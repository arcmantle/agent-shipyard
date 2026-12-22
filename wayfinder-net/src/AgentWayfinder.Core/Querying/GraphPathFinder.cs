using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Querying;

public sealed record PathRequest
{
	public required string Source { get; init; }

	public required string Target { get; init; }

	public bool AllowUndirectedFallback { get; init; }

	public IReadOnlyList<string> ProjectIds { get; init; } = [];

	public IReadOnlyList<string> Relations { get; init; } = [];

	public int MaxDepth { get; init; } = 8;

	public int MaxNodes { get; init; } = 100;
}

public sealed record PathResult
{
	public IReadOnlyList<Node> SourceCandidates { get; init; } = [];

	public int SourceRemainderCount { get; init; }

	public IReadOnlyList<Node> TargetCandidates { get; init; } = [];

	public int TargetRemainderCount { get; init; }

	public IReadOnlyList<Node> Nodes { get; init; } = [];

	public IReadOnlyList<Edge> Edges { get; init; } = [];

	public Node? ScopeBoundary { get; init; }

	public bool UsedUndirectedFallback { get; init; }

	public bool UndirectedFallbackAttempted { get; init; }
}

public static class GraphPathFinder
{
	private const int MaxCandidatesPerEndpoint = 5;

	public static async ValueTask<PathResult> FindPathAsync(
		IGraphStore store,
		Snapshot snapshot,
		PathRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(request);

		if (string.IsNullOrWhiteSpace(request.Source) ||
			string.IsNullOrWhiteSpace(request.Target) ||
			request.MaxDepth < 0 ||
			request.MaxNodes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"find published graph path: source, target, nonnegative maximum depth, and positive maximum nodes are required");
		}

		var sources = await LookupEndpointAsync(store, snapshot, request.Source, cancellationToken).ConfigureAwait(false);
		var targets = await LookupEndpointAsync(store, snapshot, request.Target, cancellationToken).ConfigureAwait(false);

		if (sources.Count != 1 || targets.Count != 1)
		{
			return new PathResult
			{
				SourceCandidates = SelectCandidates(sources),
				SourceRemainderCount = CandidateRemainder(sources),
				TargetCandidates = SelectCandidates(targets),
				TargetRemainderCount = CandidateRemainder(targets),
			};
		}

		var sourceId = sources[0].Id;
		var targetId = targets[0].Id;

