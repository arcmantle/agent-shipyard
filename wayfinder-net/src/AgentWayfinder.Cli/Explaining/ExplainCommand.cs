using System.CommandLine;
using System.Globalization;
using System.Text;
using AgentWayfinder.Cli.Infrastructure;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Cli.Explaining;

internal static class ExplainCommand
{
	private const int MaxCandidates = 5;

	public static Command Build() => Build(io: null);

	public static Command Build(CliIo? io)
	{
		var firstArg = new Argument<string?>("workspace-or-node")
		{
			Description = "Workspace path (when two arguments are passed) or node query",
			DefaultValueFactory = _ => null,
		};
		var secondArg = new Argument<string?>("node")
		{
			Description = "Node ID, name, or qualified name when workspace is passed first",
			DefaultValueFactory = _ => null,
		};
		var workspaceOption = CliOutput.CreateWorkspaceOption();
		var dbOption = CliOutput.CreateDatabaseOption();
		var formatOption = CliOutput.CreateFormatOption();

		var command = new Command("explain", "Inspect a graph node, its evidence, and supporting edges");
		command.Aliases.Add("inspect");
		command.Arguments.Add(firstArg);
		command.Options.Add(workspaceOption);
		command.Arguments.Add(secondArg);
		command.Options.Add(dbOption);
		command.Options.Add(formatOption);

		command.SetAction(async (parseResult, cancellationToken) =>
		{
			var resolvedIo = CliIo.Resolve(parseResult, io);
			string? workspace = null;
			try
			{
				var format = CliOutput.ParseFormat(parseResult.GetValue(formatOption));
				var first = parseResult.GetValue(firstArg);
				var second = parseResult.GetValue(secondArg);

				string term;
				if (!string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second))
				{
					workspace = Path.GetFullPath(first);
					term = second;
				}
				else if (!string.IsNullOrWhiteSpace(first))
				{
					workspace = Path.GetFullPath(parseResult.GetValue(workspaceOption) ?? Directory.GetCurrentDirectory());
					term = first;
				}
				else
				{
					return CliOutput.WriteInvalidArgument(
						resolvedIo.Error,
						"explain requires a node query (or workspace path and node query)");
				}

				var dbPath = WayfinderRuntime.ResolveDatabasePath(workspace, parseResult.GetValue(dbOption), ensureDirectory: false);
				using var store = WayfinderRuntime.OpenExistingSqliteStore(dbPath, workspace, ftsEnabled: true);
				var snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace), cancellationToken).ConfigureAwait(false);

				var exactMatches = await store.LookupExactNodesAsync(snapshot, term, cancellationToken).ConfigureAwait(false);
				var matches = exactMatches.Count > 0
					? exactMatches
					: await store.LookupNodesAsync(
						snapshot,
						new NodeLookupRequest { Text = term, Limit = MaxCandidates + 1 },
						cancellationToken).ConfigureAwait(false);

				ExplainCommandOutput payload;
				if (matches.Count == 1)
				{
					var explanation = await store.ExplainAsync(
						snapshot,
						new ExplainRequest(matches[0].Node.Id),
						cancellationToken).ConfigureAwait(false);

					var catalogStore = new SqliteCatalogStore(store);
					var entries = await catalogStore.ReadCatalogEntriesAsync(
						snapshot,
						new CatalogEntryReadRequest([explanation.Node.Id]),
						cancellationToken).ConfigureAwait(false);

					payload = new ExplainCommandOutput(
						[],
						0,
						explanation,
						BuildCatalogEvidence(entries));
				}
				else
				{
					var candidateCount = Math.Min(matches.Count, MaxCandidates);
					var candidates = new Node[candidateCount];
					for (var i = 0; i < candidateCount; i++)
					{
						candidates[i] = matches[i].Node;
					}
					payload = new ExplainCommandOutput(
						candidates,
						Math.Max(0, matches.Count - MaxCandidates),
						null,
						[]);
				}

				CliOutput.RenderSnapshot(
					resolvedIo.Out,
					snapshot,
					FormatExplainText(payload),
					payload,
					CliJsonContext.Default.CliSnapshotEnvelopeExplainCommandOutput,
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

	private static List<ExplainCatalogEvidenceDto> BuildCatalogEvidence(IReadOnlyList<CatalogEntry> entries)
	{
		var evidence = new List<ExplainCatalogEvidenceDto>();
		for (var i = 0; i < entries.Count; i++)
		{
			var entry = entries[i];
			if (!string.IsNullOrWhiteSpace(entry.DeterministicSynopsis))
			{
				evidence.Add(new ExplainCatalogEvidenceDto(CatalogEmbeddingSource.Deterministic, entry.DeterministicSynopsis));
			}
			if (!string.IsNullOrWhiteSpace(entry.CopilotSynopsis))
			{
				evidence.Add(new ExplainCatalogEvidenceDto(CatalogEmbeddingSource.Copilot, entry.CopilotSynopsis));
			}
			if (!string.IsNullOrWhiteSpace(entry.OllamaSynopsis))
			{
				evidence.Add(new ExplainCatalogEvidenceDto(CatalogEmbeddingSource.Ollama, entry.OllamaSynopsis));
			}
			if (!string.IsNullOrWhiteSpace(entry.ClaudeSynopsis))
			{
				evidence.Add(new ExplainCatalogEvidenceDto(CatalogEmbeddingSource.Claude, entry.ClaudeSynopsis));
			}
		}
		return evidence;
	}

	private static string FormatExplainText(ExplainCommandOutput data)
	{
		if (data.Explanation is null)
		{
			if (data.Candidates.Count == 0)
			{
				return "No matching node.";
			}
			var candidateBuilder = new StringBuilder();
			candidateBuilder.AppendLine("Ambiguous node query. Candidates:");
			for (var i = 0; i < data.Candidates.Count; i++)
			{
				var candidate = data.Candidates[i];
				candidateBuilder.AppendLine($"- {candidate.Id}: {candidate.QualifiedName}");
			}
			if (data.RemainderCount > 0)
			{
				candidateBuilder.AppendLine(string.Create(
					CultureInfo.InvariantCulture,
					$"- {data.RemainderCount} additional candidate(s)"));
			}
			return candidateBuilder.ToString().TrimEnd();
		}

		var node = data.Explanation.Node;
		var builder = new StringBuilder();
		builder.AppendLine($"Node: {node.Id}");
		builder.AppendLine($"Name: {node.QualifiedName}");
		builder.AppendLine($"Kind: {node.Kind}");
		builder.AppendLine(string.Create(
			CultureInfo.InvariantCulture,
			$"Source: {node.Evidence.Span.Path}:{node.Evidence.Span.StartLine}:{node.Evidence.Span.StartColumn}-{node.Evidence.Span.EndLine}:{node.Evidence.Span.EndColumn}"));
		builder.AppendLine($"Extractor: {node.Evidence.Extractor}");
		builder.AppendLine($"Provenance: {node.Evidence.Provenance}");
		builder.AppendLine($"Confidence: {node.Evidence.Confidence}");
		builder.AppendLine();
		builder.AppendLine("Direct edges:");

		var groups = new Dictionary<string, List<Edge>>(StringComparer.Ordinal);
		var edges = data.Explanation.SupportingFacts.Edges;
		for (var i = 0; i < edges.Count; i++)
		{
			var edge = edges[i];
			if (!groups.TryGetValue(edge.Relation, out var list))
			{
				list = [];
				groups[edge.Relation] = list;
			}
			list.Add(edge);
		}

		if (groups.Count == 0)
		{
			builder.AppendLine("None.");
		}
		else
		{
			var relations = new List<string>(groups.Keys);
			relations.Sort(StringComparer.Ordinal);
			for (var i = 0; i < relations.Count; i++)
			{
				var relation = relations[i];
				var relationEdges = groups[relation];
				relationEdges.Sort(static (left, right) =>
				{
					var cmp = string.CompareOrdinal(left.SourceId, right.SourceId);
					return cmp != 0 ? cmp : string.CompareOrdinal(left.TargetId, right.TargetId);
				});
				builder.AppendLine(string.Create(
					CultureInfo.InvariantCulture,
					$"{relation} ({relationEdges.Count}):"));
				for (var e = 0; e < relationEdges.Count; e++)
				{
					var edge = relationEdges[e];
					builder.AppendLine($"- {edge.SourceId} -> {edge.TargetId} [{edge.Evidence.Confidence}, {edge.Evidence.Span.Path}]");
				}
			}
		}

		if (data.CatalogEvidence.Count > 0)
		{
			builder.AppendLine();
			builder.AppendLine("Catalog evidence:");
			for (var i = 0; i < data.CatalogEvidence.Count; i++)
			{
				var item = data.CatalogEvidence[i];
				builder.AppendLine($"- {item.Generator}: {item.Synopsis}");
			}
		}

		return builder.ToString().TrimEnd();
	}
}
