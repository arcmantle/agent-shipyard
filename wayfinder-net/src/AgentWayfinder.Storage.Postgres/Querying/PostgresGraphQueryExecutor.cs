using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Querying;

public sealed class PostgresGraphQueryExecutor : IGraphQueryExecutor
{
	private readonly record struct PropertyColumn(string ColumnName, bool IsInteger);

	private static readonly Dictionary<string, PropertyColumn> NodePropertyColumns = new(StringComparer.Ordinal)
	{
		["id"] = new("node_id", IsInteger: false),
		["kind"] = new("kind", IsInteger: false),
		["name"] = new("label", IsInteger: false),
		["label"] = new("label", IsInteger: false),
		["qualifiedName"] = new("qualified_name", IsInteger: false),
		["path"] = new("span_path", IsInteger: false),
		["startLine"] = new("start_line", IsInteger: true),
		["startColumn"] = new("start_column", IsInteger: true),
		["endLine"] = new("end_line", IsInteger: true),
		["endColumn"] = new("end_column", IsInteger: true),
		["fileHash"] = new("file_hash", IsInteger: false),
		["extractor"] = new("extractor", IsInteger: false),
		["provenance"] = new("provenance", IsInteger: false),
		["confidence"] = new("confidence", IsInteger: false),
	};

	private static readonly Dictionary<string, PropertyColumn> EdgePropertyColumns = new(StringComparer.Ordinal)
	{
		["sourceId"] = new("source_id", IsInteger: false),
		["targetId"] = new("target_id", IsInteger: false),
		["relation"] = new("relation", IsInteger: false),
		["path"] = new("span_path", IsInteger: false),
		["startLine"] = new("start_line", IsInteger: true),
		["startColumn"] = new("start_column", IsInteger: true),
		["endLine"] = new("end_line", IsInteger: true),
		["endColumn"] = new("end_column", IsInteger: true),
		["fileHash"] = new("file_hash", IsInteger: false),
		["extractor"] = new("extractor", IsInteger: false),
		["provenance"] = new("provenance", IsInteger: false),
		["confidence"] = new("confidence", IsInteger: false),
	};

	private const string NodeColumnsSql =
		"node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	private const string EdgeColumnsSql =
		"source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence";

	private readonly PostgresDatabase _database;

	internal PostgresGraphQueryExecutor(PostgresDatabase database)
	{
		ArgumentNullException.ThrowIfNull(database);
		_database = database;
	}

