using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Querying;

internal static class SqliteGraphQueryExecutor
{
	private static readonly Dictionary<string, string> NodePropertyColumns = new(StringComparer.Ordinal)
	{
		["id"] = "node_id",
		["kind"] = "kind",
		["name"] = "label",
		["label"] = "label",
		["qualifiedName"] = "qualified_name",
		["path"] = "span_path",
		["startLine"] = "start_line",
		["startColumn"] = "start_column",
		["endLine"] = "end_line",
		["endColumn"] = "end_column",
		["fileHash"] = "file_hash",
		["extractor"] = "extractor",
		["provenance"] = "provenance",
		["confidence"] = "confidence",
	};

	private static readonly Dictionary<string, string> EdgePropertyColumns = new(StringComparer.Ordinal)
	{
		["sourceId"] = "source_id",
		["targetId"] = "target_id",
		["relation"] = "relation",
		["path"] = "span_path",
		["startLine"] = "start_line",
		["startColumn"] = "start_column",
		["endLine"] = "end_line",
		["endColumn"] = "end_column",
		["fileHash"] = "file_hash",
		["extractor"] = "extractor",
		["provenance"] = "provenance",
		["confidence"] = "confidence",
	};

	private const string NodeColumnsSql =
		"node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	private const string EdgeColumnsSql =
		"source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	internal static GraphQuerySchema ReadSchema(sqlite3 db, Snapshot snapshot)
	{
		VerifySnapshotExists(db, snapshot);

		var nodeKinds = new List<string>();
		using (var stmt = SqliteNative.Prepare(
			db,
			"""
			SELECT DISTINCT kind FROM contribution_nodes
			WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
			UNION
			SELECT DISTINCT kind FROM workspace_nodes
			WHERE workspace = ?1 AND version = ?2
			ORDER BY kind;
			"""))
		{
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
			while (SqliteNative.StepRow(db, stmt))
			{
				nodeKinds.Add(SqliteNative.GetText(stmt, 0));
			}
		}

		var relations = new List<string>();
		using (var stmt = SqliteNative.Prepare(
			db,
			"""
			SELECT DISTINCT relation FROM contribution_edges
			WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
			UNION
			SELECT DISTINCT relation FROM workspace_edges
			WHERE workspace = ?1 AND version = ?2
			ORDER BY relation;
			"""))
		{
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
			while (SqliteNative.StepRow(db, stmt))
			{
				relations.Add(SqliteNative.GetText(stmt, 0));
			}
		}

		return new GraphQuerySchema(nodeKinds, relations);
	}

	internal static GraphQueryResult Execute(sqlite3 db, Snapshot snapshot, GraphQueryRequest request)
	{
		VerifySnapshotExists(db, snapshot);

		var query = request.Query;
		var limits = request.Limits;
		if (limits.MaxNodes <= 0 || limits.MaxDepth < 0 || query.Limit <= 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "graph query limits and limit must be positive");
		}

