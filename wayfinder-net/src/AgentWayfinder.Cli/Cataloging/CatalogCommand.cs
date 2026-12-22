using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Cli.Cataloging;

internal static class CatalogCommand
{
	public static Command Build() => Build(io: null, httpMessageHandler: null);

	public static Command Build(CliIo? io, HttpMessageHandler? httpMessageHandler = null)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the published graph",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();
		var foregroundOption = new Option<bool>("--foreground")
		{
			Description = "Run cataloging in the current terminal",
			DefaultValueFactory = _ => true,
		};
		var concurrencyOption = new Option<int>("--concurrency")
		{
			Description = "Maximum concurrent catalog operations (1-4)",
			DefaultValueFactory = _ => 1,
		};
		var changedPathOption = new Option<string[]>("--changed-path")
		{
			Description = "Incremental changed relative source path(s)",
			AllowMultipleArgumentsPerToken = true,
			DefaultValueFactory = _ => [],
		};
		var embeddingProviderOption = new Option<string?>("--embedding-provider")
		{
			Description = "Embedding provider override (ollama or openai)",
		};
		var embeddingEndpointOption = new Option<string?>("--embedding-endpoint")
		{
			Description = "Embedding endpoint URL override",
		};
		var embeddingModelOption = new Option<string?>("--embedding-model")
		{
			Description = "Embedding model override",
		};

