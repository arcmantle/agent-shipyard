using System.Text;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Lexical;

internal static class PostgresLexical
{
	private readonly record struct LexicalRow(
		long RowKey,
		string Label,
		string QualifiedName,
		string SpanPath,
		string Kind,
		string IdentifierTokens,
		string LabelTokens,
		string QualifiedNameTokens,
		string SpanPathTokens,
		string KindTokens);

	private readonly record struct RawNodeRow(
		long RowId,
		string NodeId,
		string Label,
		string QualifiedName,
		string SpanPath,
		string Kind);

	internal static string BuildIdentifierTokens(string value) =>
		LexicalTokenizer.BuildIdentifierTokens(value);

	internal static IReadOnlyList<string> ExtractTerms(string value) =>
		LexicalTokenizer.ExtractTerms(value);

	internal static string BuildTsQuery(LexicalSearchRequest request)
	{
		ArgumentNullException.ThrowIfNull(request);

		var groups = new List<string>();

		for (var i = 0; i < request.TokenGroups.Count; i++)
		{
			var terms = ExtractSafeTerms(string.Join(' ', request.TokenGroups[i]));
			if (terms.Count > 0)
			{
				var prefixTerms = new string[terms.Count];
				for (var j = 0; j < terms.Count; j++)
				{
					prefixTerms[j] = terms[j] + ":*";
				}
				groups.Add("(" + string.Join(" & ", prefixTerms) + ")");
			}
		}

		for (var i = 0; i < request.Phrases.Count; i++)
		{
			var terms = ExtractSafeTerms(request.Phrases[i]);
			if (terms.Count == 1)
			{
				groups.Add(terms[0]);
			}
			else if (terms.Count > 1)
			{
				groups.Add("(" + string.Join(" <-> ", terms) + ")");
			}
		}

		if (groups.Count == 0)
		{
			var terms = ExtractSafeTerms(request.Text);
			for (var i = 0; i < terms.Count; i++)
			{
				groups.Add(terms[i] + ":*");
			}
		}

		return string.Join(" | ", groups);
	}

	internal static async Task<int> RebuildLexicalSnapshotAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		ulong version,
		StoreMemoryLimits limits,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(conn);
		ArgumentNullException.ThrowIfNull(tx);
		cancellationToken.ThrowIfCancellationRequested();

		var priorIndexedVersion = await QueryIndexedVersionAsync(conn, tx, workspace, cancellationToken).ConfigureAwait(false);
		var incremental = version > 0 && priorIndexedVersion == (long)(version - 1);

		var maxRows = Math.Max(1, limits.LexicalBatchRows);
		var maxBytes = Math.Max(1, limits.LexicalBatchBytes);
		var buffer = new List<LexicalRow>(Math.Min(maxRows, 1024));
		var bufferedBytes = 0;
		var flushCount = 0;

		var contributionSelectSql = incremental
			? """
				SELECT row_id, node_id, label, qualified_name, span_path, kind
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version = @version AND row_id > @last_row_id
				ORDER BY row_id
				LIMIT @page_size;
				"""
			: """
				SELECT node.row_id, node.node_id, node.label, node.qualified_name, node.span_path, node.kind
				FROM contribution_nodes AS node
				WHERE node.workspace = @workspace AND node.valid_from_version <= @version AND node.row_id > @last_row_id
					AND NOT EXISTS (
						SELECT 1 FROM node_search AS ns
						WHERE ns.workspace = @workspace AND ns.row_key = node.row_id
					)
				ORDER BY node.row_id
				LIMIT @page_size;
				""";

		var workspaceSelectSql = incremental
			? """
				SELECT row_id, node_id, label, qualified_name, span_path, kind
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version AND row_id > @last_row_id
				ORDER BY row_id
				LIMIT @page_size;
				"""
			: """
				SELECT node.row_id, node.node_id, node.label, node.qualified_name, node.span_path, node.kind
				FROM workspace_nodes AS node
				WHERE node.workspace = @workspace AND node.version <= @version AND node.row_id > @last_row_id
					AND NOT EXISTS (
						SELECT 1 FROM node_search AS ns
						WHERE ns.workspace = @workspace AND ns.row_key = -node.row_id
					)
				ORDER BY node.row_id
				LIMIT @page_size;
				""";

