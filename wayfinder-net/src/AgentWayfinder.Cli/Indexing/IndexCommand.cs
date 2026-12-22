using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Indexing;

namespace AgentWayfinder.Cli.Indexing;

internal static class IndexCommand
{
	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var workspaceArg = new Argument<string>("workspace")
		{
			Description = "Workspace directory to index",
			DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
		};
		var dbOption = CliOutput.CreateDatabaseOption();
		var ftsOption = new Option<bool>("--fts")
		{
			Description = "Enable contentless FTS5 node lexical index",
			DefaultValueFactory = _ => true,
		};
		var retainCatalogUnitsOption = new Option<bool>("--retain-catalog-units")
		{
			Description = "Retain extracted catalog units for capability cataloging",
			DefaultValueFactory = _ => true,
		};
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("index", "Index a workspace into a local SQLite code graph");
		command.Arguments.Add(workspaceArg);
		command.Options.Add(dbOption);
		command.Options.Add(ftsOption);
		command.Options.Add(retainCatalogUnitsOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var workspace = Path.GetFullPath(parseResult.GetValue(workspaceArg) ?? Directory.GetCurrentDirectory());
				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption));
				var ftsEnabled = parseResult.GetValue(ftsOption);
				var retainCatalogUnits = parseResult.GetValue(retainCatalogUnitsOption);

				var started = Stopwatch.GetTimestamp();
				var registry = WayfinderRuntime.CreateDefaultRegistry();
				var discoverer = WayfinderRuntime.CreateDiscoverer();
				var indexer = new WorkspaceIndexer(registry, discoverer);

				using var store = WayfinderRuntime.OpenStore(dbPath, ftsEnabled);
				var result = await indexer.IndexAsync(
					store,
					new IndexRequest
					{
						Root = workspace,
						RetainCatalogUnits = retainCatalogUnits,
					},
					cancellationToken).ConfigureAwait(false);
				var counts = await store.GetFactCountsAsync(result.Snapshot, cancellationToken).ConfigureAwait(false);
				var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

				var payload = new IndexCommandOutput(
					workspace,
					dbPath,
					result.Snapshot.Version,
					result.Snapshot.PublishedAt,
					counts.Nodes,
					counts.Edges,
					result.Diagnostics.Count,
					elapsedMs);

				var text = string.Create(
					CultureInfo.InvariantCulture,
					$"Indexed {workspace} -> {dbPath} (v{result.Snapshot.Version}, {counts.Nodes} nodes, {counts.Edges} edges, {elapsedMs:F1} ms)");

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					result.Snapshot,
					text,
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopeIndexCommandOutput,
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
}