	public async ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(
		Snapshot snapshot,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await VerifySnapshotExistsAsync(conn, snapshot, cancellationToken).ConfigureAwait(false);

		var nodeKinds = new List<string>();
		await using (var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT kind FROM (
				SELECT DISTINCT kind FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION
				SELECT DISTINCT kind FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
			) AS kinds
			ORDER BY kind COLLATE "C";
			"""))
		{
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				nodeKinds.Add(reader.GetString(0));
			}
		}

		var relations = new List<string>();
		await using (var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"""
			SELECT relation FROM (
				SELECT DISTINCT relation FROM contribution_edges
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION
				SELECT DISTINCT relation FROM workspace_edges
				WHERE workspace = @workspace AND version = @version
			) AS relations
			ORDER BY relation COLLATE "C";
			"""))
		{
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				relations.Add(reader.GetString(0));
			}
		}

		return new GraphQuerySchema(nodeKinds, relations);
	}

	public async ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(
		Snapshot snapshot,
		GraphQueryRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();

		await using var conn = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await VerifySnapshotExistsAsync(conn, snapshot, cancellationToken).ConfigureAwait(false);

		var query = request.Query;
		var limits = request.Limits;
		if (limits.MaxNodes <= 0 || limits.MaxDepth < 0 || query.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"graph query limits and limit must be positive");
		}

		var nodes = query.Match.Nodes;
		if (nodes.Count == 0 && query.Search is not null)
		{
			nodes = [new GraphQueryNodePattern(query.Search.Alias, string.Empty, [])];
		}
		if (nodes.Count == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"graph query requires at least one node pattern");
		}

		var relationships = query.Match.Relationships;
		if (relationships.Count != nodes.Count - 1)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"graph query relationship count does not match node patterns");
		}

		var bindings = BuildBindings(nodes, relationships);
		ValidateQuery(query, nodes, relationships, bindings, limits);

		if (relationships.Count == 0)
		{
			return await ExecuteSingleNodeQueryAsync(
				conn,
				snapshot,
				query,
				nodes[0],
				request.SeedNodeIds,
				limits,
				request.Diagnostics,
				cancellationToken).ConfigureAwait(false);
		}

		return await ExecutePatternQueryAsync(
			conn,
			snapshot,
			query,
			nodes,
			relationships,
			bindings,
			request.SeedNodeIds,
			limits,
			request.Diagnostics,
			cancellationToken).ConfigureAwait(false);
	}

	private static async Task<GraphQueryResult> ExecuteSingleNodeQueryAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		GraphQuery query,
		GraphQueryNodePattern pattern,
		IReadOnlyList<string> seedNodeIds,
		GraphQueryLimits limits,
		bool includeDiagnostics,
		CancellationToken cancellationToken)
	{
		var parameters = new ParameterBuilder();
		var wsParam = parameters.AddText(snapshot.Workspace);
		var verParam = parameters.AddInt64((long)snapshot.Version);

		var conditions = new List<string>();
		if (!string.IsNullOrEmpty(pattern.Label))
		{
			var p = parameters.AddText(pattern.Label);
			conditions.Add($"kind = {p}");
		}

		for (var i = 0; i < pattern.Properties.Count; i++)
		{
			var predicate = pattern.Properties[i];
			conditions.Add(BuildPropertyComparison(string.Empty, GetNodeColumn(predicate.Property), predicate.Value, negate: false, parameters));
		}

		for (var i = 0; i < query.Where.Count; i++)
		{
			var predicate = query.Where[i];
			if (string.Equals(predicate.Alias, pattern.Alias, StringComparison.Ordinal))
			{
				conditions.Add(BuildPropertyComparison(string.Empty, GetNodeColumn(predicate.Property), predicate.Value, negate: false, parameters));
			}
		}

		var hasSeedRanks = false;
		string? seedParam = null;
		if (query.Search is not null && string.Equals(query.Search.Alias, pattern.Alias, StringComparison.Ordinal))
		{
			if (seedNodeIds.Count == 0)
			{
				conditions.Add("0 = 1");
			}
			else
			{
				hasSeedRanks = true;
				seedParam = parameters.AddTextArray(ToStringArray(seedNodeIds));
			}
		}

		var filterSql = conditions.Count > 0 ? " AND " + string.Join(" AND ", conditions) : string.Empty;
		var orderParts = new List<string>(query.OrderBy.Count + 2);
		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var term = query.OrderBy[i];
			var expr = string.IsNullOrEmpty(term.Projection.Property)
				? "visible_nodes.node_id COLLATE \"C\""
				: FormatOrderColumn("visible_nodes", GetNodeColumn(term.Projection.Property));
			orderParts.Add(term.Descending ? expr + " DESC" : expr);
		}
		if (hasSeedRanks)
		{
			orderParts.Add("seed_ranks.seed_rank");
		}
		orderParts.Add("visible_nodes.node_id COLLATE \"C\"");

		var effectiveLimit = Math.Min(query.Limit, limits.MaxNodes);
		var fetchLimit = effectiveLimit < int.MaxValue ? effectiveLimit + 1 : int.MaxValue;
		var limitParam = parameters.AddInt(fetchLimit);

		var seedCteSql = hasSeedRanks
			? $", seed_ranks(seed_node_id, seed_rank) AS (SELECT seed.seed_node_id, MIN(seed.ord) FROM unnest({seedParam}) WITH ORDINALITY AS seed(seed_node_id, ord) GROUP BY seed.seed_node_id)"
			: string.Empty;
		var seedJoinSql = hasSeedRanks
			? " JOIN seed_ranks ON seed_ranks.seed_node_id = visible_nodes.node_id"
			: string.Empty;

		var sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = {wsParam} AND valid_from_version <= {verParam} AND (valid_to_version IS NULL OR valid_to_version >= {verParam}){filterSql}
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = {wsParam} AND version = {verParam}{filterSql}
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
			LIMIT {limitParam};
			""";

		var matchedNodes = new List<Node>();
		var truncated = false;
		await using (var cmd = PostgresDatabase.CreateCommand(conn, null, sql))
		{
			parameters.BindTo(cmd);
			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				if (matchedNodes.Count >= effectiveLimit)
				{
					truncated = true;
					break;
				}
				matchedNodes.Add(PostgresRowReader.ReadNode(reader, 0));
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
			? new GraphQueryDiagnostics(sql, parameters.FormatForDiagnostics())
			: null;

		return new GraphQueryResult(rows, new Facts(sortedFactsNodes, []), truncated, diagnostics);
	}

	private static async Task<GraphQueryResult> ExecutePatternQueryAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		GraphQuery query,
		IReadOnlyList<GraphQueryNodePattern> nodes,
		IReadOnlyList<GraphQueryRelationshipPattern> relationships,
		Dictionary<string, Binding> bindings,
		IReadOnlyList<string> seedNodeIds,
		GraphQueryLimits limits,
		bool includeDiagnostics,
		CancellationToken cancellationToken)
	{
		var workLimit = limits.MaxNodes < int.MaxValue ? limits.MaxNodes + 1 : int.MaxValue;
		var parameters = new ParameterBuilder();
		var wsParam = parameters.AddText(snapshot.Workspace);
		var verParam = parameters.AddInt64((long)snapshot.Version);

		var sql = new StringBuilder(1024);
		sql.Append("WITH RECURSIVE raw_nodes AS (");
		sql.Append("SELECT ").Append(NodeColumnsSql).Append(", 0 AS precedence FROM contribution_nodes WHERE workspace = ").Append(wsParam).Append(" AND valid_from_version <= ").Append(verParam).Append(" AND (valid_to_version IS NULL OR valid_to_version >= ").Append(verParam).Append(')');
		sql.Append(" UNION ALL SELECT ").Append(NodeColumnsSql).Append(", 1 AS precedence FROM workspace_nodes WHERE workspace = ").Append(wsParam).Append(" AND version = ").Append(verParam);
		sql.Append("), ranked_nodes AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn FROM raw_nodes");
		sql.Append("), visible_nodes AS (SELECT ").Append(NodeColumnsSql).Append(" FROM ranked_nodes WHERE rn = 1");
		sql.Append("), raw_edges AS (");
		sql.Append("SELECT ").Append(EdgeColumnsSql).Append(", 0 AS precedence FROM contribution_edges WHERE workspace = ").Append(wsParam).Append(" AND valid_from_version <= ").Append(verParam).Append(" AND (valid_to_version IS NULL OR valid_to_version >= ").Append(verParam).Append(')');
		sql.Append(" UNION ALL SELECT ").Append(EdgeColumnsSql).Append(", 1 AS precedence FROM workspace_edges WHERE workspace = ").Append(wsParam).Append(" AND version = ").Append(verParam);
		sql.Append("), ranked_edges AS (SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC, span_path DESC) AS rn FROM raw_edges");
		sql.Append("), visible_edges AS (SELECT ").Append(EdgeColumnsSql).Append(" FROM ranked_edges WHERE rn = 1");
		sql.Append("), numbered_edges AS (");
		sql.Append("SELECT ROW_NUMBER() OVER (ORDER BY edge.source_id COLLATE \"C\", edge.target_id COLLATE \"C\", edge.relation COLLATE \"C\", edge.span_path COLLATE \"C\", edge.start_line, edge.start_column, edge.end_line, edge.end_column) AS edge_id, ");
		sql.Append("edge.source_id, edge.target_id, edge.relation, edge.span_path, edge.start_line, edge.start_column, edge.end_line, edge.end_column, edge.file_hash, edge.extractor, edge.provenance, edge.confidence ");
		sql.Append("FROM visible_edges AS edge JOIN visible_nodes AS src ON src.node_id = edge.source_id JOIN visible_nodes AS dst ON dst.node_id = edge.target_id)");

		var hasSeedRanks = query.Search is not null && seedNodeIds.Count > 0;
		if (hasSeedRanks)
		{
			var seedParam = parameters.AddTextArray(ToStringArray(seedNodeIds));
			sql.Append(", seed_ranks(seed_node_id, seed_rank) AS (SELECT seed.seed_node_id, MIN(seed.ord) FROM unnest(")
				.Append(seedParam)
				.Append(") WITH ORDINALITY AS seed(seed_node_id, ord) GROUP BY seed.seed_node_id)");
		}

		for (var i = 0; i < relationships.Count; i++)
		{
			var rel = relationships[i];
			var startCol = rel.Incoming ? "target_id" : "source_id";
			var endCol = rel.Incoming ? "source_id" : "target_id";
			var anchor = nodes[i];

			var anchorConditions = new List<string>();
			string? relTypeParam = null;
			if (!string.IsNullOrEmpty(rel.Type))
			{
				relTypeParam = parameters.AddText(rel.Type);
				anchorConditions.Add($"edge.relation = {relTypeParam}");
			}
			else
			{
				anchorConditions.Add("1 = 1");
			}

			if (!string.IsNullOrEmpty(anchor.Label))
			{
				var labelParam = parameters.AddText(anchor.Label);
				anchorConditions.Add($"anchor.kind = {labelParam}");
			}
			for (var p = 0; p < anchor.Properties.Count; p++)
			{
				var pred = anchor.Properties[p];
				anchorConditions.Add(BuildPropertyComparison("anchor", GetNodeColumn(pred.Property), pred.Value, negate: false, parameters));
			}
			for (var w = 0; w < query.Where.Count; w++)
			{
				var predicate = query.Where[w];
				if (string.Equals(predicate.Alias, anchor.Alias, StringComparison.Ordinal))
				{
					anchorConditions.Add(BuildPropertyComparison("anchor", GetNodeColumn(predicate.Property), predicate.Value, negate: false, parameters));
				}
			}
			if (i > 0)
			{
				var prevMinParam = parameters.AddInt(relationships[i - 1].MinHops);
				anchorConditions.Add(string.Create(CultureInfo.InvariantCulture, $"anchor.node_id IN (SELECT end_id FROM path{i - 1} WHERE depth >= {prevMinParam})"));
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

			var workLimitParam = parameters.AddInt(workLimit);
			var maxHopsParam = parameters.AddInt(rel.MaxHops);
			var relStepCondition = relTypeParam is not null ? $"edge.relation = {relTypeParam} AND " : string.Empty;

			sql.Append(CultureInfo.InvariantCulture, $", seed{i}(start_id, end_id, depth, node_ids, edge_ids) AS (")
				.Append(CultureInfo.InvariantCulture, $"SELECT edge.{startCol}, edge.{endCol}, 1, ARRAY[edge.{startCol}, edge.{endCol}]::TEXT[], ARRAY[edge.edge_id]::BIGINT[] ")
				.Append(CultureInfo.InvariantCulture, $"FROM numbered_edges AS edge JOIN visible_nodes AS anchor ON anchor.node_id = edge.{startCol} ")
				.Append("WHERE ").Append(string.Join(" AND ", anchorConditions))
				.Append(" ORDER BY edge.edge_id LIMIT ").Append(workLimitParam)
				.Append(CultureInfo.InvariantCulture, $"), path_raw{i}(start_id, end_id, depth, node_ids, edge_ids) AS (")
				.Append(CultureInfo.InvariantCulture, $"SELECT start_id, end_id, depth, node_ids, edge_ids FROM seed{i} UNION ALL ")
				.Append(CultureInfo.InvariantCulture, $"SELECT p.start_id, edge.{endCol}, p.depth + 1, array_append(p.node_ids, edge.{endCol}), array_append(p.edge_ids, edge.edge_id) ")
				.Append(CultureInfo.InvariantCulture, $"FROM path_raw{i} AS p JOIN numbered_edges AS edge ON edge.{startCol} = p.end_id ")
				.Append("WHERE ").Append(relStepCondition)
				.Append("p.depth < ").Append(maxHopsParam)
				.Append(" AND NOT (edge.edge_id = ANY(p.edge_ids))")
				.Append(CultureInfo.InvariantCulture, $"), path{i}(start_id, end_id, depth, node_ids, edge_ids) AS (")
				.Append(CultureInfo.InvariantCulture, $"SELECT start_id, end_id, depth, node_ids, edge_ids FROM path_raw{i} ")
				.Append("ORDER BY depth, start_id COLLATE \"C\", end_id COLLATE \"C\", edge_ids LIMIT ").Append(workLimitParam).Append(')');
		}

		var selectColumns = new List<string>();
		var joins = new List<string>();
		var whereConditions = new List<string> { "1 = 1" };
		var defaultOrder = new List<string>();
		var seenAliases = new Dictionary<string, int>(StringComparer.Ordinal);

		for (var i = 0; i < nodes.Count; i++)
		{
			var alias = string.Create(CultureInfo.InvariantCulture, $"node{i}");
			selectColumns.Add($"{alias}.node_id AS {alias}_node_id");
			defaultOrder.Add($"{alias}.node_id COLLATE \"C\"");
			if (i == 0)
			{
				joins.Add($"visible_nodes AS {alias}");
			}
			else
			{
				var prevPath = string.Create(CultureInfo.InvariantCulture, $"path{i - 1}");
				var prevNode = string.Create(CultureInfo.InvariantCulture, $"node{i - 1}");
				var minHopsParam = parameters.AddInt(relationships[i - 1].MinHops);
				joins.Add($"JOIN {prevPath} ON {prevPath}.start_id = {prevNode}.node_id AND {prevPath}.depth >= {minHopsParam} JOIN visible_nodes AS {alias} ON {alias}.node_id = {prevPath}.end_id");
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
				var labelParam = parameters.AddText(nodes[i].Label);
				whereConditions.Add($"{alias}.kind = {labelParam}");
			}
			for (var p = 0; p < nodes[i].Properties.Count; p++)
			{
				var pred = nodes[i].Properties[p];
				whereConditions.Add(BuildPropertyComparison(alias, GetNodeColumn(pred.Property), pred.Value, negate: false, parameters));
			}
		}

		for (var w = 0; w < query.Where.Count; w++)
		{
			var pred = query.Where[w];
			var binding = bindings[pred.Alias];
			if (binding.IsRelationship)
			{
				var col = GetEdgeColumn(pred.Property);
				var cmp = BuildPropertyComparison("edge", col, pred.Value, negate: true, parameters);
				whereConditions.Add(string.Create(CultureInfo.InvariantCulture, $"NOT EXISTS (SELECT 1 FROM unnest(path{binding.Index}.edge_ids) AS pe(edge_id) JOIN numbered_edges AS edge ON edge.edge_id = pe.edge_id WHERE {cmp})"));
			}
			else
			{
				var col = GetNodeColumn(pred.Property);
				var nodeAlias = string.Create(CultureInfo.InvariantCulture, $"node{binding.Index}");
				whereConditions.Add(BuildPropertyComparison(nodeAlias, col, pred.Value, negate: false, parameters));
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

		for (var i = 0; i < relationships.Count; i++)
		{
			selectColumns.Add(string.Create(CultureInfo.InvariantCulture, $"path{i}.node_ids AS path{i}_node_ids, path{i}.edge_ids AS path{i}_edge_ids"));
			defaultOrder.Add(string.Create(CultureInfo.InvariantCulture, $"path{i}.edge_ids"));
		}

		var orderByExpressions = new List<string>(query.OrderBy.Count + defaultOrder.Count + 1);
		for (var i = 0; i < query.OrderBy.Count; i++)
		{
			var term = query.OrderBy[i];
			var binding = bindings[term.Projection.Alias];
			string expr;
			if (!binding.IsRelationship)
			{
				var nodeAlias = string.Create(CultureInfo.InvariantCulture, $"node{binding.Index}");
				expr = string.IsNullOrEmpty(term.Projection.Property)
					? $"{nodeAlias}.node_id COLLATE \"C\""
					: FormatOrderColumn(nodeAlias, GetNodeColumn(term.Projection.Property));
			}
			else if (string.IsNullOrEmpty(term.Projection.Property))
			{
				expr = string.Create(CultureInfo.InvariantCulture, $"path{binding.Index}.edge_ids");
			}
			else
			{
				var col = GetEdgeColumn(term.Projection.Property);
				var sub = string.Create(CultureInfo.InvariantCulture, $"(SELECT edge.{col.ColumnName} FROM numbered_edges AS edge WHERE edge.edge_id = path{binding.Index}.edge_ids[1])");
				expr = col.IsInteger ? sub : sub + " COLLATE \"C\"";
			}
			orderByExpressions.Add(term.Descending ? expr + " DESC" : expr);
		}
		if (hasSeedRanks)
		{
			orderByExpressions.Add("seed_ranks.seed_rank");
		}
		orderByExpressions.AddRange(defaultOrder);

		var rowLimit = query.Limit < int.MaxValue ? query.Limit + 1 : int.MaxValue;
		var rowLimitParam = parameters.AddInt(rowLimit);

		sql.Append(" SELECT ").Append(string.Join(", ", selectColumns))
			.Append(" FROM ").Append(string.Join(' ', joins))
			.Append(" WHERE ").Append(string.Join(" AND ", whereConditions))
			.Append(" ORDER BY ").Append(string.Join(", ", orderByExpressions))
			.Append(" LIMIT ").Append(rowLimitParam).Append(';');

		var finalSql = sql.ToString();
		var rawMatches = new List<RawPatternMatch>();
		var selectedNodeIds = new HashSet<string>(StringComparer.Ordinal);
		var selectedEdgeIds = new HashSet<long>();
		var truncated = false;

		await using (var cmd = PostgresDatabase.CreateCommand(conn, null, finalSql))
		{
			parameters.BindTo(cmd);
			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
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
					var id = reader.GetString(i);
					nodeIds[i] = id;
					rowNodes.Add(id);
				}

				var edgeIdLists = new long[relationships.Count][];
				for (var i = 0; i < relationships.Count; i++)
				{
					var pathNodes = reader.GetFieldValue<string[]>(nodes.Count + (i * 2));
					for (var k = 0; k < pathNodes.Length; k++)
					{
						if (!string.IsNullOrEmpty(pathNodes[k]))
						{
							rowNodes.Add(pathNodes[k]);
						}
					}
					edgeIdLists[i] = reader.GetFieldValue<long[]>(nodes.Count + (i * 2) + 1);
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

		var nodesById = await FetchNodesByIdsAsync(conn, snapshot, selectedNodeIds, cancellationToken).ConfigureAwait(false);
		var edgesById = await FetchEdgesByNumberedIdsAsync(conn, snapshot, selectedEdgeIds, cancellationToken).ConfigureAwait(false);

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
			? new GraphQueryDiagnostics(finalSql, parameters.FormatForDiagnostics())
			: null;

		return new GraphQueryResult(rows, new Facts(factNodes, factEdges), truncated, diagnostics);
	}

	private static async Task<Dictionary<string, Node>> FetchNodesByIdsAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		HashSet<string> ids,
		CancellationToken cancellationToken)
	{
		var result = new Dictionary<string, Node>(ids.Count, StringComparer.Ordinal);
		if (ids.Count == 0)
		{
			return result;
		}

		var idArray = new string[ids.Count];
		ids.CopyTo(idArray);

		const string sql = $"""
			WITH raw_nodes AS (
				SELECT {NodeColumnsSql}, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND node_id = ANY(@node_ids)
				UNION ALL
				SELECT {NodeColumnsSql}, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
					AND node_id = ANY(@node_ids)
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			)
			SELECT {NodeColumnsSql}
			FROM ranked_nodes
			WHERE rn = 1
			ORDER BY node_id COLLATE "C";
			""";

		await using var cmd = PostgresDatabase.CreateCommand(conn, null, sql);
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		cmd.Parameters.AddWithValue("node_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, idArray);

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var node = PostgresRowReader.ReadNode(reader, 0);
			result[node.Id] = node;
		}

		return result;
	}

	private static async Task<Dictionary<long, Edge>> FetchEdgesByNumberedIdsAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		HashSet<long> ids,
		CancellationToken cancellationToken)
	{
		var result = new Dictionary<long, Edge>(ids.Count);
		if (ids.Count == 0)
		{
			return result;
		}

		var idArray = new long[ids.Count];
		ids.CopyTo(idArray);

		const string sql = $"""
			WITH visible_nodes AS (
				SELECT node_id FROM contribution_nodes WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION
				SELECT node_id FROM workspace_nodes WHERE workspace = @workspace AND version = @version
			), raw_edges AS (
				SELECT {EdgeColumnsSql}, 0 AS precedence FROM contribution_edges WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT {EdgeColumnsSql}, 1 AS precedence FROM workspace_edges WHERE workspace = @workspace AND version = @version
			), ranked_edges AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_edges
			), visible_edges AS (
				SELECT {EdgeColumnsSql} FROM ranked_edges WHERE rn = 1
			), numbered_edges AS (
				SELECT ROW_NUMBER() OVER (ORDER BY edge.source_id COLLATE "C", edge.target_id COLLATE "C", edge.relation COLLATE "C", edge.span_path COLLATE "C", edge.start_line, edge.start_column, edge.end_line, edge.end_column) AS edge_id,
					edge.source_id, edge.target_id, edge.relation, edge.span_path, edge.start_line, edge.start_column, edge.end_line, edge.end_column, edge.file_hash, edge.extractor, edge.provenance, edge.confidence
				FROM visible_edges AS edge
				JOIN visible_nodes AS src ON src.node_id = edge.source_id
				JOIN visible_nodes AS dst ON dst.node_id = edge.target_id
			)
			SELECT edge_id, {EdgeColumnsSql}
			FROM numbered_edges
			WHERE edge_id = ANY(@edge_ids)
			ORDER BY edge_id;
			""";

		await using var cmd = PostgresDatabase.CreateCommand(conn, null, sql);
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		cmd.Parameters.AddWithValue("edge_ids", NpgsqlDbType.Array | NpgsqlDbType.Bigint, idArray);

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var edgeId = reader.GetInt64(0);
			result[edgeId] = PostgresRowReader.ReadEdge(reader, 1);
		}

		return result;
	}

	private static async Task VerifySnapshotExistsAsync(
		NpgsqlConnection conn,
		Snapshot snapshot,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "graph query: snapshot is required");
		}

		await using var cmd = PostgresDatabase.CreateCommand(
			conn,
			null,
			"SELECT 1 FROM graph_versions WHERE workspace = @workspace AND version = @version LIMIT 1;");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		if (await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
		{
			throw new StorageException(
				StorageErrorCode.GraphVersionNotFound,
				$"graph version {snapshot.Version} not found for workspace \"{snapshot.Workspace}\"");
		}
	}

	private static string BuildPropertyComparison(
		string tableAlias,
		PropertyColumn column,
		string value,
		bool negate,
		ParameterBuilder parameters)
	{
		var op = negate ? "<>" : "=";
		var qualified = string.IsNullOrEmpty(tableAlias) ? column.ColumnName : $"{tableAlias}.{column.ColumnName}";

		if (column.IsInteger)
		{
			if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intValue))
			{
				var pInt = parameters.AddInt(intValue);
				return $"{qualified} {op} {pInt}";
			}

			var pText = parameters.AddText(value);
			return $"CAST({qualified} AS TEXT) {op} {pText}";
		}