		(bufferedBytes, flushCount) = await IndexSourceTableAsync(
			conn,
			tx,
			contributionSelectSql,
			workspace,
			version,
			negateRowKey: false,
			maxRows,
			maxBytes,
			buffer,
			bufferedBytes,
			flushCount,
			cancellationToken).ConfigureAwait(false);

		(bufferedBytes, flushCount) = await IndexSourceTableAsync(
			conn,
			tx,
			workspaceSelectSql,
			workspace,
			version,
			negateRowKey: true,
			maxRows,
			maxBytes,
			buffer,
			bufferedBytes,
			flushCount,
			cancellationToken).ConfigureAwait(false);

		if (buffer.Count > 0)
		{
			await FlushLexicalRowsAsync(conn, tx, workspace, buffer, version, cancellationToken).ConfigureAwait(false);
			buffer.Clear();
			flushCount++;
		}
		else
		{
			await using var stateCommand = PostgresDatabase.CreateCommand(
				conn,
				tx,
				"""
				INSERT INTO lexical_state (workspace, indexed_version)
				VALUES (@workspace, @version)
				ON CONFLICT (workspace) DO UPDATE SET indexed_version = EXCLUDED.indexed_version;
				""");
			stateCommand.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			stateCommand.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)version);
			_ = await stateCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		}

		return flushCount;
	}

	internal static async Task<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		string identifier,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "look up exact graph nodes");
		if (string.IsNullOrEmpty(identifier))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"look up exact graph nodes: identifier is required");
		}

		const string sql = """
			WITH raw_nodes AS (
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND (node_id = @identifier OR qualified_name = @identifier OR (kind = 'file' AND span_path = @identifier))
				UNION ALL
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
					AND (node_id = @identifier OR qualified_name = @identifier OR (kind = 'file' AND span_path = @identifier))
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			)
			SELECT 0.0::DOUBLE PRECISION, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_nodes
			WHERE rn = 1
			ORDER BY qualified_name COLLATE "C", label COLLATE "C", node_id COLLATE "C";
			""";

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("identifier", NpgsqlDbType.Text, identifier);

		var matches = new List<NodeMatch>();
		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			matches.Add(new NodeMatch(PostgresRowReader.ReadNode(reader, 1), reader.GetDouble(0)));
		}

		return matches;
	}

	internal static async Task<IReadOnlyList<NodeMatch>> LookupNodesAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		NodeLookupRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "look up graph nodes");
		if (string.IsNullOrEmpty(request.Text) || request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"look up graph nodes: search text and positive limit are required");
		}

		var term = request.Text;
		var folded = term.ToLowerInvariant();
		var boundaryRegex = "[^a-z0-9]" + EscapePostgresRegexLiteral(folded);
		var hasKinds = request.Kinds.Count > 0;
		var hasProjectScope = request.ProjectIds.Count > 0;

		var kindFilter = hasKinds ? " AND kind = ANY(@kinds)" : string.Empty;
		var withKeyword = hasProjectScope ? "WITH RECURSIVE" : "WITH";
		var scopeCte = hasProjectScope
			? """
				, scope_edges AS (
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
					SELECT scope_edges.target_id
					FROM scoped
					JOIN scope_edges ON scope_edges.source_id = scoped.node_id
					WHERE scope_edges.relation = 'contains'
				)
				"""
			: string.Empty;
		var scopeJoin = hasProjectScope
			? " JOIN scoped ON scoped.node_id = matched.node_id"
			: string.Empty;

		const string matchPredicate = """
			(
				node_id = @term
				OR qualified_name = @term
				OR strpos(lower(label), @folded) > 0
				OR strpos(lower(qualified_name COLLATE "default"), @folded) > 0
				OR strpos(lower(span_path COLLATE "default"), @folded) > 0
				OR strpos(lower(node_id COLLATE "default"), @folded) > 0
			)
			""";

		var sql = $"""
			{withKeyword} raw_nodes AS (
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND {matchPredicate}{kindFilter}
				UNION ALL
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
					AND {matchPredicate}{kindFilter}
			),
			ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
				FROM raw_nodes
			),
			matched AS (
				SELECT
					CASE
						WHEN node_id = @term THEN 0
						WHEN qualified_name = @term THEN 1
						WHEN lower(label) = @folded THEN 2
						WHEN starts_with(lower(label), @folded)
							OR starts_with(lower(qualified_name COLLATE "default"), @folded)
							OR lower(label) ~ @boundary_regex
							OR lower(qualified_name COLLATE "default") ~ @boundary_regex THEN 3
						WHEN strpos(lower(span_path COLLATE "default"), @folded) > 0 THEN 4
						ELSE 5
					END AS match_rank,
					node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM ranked_nodes
				WHERE rn = 1
			){scopeCte}
			SELECT CAST(matched.match_rank AS DOUBLE PRECISION),
				matched.node_id, matched.kind, matched.label, matched.qualified_name,
				matched.span_path, matched.start_line, matched.start_column, matched.end_line, matched.end_column,
				matched.file_hash, matched.extractor, matched.provenance, matched.confidence
			FROM matched{scopeJoin}
			ORDER BY matched.match_rank ASC, matched.qualified_name COLLATE "C" ASC, matched.label COLLATE "C" ASC, matched.node_id COLLATE "C" ASC
			LIMIT @limit;
			""";

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("term", NpgsqlDbType.Text, term);
		command.Parameters.AddWithValue("folded", NpgsqlDbType.Text, folded);
		command.Parameters.AddWithValue("boundary_regex", NpgsqlDbType.Text, boundaryRegex);
		command.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, request.Limit);

		if (hasKinds)
		{
			command.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, ToStringArray(request.Kinds));
		}

		if (hasProjectScope)
		{
			command.Parameters.AddWithValue("project_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, ToStringArray(request.ProjectIds));
		}

		var matches = new List<NodeMatch>();
		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			matches.Add(new NodeMatch(PostgresRowReader.ReadNode(reader, 1), reader.GetDouble(0)));
		}

		return matches;
	}

	internal static async Task<IReadOnlyList<LexicalMatch>> SearchNodesAsync(
		PostgresDatabase database,
		Snapshot snapshot,
		LexicalSearchRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ValidateSnapshot(snapshot, "search graph nodes");
		if (request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search graph nodes: positive limit is required");
		}

		var tsQuery = BuildTsQuery(request);
		if (string.IsNullOrEmpty(tsQuery))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"search graph nodes: search text, phrase, or token group is required");
		}

		if (database.Options.DisableNodeFts)
		{
			return [];
		}

		await using var conn = await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		var hasKinds = request.Kinds.Count > 0;
		var hasSourcePath = !string.IsNullOrEmpty(request.SourcePath);
		var hasProjectScope = request.ProjectIds.Count > 0;

		var withKeyword = hasProjectScope ? "WITH RECURSIVE" : "WITH";
		var scopeCte = hasProjectScope
			? """
				, scope_edges AS (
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
					SELECT scope_edges.target_id
					FROM scoped
					JOIN scope_edges ON scope_edges.source_id = scoped.node_id
					WHERE scope_edges.relation = 'contains'
				)
				"""
			: string.Empty;
		var scopeJoin = hasProjectScope
			? " JOIN scoped ON scoped.node_id = v.node_id"
			: string.Empty;

		var extraFilters = new StringBuilder();
		if (hasKinds)
		{
			extraFilters.Append(" AND v.kind = ANY(@kinds)");
		}
		if (hasSourcePath)
		{
			extraFilters.Append(" AND v.span_path = @source_path");
		}

		var sql = $"""
			{withKeyword} visible_nodes AS (
				SELECT row_id AS lexical_row_key, 0 AS precedence,
					node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM contribution_nodes
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				UNION ALL
				SELECT -row_id AS lexical_row_key, 1 AS precedence,
					node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM workspace_nodes
				WHERE workspace = @workspace AND version = @version
			){scopeCte},
			query AS (
				SELECT to_tsquery('simple', @tsquery) AS q
			),
			scored AS (
				SELECT
					CASE
						WHEN @text <> '' AND replace(replace(replace(lower(v.label), '_', ''), '-', ''), ' ', '') = replace(replace(replace(lower(@text), '_', ''), '-', ''), ' ', '') THEN 0
						ELSE 1
					END AS label_rank,
					CAST(ts_rank_cd(ns.search_vector, query.q) AS DOUBLE PRECISION) AS score,
					ns.identifier_tokens,
					v.precedence,
					v.node_id, v.kind, v.label, v.qualified_name, v.span_path, v.start_line, v.start_column, v.end_line, v.end_column, v.file_hash, v.extractor, v.provenance, v.confidence
				FROM node_search AS ns
				CROSS JOIN query
				JOIN visible_nodes AS v ON v.lexical_row_key = ns.row_key{scopeJoin}
				WHERE ns.workspace = @workspace
					AND ns.search_vector @@ query.q{extraFilters}
			),
			deduped AS (
				SELECT *,
					ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY label_rank ASC, score DESC, precedence DESC, span_path DESC) AS rn
				FROM scored
			)
			SELECT score, identifier_tokens,
				node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM deduped
			WHERE rn = 1
			ORDER BY label_rank ASC, score DESC, qualified_name COLLATE "C" ASC, node_id COLLATE "C" ASC
			LIMIT @limit;
			""";

		await using var command = PostgresDatabase.CreateCommand(conn, null, sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
		command.Parameters.AddWithValue("tsquery", NpgsqlDbType.Text, tsQuery);
		command.Parameters.AddWithValue("text", NpgsqlDbType.Text, request.Text);
		command.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, request.Limit);

		if (hasKinds)
		{
			command.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, ToStringArray(request.Kinds));
		}
		if (hasSourcePath)
		{
			command.Parameters.AddWithValue("source_path", NpgsqlDbType.Text, request.SourcePath);
		}
		if (hasProjectScope)
		{
			command.Parameters.AddWithValue("project_ids", NpgsqlDbType.Array | NpgsqlDbType.Text, ToStringArray(request.ProjectIds));
		}

		var matches = new List<LexicalMatch>();
		await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var score = reader.GetDouble(0);
			var identifierTokens = reader.GetString(1);
			var node = PostgresRowReader.ReadNode(reader, 2);
			var matchedFields = LexicalTokenizer.GetMatchedFields(request, node, identifierTokens);
			matches.Add(new LexicalMatch(node, score, matchedFields));
		}

		return matches;
	}

	private static async Task<(int BufferedBytes, int FlushCount)> IndexSourceTableAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string selectSql,
		string workspace,
		ulong version,
		bool negateRowKey,
		int maxRows,
		int maxBytes,
		List<LexicalRow> buffer,
		int bufferedBytes,
		int flushCount,
		CancellationToken cancellationToken)
	{
		var lastRowId = 0L;
		var page = new List<RawNodeRow>(Math.Min(maxRows, 1024));

		while (true)
		{
			page.Clear();
			await using (var selectCommand = PostgresDatabase.CreateCommand(conn, tx, selectSql))
			{
				selectCommand.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
				selectCommand.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)version);
				selectCommand.Parameters.AddWithValue("last_row_id", NpgsqlDbType.Bigint, lastRowId);
				selectCommand.Parameters.AddWithValue("page_size", NpgsqlDbType.Integer, maxRows);

				await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
				while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				{
					page.Add(new RawNodeRow(
						reader.GetInt64(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetString(3),
						reader.GetString(4),
						reader.GetString(5)));
				}
			}

			if (page.Count == 0)
			{
				break;
			}

			for (var i = 0; i < page.Count; i++)
			{
				var raw = page[i];
				lastRowId = raw.RowId;

				var rowKey = negateRowKey ? -raw.RowId : raw.RowId;
				var identifierTokens = BuildIdentifierTokens($"{raw.NodeId} {raw.Label} {raw.QualifiedName} {raw.SpanPath} {raw.Kind}");
				var rowBytes = 48 + raw.Label.Length + raw.QualifiedName.Length + raw.SpanPath.Length + raw.Kind.Length + identifierTokens.Length;
				if (rowBytes > maxBytes)
				{
					throw new StorageException(
						StorageErrorCode.InvalidRequest,
						$"index lexical snapshot node: row exceeds {maxBytes} byte limit");
				}

				if (buffer.Count > 0 && (buffer.Count >= maxRows || bufferedBytes + rowBytes > maxBytes))
				{
					await FlushLexicalRowsAsync(conn, tx, workspace, buffer, updateIndexedVersion: null, cancellationToken).ConfigureAwait(false);
					buffer.Clear();
					bufferedBytes = 0;
					flushCount++;
				}

				buffer.Add(new LexicalRow(
					rowKey,
					raw.Label,
					raw.QualifiedName,
					raw.SpanPath,
					raw.Kind,
					identifierTokens,
					BuildSearchText(raw.Label),
					BuildSearchText(raw.QualifiedName),
					BuildSearchText(raw.SpanPath),
					BuildSearchText(raw.Kind)));
				bufferedBytes += rowBytes;
			}

			if (page.Count < maxRows)
			{
				break;
			}
		}

		return (bufferedBytes, flushCount);
	}

	private static async Task FlushLexicalRowsAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		List<LexicalRow> rows,
		ulong? updateIndexedVersion,
		CancellationToken cancellationToken)
	{
		var count = rows.Count;
		var rowKeys = new long[count];
		var labels = new string[count];
		var qualifiedNames = new string[count];
		var spanPaths = new string[count];
		var kinds = new string[count];
		var identifierTokens = new string[count];
		var labelTokens = new string[count];
		var qualifiedNameTokens = new string[count];
		var spanPathTokens = new string[count];
		var kindTokens = new string[count];

		for (var i = 0; i < count; i++)
		{
			var row = rows[i];
			rowKeys[i] = row.RowKey;
			labels[i] = row.Label;
			qualifiedNames[i] = row.QualifiedName;
			spanPaths[i] = row.SpanPath;
			kinds[i] = row.Kind;
			identifierTokens[i] = row.IdentifierTokens;
			labelTokens[i] = row.LabelTokens;
			qualifiedNameTokens[i] = row.QualifiedNameTokens;
			spanPathTokens[i] = row.SpanPathTokens;
			kindTokens[i] = row.KindTokens;
		}

		const string upsertSql = """
			INSERT INTO node_search (
				workspace, row_key, label, qualified_name, span_path, kind, identifier_tokens, search_vector
			)
			SELECT
				@workspace,
				u.row_key,
				u.label,
				u.qualified_name,
				u.span_path,
				u.kind,
				u.identifier_tokens,
				setweight(to_tsvector('simple', u.label_tokens), 'A') ||
				setweight(to_tsvector('simple', u.qname_tokens), 'A') ||
				setweight(to_tsvector('simple', u.path_tokens), 'B') ||
				setweight(to_tsvector('simple', u.kind_tokens), 'C') ||
				setweight(to_tsvector('simple', u.identifier_tokens), 'D')
			FROM UNNEST(
				@row_keys, @labels, @qnames, @paths, @kinds, @id_tokens,
				@label_tokens, @qname_tokens, @path_tokens, @kind_tokens
			) AS u(
				row_key, label, qualified_name, span_path, kind, identifier_tokens,
				label_tokens, qname_tokens, path_tokens, kind_tokens
			)
			ON CONFLICT (workspace, row_key) DO UPDATE SET
				label = EXCLUDED.label,
				qualified_name = EXCLUDED.qualified_name,
				span_path = EXCLUDED.span_path,
				kind = EXCLUDED.kind,
				identifier_tokens = EXCLUDED.identifier_tokens,
				search_vector = EXCLUDED.search_vector;
			""";

		await using var batch = new NpgsqlBatch(conn, tx);
		var upsertCmd = new NpgsqlBatchCommand(upsertSql);
		upsertCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		upsertCmd.Parameters.AddWithValue("row_keys", NpgsqlDbType.Array | NpgsqlDbType.Bigint, rowKeys);
		upsertCmd.Parameters.AddWithValue("labels", NpgsqlDbType.Array | NpgsqlDbType.Text, labels);
		upsertCmd.Parameters.AddWithValue("qnames", NpgsqlDbType.Array | NpgsqlDbType.Text, qualifiedNames);
		upsertCmd.Parameters.AddWithValue("paths", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPaths);
		upsertCmd.Parameters.AddWithValue("kinds", NpgsqlDbType.Array | NpgsqlDbType.Text, kinds);
		upsertCmd.Parameters.AddWithValue("id_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, identifierTokens);
		upsertCmd.Parameters.AddWithValue("label_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, labelTokens);
		upsertCmd.Parameters.AddWithValue("qname_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, qualifiedNameTokens);
		upsertCmd.Parameters.AddWithValue("path_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, spanPathTokens);
		upsertCmd.Parameters.AddWithValue("kind_tokens", NpgsqlDbType.Array | NpgsqlDbType.Text, kindTokens);
		batch.BatchCommands.Add(upsertCmd);

		if (updateIndexedVersion.HasValue)
		{
			var stateCmd = new NpgsqlBatchCommand(
				"""
				INSERT INTO lexical_state (workspace, indexed_version)
				VALUES (@workspace, @version)
				ON CONFLICT (workspace) DO UPDATE SET indexed_version = EXCLUDED.indexed_version;
				""");
			stateCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
			stateCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)updateIndexedVersion.Value);
			batch.BatchCommands.Add(stateCmd);
		}

		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private static async Task<long> QueryIndexedVersionAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction tx,
		string workspace,
		CancellationToken cancellationToken)
	{
		await using var command = PostgresDatabase.CreateCommand(
			conn,
			tx,
			"SELECT indexed_version FROM lexical_state WHERE workspace = @workspace;");
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
		return scalar is long indexedVersion ? indexedVersion : 0L;
	}

	private static string BuildSearchText(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return string.Empty;
		}

		var tokens = BuildIdentifierTokens(value);
		return string.IsNullOrEmpty(tokens) || string.Equals(value, tokens, StringComparison.OrdinalIgnoreCase)
			? value
			: $"{value} {tokens}";
	}

	private static void ValidateSnapshot(Snapshot snapshot, string operation)
	{
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"{operation}: snapshot is required");
		}
	}

	private static List<string> ExtractSafeTerms(string value)
	{
		var rawTerms = ExtractTerms(value);
		var result = new List<string>(rawTerms.Count);
		for (var i = 0; i < rawTerms.Count; i++)
		{
			var term = rawTerms[i];
			var clean = SanitizeTsQueryToken(term);
			if (clean.Length > 0)
			{
				result.Add(clean);
			}
		}
		return result;
	}

	private static string SanitizeTsQueryToken(string token)
	{
		var allSafe = true;
		for (var i = 0; i < token.Length; i++)
		{
			if (!char.IsLetterOrDigit(token[i]))
			{
				allSafe = false;
				break;
			}
		}

		if (allSafe)
		{
			return token;
		}

		var builder = new StringBuilder(token.Length);
		for (var i = 0; i < token.Length; i++)
		{
			if (char.IsLetterOrDigit(token[i]))
			{
				builder.Append(char.ToLowerInvariant(token[i]));
			}
		}
		return builder.ToString();
	}

	private static string EscapePostgresRegexLiteral(string value)
	{
		var builder = new StringBuilder(value.Length + 8);
		for (var i = 0; i < value.Length; i++)
		{
			var ch = value[i];
			if (ch is '\\' or '^' or '$' or '.' or '[' or ']' or '|' or '(' or ')' or '?' or '*' or '+' or '{' or '}')
			{
				builder.Append('\\');
			}
			builder.Append(ch);
		}
		return builder.ToString();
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
}
