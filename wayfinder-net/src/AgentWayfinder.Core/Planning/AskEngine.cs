using System.Globalization;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Planning;

public sealed record AskRequest
{
	public required string Question { get; init; }

	public int MaxDepth { get; init; } = 2;

	public int MaxNodes { get; init; } = 100;

	public int MaxQueries { get; init; } = 3;

	public int MaxRankedNodes { get; init; } = 25;

	public IReadOnlyList<string> Hints { get; init; } = [];

	public bool ExpandNeighborhood { get; init; } = true;

	public bool IncludeDiagnostics { get; init; }

	public bool AllowDeterministicFallback { get; init; }
}

public sealed record ExecutedAskQuery(
	string Source,
	bool Succeeded,
	int RowCount,
	int NodeCount,
	int EdgeCount,
	bool Truncated,
	string Error = "",
	GraphQueryDiagnostics? Diagnostics = null);

public sealed record AskPlanSummary(
	string Provider,
	string Model,
	bool UsedFallback,
	string Rationale,
	IReadOnlyList<string> PlannedQueries,
	IReadOnlyList<string> SearchTerms,
	string SelectedSource,
	double Confidence,
	IReadOnlyList<string> ConfidenceBasis,
	PlannerMetric? Metric = null);

public sealed record AskResult
{
	public required string Question { get; init; }

	public required Snapshot Snapshot { get; init; }

	public required AskPlanSummary Plan { get; init; }

	public IReadOnlyList<RankedNode> RankedNodes { get; init; } = [];

	public Facts Facts { get; init; } = Facts.Empty;

	public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];

	public IReadOnlyList<FactEvidence> Evidence { get; init; } = [];

	public IReadOnlyList<ExecutedAskQuery> ExecutedQueries { get; init; } = [];

	public IReadOnlyList<string> Warnings { get; init; } = [];

	public GraphQueryDiagnostics? Diagnostics { get; init; }

	public bool Truncated { get; init; }
}

public sealed class AskEngine
{
	private readonly IGraphStore _graphStore;
	private readonly ICatalogStore? _catalogStore;
	private readonly IEmbeddingProvider? _embeddingProvider;
	private readonly IPlannerProvider? _planner;

	public AskEngine(
		IGraphStore graphStore,
		ICatalogStore? catalogStore = null,
		IEmbeddingProvider? embeddingProvider = null,
		IPlannerProvider? planner = null)
	{
		ArgumentNullException.ThrowIfNull(graphStore);
		_graphStore = graphStore;
		_catalogStore = catalogStore;
		_embeddingProvider = embeddingProvider;
		_planner = planner;
	}