		var nodes = query.Match.Nodes;
		if (nodes.Count == 0 && query.Search is not null)
		{
			nodes = [new GraphQueryNodePattern(query.Search.Alias, string.Empty, [])];
		}
		if (nodes.Count == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "graph query requires at least one node pattern");
		}

		var relationships = query.Match.Relationships;
		if (relationships.Count != nodes.Count - 1)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "graph query relationship count does not match node patterns");
		}

		var bindings = BuildBindings(nodes, relationships);
		ValidateQuery(query, nodes, relationships, bindings, limits);

		if (relationships.Count == 0)
		{
			return ExecuteSingleNodeQuery(db, snapshot, query, nodes[0], bindings, request.SeedNodeIds, limits, request.Diagnostics);
		}

		return ExecutePatternQuery(db, snapshot, query, nodes, relationships, bindings, request.SeedNodeIds, limits, request.Diagnostics);
	}

	private static GraphQueryResult ExecuteSingleNodeQuery(
		sqlite3 db,
		Snapshot snapshot,
		GraphQuery query,
		GraphQueryNodePattern pattern,
		Dictionary<string, Binding> bindings,
		IReadOnlyList<string> seedNodeIds,
		GraphQueryLimits limits,
		bool includeDiagnostics)
	{
		var conditions = new List<string>();
		var filterParams = new List<SqlParam>();

		if (!string.IsNullOrEmpty(pattern.Label))
		{
			conditions.Add("kind = ?");
			filterParams.Add(SqlParam.Text(pattern.Label));
		}

		for (var i = 0; i < pattern.Properties.Count; i++)
		{
			var predicate = pattern.Properties[i];
			conditions.Add(GetNodeColumn(predicate.Property) + " = ?");
			filterParams.Add(SqlParam.Text(predicate.Value));
		}

		for (var i = 0; i < query.Where.Count; i++)
		{
			var predicate = query.Where[i];
			if (string.Equals(predicate.Alias, pattern.Alias, StringComparison.Ordinal))
			{
				conditions.Add(GetNodeColumn(predicate.Property) + " = ?");
				filterParams.Add(SqlParam.Text(predicate.Value));
			}
		}

		var hasSeedRanks = false;
		string? seedIdsJson = null;
		if (query.Search is not null && string.Equals(query.Search.Alias, pattern.Alias, StringComparison.Ordinal))
		{
			if (seedNodeIds.Count == 0)
			{
				conditions.Add("0 = 1");
			}
			else
			{
				hasSeedRanks = true;
				seedIdsJson = JsonSerializer.Serialize(seedNodeIds, SqliteJsonContext.Default.IReadOnlyListString);
			}
		}

		var filterSql = conditions.Count > 0 ? " AND " + string.Join(" AND ", conditions) : string.Empty;
		var orderParts = new List<string>(query.OrderBy.Count + 2);
		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var term = query.OrderBy[i];
			var col = string.IsNullOrEmpty(term.Projection.Property)
				? "visible_nodes.node_id"
				: "visible_nodes." + GetNodeColumn(term.Projection.Property);
			orderParts.Add(term.Descending ? col + " DESC" : col);
		}
		if (hasSeedRanks)
		{
			orderParts.Add("seed_ranks.seed_rank");
		}
		orderParts.Add("visible_nodes.node_id");

		var effectiveLimit = Math.Min(query.Limit, limits.MaxNodes);
		var fetchLimit = effectiveLimit < int.MaxValue ? effectiveLimit + 1 : int.MaxValue;

		var seedCteSql = hasSeedRanks
			? ", seed_ranks(seed_node_id, seed_rank) AS (SELECT value, MIN(CAST(key AS INTEGER)) FROM json_each(?) GROUP BY value)"
			: string.Empty;
		var seedJoinSql = hasSeedRanks
			? " JOIN seed_ranks ON seed_ranks.seed_node_id = visible_nodes.node_id"
			: string.Empty;

		var sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?){filterSql}
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = ? AND version = ?{filterSql}
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			), visible_nodes AS (
				SELECT {NodeColumnsSql}
				FROM ranked_nodes
				WHERE rn = 1
			){seedCteSql}
			SELECT visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name, visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column, visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
			FROM visible_nodes{seedJoinSql}
			ORDER BY {string.Join(", ", orderParts)}
			LIMIT ?;
			""";

		var allParams = new List<SqlParam>((filterParams.Count * 2) + 7)
		{
			SqlParam.Text(snapshot.Workspace),
			SqlParam.Int64((long)snapshot.Version),
			SqlParam.Int64((long)snapshot.Version),
		};
		allParams.AddRange(filterParams);
		allParams.Add(SqlParam.Text(snapshot.Workspace));
		allParams.Add(SqlParam.Int64((long)snapshot.Version));
		allParams.AddRange(filterParams);
		if (hasSeedRanks)
		{
			allParams.Add(SqlParam.Text(seedIdsJson!));
		}
		allParams.Add(SqlParam.Int(fetchLimit));

		var matchedNodes = new List<Node>();
		var truncated = false;
		using (var stmt = SqliteNative.Prepare(db, sql))
		{
			BindParams(db, stmt, allParams);
			while (SqliteNative.StepRow(db, stmt))
			{
				if (matchedNodes.Count >= effectiveLimit)
				{
					truncated = true;
					break;
				}
				matchedNodes.Add(SqliteRowReader.ReadNode(stmt, 0));
			}
		}

		var rows = new List<IReadOnlyList<string>>(matchedNodes.Count);
		for (var i = 0; i < matchedNodes.Count; i++)
		{
			var node = matchedNodes[i];
			var row = new string[query.Return.Count];
			for (var p = 0; p < query.Return.Count; p++)
			{
				row[p] = ReadNodeProperty(node, query.Return[p].Property);
			}
			rows.Add(row);
		}

		var sortedFactsNodes = new List<Node>(matchedNodes);
		sortedFactsNodes.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));

		var diagnostics = includeDiagnostics
			? new GraphQueryDiagnostics(sql, FormatParams(allParams))
			: null;

		return new GraphQueryResult(rows, new Facts(sortedFactsNodes, []), truncated, diagnostics);
	}

	private static GraphQueryResult ExecutePatternQuery(
		sqlite3 db,
		Snapshot snapshot,
		GraphQuery query,
		IReadOnlyList<GraphQueryNodePattern> nodes,
		IReadOnlyList<GraphQueryRelationshipPattern> relationships,
		Dictionary<string, Binding> bindings,
		IReadOnlyList<string> seedNodeIds,
		GraphQueryLimits limits,
		bool includeDiagnostics)
	{
		var workLimit = limits.MaxNodes < int.MaxValue ? limits.MaxNodes + 1 : int.MaxValue;
		var parameters = new List<SqlParam>(32);

		var sql = new StringBuilder(1024);
		sql.Append("WITH RECURSIVE raw_nodes AS (");
		sql.Append("SELECT ").Append(NodeColumnsSql).Append(", 0 AS precedence FROM contribution_nodes WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)");
		sql.Append(" UNION ALL SELECT ").Append(NodeColumnsSql).Append(", 1 AS precedence FROM workspace_nodes WHERE workspace = ? AND version = ?");
		sql.Append("), ranked_nodes AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn FROM raw_nodes");
		sql.Append("), visible_nodes AS (SELECT ").Append(NodeColumnsSql).Append(" FROM ranked_nodes WHERE rn = 1");
		sql.Append("), raw_edges AS (");
		sql.Append("SELECT ").Append(EdgeColumnsSql).Append(", 0 AS precedence FROM contribution_edges WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)");
		sql.Append(" UNION ALL SELECT ").Append(EdgeColumnsSql).Append(", 1 AS precedence FROM workspace_edges WHERE workspace = ? AND version = ?");
		sql.Append("), ranked_edges AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC, span_path DESC) AS rn FROM raw_edges");
		sql.Append("), visible_edges AS (SELECT ").Append(EdgeColumnsSql).Append(" FROM ranked_edges WHERE rn = 1");
		sql.Append("), numbered_edges AS (");
		sql.Append("SELECT ROW_NUMBER() OVER (ORDER BY edge.source_id, edge.target_id, edge.relation, edge.span_path, edge.start_line, edge.start_column, edge.end_line, edge.end_column) AS edge_id, edge.* ");
		sql.Append("FROM visible_edges AS edge JOIN visible_nodes AS src ON src.node_id = edge.source_id JOIN visible_nodes AS dst ON dst.node_id = edge.target_id)");

		AddSnapshotVisibilityParams(parameters, snapshot);

		var hasSeedRanks = query.Search is not null && seedNodeIds.Count > 0;
		if (hasSeedRanks)
		{
			sql.Append(", seed_ranks(seed_node_id, seed_rank) AS (SELECT value, MIN(CAST(key AS INTEGER)) FROM json_each(?) GROUP BY value)");
			parameters.Add(SqlParam.Text(JsonSerializer.Serialize(seedNodeIds, SqliteJsonContext.Default.IReadOnlyListString)));
		}

		for (var i = 0; i < relationships.Count; i++)
		{
			var rel = relationships[i];
			var startCol = rel.Incoming ? "target_id" : "source_id";
			var endCol = rel.Incoming ? "source_id" : "target_id";
			var anchor = nodes[i];

			var anchorConditions = new List<string>();
			if (!string.IsNullOrEmpty(rel.Type))
			{
				anchorConditions.Add("edge.relation = ?");
				parameters.Add(SqlParam.Text(rel.Type));
			}
			else
			{
				anchorConditions.Add("1 = 1");
			}

			if (!string.IsNullOrEmpty(anchor.Label))
			{
				anchorConditions.Add("anchor.kind = ?");
				parameters.Add(SqlParam.Text(anchor.Label));
			}
			for (var p = 0; p < anchor.Properties.Count; p++)
			{
				anchorConditions.Add("anchor." + GetNodeColumn(anchor.Properties[p].Property) + " = ?");
				parameters.Add(SqlParam.Text(anchor.Properties[p].Value));
			}
			for (var w = 0; w < query.Where.Count; w++)
			{
				var predicate = query.Where[w];
				if (string.Equals(predicate.Alias, anchor.Alias, StringComparison.Ordinal))
				{
					anchorConditions.Add("anchor." + GetNodeColumn(predicate.Property) + " = ?");
					parameters.Add(SqlParam.Text(predicate.Value));
				}
			}
			if (i > 0)
			{
				anchorConditions.Add(string.Create(CultureInfo.InvariantCulture, $"anchor.node_id IN (SELECT end_id FROM path{i - 1} WHERE depth >= ?)"));
				parameters.Add(SqlParam.Int(relationships[i - 1].MinHops));
			}
			if (query.Search is not null && string.Equals(query.Search.Alias, anchor.Alias, StringComparison.Ordinal))
			{
				if (seedNodeIds.Count == 0)
				{
					anchorConditions.Add("0 = 1");
				}
				else
				{
					anchorConditions.Add("anchor.node_id IN (SELECT seed_node_id FROM seed_ranks)");
				}
			}

			var relStepCondition = !string.IsNullOrEmpty(rel.Type) ? "edge.relation = ? AND " : string.Empty;
			sql.Append(CultureInfo.InvariantCulture, $", seed{i}(start_id, end_id, depth, node_ids, edge_ids) AS (")
				.Append(CultureInfo.InvariantCulture, $"SELECT edge.{startCol}, edge.{endCol}, 1, json_array(edge.{startCol}, edge.{endCol}), json_array(edge.edge_id) ")
				.Append(CultureInfo.InvariantCulture, $"FROM numbered_edges AS edge JOIN visible_nodes AS anchor ON anchor.node_id = edge.{startCol} ")
				.Append("WHERE ").Append(string.Join(" AND ", anchorConditions))
				.Append(" ORDER BY edge.edge_id LIMIT ?")
				.Append(CultureInfo.InvariantCulture, $"), path{i}(start_id, end_id, depth, node_ids, edge_ids) AS (")
				.Append(CultureInfo.InvariantCulture, $"SELECT * FROM seed{i} UNION ALL ")
				.Append(CultureInfo.InvariantCulture, $"SELECT p.start_id, edge.{endCol}, p.depth + 1, json_insert(p.node_ids, '$[#]', edge.{endCol}), json_insert(p.edge_ids, '$[#]', edge.edge_id) ")
				.Append(CultureInfo.InvariantCulture, $"FROM path{i} AS p JOIN numbered_edges AS edge ON edge.{startCol} = p.end_id ")
				.Append("WHERE ").Append(relStepCondition)
				.Append("p.depth < ? AND NOT EXISTS (SELECT 1 FROM json_each(p.edge_ids) AS used WHERE used.value = edge.edge_id) ")
				.Append("ORDER BY 3, 1, 2, 5 LIMIT ?)");

			parameters.Add(SqlParam.Int(workLimit));
			if (!string.IsNullOrEmpty(rel.Type))
			{
				parameters.Add(SqlParam.Text(rel.Type));
			}
			parameters.Add(SqlParam.Int(rel.MaxHops));
			parameters.Add(SqlParam.Int(workLimit));
		}

		var selectColumns = new List<string>();
		var joins = new List<string>();
		var joinParams = new List<SqlParam>();
		var whereConditions = new List<string> { "1 = 1" };
		var whereParams = new List<SqlParam>();
		var defaultOrder = new List<string>();
		var seenAliases = new Dictionary<string, int>(StringComparer.Ordinal);

		for (var i = 0; i < nodes.Count; i++)
		{
			var alias = string.Create(CultureInfo.InvariantCulture, $"node{i}");
			selectColumns.Add($"{alias}.node_id AS {alias}_node_id");
			defaultOrder.Add($"{alias}_node_id");
			if (i == 0)
			{
				joins.Add($"visible_nodes AS {alias}");
			}
			else
			{
				var prevPath = string.Create(CultureInfo.InvariantCulture, $"path{i - 1}");
				var prevNode = string.Create(CultureInfo.InvariantCulture, $"node{i - 1}");
				joins.Add($"JOIN {prevPath} ON {prevPath}.start_id = {prevNode}.node_id AND {prevPath}.depth >= ? JOIN visible_nodes AS {alias} ON {alias}.node_id = {prevPath}.end_id");
				joinParams.Add(SqlParam.Int(relationships[i - 1].MinHops));
			}

			if (!string.IsNullOrEmpty(nodes[i].Alias))
			{
				if (seenAliases.TryGetValue(nodes[i].Alias, out var prevIndex))
				{
					whereConditions.Add(string.Create(CultureInfo.InvariantCulture, $"{alias}.node_id = node{prevIndex}.node_id"));
				}
				else
				{
					seenAliases[nodes[i].Alias] = i;
				}
			}

			if (!string.IsNullOrEmpty(nodes[i].Label))
			{
				whereConditions.Add($"{alias}.kind = ?");
				whereParams.Add(SqlParam.Text(nodes[i].Label));
			}
			for (var p = 0; p < nodes[i].Properties.Count; p++)
			{
				var pred = nodes[i].Properties[p];
				whereConditions.Add($"{alias}.{GetNodeColumn(pred.Property)} = ?");
				whereParams.Add(SqlParam.Text(pred.Value));
			}
		}

		for (var w = 0; w < query.Where.Count; w++)
		{
			var pred = query.Where[w];
			var binding = bindings[pred.Alias];
			if (binding.IsRelationship)
			{
				var col = GetEdgeColumn(pred.Property);
				whereConditions.Add(string.Create(CultureInfo.InvariantCulture, $"NOT EXISTS (SELECT 1 FROM json_each(path{binding.Index}.edge_ids) AS pe JOIN numbered_edges AS edge ON edge.edge_id = pe.value WHERE edge.{col} != ?)"));
				whereParams.Add(SqlParam.Text(pred.Value));
			}
			else
			{
				var col = GetNodeColumn(pred.Property);
				whereConditions.Add(string.Create(CultureInfo.InvariantCulture, $"node{binding.Index}.{col} = ?"));
				whereParams.Add(SqlParam.Text(pred.Value));
			}
		}

		if (query.Search is not null)
		{
			var searchBinding = bindings[query.Search.Alias];
			if (seedNodeIds.Count == 0)
			{
				whereConditions.Add("0 = 1");
			}
			else
			{
				joins.Add(string.Create(CultureInfo.InvariantCulture, $"JOIN seed_ranks ON seed_ranks.seed_node_id = node{searchBinding.Index}.node_id"));
			}
		}

		parameters.AddRange(joinParams);
		parameters.AddRange(whereParams);

		for (var i = 0; i < relationships.Count; i++)
		{
			selectColumns.Add(string.Create(CultureInfo.InvariantCulture, $"path{i}.node_ids AS path{i}_node_ids, path{i}.edge_ids AS path{i}_edge_ids"));
			defaultOrder.Add(string.Create(CultureInfo.InvariantCulture, $"path{i}_edge_ids"));
		}

		var orderByExpressions = new List<string>(query.OrderBy.Count + defaultOrder.Count + 1);
		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var term = query.OrderBy[i];
			var binding = bindings[term.Projection.Alias];
			string expr;
			if (!binding.IsRelationship)
			{
				var col = string.IsNullOrEmpty(term.Projection.Property) ? "node_id" : GetNodeColumn(term.Projection.Property);
				expr = string.Create(CultureInfo.InvariantCulture, $"node{binding.Index}.{col}");
			}
			else if (string.IsNullOrEmpty(term.Projection.Property))
			{
				expr = string.Create(CultureInfo.InvariantCulture, $"path{binding.Index}.edge_ids");
			}
			else
			{
				var col = GetEdgeColumn(term.Projection.Property);
				expr = string.Create(CultureInfo.InvariantCulture, $"(SELECT edge.{col} FROM numbered_edges AS edge WHERE edge.edge_id = json_extract(path{binding.Index}.edge_ids, '$[0]'))");
			}
			orderByExpressions.Add(term.Descending ? expr + " DESC" : expr);
		}
		if (hasSeedRanks)
		{
			orderByExpressions.Add("seed_ranks.seed_rank");
		}
		orderByExpressions.AddRange(defaultOrder);

		var rowLimit = query.Limit < int.MaxValue ? query.Limit + 1 : int.MaxValue;
		sql.Append(" SELECT ").Append(string.Join(", ", selectColumns))
			.Append(" FROM ").Append(string.Join(' ', joins))
			.Append(" WHERE ").Append(string.Join(" AND ", whereConditions))
			.Append(" ORDER BY ").Append(string.Join(", ", orderByExpressions))
			.Append(" LIMIT ?;");
		parameters.Add(SqlParam.Int(rowLimit));

		var finalSql = sql.ToString();
		var rawMatches = new List<RawPatternMatch>();
		var selectedNodeIds = new HashSet<string>(StringComparer.Ordinal);
		var selectedEdgeIds = new HashSet<long>();
		var truncated = false;

		using (var stmt = SqliteNative.Prepare(db, finalSql))
		{
			BindParams(db, stmt, parameters);
			while (SqliteNative.StepRow(db, stmt))
			{
				if (rawMatches.Count >= query.Limit)
				{
					truncated = true;
					break;
				}

				var nodeIds = new string[nodes.Count];
				var rowNodes = new HashSet<string>(StringComparer.Ordinal);
				for (var i = 0; i < nodes.Count; i++)
				{
					var id = SqliteNative.GetText(stmt, i);
					nodeIds[i] = id;
					rowNodes.Add(id);
				}

				var edgeIdLists = new long[relationships.Count][];
				for (var i = 0; i < relationships.Count; i++)
				{
					var pathNodesJson = SqliteNative.GetText(stmt, nodes.Count + (i * 2));
					var pathEdgesJson = SqliteNative.GetText(stmt, nodes.Count + (i * 2) + 1);
					ParseJsonStringArray(pathNodesJson, rowNodes);
					edgeIdLists[i] = ParseJsonInt64Array(pathEdgesJson);
				}

				var newNodeCount = selectedNodeIds.Count;
				foreach (var id in rowNodes)
				{
					if (!selectedNodeIds.Contains(id))
					{
						newNodeCount++;
					}
				}
				if (newNodeCount > limits.MaxNodes)
				{
					truncated = true;
					break;
				}

				foreach (var id in rowNodes)
				{
					selectedNodeIds.Add(id);
				}
				for (var i = 0; i < edgeIdLists.Length; i++)
				{
					for (var j = 0; j < edgeIdLists[i].Length; j++)
					{
						selectedEdgeIds.Add(edgeIdLists[i][j]);
					}
				}

				rawMatches.Add(new RawPatternMatch(nodeIds, edgeIdLists));
			}
		}

		var nodesById = FetchNodesByIds(db, snapshot, selectedNodeIds);
		var edgesById = FetchEdgesByNumberedIds(db, snapshot, selectedEdgeIds);

		var factNodes = new List<Node>(nodesById.Values);
		factNodes.Sort(static (left, right) => string.CompareOrdinal(left.Id, right.Id));

		var factEdges = new List<Edge>(edgesById.Values);
		factEdges.Sort(static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.SourceId, right.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = string.CompareOrdinal(left.TargetId, right.TargetId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Relation, right.Relation);
		});

		var rows = new List<IReadOnlyList<string>>(rawMatches.Count);
		for (var m = 0; m < rawMatches.Count; m++)
		{
			var match = rawMatches[m];
			var row = new string[query.Return.Count];
			for (var p = 0; p < query.Return.Count; p++)
			{
				var proj = query.Return[p];
				var binding = bindings[proj.Alias];
				if (!binding.IsRelationship)
				{
					var node = nodesById[match.NodeIds[binding.Index]];
					row[p] = ReadNodeProperty(node, proj.Property);
				}
				else
				{
					var ids = match.EdgeIds[binding.Index];
					if (relationships[binding.Index].MaxHops == 1 && ids.Length == 1)
					{
						row[p] = ReadEdgeProperty(edgesById[ids[0]], proj.Property);
					}
					else
					{
						var values = new string[ids.Length];
						for (var k = 0; k < ids.Length; k++)
						{
							values[k] = ReadEdgeProperty(edgesById[ids[k]], proj.Property);
						}
						row[p] = string.Join(",", values);
					}
				}
			}
			rows.Add(row);
		}

		var diagnostics = includeDiagnostics
			? new GraphQueryDiagnostics(finalSql, FormatParams(parameters))
			: null;

		return new GraphQueryResult(rows, new Facts(factNodes, factEdges), truncated, diagnostics);
	}

	private static Dictionary<string, Node> FetchNodesByIds(sqlite3 db, Snapshot snapshot, HashSet<string> ids)
	{
		var result = new Dictionary<string, Node>(ids.Count, StringComparer.Ordinal);
		if (ids.Count == 0)
		{
			return result;
		}
		var idList = new List<string>(ids);
		var variableLimit = Math.Max(64, raw.sqlite3_limit(db, raw.SQLITE_LIMIT_VARIABLE_NUMBER, -1));
		var chunkSize = Math.Max(1, (variableLimit - 5) / 2);

		for (var start = 0; start < idList.Count; start += chunkSize)
		{
			var count = Math.Min(chunkSize, idList.Count - start);
			var inBuilder = new StringBuilder(count * 2);
			SqliteRowReader.AppendPlaceholders(inBuilder, count);
			var inClause = inBuilder.ToString();

			var sql = $"""
				SELECT {NodeColumnsSql}
				FROM contribution_nodes
				WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
					AND node_id IN ({inClause})
				UNION
				SELECT {NodeColumnsSql}
				FROM workspace_nodes
				WHERE workspace = ? AND version = ?
					AND node_id IN ({inClause})
				ORDER BY node_id;
				""";

			using var stmt = SqliteNative.Prepare(db, sql);
			var param = 1;
			SqliteNative.BindText(db, stmt, param++, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, param++, (long)snapshot.Version);
			SqliteNative.BindInt64(db, stmt, param++, (long)snapshot.Version);
			for (var i = 0; i < count; i++)
			{
				SqliteNative.BindText(db, stmt, param++, idList[start + i]);
			}
			SqliteNative.BindText(db, stmt, param++, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, param++, (long)snapshot.Version);
			for (var i = 0; i < count; i++)
			{
				SqliteNative.BindText(db, stmt, param++, idList[start + i]);
			}

			while (SqliteNative.StepRow(db, stmt))
			{
				var node = SqliteRowReader.ReadNode(stmt, 0);
				result[node.Id] = node;
			}
		}
		return result;
	}

	private static Dictionary<long, Edge> FetchEdgesByNumberedIds(sqlite3 db, Snapshot snapshot, HashSet<long> ids)
	{
		var result = new Dictionary<long, Edge>(ids.Count);
		if (ids.Count == 0)
		{
			return result;
		}
		var idList = new List<long>(ids);
		var inBuilder = new StringBuilder();
		SqliteRowReader.AppendPlaceholders(inBuilder, idList.Count);

		var sql = $"""
			WITH visible_nodes AS (
				SELECT node_id FROM contribution_nodes WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
				UNION
				SELECT node_id FROM workspace_nodes WHERE workspace = ? AND version = ?
			), raw_edges AS (
				SELECT {EdgeColumnsSql}, 0 AS precedence FROM contribution_edges WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
				UNION ALL
				SELECT {EdgeColumnsSql}, 1 AS precedence FROM workspace_edges WHERE workspace = ? AND version = ?
			), ranked_edges AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_edges
			), visible_edges AS (
				SELECT {EdgeColumnsSql} FROM ranked_edges WHERE rn = 1
			), numbered_edges AS (
				SELECT ROW_NUMBER() OVER (ORDER BY edge.source_id, edge.target_id, edge.relation, edge.span_path, edge.start_line, edge.start_column, edge.end_line, edge.end_column) AS edge_id, edge.*
				FROM visible_edges AS edge
				JOIN visible_nodes AS src ON src.node_id = edge.source_id
				JOIN visible_nodes AS dst ON dst.node_id = edge.target_id
			)
			SELECT edge_id, {EdgeColumnsSql}
			FROM numbered_edges
			WHERE edge_id IN ({inBuilder})
			ORDER BY edge_id;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		var parameters = new List<SqlParam>(10 + idList.Count);
		AddSnapshotVisibilityParams(parameters, snapshot);
		for (var i = 0; i < idList.Count; i++)
		{
			parameters.Add(SqlParam.Int64(idList[i]));
		}
		BindParams(db, stmt, parameters);

		while (SqliteNative.StepRow(db, stmt))
		{
			var edgeId = SqliteNative.GetInt64(stmt, 0);
			result[edgeId] = SqliteRowReader.ReadEdge(stmt, 1);
		}
		return result;
	}

	private static void AddSnapshotVisibilityParams(List<SqlParam> parameters, Snapshot snapshot)
	{
		parameters.Add(SqlParam.Text(snapshot.Workspace));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
		parameters.Add(SqlParam.Text(snapshot.Workspace));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
		parameters.Add(SqlParam.Text(snapshot.Workspace));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
		parameters.Add(SqlParam.Text(snapshot.Workspace));
		parameters.Add(SqlParam.Int64((long)snapshot.Version));
	}

	private static void VerifySnapshotExists(sqlite3 db, Snapshot snapshot)
	{
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "graph query: snapshot is required");
		}
		using var stmt = SqliteNative.Prepare(db, "SELECT 1 FROM graph_versions WHERE workspace = ?1 AND version = ?2;");
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		if (!SqliteNative.StepRow(db, stmt))
		{
			throw new StorageException(StorageErrorCode.GraphVersionNotFound, $"graph version {snapshot.Version} not found for workspace \"{snapshot.Workspace}\"");
		}
	}

	private static Dictionary<string, Binding> BuildBindings(
		IReadOnlyList<GraphQueryNodePattern> nodes,
		IReadOnlyList<GraphQueryRelationshipPattern> relationships)
	{
		var bindings = new Dictionary<string, Binding>(nodes.Count + relationships.Count, StringComparer.Ordinal);
		for (var i = 0; i < nodes.Count; i++)
		{
			if (!string.IsNullOrEmpty(nodes[i].Alias) && !bindings.ContainsKey(nodes[i].Alias))
			{
				bindings[nodes[i].Alias] = new Binding(i, IsRelationship: false);
			}
		}
		for (var i = 0; i < relationships.Count; i++)
		{
			if (!string.IsNullOrEmpty(relationships[i].Alias))
			{
				bindings[relationships[i].Alias] = new Binding(i, IsRelationship: true);
			}
		}
		return bindings;
	}

	private static void ValidateQuery(
		GraphQuery query,
		IReadOnlyList<GraphQueryNodePattern> nodes,
		IReadOnlyList<GraphQueryRelationshipPattern> relationships,
		Dictionary<string, Binding> bindings,
		GraphQueryLimits limits)
	{
		if (query.Search is not null)
		{
			if (query.Search.Kind is not (GraphQuerySearchKind.Lexical or GraphQuerySearchKind.Vector))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"unsupported graph query SEARCH kind \"{query.Search.Kind}\"");
			}
			if (string.IsNullOrEmpty(query.Search.Alias) || string.IsNullOrWhiteSpace(query.Search.Text))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, "graph query SEARCH requires an alias and non-empty text");
			}
			if (!bindings.TryGetValue(query.Search.Alias, out var searchBinding) || searchBinding.IsRelationship)
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"graph query SEARCH alias \"{query.Search.Alias}\" is not bound to a node");
			}
		}

		for (var i = 0; i < nodes.Count; i++)
		{
			for (var p = 0; p < nodes[i].Properties.Count; p++)
			{
				_ = GetNodeColumn(nodes[i].Properties[p].Property);
			}
		}

		for (var i = 0; i < relationships.Count; i++)
		{
			if (relationships[i].MinHops < 1 || relationships[i].MaxHops < relationships[i].MinHops || relationships[i].MaxHops > limits.MaxDepth)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"graph query relationship hop range {relationships[i].MinHops}..{relationships[i].MaxHops} exceeds max depth {limits.MaxDepth}");
			}
		}

		for (var i = 0; i < query.Where.Count; i++)
		{
			var pred = query.Where[i];
			if (!bindings.TryGetValue(pred.Alias, out var binding))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"graph query WHERE references unknown alias \"{pred.Alias}\"");
			}
			_ = binding.IsRelationship ? GetEdgeColumn(pred.Property) : GetNodeColumn(pred.Property);
		}

		for (var i = 0; i < query.Return.Count; i++)
		{
			var proj = query.Return[i];
			if (!bindings.TryGetValue(proj.Alias, out var binding))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"graph query RETURN references unknown alias \"{proj.Alias}\"");
			}
			if (!string.IsNullOrEmpty(proj.Property))
			{
				_ = binding.IsRelationship ? GetEdgeColumn(proj.Property) : GetNodeColumn(proj.Property);
			}
		}

		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var proj = query.OrderBy[i].Projection;
			if (!bindings.TryGetValue(proj.Alias, out var binding))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"graph query ORDER BY references unknown alias \"{proj.Alias}\"");
			}
			if (!string.IsNullOrEmpty(proj.Property))
			{
				_ = binding.IsRelationship ? GetEdgeColumn(proj.Property) : GetNodeColumn(proj.Property);
			}
		}
	}

	private static string GetNodeColumn(string property) =>
		NodePropertyColumns.TryGetValue(property, out var column)
			? column
			: throw new StorageException(StorageErrorCode.InvalidRequest, $"unsupported graph query node property \"{property}\"");

	private static string GetEdgeColumn(string property) =>
		EdgePropertyColumns.TryGetValue(property, out var column)
			? column
			: throw new StorageException(StorageErrorCode.InvalidRequest, $"unsupported graph query edge property \"{property}\"");

	private static string ReadNodeProperty(Node node, string property) =>
		property switch
		{
			"" or "id" => node.Id,
			"kind" => node.Kind,
			"name" or "label" => node.Label,
			"qualifiedName" => node.QualifiedName,
			"path" => node.Evidence.Span.Path,
			"startLine" => node.Evidence.Span.StartLine.ToString(CultureInfo.InvariantCulture),
			"startColumn" => node.Evidence.Span.StartColumn.ToString(CultureInfo.InvariantCulture),
			"endLine" => node.Evidence.Span.EndLine.ToString(CultureInfo.InvariantCulture),
			"endColumn" => node.Evidence.Span.EndColumn.ToString(CultureInfo.InvariantCulture),
			"fileHash" => node.Evidence.FileHash,
			"extractor" => node.Evidence.Extractor,
			"provenance" => node.Evidence.Provenance,
			"confidence" => node.Evidence.Confidence,
			_ => throw new StorageException(StorageErrorCode.InvalidRequest, $"unsupported graph query node property \"{property}\""),
		};

	private static string ReadEdgeProperty(Edge edge, string property) =>
		property switch
		{
			"" => $"{edge.SourceId}->{edge.TargetId}:{edge.Relation}",
			"sourceId" => edge.SourceId,
			"targetId" => edge.TargetId,
			"relation" => edge.Relation,
			"path" => edge.Evidence.Span.Path,
			"startLine" => edge.Evidence.Span.StartLine.ToString(CultureInfo.InvariantCulture),
			"startColumn" => edge.Evidence.Span.StartColumn.ToString(CultureInfo.InvariantCulture),
			"endLine" => edge.Evidence.Span.EndLine.ToString(CultureInfo.InvariantCulture),
			"endColumn" => edge.Evidence.Span.EndColumn.ToString(CultureInfo.InvariantCulture),
			"fileHash" => edge.Evidence.FileHash,
			"extractor" => edge.Evidence.Extractor,
			"provenance" => edge.Evidence.Provenance,
			"confidence" => edge.Evidence.Confidence,
			_ => throw new StorageException(StorageErrorCode.InvalidRequest, $"unsupported graph query edge property \"{property}\""),
		};

	private static void BindParams(sqlite3 db, sqlite3_stmt stmt, List<SqlParam> parameters)
	{
		for (var i = 0; i < parameters.Count; i++)
		{
			var p = parameters[i];
			switch (p.Kind)
			{
				case ParamKind.Text:
					SqliteNative.BindText(db, stmt, i + 1, p.TextValue!);
					break;
				case ParamKind.Int:
					SqliteNative.BindInt(db, stmt, i + 1, p.IntValue);
					break;
				case ParamKind.Int64:
					SqliteNative.BindInt64(db, stmt, i + 1, p.Int64Value);
					break;
			}
		}
	}

	private static string[] FormatParams(List<SqlParam> parameters)
	{
		var formatted = new string[parameters.Count];
		for (var i = 0; i < parameters.Count; i++)
		{
			var p = parameters[i];
			formatted[i] = p.Kind switch
			{
				ParamKind.Text => p.TextValue ?? string.Empty,
				ParamKind.Int => p.IntValue.ToString(CultureInfo.InvariantCulture),
				ParamKind.Int64 => p.Int64Value.ToString(CultureInfo.InvariantCulture),
				_ => string.Empty,
			};
		}
		return formatted;
	}

	private static void ParseJsonStringArray(string json, HashSet<string> target)
	{
		using var doc = System.Text.Json.JsonDocument.Parse(json);
		foreach (var element in doc.RootElement.EnumerateArray())
		{
			var value = element.GetString();
			if (!string.IsNullOrEmpty(value))
			{
				target.Add(value);
			}
		}
	}

	private static long[] ParseJsonInt64Array(string json)
	{
		using var doc = System.Text.Json.JsonDocument.Parse(json);
		var length = doc.RootElement.GetArrayLength();
		var result = new long[length];
		var index = 0;
		foreach (var element in doc.RootElement.EnumerateArray())
		{
			result[index++] = element.GetInt64();
		}
		return result;
	}

	private readonly record struct Binding(int Index, bool IsRelationship);

	private readonly record struct RawPatternMatch(string[] NodeIds, long[][] EdgeIds);

	private enum ParamKind : byte
	{
		Text,
		Int,
		Int64,
	}

	private readonly record struct SqlParam(ParamKind Kind, string? TextValue, int IntValue, long Int64Value)
	{
		internal static SqlParam Text(string value) => new(ParamKind.Text, value, 0, 0);

		internal static SqlParam Int(int value) => new(ParamKind.Int, null, value, 0);

		internal static SqlParam Int64(long value) => new(ParamKind.Int64, null, 0, value);
	}
}
