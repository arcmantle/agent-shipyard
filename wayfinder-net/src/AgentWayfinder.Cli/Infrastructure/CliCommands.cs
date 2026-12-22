using System.CommandLine;
using AgentWayfinder.Cli.Asking;
using AgentWayfinder.Cli.Benchmarking;
using AgentWayfinder.Cli.Cataloging;
using AgentWayfinder.Cli.Daemon;
using AgentWayfinder.Cli.Explaining;
using AgentWayfinder.Cli.Exporting;
using AgentWayfinder.Cli.Indexing;
using AgentWayfinder.Cli.Mcp;
using AgentWayfinder.Cli.Pathing;
using AgentWayfinder.Cli.Planning;
using AgentWayfinder.Cli.Querying;
using AgentWayfinder.Cli.Skills;
using AgentWayfinder.Cli.Versioning;

namespace AgentWayfinder.Cli.Infrastructure;

internal static class CliCommands
{
	public static void RegisterCoreCommands(RootCommand root) =>
		RegisterCoreCommands(root, io: null);

	public static void RegisterCoreCommands(RootCommand root, CliIo? io, HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentNullException.ThrowIfNull(root);

		root.Subcommands.Add(IndexCommand.Build(io));
		root.Subcommands.Add(QueryCommand.Build(io, httpMessageHandler));
		root.Subcommands.Add(BenchmarkCommand.Build());
		root.Subcommands.Add(AskCommand.Build(io, httpMessageHandler));
		root.Subcommands.Add(ExplainCommand.Build(io));
		root.Subcommands.Add(PathCommand.Build(io));
		root.Subcommands.Add(ExportCommand.Build(io));
		root.Subcommands.Add(RollbackCommand.Build(io));
		root.Subcommands.Add(PruneCommand.Build(io));
		root.Subcommands.Add(CatalogCommand.Build(io, httpMessageHandler));
		root.Subcommands.Add(CatalogCommand.BuildStatus(io));
		root.Subcommands.Add(CatalogCommand.BuildStop(io));
		root.Subcommands.Add(IndexerCommand.Build(io));
		root.Subcommands.Add(PlannerMetricsCommand.Build(io));
		root.Subcommands.Add(InstallCommand.Build(io));
	}
}

public static class CliApp
{
	public static Task<int> RunAsync(string[] args)
	{
		ArgumentNullException.ThrowIfNull(args);
		var rootCommand = new RootCommand("Agent Wayfinder (.NET 11 NativeAOT)");
		CliCommands.RegisterCoreCommands(rootCommand);
		rootCommand.Subcommands.Add(McpCommand.Build());
		return rootCommand.Parse(args).InvokeAsync();
	}
}