	public async ValueTask<AskResult> AskAsync(
		Snapshot snapshot,
		AskRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		if (string.IsNullOrWhiteSpace(request.Question))
		{
			throw new ArgumentException("ask planning: question is required.", nameof(request));
		}
		if (request.MaxDepth < 0 || request.MaxNodes <= 0)
		{
			throw new ArgumentException(
				"ask planning: limits require non-negative MaxDepth and positive MaxNodes.",
				nameof(request));
		}
		if (request.MaxQueries is < 1 or > GraphPlanningProtocol.MaxCandidates)
		{
			throw new ArgumentException(
				"ask planning: MaxQueries must be between 1 and 3.",
				nameof(request));
		}

		var schema = await _graphStore.GetGraphQuerySchemaAsync(snapshot, cancellationToken).ConfigureAwait(false);
		var limits = new GraphQueryLimits(request.MaxDepth, request.MaxNodes);
		var capabilities = new GraphRetrievalCapabilities(
			Lexical: _catalogStore is not null || _graphStore.NodeFtsEnabled,
			Vector: _catalogStore is not null && _embeddingProvider is not null);

		var planRequest = new PlanRequest
		{
			Question = request.Question,
			Schema = schema,
			Hints = request.Hints,
			MaxQueries = request.MaxQueries,
			MaxDepth = request.MaxDepth,
			MaxNodes = request.MaxNodes,
		};

		var warnings = new List<string>();
		PlanResult plan;
		if (_planner is null)
		{
			plan = await DeterministicFallbackPlanner.Instance.PlanAsync(planRequest, cancellationToken).ConfigureAwait(false);
		}
		else
		{
			try
			{
				plan = await _planner.PlanAsync(planRequest, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex) when (request.AllowDeterministicFallback)
			{
				warnings.Add($"configured planner \"{_planner.Name}\" failed and fell back to deterministic planning: {ex.Message}");
				plan = await DeterministicFallbackPlanner.Instance.PlanAsync(planRequest, cancellationToken).ConfigureAwait(false);
			}
			catch (PlannerException)
			{
				throw;
			}
			catch (Exception ex)
			{
				throw new PlannerException(
					PlannerErrorKind.Unavailable,
					$"ask planning: check the selected AI provider: {ex.Message}",
					ex);
			}
		}

		if (plan.Queries.Count == 0 || plan.Queries.Count > GraphPlanningProtocol.MaxCandidates)
		{
			throw new PlannerException(
				PlannerErrorKind.InvalidResponse,
				"ask planning: selected provider must return one through three candidates");
		}

		var executedQueries = new List<ExecutedAskQuery>(plan.Queries.Count);
		var executedCandidates = new List<ExecutedCandidate>(plan.Queries.Count);
		var rejectedWarnings = new List<string>();

		for (var i = 0; i < plan.Queries.Count; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var source = plan.Queries[i];
			try
			{
				var parsed = GraphQueryParser.Parse(source);
				ValidateAgainstSchemaAndLimits(parsed, schema, limits, capabilities);

				var seeds = parsed.Search is not null
					? await ResolveSearchSeedsAsync(snapshot, parsed.Search, limits.MaxNodes, cancellationToken).ConfigureAwait(false)
					: [];

				var queryResult = await _graphStore.ExecuteGraphQueryAsync(
					snapshot,
					new GraphQueryRequest
					{
						Query = parsed,
						Limits = limits,
						SeedNodeIds = seeds,
						Diagnostics = request.IncludeDiagnostics,
					},
					cancellationToken).ConfigureAwait(false);

				var evidence = CollectEvidence(queryResult.Facts);
				var key = ResultRanker.BuildCandidateKey(queryResult);
				var quality = ResultRanker.ComputeEvidenceQuality(evidence, queryResult.Truncated);

				executedCandidates.Add(new ExecutedCandidate(
					source,
					queryResult,
					evidence,
					key,
					quality,
					queryResult.Truncated));

				executedQueries.Add(new ExecutedAskQuery(
					source,
					Succeeded: true,
					RowCount: queryResult.Rows.Count,
					NodeCount: queryResult.Facts.Nodes.Count,
					EdgeCount: queryResult.Facts.Edges.Count,
					Truncated: queryResult.Truncated,
					Diagnostics: queryResult.Diagnostics));
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex) when (ex is FormatException or StorageException or PlannerException or InvalidOperationException)
			{
				var message = string.Create(CultureInfo.InvariantCulture, $"candidate {i + 1}: {ex.Message}");
				rejectedWarnings.Add(message);
				executedQueries.Add(new ExecutedAskQuery(
					source,
					Succeeded: false,
					RowCount: 0,
					NodeCount: 0,
					EdgeCount: 0,
					Truncated: false,
					Error: ex.Message));
			}
		}

		if (executedCandidates.Count == 0 && !plan.UsedFallback)
		{
			throw new PlannerException(
				PlannerErrorKind.InvalidResponse,
				$"ask planning: no valid candidate could execute; check the selected provider and snapshot vocabulary: {string.Join("; ", rejectedWarnings)}");
		}

		var searchTerms = plan.SearchTerms.Count > 0
			? plan.SearchTerms
			: GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints);

		var retrievalScores = new Dictionary<string, double>(StringComparer.Ordinal);
		var retrievalNodes = new Dictionary<string, Node>(StringComparer.Ordinal);

		await CollectRetrievalSignalsAsync(
			snapshot,
			request.Question,
			searchTerms,
			limits.MaxNodes,
			retrievalScores,
			retrievalNodes,
			cancellationToken).ConfigureAwait(false);

		Facts mergedFacts;
		IReadOnlyList<IReadOnlyList<string>> selectedRows;
		string selectedSource;
		double confidence;
		IReadOnlyList<string> confidenceBasis;
		GraphQueryDiagnostics? selectedDiagnostics;
		var truncated = false;
		var primaryNodeIds = new HashSet<string>(StringComparer.Ordinal);

		if (executedCandidates.Count > 0)
		{
			var selection = ResultRanker.SelectBestCandidate(executedCandidates, rejectedWarnings);
			selectedSource = selection.Selected.Source;
			confidence = selection.Confidence;
			confidenceBasis = selection.ConfidenceBasis;
			selectedRows = selection.Selected.Result.Rows;
			selectedDiagnostics = selection.Selected.Result.Diagnostics;
			truncated = selection.Selected.Result.Truncated;
			mergedFacts = selection.Selected.Result.Facts;

			for (var i = 0; i < selection.Warnings.Count; i++)
			{
				warnings.Add(selection.Warnings[i]);
			}

			for (var i = 0; i < mergedFacts.Nodes.Count; i++)
			{
				primaryNodeIds.Add(mergedFacts.Nodes[i].Id);
			}

			if (mergedFacts.Nodes.Count == 0 && plan.UsedFallback && retrievalNodes.Count > 0)
			{
				var fallbackNodes = retrievalNodes.Values.Take(limits.MaxNodes).ToList();
				fallbackNodes.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
				mergedFacts = new Facts(fallbackNodes, []);
			}
		}
		else
		{
			for (var i = 0; i < rejectedWarnings.Count; i++)
			{
				warnings.Add(rejectedWarnings[i]);
			}
			selectedSource = string.Empty;
			confidence = 0.0;
			confidenceBasis = ["fallback retrieval used after candidate queries produced no executable plan"];
			selectedRows = [];
			selectedDiagnostics = null;

			var fallbackNodes = retrievalNodes.Values.Take(limits.MaxNodes).ToList();
			fallbackNodes.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));
			mergedFacts = new Facts(fallbackNodes, []);
		}

		if (request.ExpandNeighborhood &&
			request.MaxDepth > 0 &&
			mergedFacts.Nodes.Count > 0 &&
			mergedFacts.Edges.Count == 0 &&
			mergedFacts.Nodes.Count < request.MaxNodes)
		{
			var seedIds = mergedFacts.Nodes.Take(Math.Min(10, mergedFacts.Nodes.Count)).Select(static n => n.Id).ToArray();
			var traversal = await _graphStore.TraverseAsync(
				snapshot,
				new TraversalRequest
				{
					StartNodeIds = seedIds,
					Direction = TraversalDirection.Both,
					MaxDepth = Math.Min(request.MaxDepth, 1),
					MaxNodes = request.MaxNodes,
				},
				cancellationToken).ConfigureAwait(false);

			mergedFacts = MergeFacts(mergedFacts, traversal.Facts, request.MaxNodes);
			truncated |= traversal.Truncated;
		}

		var allEvidence = CollectEvidence(mergedFacts);
		var rankedNodes = ResultRanker.RankNodes(
			mergedFacts,
			primaryNodeIds,
			searchTerms,
			retrievalScores,
			request.MaxRankedNodes);

		return new AskResult
		{
			Question = request.Question,
			Snapshot = snapshot,
			Plan = new AskPlanSummary(
				plan.Provider,
				plan.Model,
				plan.UsedFallback,
				plan.Rationale,
				plan.Queries,
				searchTerms,
				selectedSource,
				confidence,
				confidenceBasis,
				plan.Metric),
			RankedNodes = rankedNodes,
			Facts = mergedFacts,
			Rows = selectedRows,
			Evidence = allEvidence,
			ExecutedQueries = executedQueries,
			Warnings = warnings,
			Diagnostics = selectedDiagnostics,
			Truncated = truncated,
		};
	}

	private async ValueTask<IReadOnlyList<string>> ResolveSearchSeedsAsync(
		Snapshot snapshot,
		GraphQuerySearchClause search,
		int limit,
		CancellationToken cancellationToken)
	{
		if (search.Kind == GraphQuerySearchKind.Lexical)
		{
			if (_catalogStore is not null)
			{
				var catalogMatches = await _catalogStore.SearchCatalogAsync(
					snapshot,
					new CatalogSearchRequest(search.Text, limit),
					cancellationToken).ConfigureAwait(false);
				if (catalogMatches.Count > 0)
				{
					var seeds = new string[Math.Min(limit, catalogMatches.Count)];
					for (var i = 0; i < seeds.Length; i++)
					{
						seeds[i] = catalogMatches[i].Node.Id;
					}
					return seeds;
				}
			}

			var lexicalMatches = await _graphStore.SearchNodesAsync(
				snapshot,
				new LexicalSearchRequest { Text = search.Text, Limit = limit },
				cancellationToken).ConfigureAwait(false);
			var lexicalSeeds = new string[Math.Min(limit, lexicalMatches.Count)];
			for (var i = 0; i < lexicalSeeds.Length; i++)
			{
				lexicalSeeds[i] = lexicalMatches[i].Node.Id;
			}
			return lexicalSeeds;
		}

		if (_catalogStore is null || _embeddingProvider is null)
		{
			throw new InvalidOperationException("vector SEARCH requires configured catalog embeddings");
		}

		var vectors = await _embeddingProvider.EmbedAsync([search.Text], cancellationToken).ConfigureAwait(false);
		if (vectors.Count == 0 || vectors[0].Count == 0)
		{
			return [];
		}

		var vectorMatches = await _catalogStore.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest(vectors[0], limit),
			cancellationToken).ConfigureAwait(false);

		var vectorSeeds = new string[Math.Min(limit, vectorMatches.Count)];
		for (var i = 0; i < vectorSeeds.Length; i++)
		{
			vectorSeeds[i] = vectorMatches[i].Node.Id;
		}
		return vectorSeeds;
	}

	private async ValueTask CollectRetrievalSignalsAsync(
		Snapshot snapshot,
		string question,
		IReadOnlyList<string> searchTerms,
		int limit,
		Dictionary<string, double> scores,
		Dictionary<string, Node> nodes,
		CancellationToken cancellationToken)
	{
		var queryText = searchTerms.Count > 0 ? string.Join(' ', searchTerms.Take(6)) : question;
		if (string.IsNullOrWhiteSpace(queryText))
		{
			return;
		}

		var cappedLimit = Math.Min(limit, 25);
		if (_graphStore.NodeFtsEnabled)
		{
			var lexicalMatches = await _graphStore.SearchNodesAsync(
				snapshot,
				new LexicalSearchRequest { Text = queryText, Limit = cappedLimit },
				cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < lexicalMatches.Count; i++)
			{
				var match = lexicalMatches[i];
				nodes[match.Node.Id] = match.Node;
				AddScore(scores, match.Node.Id, NormalizeRankScore(match.Score, i));
			}
		}

		if (_catalogStore is not null)
		{
			var catalogMatches = await _catalogStore.SearchCatalogAsync(
				snapshot,
				new CatalogSearchRequest(queryText, cappedLimit),
				cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < catalogMatches.Count; i++)
			{
				var match = catalogMatches[i];
				nodes[match.Node.Id] = match.Node;
				AddScore(scores, match.Node.Id, NormalizeRankScore(match.Score, i));
			}

			if (_embeddingProvider is not null)
			{
				var embeddings = await _embeddingProvider.EmbedAsync([question], cancellationToken).ConfigureAwait(false);
				if (embeddings.Count > 0 && embeddings[0].Count > 0)
				{
					var vectorMatches = await _catalogStore.SearchCatalogVectorsAsync(
						snapshot,
						new CatalogVectorSearchRequest(embeddings[0], cappedLimit),
						cancellationToken).ConfigureAwait(false);
					for (var i = 0; i < vectorMatches.Count; i++)
					{
						var match = vectorMatches[i];
						nodes[match.Node.Id] = match.Node;
						AddScore(scores, match.Node.Id, NormalizeRankScore(match.Score, i));
					}
				}
			}
		}
	}

	private static void ValidateAgainstSchemaAndLimits(
		GraphQuery query,
		GraphQuerySchema schema,
		GraphQueryLimits limits,
		GraphRetrievalCapabilities capabilities)
	{
		if (query.Limit <= 0)
		{
			throw new InvalidOperationException("graph query LIMIT must be positive");
		}

		if (query.Search is not null)
		{
			if (query.Search.Kind == GraphQuerySearchKind.Lexical && !capabilities.Lexical)
			{
				throw new InvalidOperationException("lexical SEARCH is unavailable");
			}
			if (query.Search.Kind == GraphQuerySearchKind.Vector && !capabilities.Vector)
			{
				throw new InvalidOperationException("vector SEARCH requires configured catalog embeddings");
			}
		}

		var nodeKinds = new HashSet<string>(schema.NodeKinds, StringComparer.Ordinal);
		for (var i = 0; i < query.Match.Nodes.Count; i++)
		{
			var label = query.Match.Nodes[i].Label;
			if (!string.IsNullOrEmpty(label) && !nodeKinds.Contains(label))
			{
				throw new InvalidOperationException($"unknown node kind \"{label}\"");
			}
		}

		var relations = new HashSet<string>(schema.Relations, StringComparer.Ordinal);
		var totalMaxHops = 0;
		for (var i = 0; i < query.Match.Relationships.Count; i++)
		{
			var rel = query.Match.Relationships[i];
			if (!string.IsNullOrEmpty(rel.Type) && !relations.Contains(rel.Type))
			{
				throw new InvalidOperationException($"unknown relation \"{rel.Type}\"");
			}
			if (rel.MinHops < 1 || rel.MaxHops < rel.MinHops || rel.MaxHops > 5)
			{
				throw new InvalidOperationException($"invalid hop range {rel.MinHops}..{rel.MaxHops}");
			}
			totalMaxHops += rel.MaxHops;
		}

		if (totalMaxHops > limits.MaxDepth)
		{
			throw new InvalidOperationException($"query depth {totalMaxHops} exceeds max depth {limits.MaxDepth}");
		}
	}

	private static List<FactEvidence> CollectEvidence(Facts facts)
	{
		var evidence = new List<FactEvidence>(facts.Nodes.Count + facts.Edges.Count);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			evidence.Add(facts.Nodes[i].Evidence);
		}
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			evidence.Add(facts.Edges[i].Evidence);
		}
		return evidence;
	}

	private static Facts MergeFacts(Facts primary, Facts expanded, int maxNodes)
	{
		var nodesById = new Dictionary<string, Node>(primary.Nodes.Count + expanded.Nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < primary.Nodes.Count; i++)
		{
			nodesById[primary.Nodes[i].Id] = primary.Nodes[i];
		}
		for (var i = 0; i < expanded.Nodes.Count && nodesById.Count < maxNodes; i++)
		{
			nodesById.TryAdd(expanded.Nodes[i].Id, expanded.Nodes[i]);
		}

		var edgesByKey = new Dictionary<(string SourceId, string TargetId, string Relation), Edge>();
		for (var i = 0; i < primary.Edges.Count; i++)
		{
			var edge = primary.Edges[i];
			edgesByKey[(edge.SourceId, edge.TargetId, edge.Relation)] = edge;
		}
		for (var i = 0; i < expanded.Edges.Count; i++)
		{
			var edge = expanded.Edges[i];
			if (nodesById.ContainsKey(edge.SourceId) && nodesById.ContainsKey(edge.TargetId))
			{
				edgesByKey.TryAdd((edge.SourceId, edge.TargetId, edge.Relation), edge);
			}
		}

		var sortedNodes = new List<Node>(nodesById.Values);
		sortedNodes.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));

		var sortedEdges = new List<Edge>(edgesByKey.Values);
		sortedEdges.Sort(static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.SourceId, right.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = string.CompareOrdinal(left.TargetId, right.TargetId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Relation, right.Relation);
		});

		return new Facts(sortedNodes, sortedEdges);
	}

	private static void AddScore(Dictionary<string, double> scores, string nodeId, double value)
	{
		scores[nodeId] = scores.TryGetValue(nodeId, out var current)
			? Math.Max(current, value)
			: value;
	}

	private static double NormalizeRankScore(double rawScore, int rankIndex)
	{
		if (!double.IsNaN(rawScore) && !double.IsInfinity(rawScore) && rawScore > 0)
		{
			return Math.Min(2.0, rawScore);
		}
		return 1.5 / (1.0 + rankIndex);
	}
}
