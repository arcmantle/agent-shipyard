using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Catalog;

public sealed class SemanticGraphQueryOptions
{
	public IEmbeddingProvider? EmbeddingProvider { get; init; }

	public bool Diagnostics { get; init; }
}

public sealed class SemanticGraphQueryExecutor
{
	private static readonly HashSet<string> ValidNodeProperties = new(StringComparer.Ordinal)
	{
		"id",
		"kind",
		"name",
		"label",
		"qualifiedName",
		"path",
		"startLine",
		"startColumn",
		"endLine",
		"endColumn",
		"fileHash",
		"extractor",
		"provenance",
		"confidence",
	};

	private static readonly HashSet<string> ValidEdgeProperties = new(StringComparer.Ordinal)
	{
		"sourceId",
		"targetId",
		"relation",
		"path",
		"startLine",
		"startColumn",
		"endLine",
		"endColumn",
		"fileHash",
		"extractor",
		"provenance",
		"confidence",
	};

	private readonly IGraphStore _graphStore;
	private readonly ICatalogStore _catalogStore;

	public SemanticGraphQueryExecutor(IGraphStore graphStore, ICatalogStore catalogStore)
	{
		ArgumentNullException.ThrowIfNull(graphStore);
		ArgumentNullException.ThrowIfNull(catalogStore);
		_graphStore = graphStore;
		_catalogStore = catalogStore;
	}

	public ValueTask<GraphQueryResult> ExecuteAsync(
		Snapshot snapshot,
		string querySource,
		GraphQueryLimits limits,
		SemanticGraphQueryOptions? options = null,
		CancellationToken cancellationToken = default)
	{
		var parsed = GraphQueryParser.Parse(querySource);
		return ExecuteAsync(snapshot, parsed, limits, options, cancellationToken);
	}

