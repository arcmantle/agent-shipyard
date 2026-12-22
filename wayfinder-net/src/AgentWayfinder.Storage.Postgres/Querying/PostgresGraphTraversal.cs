using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Querying;

internal static class PostgresGraphTraversal
{
	internal static async Task<TraversalResult> TraverseAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		TraversalRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "traverse graph");
		if (request.StartNodeIds.Count == 0 || request.MaxDepth < 0 || request.MaxNodes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"traverse graph: start nodes, nonnegative depth, and positive node limit are required");
		}

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		var scopedNodeIds = request.ProjectIds.Count > 0
			? await ReadScopedNodeIdsAsync(conn, snapshot, request.ProjectIds, cancellationToken).ConfigureAwait(false)
			: null;

		HashSet<string>? relations = null;
		if (request.Relations.Count > 0)
		{
			relations = new HashSet<string>(request.Relations, StringComparer.Ordinal);
		}

		var selectedNodes = new Dictionary<string, Node>(Math.Min(request.MaxNodes, 64), StringComparer.Ordinal);
		var frontier = new List<string>(request.StartNodeIds.Count);
		var startIds = new List<string>(request.StartNodeIds);
		startIds.Sort(StringComparer.Ordinal);

		var uniqueStartIds = new List<string>(startIds.Count);
		for (var i = 0; i < startIds.Count; i++)
		{
			if (i == 0 || !string.Equals(startIds[i], startIds[i - 1], StringComparison.Ordinal))
			{
				uniqueStartIds.Add(startIds[i]);
			}
		}

		var startNodesById = await ReadNodesByIdsAsync(conn, snapshot, uniqueStartIds, cancellationToken).ConfigureAwait(false);

		for (var i = 0; i < uniqueStartIds.Count; i++)
		{
			var nodeId = uniqueStartIds[i];
			if (selectedNodes.ContainsKey(nodeId))
			{
				continue;
			}
			if (!startNodesById.TryGetValue(nodeId, out var node))
			{
				continue;
			}
			if (scopedNodeIds is not null && !scopedNodeIds.Contains(nodeId))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"traverse graph: start node \"{nodeId}\" is outside the project scope");
			}
			if (selectedNodes.Count == request.MaxNodes)
			{
				return new TraversalResult(
					new Facts(SortedNodes(selectedNodes), []),
					[TruncationReason.NodeLimit]);
			}
			selectedNodes[nodeId] = node;
			frontier.Add(nodeId);
		}

		var selectedEdges = new Dictionary<EdgeKey, Edge>();
		var truncationReasons = new List<string>(2);
		Node? scopeBoundary = null;

		for (var depth = 0; depth < request.MaxDepth && frontier.Count > 0; depth++)
		{
			cancellationToken.ThrowIfCancellationRequested();

			var edgesByNode = await ReadIncidentEdgesByNodesAsync(conn, snapshot, frontier, cancellationToken).ConfigureAwait(false);

			var missingNeighborIds = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < frontier.Count; i++)
			{
				var nodeId = frontier[i];
				if (!edgesByNode.TryGetValue(nodeId, out var edges))
				{
					continue;
				}
				for (var e = 0; e < edges.Count; e++)
				{
					var edge = edges[e];
					if (relations is not null && !relations.Contains(edge.Relation))
					{
						continue;
					}
					if (TryGetTraversalNeighbor(nodeId, edge, request.Direction, out var neighborId) &&
						!selectedNodes.ContainsKey(neighborId))
					{
						missingNeighborIds.Add(neighborId);
					}
				}
			}

			var fetchedNeighbors = missingNeighborIds.Count > 0
				? await ReadNodesByIdsAsync(conn, snapshot, [.. missingNeighborIds], cancellationToken).ConfigureAwait(false)
				: null;

			var nextFrontier = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < frontier.Count; i++)
			{
				var nodeId = frontier[i];
				if (!edgesByNode.TryGetValue(nodeId, out var edges))
				{
					continue;
				}
				for (var e = 0; e < edges.Count; e++)
				{
					var edge = edges[e];
					if (relations is not null && !relations.Contains(edge.Relation))
					{
						continue;
					}
					if (!TryGetTraversalNeighbor(nodeId, edge, request.Direction, out var neighborId))
					{
						continue;
					}

					Node neighbor;
					if (selectedNodes.TryGetValue(neighborId, out var existing))
					{
						neighbor = existing;
					}
					else if (fetchedNeighbors is not null && fetchedNeighbors.TryGetValue(neighborId, out var fetched))
					{
						neighbor = fetched;
					}
					else
					{
						continue;
					}

					if (scopedNodeIds is not null && !scopedNodeIds.Contains(neighborId))
					{
						scopeBoundary ??= neighbor;
						if (!selectedNodes.ContainsKey(neighborId) && selectedNodes.Count == request.MaxNodes)
						{
							AddUnique(truncationReasons, TruncationReason.NodeLimit);
							continue;
						}
						selectedNodes[neighborId] = neighbor;
						selectedEdges[EdgeKey.From(edge)] = edge;
						continue;
					}

					if (!selectedNodes.ContainsKey(neighborId))
					{
						if (selectedNodes.Count == request.MaxNodes)
						{
							AddUnique(truncationReasons, TruncationReason.NodeLimit);
							continue;
						}
						selectedNodes[neighborId] = neighbor;
						nextFrontier.Add(neighborId);
					}
					selectedEdges[EdgeKey.From(edge)] = edge;
				}
			}

			frontier = [.. nextFrontier];
			frontier.Sort(StringComparer.Ordinal);
		}

		if (frontier.Count > 0)
		{
			var frontierEdgesByNode = await ReadIncidentEdgesByNodesAsync(conn, snapshot, frontier, cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < frontier.Count; i++)
			{
				var nodeId = frontier[i];
				if (frontierEdgesByNode.TryGetValue(nodeId, out var edges) &&
					HasTraversableUnselectedNeighbor(edges, nodeId, request.Direction, relations, selectedNodes))
				{
					AddUnique(truncationReasons, TruncationReason.DepthLimit);
					break;
				}
			}
		}

		return new TraversalResult(
			new Facts(SortedNodes(selectedNodes), SortedEdges(selectedEdges)),
			truncationReasons,
			scopeBoundary);
	}

	internal static async Task<Explanation> ExplainAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		ExplainRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "explain graph node");
		if (string.IsNullOrEmpty(request.NodeId))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"explain graph node: node ID is required");
		}

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		var targetNodes = await ReadNodesByIdsAsync(conn, snapshot, [request.NodeId], cancellationToken).ConfigureAwait(false);
		if (!targetNodes.TryGetValue(request.NodeId, out var node))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"explain graph node: node \"{request.NodeId}\" not found");
		}

		var supportingNodes = new Dictionary<string, Node>(StringComparer.Ordinal) { [node.Id] = node };
		var supportingEdges = new Dictionary<EdgeKey, Edge>();

		var incidentByNode = await ReadIncidentEdgesByNodesAsync(conn, snapshot, [node.Id], cancellationToken).ConfigureAwait(false);
		if (incidentByNode.TryGetValue(node.Id, out var incident))
		{
			var adjacentIds = new HashSet<string>(StringComparer.Ordinal);
			for (var i = 0; i < incident.Count; i++)
			{
				var edge = incident[i];
				supportingEdges[EdgeKey.From(edge)] = edge;
				if (!supportingNodes.ContainsKey(edge.SourceId))
				{
					adjacentIds.Add(edge.SourceId);
				}
				if (!supportingNodes.ContainsKey(edge.TargetId))
				{
					adjacentIds.Add(edge.TargetId);
				}
			}

			if (adjacentIds.Count > 0)
			{
				var adjacentNodes = await ReadNodesByIdsAsync(conn, snapshot, [.. adjacentIds], cancellationToken).ConfigureAwait(false);
				foreach (var pair in adjacentNodes)
				{
					supportingNodes[pair.Key] = pair.Value;
				}
			}
		}

		return new Explanation(
			node,
			new Facts(SortedNodes(supportingNodes), SortedEdges(supportingEdges)));
	}

	internal static async Task ExportAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		ExportRequest request,
		IExportSink sink,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(sink);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "export graph");

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		if (request.IsUnfiltered)
		{
			await StreamVisibleNodesAsync(
				conn,
				snapshot,
				node =>
				{
					cancellationToken.ThrowIfCancellationRequested();
					sink.WriteNode(node);
				},
				cancellationToken).ConfigureAwait(false);

			await StreamVisibleEdgesAsync(
				conn,
				snapshot,
				edge =>
				{
					cancellationToken.ThrowIfCancellationRequested();
					sink.WriteEdge(edge);
				},
				cancellationToken).ConfigureAwait(false);
			return;
		}

		var allowedKinds = request.NodeKinds.Count > 0
			? new HashSet<string>(request.NodeKinds, StringComparer.Ordinal)
			: null;
		var allowedRelations = request.Relations.Count > 0
			? new HashSet<string>(request.Relations, StringComparer.Ordinal)
			: null;

		var exportedNodeIds = new HashSet<string>(StringComparer.Ordinal);
		await StreamVisibleNodesAsync(
			conn,
			snapshot,
			node =>
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (allowedKinds is not null && !allowedKinds.Contains(node.Kind))
				{
					return;
				}
				exportedNodeIds.Add(node.Id);
				sink.WriteNode(node);
			},
			cancellationToken).ConfigureAwait(false);

		await StreamVisibleEdgesAsync(
			conn,
			snapshot,
			edge =>
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (allowedRelations is not null && !allowedRelations.Contains(edge.Relation))
				{
					return;
				}
				if (!exportedNodeIds.Contains(edge.SourceId) || !exportedNodeIds.Contains(edge.TargetId))
				{
					return;
				}
				sink.WriteEdge(edge);
			},
			cancellationToken).ConfigureAwait(false);
	}

	private static async Task<Dictionary<string, Node>> ReadNodesByIdsAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		List<string> nodeIds,
		CancellationToken cancellationToken)
	{
		var result = new Dictionary<string, Node>(nodeIds.Count, StringComparer.Ordinal);
		if (nodeIds.Count == 0)
		{
			return result;
		}

		const string sql = """
			WITH raw_nodes AS (
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND node_id = ANY(@node_ids)
				UNION ALL
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
					AND node_id = ANY(@node_ids)
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			)
			SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_nodes
			WHERE rn = 1;
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, nodeIds.ToArray());

		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var node = PostgresRowReader.ReadNode(reader, 0);
			result[node.Id] = node;
		}

		return result;
	}

	private static async Task<Dictionary<string, List<Edge>>> ReadIncidentEdgesByNodesAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		List<string> nodeIds,
		CancellationToken cancellationToken)
	{
		var result = new Dictionary<string, List<Edge>>(nodeIds.Count, StringComparer.Ordinal);
		if (nodeIds.Count == 0)
		{
			return result;
		}

		var requested = new HashSet<string>(nodeIds, StringComparer.Ordinal);

		const string sql = """
			SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, precedence
			FROM (
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_edges
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND (source_id = ANY(@node_ids) OR target_id = ANY(@node_ids))
				UNION ALL
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_edges
				WHERE workspace = @workspace AND version = @version
					AND (source_id = ANY(@node_ids) OR target_id = ANY(@node_ids))
			) AS incident_edges
			ORDER BY source_id COLLATE "C", target_id COLLATE "C", relation COLLATE "C", precedence ASC;
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, nodeIds.ToArray());

		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var edge = PostgresRowReader.ReadEdge(reader, 0);
			if (requested.Contains(edge.SourceId))
			{
				AddIncidentEdge(result, edge.SourceId, edge);
			}
			if (!string.Equals(edge.TargetId, edge.SourceId, StringComparison.Ordinal) &&
				requested.Contains(edge.TargetId))
			{
				AddIncidentEdge(result, edge.TargetId, edge);
			}
		}

		return result;
	}

	private static async Task<HashSet<string>> ReadScopedNodeIdsAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		IReadOnlyList<string> projectIds,
		CancellationToken cancellationToken)
	{
		const string sql = """
			WITH RECURSIVE visible_edges AS (
				SELECT source_id, target_id, relation
				FROM contribution_edges
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT source_id, target_id, relation
				FROM workspace_edges
				WHERE workspace = @workspace AND version = @version
			),
			scoped(node_id) AS (
				SELECT seed.node_id COLLATE "C"
				FROM unnest(@project_ids) AS seed(node_id)
				UNION
				SELECT visible_edges.target_id
				FROM scoped
				JOIN visible_edges ON visible_edges.source_id = scoped.node_id
				WHERE visible_edges.relation = 'contains'
			)
			SELECT node_id FROM scoped;
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("project_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, ToStringArray(projectIds));

		var scoped = new HashSet<string>(StringComparer.Ordinal);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			scoped.Add(reader.GetString(0));
		}

		return scoped;
	}

	private static async Task StreamVisibleNodesAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		Action<Node> onNode,
		CancellationToken cancellationToken)
	{
		const string sql = """
			WITH visible_nodes AS (
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, source_path, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, '' AS source_path, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, source_path DESC) AS rank
				FROM visible_nodes
			)
			SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_nodes
			WHERE rank = 1
			ORDER BY node_id COLLATE "C";
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);

		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			onNode(PostgresRowReader.ReadNode(reader, 0));
		}
	}

	private static async Task StreamVisibleEdgesAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		Action<Edge> onEdge,
		CancellationToken cancellationToken)
	{
		const string sql = """
			WITH visible_edges AS (
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_edges
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_edges
				WHERE workspace = @workspace AND version = @version
			), ranked_edges AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC, span_path DESC) AS rank
				FROM visible_edges
			)
			SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_edges
			WHERE rank = 1
			ORDER BY source_id COLLATE "C", target_id COLLATE "C", relation COLLATE "C";
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);

		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			onEdge(PostgresRowReader.ReadEdge(reader, 0));
		}
	}

	private static void AddIncidentEdge(Dictionary<string, List<Edge>> map, string nodeId, Edge edge)
	{
		if (!map.TryGetValue(nodeId, out var list))
		{
			list = [];
			map[nodeId] = list;
		}
		list.Add(edge);
	}

	private static bool TryGetTraversalNeighbor(
		string nodeId,
		Edge edge,
		TraversalDirection direction,
		out string neighborId)
	{
		if (direction is TraversalDirection.Outgoing or TraversalDirection.Both &&
			string.Equals(edge.SourceId, nodeId, StringComparison.Ordinal))
		{
			neighborId = edge.TargetId;
			return true;
		}
		if (direction is TraversalDirection.Incoming or TraversalDirection.Both &&
			string.Equals(edge.TargetId, nodeId, StringComparison.Ordinal))
		{
			neighborId = edge.SourceId;
			return true;
		}
		neighborId = string.Empty;
		return false;
	}

	private static bool HasTraversableUnselectedNeighbor(
		List<Edge> edges,
		string nodeId,
		TraversalDirection direction,
		HashSet<string>? relations,
		Dictionary<string, Node> selectedNodes)
	{
		for (var i = 0; i < edges.Count; i++)
		{
			var edge = edges[i];
			if (relations is not null && !relations.Contains(edge.Relation))
			{
				continue;
			}
			if (TryGetTraversalNeighbor(nodeId, edge, direction, out var neighborId) &&
				!selectedNodes.ContainsKey(neighborId))
			{
				return true;
			}
		}
		return false;
	}

	private static void AddUnique(List<string> list, string value)
	{
		for (var i = 0; i < list.Count; i++)
		{
			if (string.Equals(list[i], value, StringComparison.Ordinal))
			{
				return;
			}
		}
		list.Add(value);
	}

	private static Node[] SortedNodes(Dictionary<string, Node> nodesById)
	{
		var result = new Node[nodesById.Count];
		var index = 0;
		foreach (var node in nodesById.Values)
		{
			result[index++] = node;
		}
		Array.Sort(result, static (left, right) => string.CompareOrdinal(left.Id, right.Id));
		return result;
	}

	private static Edge[] SortedEdges(Dictionary<EdgeKey, Edge> edgesByKey)
	{
		var result = new Edge[edgesByKey.Count];
		var index = 0;
		foreach (var edge in edgesByKey.Values)
		{
			result[index++] = edge;
		}
		Array.Sort(result, static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.SourceId, right.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = string.CompareOrdinal(left.TargetId, right.TargetId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Relation, right.Relation);
		});
		return result;
	}

	private static void ValidateSnapshot(Snapshot snapshot, string operation)
	{
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"{operation}: snapshot is required");
		}
	}

	private static string[] ToStringArray(IReadOnlyList<string> values)
	{
		if (values is string[] array)
		{
			return array;
		}

		var copy = new string[values.Count];
		for (var i = 0; i < values.Count; i++)
		{
			copy[i] = values[i];
		}
		return copy;
	}

	private readonly record struct EdgeKey(string SourceId, string TargetId, string Relation)
	{
		internal static EdgeKey From(Edge edge) => new(edge.SourceId, edge.TargetId, edge.Relation);
	}
}
