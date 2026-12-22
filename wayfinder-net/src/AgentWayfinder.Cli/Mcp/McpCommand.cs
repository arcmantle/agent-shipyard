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
		var dbOption = new Option<string?>("--db")
		{
			Description = "Optional default path to the SQLite graph database",
		};

		var command = new Command("mcp", "Run the Model Context Protocol stdio server");
		command.Options.Add(workspaceOption);
		command.Options.Add(dbOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var workspace = parseResult.GetValue(workspaceOption);
			var dbPath = parseResult.GetValue(dbOption);

			var options = new McpServerOptions
			{
				DefaultWorkspace = string.IsNullOrWhiteSpace(workspace) ? null : Path.GetFullPath(workspace),
				DefaultDatabasePath = string.IsNullOrWhiteSpace(dbPath) ? null : Path.GetFullPath(dbPath),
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
			catch (Exception ex)
			{
				Console.Error.WriteLine($"error: serve MCP over stdio: {ex.Message}");
				return 1;
			}
		});

		return command;
	}
}