		var param = parameters.AddText(value);
		return $"{qualified} {op} {param}";
	}

	private static string FormatOrderColumn(string tableAlias, PropertyColumn column) =>
		column.IsInteger
			? $"{tableAlias}.{column.ColumnName}"
			: $"{tableAlias}.{column.ColumnName} COLLATE \"C\"";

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
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"unsupported graph query SEARCH kind \"{query.Search.Kind}\"");
			}
			if (string.IsNullOrEmpty(query.Search.Alias) || string.IsNullOrWhiteSpace(query.Search.Text))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					"graph query SEARCH requires an alias and non-empty text");
			}
			if (!bindings.TryGetValue(query.Search.Alias, out var searchBinding) || searchBinding.IsRelationship)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"graph query SEARCH alias \"{query.Search.Alias}\" is not bound to a node");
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
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"graph query WHERE references unknown alias \"{pred.Alias}\"");
			}
			_ = binding.IsRelationship ? GetEdgeColumn(pred.Property) : GetNodeColumn(pred.Property);
		}

		for (var i = 0; i < query.Return.Count; i++)
		{
			var proj = query.Return[i];
			if (!bindings.TryGetValue(proj.Alias, out var binding))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"graph query RETURN references unknown alias \"{proj.Alias}\"");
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
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"graph query ORDER BY references unknown alias \"{proj.Alias}\"");
			}
			if (!string.IsNullOrEmpty(proj.Property))
			{
				_ = binding.IsRelationship ? GetEdgeColumn(proj.Property) : GetNodeColumn(proj.Property);
			}
		}
	}

	private static PropertyColumn GetNodeColumn(string property) =>
		NodePropertyColumns.TryGetValue(property, out var column)
			? column
			: throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"unsupported graph query node property \"{property}\"");

	private static PropertyColumn GetEdgeColumn(string property) =>
		EdgePropertyColumns.TryGetValue(property, out var column)
			? column
			: throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"unsupported graph query edge property \"{property}\"");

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
			_ => throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"unsupported graph query node property \"{property}\""),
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
			_ => throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"unsupported graph query edge property \"{property}\""),
		};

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

	private readonly record struct Binding(int Index, bool IsRelationship);

	private readonly record struct RawPatternMatch(string[] NodeIds, long[][] EdgeIds);

	private enum ParamKind : byte
	{
		Text,
		Int,
		Int64,
		TextArray,
	}

	private readonly record struct SqlParam(
		string Name,
		ParamKind Kind,
		string? TextValue,
		int IntValue,
		long Int64Value,
		string[]? TextArrayValue);

	private sealed class ParameterBuilder
	{
		private readonly List<SqlParam> _params = new(32);

		internal string AddText(string value)
		{
			var name = NextName();
			_params.Add(new SqlParam(name, ParamKind.Text, value, 0, 0, null));
			return "@" + name;
		}

		internal string AddInt(int value)
		{
			var name = NextName();
			_params.Add(new SqlParam(name, ParamKind.Int, null, value, 0, null));
			return "@" + name;
		}

		internal string AddInt64(long value)
		{
			var name = NextName();
			_params.Add(new SqlParam(name, ParamKind.Int64, null, 0, value, null));
			return "@" + name;
		}

		internal string AddTextArray(string[] value)
		{
			var name = NextName();
			_params.Add(new SqlParam(name, ParamKind.TextArray, null, 0, 0, value));
			return "@" + name;
		}

		internal void BindTo(NpgsqlCommand command)
		{
			for (var i = 0; i < _params.Count; i++)
			{
				var p = _params[i];
				switch (p.Kind)
				{
					case ParamKind.Text:
						command.Parameters.AddWithValue(p.Name, NpgsqlDbType.Text, p.TextValue!);
						break;
					case ParamKind.Int:
						command.Parameters.AddWithValue(p.Name, NpgsqlDbType.Integer, p.IntValue);
						break;
					case ParamKind.Int64:
						command.Parameters.AddWithValue(p.Name, NpgsqlDbType.Bigint, p.Int64Value);
						break;
					case ParamKind.TextArray:
						command.Parameters.AddWithValue(p.Name, NpgsqlDbType.Array | NpgsqlDbType.Text, p.TextArrayValue!);
						break;
				}
			}
		}

		internal string[] FormatForDiagnostics()
		{
			var formatted = new string[_params.Count];
			for (var i = 0; i < _params.Count; i++)
			{
				var p = _params[i];
				formatted[i] = p.Kind switch
				{
					ParamKind.Text => p.TextValue ?? string.Empty,
					ParamKind.Int => p.IntValue.ToString(CultureInfo.InvariantCulture),
					ParamKind.Int64 => p.Int64Value.ToString(CultureInfo.InvariantCulture),
					ParamKind.TextArray => string.Join(",", p.TextArrayValue ?? []),
					_ => string.Empty,
				};
			}
			return formatted;
		}

		private string NextName() =>
			string.Create(CultureInfo.InvariantCulture, $"p{_params.Count}");
	}
}
