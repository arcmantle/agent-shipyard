using System.CommandLine;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Mcp;

namespace AgentWayfinder.Cli.Mcp;

internal static class McpCommand
{
	public static Command Build()
	{
		var workspaceOption = new Option<string?>("--workspace")
		{
			Description = "Optional default workspace directory for MCP tool calls",
		};
		var storageOptions = CliStorageOptions.Create(defaultDescriptions: true);

		var command = new Command("mcp", "Run the Model Context Protocol stdio server");
		command.Options.Add(workspaceOption);
		storageOptions.AddTo(command);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var workspace = parseResult.GetValue(workspaceOption);
			var storageSelection = storageOptions.Bind(parseResult);

			var options = new McpServerOptions
			{
				DefaultWorkspace = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace),
				DefaultStorageProvider = storageSelection.StorageProvider,
				DefaultDatabasePath = string.IsNullOrWhiteSpace(storageSelection.DatabasePath)
					? null
					: string.Equals(storageSelection.DatabasePath, ":memory:", StringComparison.Ordinal)
						? ":memory:"
						: Path.GetFullPath(storageSelection.DatabasePath),
				DefaultConnectionString = storageSelection.ConnectionString,
				DefaultSchema = storageSelection.Schema,
				StorageProviders = WayfinderRuntime.CreateStorageProviders(),
				ExtractorRegistry = WayfinderRuntime.CreateDefaultRegistry(),
				Discoverer = WayfinderRuntime.CreateDiscoverer(),
			};

			try
			{
				using var server = new McpServer(Console.In, Console.Out, options);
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
				Console.Error.WriteLine($"error: serve MCP over stdio: {ex.Message}");
				return CliOutput.ExitCode(ex);
			}
		});

		return command;
	}
}
