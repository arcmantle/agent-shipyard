using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Indexing;

namespace AgentWayfinder.Cli.Daemon;

internal static class IndexerCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var formatOption = CliOutput.CreateFormatOption();
		formatOption.Recursive = true;

		var command = new Command("indexer", "Control the background workspace indexer daemon");
		command.Options.Add(formatOption);

		command.Subcommands.Add(BuildServe(formatOption, io));
		command.Subcommands.Add(BuildStart(formatOption, io));
		command.Subcommands.Add(BuildStop(formatOption, io));
		command.Subcommands.Add(BuildStatus(formatOption, io));

		return command;
	}

	private static Command BuildServe(Option<string> formatOption, CliIo? io)
	{
		var workspaceArg = CreateWorkspaceArgument();
		var dbOption = CliOutput.CreateDatabaseOption();
		var endpointOption = CreateEndpointOption();
		var idleTimeoutOption = new Option<int>("--idle-timeout-seconds")
		{
			Description = "Idle shutdown timeout in seconds (0 disables idle timeout)",
			DefaultValueFactory = _ => (int)IndexerControlServer.DefaultIdleTimeout.TotalSeconds,
		};
		var noWatchOption = new Option<bool>("--no-watch")
		{
			Description = "Disable file system watcher",
			DefaultValueFactory = _ => false,
		};

		var subcommand = new Command("serve", "Run the workspace indexer in the foreground");
		subcommand.Arguments.Add(workspaceArg);
		subcommand.Options.Add(dbOption);
		subcommand.Options.Add(endpointOption);
		subcommand.Options.Add(idleTimeoutOption);
		subcommand.Options.Add(noWatchOption);

		subcommand.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				_ = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption));
				var endpoint = parseResult.GetValue(endpointOption);
				var idleSeconds = parseResult.GetValue(idleTimeoutOption);
				var noWatch = parseResult.GetValue(noWatchOption);

				if (idleSeconds < 0)
				{
					return CliOutput.WriteInvalidArgument(resolvedIo.Error, "--idle-timeout-seconds must be non-negative");
				}

				var idleTimeout = idleSeconds == 0
					? Timeout.InfiniteTimeSpan
					: TimeSpan.FromSeconds(idleSeconds);

				using var store = WayfinderRuntime.OpenStore(dbPath, ftsEnabled: true);
				var indexer = new WorkspaceIndexer(
					WayfinderRuntime.CreateDefaultRegistry(),
					WayfinderRuntime.CreateDiscoverer());

				await using var coordinator = new IndexerCoordinator(
					store,
					indexer,
					new IndexerCoordinatorOptions
					{
						WorkspaceRoot = workspace,
						EndpointOverride = endpoint,
						EnableFileWatcher = !noWatch,
						RetainCatalogUnits = true,
					});

				await using var server = new IndexerControlServer(coordinator, idleTimeout);
				await server.RunAsync(cancellationToken).ConfigureAwait(false);
				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				return 0;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return subcommand;
	}

	private static Command BuildStart(Option<string> formatOption, CliIo? io)
	{
		var workspaceArg = CreateWorkspaceArgument();
		var dbOption = CliOutput.CreateDatabaseOption();
		var endpointOption = CreateEndpointOption();

		var subcommand = new Command("start", "Start the workspace indexer in the background");
		subcommand.Arguments.Add(workspaceArg);
		subcommand.Options.Add(dbOption);
		subcommand.Options.Add(endpointOption);

		subcommand.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbValue = parseResult.GetValue(dbOption);
				var endpoint = parseResult.GetValue(endpointOption);

				var existingStatus = await IndexerLifecycle.GetStatusAsync(workspace, endpoint, cancellationToken).ConfigureAwait(false);
				if (existingStatus.Running)
				{
					RenderStatus(resolvedIo.Out, existingStatus, format);
					return 0;
				}

				LaunchBackgroundServeProcess(workspace, dbValue, endpoint);

				var deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 3.0);
				IndexerStatus? startedStatus = null;
				while (Stopwatch.GetTimestamp() < deadline)
				{
					cancellationToken.ThrowIfCancellationRequested();
					var candidate = await IndexerLifecycle.GetStatusAsync(workspace, endpoint, cancellationToken).ConfigureAwait(false);
					if (candidate.Running)
					{
						startedStatus = candidate;
						break;
					}
					await Task.Delay(25, cancellationToken).ConfigureAwait(false);
				}

				if (startedStatus is null)
				{
					throw new InvalidOperationException(
						$"start workspace indexer: timed out waiting for control endpoint for {workspace}");
				}

				RenderStatus(resolvedIo.Out, startedStatus, format);
				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return subcommand;
	}

	private static Command BuildStop(Option<string> formatOption, CliIo? io)
	{
		var workspaceArg = CreateWorkspaceArgument();
		var endpointOption = CreateEndpointOption();

		var subcommand = new Command("stop", "Stop the running workspace indexer");
		subcommand.Arguments.Add(workspaceArg);
		subcommand.Options.Add(endpointOption);

		subcommand.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var endpoint = parseResult.GetValue(endpointOption);

				var status = await IndexerLifecycle.StopAsync(workspace, endpoint, cancellationToken).ConfigureAwait(false);
				RenderStatus(resolvedIo.Out, status, format);
				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return subcommand;
	}

	private static Command BuildStatus(Option<string> formatOption, CliIo? io)
	{
		var workspaceArg = CreateWorkspaceArgument();
		var endpointOption = CreateEndpointOption();

		var subcommand = new Command("status", "Show workspace indexer status");
		subcommand.Arguments.Add(workspaceArg);
		subcommand.Options.Add(endpointOption);

		subcommand.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var endpoint = parseResult.GetValue(endpointOption);

				var status = await IndexerLifecycle.GetStatusAsync(workspace, endpoint, cancellationToken).ConfigureAwait(false);
				RenderStatus(resolvedIo.Out, status, format);
				return 0;
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
#pragma warning disable CA1031 // CLI command boundary renders structured errors and exit codes.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				return CliOutput.WriteError(resolvedIo.Error, ex);
			}
		});

		return subcommand;
	}

	private static Argument<string> CreateWorkspaceArgument() =>
		new("workspace")
		{
			Description = "Workspace directory to manage",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};

	private static Option<string?> CreateEndpointOption() =>
		new("--endpoint")
		{
			Description = "Optional control socket endpoint override",
		};

	private static void LaunchBackgroundServeProcess(string workspace, string? dbValue, string? endpoint)
	{
		var processPath = Environment.ProcessPath
			?? throw new InvalidOperationException("start workspace indexer: unable to determine executable path");

		var nullDevicePath = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
		using var nullReadHandle = File.OpenHandle(nullDevicePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		using var nullWriteHandle = File.OpenHandle(nullDevicePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);

		var startInfo = new ProcessStartInfo
		{
			FileName = processPath,
			UseShellExecute = false,
			CreateNoWindow = true,
			StandardInputHandle = nullReadHandle,
			StandardOutputHandle = nullWriteHandle,
			StandardErrorHandle = nullWriteHandle,
		};

		var fileName = Path.GetFileNameWithoutExtension(processPath);
		if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
		{
			var entryPath = Path.Combine(AppContext.BaseDirectory, "wayfinder.dll");
			startInfo.ArgumentList.Add(entryPath);
		}

		startInfo.ArgumentList.Add("indexer");
		startInfo.ArgumentList.Add("serve");
		startInfo.ArgumentList.Add(workspace);
		if (!string.IsNullOrWhiteSpace(dbValue))
		{
			startInfo.ArgumentList.Add("--database");
			startInfo.ArgumentList.Add(Path.GetFullPath(dbValue));
		}
		if (!string.IsNullOrWhiteSpace(endpoint))
		{
			startInfo.ArgumentList.Add("--endpoint");
			startInfo.ArgumentList.Add(endpoint);
		}

		using var process = Process.Start(startInfo)
			?? throw new InvalidOperationException("start workspace indexer: failed to launch background process");
	}

	private static void RenderStatus(TextWriter writer, IndexerStatus status, CliFormat format)
	{
		CliOutput.Render(
			writer,
			FormatStatusText(status),
			status,
			CliJsonContext.Default.CliResultEnvelopeIndexerStatus,
			format);
	}

	private static string FormatStatusText(IndexerStatus status)
	{
		var builder = new StringBuilder();
		builder.AppendLine($"Workspace: {status.Workspace}");
		builder.AppendLine($"State: {status.State}");
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Running: {status.Running}"));
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Process ID: {status.ProcessId}"));
		builder.AppendLine($"Endpoint: {status.Endpoint}");
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Version: {status.GraphVersion}"));
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Queued changes: {status.QueuedChanges}"));
		if (status.StartedAt is { } startedAt)
		{
			builder.AppendLine($"Started at: {CliOutput.FormatTimestamp(startedAt)}");
		}
		if (status.LastIndexedAt is { } lastIndexedAt)
		{
			builder.AppendLine($"Last indexed at: {CliOutput.FormatTimestamp(lastIndexedAt)}");
		}
		builder.Append($"Error: {status.LastError}");
		return builder.ToString();
	}
}