		var command = new Command("catalog", "Build the capability catalog for a published graph");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);
		command.Options.Add(foregroundOption);
		command.Options.Add(concurrencyOption);
		command.Options.Add(changedPathOption);
		command.Options.Add(embeddingProviderOption);
		command.Options.Add(embeddingEndpointOption);
		command.Options.Add(embeddingModelOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				var concurrency = parseResult.GetValue(concurrencyOption);
				var changedPaths = parseResult.GetValue(changedPathOption) ?? [];

				if (concurrency <= 0)
				{
					return CliOutput.WriteInvalidArgument(resolvedIo.Error, "catalog --concurrency must be positive");
				}

				var config = WayfinderConfig.Load(workspace);
				if (concurrency == 1 && config.Catalog is { Concurrency: > 0 })
				{
					concurrency = config.Catalog.Concurrency;
				}

				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);
				var catalogStore = new SqliteCatalogStore(store);

				var (existingTask, found) = await catalogStore.ReadCatalogTaskAsync(workspace, cancellationToken).ConfigureAwait(false);
				if (found && existingTask is not null &&
					(string.Equals(existingTask.State, CatalogTaskState.Running, StringComparison.Ordinal) ||
					 string.Equals(existingTask.State, CatalogTaskState.Queued, StringComparison.Ordinal)))
				{
					throw new InvalidOperationException(
						$"catalog already {existingTask.State} for {workspace}: use catalog-status or catalog-stop");
				}

				using var embeddingProvider = WayfinderRuntime.TryCreateEmbeddingProvider(
					config,
					parseResult.GetValue(embeddingProviderOption),
					parseResult.GetValue(embeddingEndpointOption),
					parseResult.GetValue(embeddingModelOption),
					httpMessageHandler);

				var runner = new CatalogRunner(store, catalogStore);
				var result = await runner.RunAsync(
					new CatalogRunRequest
					{
						Workspace = workspace,
						Snapshot = snapshot,
						ChangedPaths = changedPaths,
						EmbeddingProvider = embeddingProvider,
						Concurrency = concurrency,
					},
					cancellationToken).ConfigureAwait(false);

				var retrievalMethods = new List<string> { "lexical" };
				if (result.WrittenEmbeddings > 0 ||
					(embeddingProvider is not null && result.TotalUnits > 0 && string.IsNullOrEmpty(result.EmbeddingUnavailableReason)))
				{
					retrievalMethods.Add("optional embeddings");
				}

				var payload = new CatalogCommandOutput(
					result.Snapshot.Workspace,
					result.TotalUnits,
					result.WrittenEntries,
					result.WrittenEmbeddings,
					retrievalMethods,
					string.IsNullOrEmpty(result.SynopsisUnavailableReason) ? null : result.SynopsisUnavailableReason,
					string.IsNullOrEmpty(result.EmbeddingUnavailableReason) ? null : result.EmbeddingUnavailableReason);

				var textBuilder = new StringBuilder();
				textBuilder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Catalog units: {payload.Units}"));
				textBuilder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Written entries: {payload.WrittenEntries}"));
				textBuilder.AppendLine($"Retrieval methods: {string.Join(", ", payload.RetrievalMethods)}");
				if (!string.IsNullOrEmpty(payload.EmbeddingUnavailableReason))
				{
					textBuilder.AppendLine($"Optional embeddings: skipped ({payload.EmbeddingUnavailableReason})");
				}

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					result.Snapshot,
					textBuilder.ToString().TrimEnd(),
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopeCatalogCommandOutput,
					format);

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
				return CliOutput.WriteError(resolvedIo.Error, ex, workspace);
			}
		});

		return command;
	}

	public static Command BuildStatus() => BuildStatus(io: null);

	public static Command BuildStatus(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the capability catalog",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("catalog-status", "Show latest capability catalog pass status");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);

				CatalogTask? task = null;
				var found = false;
				if (WayfinderRuntime.DatabaseExists(dbPath))
				{
					using var store = WayfinderRuntime.OpenSqliteStore(dbPath, ftsEnabled: true);
					var catalogStore = new SqliteCatalogStore(store);
					(task, found) = await catalogStore.ReadCatalogTaskAsync(workspace, cancellationToken).ConfigureAwait(false);
				}

				CatalogStatusCommandOutput payload;
				if (!found || task is null)
				{
					payload = new CatalogStatusCommandOutput(
						workspace,
						"not_started",
						0,
						0,
						string.Empty,
						null,
						null,
						0,
						0,
						0,
						[],
						null);
				}
				else
				{
					var endedAt = task.FinishedAt ?? DateTimeOffset.UtcNow;
					var elapsedMs = Math.Max(0, (endedAt - task.StartedAt).TotalMilliseconds);
					payload = new CatalogStatusCommandOutput(
						task.Workspace,
						task.State,
						task.GraphVersion,
						task.ProcessId,
						task.Stage,
						task.StartedAt,
						task.FinishedAt,
						elapsedMs,
						task.CompletedUnits,
						task.TotalUnits,
						task.ChangedPaths,
						string.IsNullOrEmpty(task.Failure) ? null : task.Failure);
				}

				CliOutput.Render(
					resolvedIo.Out,
					FormatCatalogStatusText(payload),
					payload,
					CliJsonContext.Default.CliResultEnvelopeCatalogStatusCommandOutput,
					format);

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

		return command;
	}

	public static Command BuildStop() => BuildStop(io: null);

	public static Command BuildStop(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory owning the capability catalog",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("catalog-stop", "Stop a running capability catalog pass");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);

				if (!WayfinderRuntime.DatabaseExists(dbPath))
				{
					throw new InvalidOperationException($"catalog stop: no running catalog pass for {workspace}");
				}

				using var store = WayfinderRuntime.OpenSqliteStore(dbPath, ftsEnabled: true);
				var catalogStore = new SqliteCatalogStore(store);
				var (task, found) = await catalogStore.ReadCatalogTaskAsync(workspace, cancellationToken).ConfigureAwait(false);

				if (!found || task is null ||
					(!string.Equals(task.State, CatalogTaskState.Running, StringComparison.Ordinal) &&
					 !string.Equals(task.State, CatalogTaskState.Queued, StringComparison.Ordinal)))
				{
					throw new InvalidOperationException($"catalog stop: no running catalog pass for {workspace}");
				}

				var stopped = TryTerminateProcess(task.ProcessId);
				var updated = task with
				{
					State = CatalogTaskState.Interrupted,
					FinishedAt = DateTimeOffset.UtcNow,
					ProcessId = 0,
					Stage = "Interrupted",
					Failure = stopped ? "catalog process stopped" : "catalog process was not running",
				};

				await catalogStore.WriteCatalogTaskAsync(updated, cancellationToken).ConfigureAwait(false);

				var payload = new CatalogStopCommandOutput(workspace, CatalogTaskState.Interrupted, stopped);
				CliOutput.Render(
					resolvedIo.Out,
					$"Catalog stopped: {workspace}",
					payload,
					CliJsonContext.Default.CliResultEnvelopeCatalogStopCommandOutput,
					format);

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

		return command;
	}

	private static bool TryTerminateProcess(int processId)
	{
		if (processId <= 0 || processId == Environment.ProcessId)
		{
			return false;
		}
		try
		{
			using var process = Process.GetProcessById(processId);
			if (process.HasExited)
			{
				return false;
			}
			process.Kill(entireProcessTree: true);
			return true;
		}
		catch (ArgumentException)
		{
			return false;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
		catch (System.ComponentModel.Win32Exception)
		{
			return false;
		}
	}

	private static string FormatCatalogStatusText(CatalogStatusCommandOutput data)
	{
		var builder = new StringBuilder();
		builder.AppendLine("Capability Catalog Status");
		builder.AppendLine();
		builder.AppendLine($"State: {DisplayState(data.State)}");
		builder.AppendLine($"Workspace: {data.Workspace}");
		if (string.Equals(data.State, "not_started", StringComparison.Ordinal))
		{
			builder.AppendLine();
			builder.Append("No catalog pass has been recorded for this workspace.");
			return builder.ToString();
		}

		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Graph version: {data.GraphVersion}"));
		if (data.StartedAt is { } started)
		{
			builder.AppendLine($"Started: {CliOutput.FormatTimestamp(started)}");
		}
		builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Elapsed: {data.ElapsedMs:F0} ms"));
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Progress: {data.CompletedUnits}/{data.TotalUnits} catalog units"));
		if (data.ProcessId > 0)
		{
			builder.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Process: PID {data.ProcessId}"));
		}
		if (!string.IsNullOrEmpty(data.Stage))
		{
			builder.AppendLine($"Stage: {data.Stage}");
		}
		builder.AppendLine(data.ChangedPaths.Count == 0
			? "Scope: full workspace"
			: string.Create(CultureInfo.InvariantCulture, $"Scope: {data.ChangedPaths.Count} changed files"));
		if (!string.IsNullOrEmpty(data.Failure))
		{
			builder.AppendLine($"Failure: {data.Failure}");
		}
		return builder.ToString().TrimEnd();
	}

	private static string DisplayState(string state) =>
		state switch
		{
			"not_started" => "Not started",
			CatalogTaskState.Queued => "Queued",
			CatalogTaskState.Running => "Running",
			CatalogTaskState.Interrupted => "Interrupted",
			CatalogTaskState.Complete => "Complete",
			CatalogTaskState.Failed => "Failed",
			_ => state,
		};
}