		var traversal = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [sourceId],
				ProjectIds = request.ProjectIds,
				Direction = TraversalDirection.Outgoing,
				Relations = request.Relations,
				MaxDepth = request.MaxDepth,
				MaxNodes = request.MaxNodes,
			},
			cancellationToken).ConfigureAwait(false);

		var directed = FindShortestPath(traversal.Facts, sourceId, targetId, undirected: false);
		if (directed.Nodes.Count > 0 || !request.AllowUndirectedFallback)
		{
			return directed with
			{
				ScopeBoundary = directed.Nodes.Count > 0 ? traversal.ScopeBoundary : null,
			};
		}

		var fallbackTraversal = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [sourceId],
				ProjectIds = request.ProjectIds,
				Direction = TraversalDirection.Both,
				Relations = request.Relations,
				MaxDepth = request.MaxDepth,
				MaxNodes = request.MaxNodes,
			},
			cancellationToken).ConfigureAwait(false);

		var undirectedResult = FindShortestPath(fallbackTraversal.Facts, sourceId, targetId, undirected: true);
		return undirectedResult with
		{
			UndirectedFallbackAttempted = true,
			UsedUndirectedFallback = undirectedResult.Nodes.Count > 0,
			ScopeBoundary = undirectedResult.Nodes.Count > 0 ? fallbackTraversal.ScopeBoundary : null,
		};
	}

	private static async ValueTask<List<Node>> LookupEndpointAsync(
		IGraphStore store,
		Snapshot snapshot,
		string endpoint,
		CancellationToken cancellationToken)
	{
		var exact = await store.LookupExactNodesAsync(snapshot, endpoint, cancellationToken).ConfigureAwait(false);
		var matches = exact.Count > 0
			? exact
			: await store.LookupNodesAsync(
				snapshot,
				new NodeLookupRequest { Text = endpoint, Limit = MaxCandidatesPerEndpoint + 1 },
				cancellationToken).ConfigureAwait(false);

		var nodes = new List<Node>(matches.Count);
		for (var i = 0; i < matches.Count; i++)
		{
			nodes.Add(matches[i].Node);
		}
		return nodes;
	}

	private static PathResult FindShortestPath(Facts facts, string sourceId, string targetId, bool undirected)
	{
		var nodesById = new Dictionary<string, Node>(facts.Nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			nodesById[facts.Nodes[i].Id] = facts.Nodes[i];
		}

		if (!nodesById.TryGetValue(sourceId, out var sourceNode))
		{
			return new PathResult();
		}
		if (string.Equals(sourceId, targetId, StringComparison.Ordinal))
		{
			return new PathResult { Nodes = [sourceNode], Edges = [] };
		}
		if (!nodesById.ContainsKey(targetId))
		{
			return new PathResult();
		}

		var adjacency = new Dictionary<string, List<(string NeighborId, Edge Edge)>>(StringComparer.Ordinal);
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			var edge = facts.Edges[i];
			AddAdjacency(adjacency, edge.SourceId, edge.TargetId, edge);
			if (undirected && !string.Equals(edge.SourceId, edge.TargetId, StringComparison.Ordinal))
			{
				AddAdjacency(adjacency, edge.TargetId, edge.SourceId, edge);
			}
		}

		foreach (var list in adjacency.Values)
		{
			list.Sort(static (a, b) =>
			{
				var cmp = string.CompareOrdinal(a.NeighborId, b.NeighborId);
				return cmp != 0 ? cmp : string.CompareOrdinal(a.Edge.Relation, b.Edge.Relation);
			});
		}

		var parent = new Dictionary<string, (string PrevId, Edge Edge)>(StringComparer.Ordinal);
		var visited = new HashSet<string>(StringComparer.Ordinal) { sourceId };
		var queue = new Queue<string>();
		queue.Enqueue(sourceId);

		var found = false;
		while (queue.Count > 0 && !found)
		{
			var current = queue.Dequeue();
			if (!adjacency.TryGetValue(current, out var neighbors))
			{
				continue;
			}
			for (var i = 0; i < neighbors.Count; i++)
			{
				var (neighborId, edge) = neighbors[i];
				if (!visited.Add(neighborId))
				{
					continue;
				}
				parent[neighborId] = (current, edge);
				if (string.Equals(neighborId, targetId, StringComparison.Ordinal))
				{
					found = true;
					break;
				}
				queue.Enqueue(neighborId);
			}
		}

		if (!found)
		{
			return new PathResult();
		}

		var pathNodes = new List<Node>();
		var pathEdges = new List<Edge>();
		var cursor = targetId;
		while (!string.Equals(cursor, sourceId, StringComparison.Ordinal))
		{
			pathNodes.Add(nodesById[cursor]);
			var step = parent[cursor];
			pathEdges.Add(step.Edge);
			cursor = step.PrevId;
		}
		pathNodes.Add(sourceNode);
		pathNodes.Reverse();
		pathEdges.Reverse();

		return new PathResult
		{
			Nodes = pathNodes,
			Edges = pathEdges,
		};
	}

	private static void AddAdjacency(
		Dictionary<string, List<(string NeighborId, Edge Edge)>> adjacency,
		string from,
		string to,
		Edge edge)
	{
		if (!adjacency.TryGetValue(from, out var list))
		{
			list = [];
			adjacency[from] = list;
		}
		list.Add((to, edge));
	}

	private static Node[] SelectCandidates(List<Node> nodes)
	{
		if (nodes.Count == 1)
		{
			return [];
		}
		var count = Math.Min(nodes.Count, MaxCandidatesPerEndpoint);
		var result = new Node[count];
		for (var i = 0; i < count; i++)
		{
			result[i] = nodes[i];
		}
		return result;
	}

	private static int CandidateRemainder(List<Node> nodes) =>
		nodes.Count == 1 ? 0 : Math.Max(0, nodes.Count - MaxCandidatesPerEndpoint);
}