	public async ValueTask<GraphQueryResult> ExecuteAsync(
		Snapshot snapshot,
		GraphQuery query,
		GraphQueryLimits limits,
		SemanticGraphQueryOptions? options = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(query);
		options ??= new SemanticGraphQueryOptions();

		var schema = await _graphStore.GetGraphQuerySchemaAsync(snapshot, cancellationToken).ConfigureAwait(false);
		var validated = ValidateAgainstSchema(query, schema, limits);

		IReadOnlyList<string> seedNodeIds = [];
		if (validated.Search is not null)
		{
			seedNodeIds = await ResolveSearchSeedsAsync(
				snapshot,
				validated.Search,
				limits.MaxNodes,
				options,
				cancellationToken).ConfigureAwait(false);
		}

		return await _graphStore.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = validated,
				Limits = limits,
				SeedNodeIds = seedNodeIds,
				Diagnostics = options.Diagnostics,
			},
			cancellationToken).ConfigureAwait(false);
	}

	private async ValueTask<IReadOnlyList<string>> ResolveSearchSeedsAsync(
		Snapshot snapshot,
		GraphQuerySearchClause search,
		int limit,
		SemanticGraphQueryOptions options,
		CancellationToken cancellationToken)
	{
		if (search.Kind == GraphQuerySearchKind.Lexical)
		{
			var seeds = new List<string>(limit);
			var seen = new HashSet<string>(StringComparer.Ordinal);

			var catalogMatches = await _catalogStore.SearchCatalogAsync(
				snapshot,
				new CatalogSearchRequest(search.Text, limit),
				cancellationToken).ConfigureAwait(false);

			for (var i = 0; i < catalogMatches.Count && seeds.Count < limit; i++)
			{
				var nodeId = catalogMatches[i].Node.Id;
				if (seen.Add(nodeId))
				{
					seeds.Add(nodeId);
				}
			}

			if (seeds.Count < limit)
			{
				var lexicalMatches = await _graphStore.SearchNodesAsync(
					snapshot,
					new LexicalSearchRequest { Text = search.Text, Limit = limit },
					cancellationToken).ConfigureAwait(false);

				for (var i = 0; i < lexicalMatches.Count && seeds.Count < limit; i++)
				{
					var nodeId = lexicalMatches[i].Node.Id;
					if (seen.Add(nodeId))
					{
						seeds.Add(nodeId);
					}
				}
			}

			return seeds;
		}

		if (search.Kind == GraphQuerySearchKind.Vector)
		{
			if (options.EmbeddingProvider is null)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"execute graph query: vector SEARCH requires an embedding provider");
			}

			var vectors = await options.EmbeddingProvider.EmbedAsync([search.Text], cancellationToken).ConfigureAwait(false);
			if (vectors.Count == 0 || vectors[0].Count == 0)
			{
				throw new StorageException(
					StorageErrorCode.Unknown,
					"execute graph query: embedding provider returned an empty vector");
			}

			var vectorMatches = await _catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest(vectors[0], limit),
				cancellationToken).ConfigureAwait(false);

			var seeds = new List<string>(Math.Min(limit, vectorMatches.Count));
			var seen = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < vectorMatches.Count && seeds.Count < limit; i++)
			{
				var nodeId = vectorMatches[i].Node.Id;
				if (seen.Add(nodeId))
				{
					seeds.Add(nodeId);
				}
			}
			return seeds;
		}

		throw new StorageException(
			StorageErrorCode.InvalidRequest,
			$"execute graph query: unsupported SEARCH kind \"{search.Kind}\"");
	}

	private static GraphQuery ValidateAgainstSchema(
		GraphQuery query,
		GraphQuerySchema schema,
		GraphQueryLimits limits)
	{
		if (limits.MaxDepth < 0 || limits.MaxNodes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"validate graph query: limits require non-negative MaxDepth and positive MaxNodes");
		}
		if (query.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"validate graph query: a positive LIMIT is required");
		}
		if (query.Match.Nodes.Count == 0 && query.Search is null)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"validate graph query: a MATCH or SEARCH source is required");
		}
		if ((query.Match.Nodes.Count > 0 && query.Match.Relationships.Count != query.Match.Nodes.Count - 1) ||
			(query.Match.Nodes.Count == 0 && query.Match.Relationships.Count != 0))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"validate graph query: MATCH requires one relationship between each pair of nodes");
		}
		if (query.Return.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"validate graph query: RETURN requires at least one projection");
		}

		var remainingDepth = limits.MaxDepth;
		for (var i = 0; i < query.Match.Relationships.Count; i++)
		{
			var rel = query.Match.Relationships[i];
			if (rel.MinHops < 1 || rel.MaxHops > 5 || rel.MinHops > rel.MaxHops)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"validate graph query: path bounds must satisfy 1 <= minimum <= maximum <= 5");
			}
			if (rel.MaxHops > remainingDepth)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: path exceeds configured depth cap {limits.MaxDepth}");
			}
			remainingDepth -= rel.MaxHops;
		}

		var nodeKindSet = new HashSet<string>(schema.NodeKinds, StringComparer.Ordinal);
		var relationSet = new HashSet<string>(schema.Relations, StringComparer.Ordinal);
		var bindings = new Dictionary<string, (string Kind, bool IsRelationship)>(StringComparer.Ordinal);

		if (query.Search is not null)
		{
			if (query.Search.Kind is not (GraphQuerySearchKind.Lexical or GraphQuerySearchKind.Vector))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unsupported SEARCH kind \"{query.Search.Kind}\"");
			}
			if (string.IsNullOrEmpty(query.Search.Alias) || string.IsNullOrWhiteSpace(query.Search.Text))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"validate graph query: SEARCH requires an alias and non-empty text");
			}
			if (query.Match.Nodes.Count > 0)
			{
				var aliasBound = false;
				for (var i = 0; i < query.Match.Nodes.Count; i++)
				{
					if (string.Equals(query.Match.Nodes[i].Alias, query.Search.Alias, StringComparison.Ordinal))
					{
						aliasBound = true;
						break;
					}
				}
				if (!aliasBound)
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						$"validate graph query: SEARCH alias \"{query.Search.Alias}\" is not bound in MATCH");
				}
			}
			bindings[query.Search.Alias] = (string.Empty, false);
		}

		for (var i = 0; i < query.Match.Nodes.Count; i++)
		{
			var node = query.Match.Nodes[i];
			if (!string.IsNullOrEmpty(node.Label) && !nodeKindSet.Contains(node.Label))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unknown node kind \"{node.Label}\"");
			}
			if (!string.IsNullOrEmpty(node.Alias))
			{
				if (bindings.TryGetValue(node.Alias, out var existing) &&
					!string.IsNullOrEmpty(existing.Kind) &&
					!string.IsNullOrEmpty(node.Label) &&
					!string.Equals(existing.Kind, node.Label, StringComparison.Ordinal))
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						$"validate graph query: conflicting node kinds for alias \"{node.Alias}\"");
				}
				var resolvedKind = !string.IsNullOrEmpty(node.Label)
					? node.Label
					: bindings.TryGetValue(node.Alias, out var prior) ? prior.Kind : string.Empty;
				bindings[node.Alias] = (resolvedKind, false);
			}
		}

		for (var i = 0; i < query.Match.Relationships.Count; i++)
		{
			var rel = query.Match.Relationships[i];
			if (!string.IsNullOrEmpty(rel.Type) && !relationSet.Contains(rel.Type))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unknown relationship type \"{rel.Type}\"");
			}
			if (!string.IsNullOrEmpty(rel.Alias))
			{
				if (bindings.ContainsKey(rel.Alias))
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						$"validate graph query: duplicate alias \"{rel.Alias}\"");
				}
				bindings[rel.Alias] = (rel.Type, true);
			}
		}

		for (var i = 0; i < query.Match.Nodes.Count; i++)
		{
			var node = query.Match.Nodes[i];
			for (var p = 0; p < node.Properties.Count; p++)
			{
				ValidateProperty(node.Properties[p].Property, isRelationship: false);
			}
		}

		for (var i = 0; i < query.Where.Count; i++)
		{
			var pred = query.Where[i];
			if (!bindings.TryGetValue(pred.Alias, out var binding))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unbound alias \"{pred.Alias}\"");
			}
			ValidateProperty(pred.Property, binding.IsRelationship);
		}

		for (var i = 0; i < query.Return.Count; i++)
		{
			var proj = query.Return[i];
			if (!bindings.TryGetValue(proj.Alias, out var binding))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unbound alias \"{proj.Alias}\"");
			}
			if (!string.IsNullOrEmpty(proj.Property))
			{
				ValidateProperty(proj.Property, binding.IsRelationship);
			}
		}

		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var proj = query.OrderBy[i].Projection;
			if (!bindings.TryGetValue(proj.Alias, out var binding))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"validate graph query: unbound alias \"{proj.Alias}\"");
			}
			if (!string.IsNullOrEmpty(proj.Property))
			{
				ValidateProperty(proj.Property, binding.IsRelationship);
			}
		}

		return query.Limit <= limits.MaxNodes
			? query
			: query with { Limit = limits.MaxNodes };
	}

	private static void ValidateProperty(string property, bool isRelationship)
	{
		var valid = isRelationship ? ValidEdgeProperties : ValidNodeProperties;
		if (string.IsNullOrEmpty(property) || !valid.Contains(property))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"validate graph query: unknown property \"{property}\"");
		}
	}
}
