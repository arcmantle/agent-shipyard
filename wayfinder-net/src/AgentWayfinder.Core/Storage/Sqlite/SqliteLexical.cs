using System.Text;
using AgentWayfinder.Core.Graph;
using SQLitePCL;

namespace AgentWayfinder.Core.Storage.Sqlite;

internal static class SqliteLexical
{
	private readonly record struct LexicalRow(
		long RowId,
		string Label,
		string QualifiedName,
		string SpanPath,
		string Kind,
		string IdentifierTokens);

	internal static string BuildIdentifierTokens(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return string.Empty;
		}

		var builder = new StringBuilder(value.Length + 16);
		var prior = '\0';
		var wroteAny = false;
		var pendingSpace = false;

		for (var i = 0; i < value.Length; i++)
		{
			var ch = value[i];
			if (char.IsLetterOrDigit(ch))
			{
				if (pendingSpace && wroteAny)
				{
					builder.Append(' ');
					pendingSpace = false;
				}
				else if (wroteAny && char.IsUpper(ch) && (char.IsLower(prior) || char.IsDigit(prior)))
				{
					builder.Append(' ');
				}

				builder.Append(char.ToLowerInvariant(ch));
				wroteAny = true;
			}
			else if (wroteAny)
			{
				pendingSpace = true;
			}
			prior = ch;
		}

		return builder.ToString();
	}

	internal static List<string> ExtractTerms(string value)
	{
		var tokens = BuildIdentifierTokens(value);
		if (tokens.Length == 0)
		{
			return [];
		}
		var parts = tokens.Split(' ', StringSplitOptions.RemoveEmptyEntries);
		return [.. parts];
	}

	internal static string BuildMatchExpression(LexicalSearchRequest request)
	{
		var groups = new List<string>();

		for (var i = 0; i < request.TokenGroups.Count; i++)
		{
			var terms = ExtractTerms(string.Join(' ', request.TokenGroups[i]));
			if (terms.Count > 0)
			{
				groups.Add("(" + string.Join(" AND ", QuoteTerms(terms, prefix: true)) + ")");
			}
		}

		for (var i = 0; i < request.Phrases.Count; i++)
		{
			var terms = ExtractTerms(request.Phrases[i]);
			if (terms.Count > 0)
			{
				groups.Add(QuoteFts(string.Join(' ', terms)));
			}
		}

		if (groups.Count == 0)
		{
			var terms = ExtractTerms(request.Text);
			if (terms.Count > 0)
			{
				groups.AddRange(QuoteTerms(terms, prefix: true));
			}
		}

		return string.Join(" OR ", groups);
	}

	internal static IReadOnlyList<string> GetMatchedFields(
		LexicalSearchRequest request,
		Node node,
		string identifierTokens)
	{
		var terms = ExtractTerms(request.Text);
		for (var i = 0; i < request.Phrases.Count; i++)
		{
			terms.AddRange(ExtractTerms(request.Phrases[i]));
		}
		for (var i = 0; i < request.TokenGroups.Count; i++)
		{
			terms.AddRange(ExtractTerms(string.Join(' ', request.TokenGroups[i])));
		}

		var matched = new List<string>(5);
		CheckField(matched, "label", BuildIdentifierTokens(node.Label), terms);
		CheckField(matched, "qualifiedName", BuildIdentifierTokens(node.QualifiedName), terms);
		CheckField(matched, "path", BuildIdentifierTokens(node.Evidence.Span.Path), terms);
		CheckField(matched, "kind", BuildIdentifierTokens(node.Kind), terms);
		CheckField(matched, "identifierTokens", identifierTokens, terms);
		return matched;
	}

	internal static int RebuildLexicalSnapshot(
		sqlite3 db,
		string workspace,
		ulong version,
		StoreMemoryLimits limits)
	{
		var priorIndexedVersion = QueryIndexedVersion(db, workspace);
		var incremental = version > 0 && priorIndexedVersion == (long)(version - 1);

		var selectSql = incremental
			? """
				SELECT rowid, node_id, label, qualified_name, span_path, kind
				FROM contribution_nodes
				WHERE workspace = ?1 AND valid_from_version = ?2
				UNION ALL
				SELECT -rowid, node_id, label, qualified_name, span_path, kind
				FROM workspace_nodes
				WHERE workspace = ?1 AND version = ?2;
				"""
			: """
				SELECT rowid, node_id, label, qualified_name, span_path, kind
				FROM contribution_nodes AS node
				WHERE workspace = ?1 AND valid_from_version <= ?2
					AND NOT EXISTS (SELECT 1 FROM node_search WHERE rowid = node.rowid)
				UNION ALL
				SELECT -rowid, node_id, label, qualified_name, span_path, kind
				FROM workspace_nodes AS node
				WHERE workspace = ?1 AND version <= ?2
					AND NOT EXISTS (SELECT 1 FROM node_search WHERE rowid = -node.rowid);
				""";

		var maxRows = Math.Max(1, limits.LexicalBatchRows);
		var maxBytes = Math.Max(1, limits.LexicalBatchBytes);
		var buffer = new List<LexicalRow>(maxRows);
		var bufferedBytes = 0;
		var flushCount = 0;

		using var selectStmt = SqliteNative.Prepare(db, selectSql);
		using var insertStmt = SqliteNative.Prepare(
			db,
			"INSERT OR REPLACE INTO node_search (rowid, label, qualified_name, span_path, kind, identifier_tokens) VALUES (?1, ?2, ?3, ?4, ?5, ?6);");

		SqliteNative.BindText(db, selectStmt, 1, workspace);
		SqliteNative.BindInt64(db, selectStmt, 2, (long)version);

		while (SqliteNative.StepRow(db, selectStmt))
		{
			var rowId = SqliteNative.GetInt64(selectStmt, 0);
			var nodeId = SqliteNative.GetText(selectStmt, 1);
			var label = SqliteNative.GetText(selectStmt, 2);
			var qualifiedName = SqliteNative.GetText(selectStmt, 3);
			var spanPath = SqliteNative.GetText(selectStmt, 4);
			var kind = SqliteNative.GetText(selectStmt, 5);
			var tokens = BuildIdentifierTokens($"{nodeId} {label} {qualifiedName} {spanPath} {kind}");

			var rowBytes = 48 + label.Length + qualifiedName.Length + spanPath.Length + kind.Length + tokens.Length;
			if (rowBytes > maxBytes)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"index lexical snapshot node: row exceeds {maxBytes} byte limit");
			}

			if (buffer.Count > 0 && (buffer.Count >= maxRows || bufferedBytes + rowBytes > maxBytes))
			{
				FlushLexicalRows(db, insertStmt, buffer);
				buffer.Clear();
				bufferedBytes = 0;
				flushCount++;
			}

			buffer.Add(new LexicalRow(rowId, label, qualifiedName, spanPath, kind, tokens));
			bufferedBytes += rowBytes;
		}

		if (buffer.Count > 0)
		{
			FlushLexicalRows(db, insertStmt, buffer);
			buffer.Clear();
			flushCount++;
		}

		using var stateStmt = SqliteNative.Prepare(
			db,
			"INSERT INTO lexical_state (workspace, indexed_version) VALUES (?1, ?2) ON CONFLICT(workspace) DO UPDATE SET indexed_version = excluded.indexed_version;");
		SqliteNative.BindText(db, stateStmt, 1, workspace);
		SqliteNative.BindInt64(db, stateStmt, 2, (long)version);
		SqliteNative.StepDone(db, stateStmt);

		return flushCount;
	}

	private static long QueryIndexedVersion(sqlite3 db, string workspace)
	{
		using var stmt = SqliteNative.Prepare(db, "SELECT indexed_version FROM lexical_state WHERE workspace = ?1;");
		SqliteNative.BindText(db, stmt, 1, workspace);
		return SqliteNative.StepRow(db, stmt) ? SqliteNative.GetInt64(stmt, 0) : 0;
	}

	private static void FlushLexicalRows(sqlite3 db, sqlite3_stmt insertStmt, List<LexicalRow> rows)
	{
		for (var i = 0; i < rows.Count; i++)
		{
			var row = rows[i];
			SqliteNative.BindInt64(db, insertStmt, 1, row.RowId);
			SqliteNative.BindText(db, insertStmt, 2, row.Label);
			SqliteNative.BindText(db, insertStmt, 3, row.QualifiedName);
			SqliteNative.BindText(db, insertStmt, 4, row.SpanPath);
			SqliteNative.BindText(db, insertStmt, 5, row.Kind);
			SqliteNative.BindText(db, insertStmt, 6, row.IdentifierTokens);
			SqliteNative.StepDone(db, insertStmt);
			SqliteNative.ResetAndClear(insertStmt);
		}
	}

	private static void CheckField(List<string> matched, string name, string fieldTokens, List<string> terms)
	{
		if (fieldTokens.Length == 0 || terms.Count == 0)
		{
			return;
		}
		var padded = " " + fieldTokens + " ";
		for (var i = 0; i < terms.Count; i++)
		{
			if (padded.Contains(" " + terms[i] + " ", StringComparison.Ordinal))
			{
				matched.Add(name);
				return;
			}
		}
	}

	private static List<string> QuoteTerms(List<string> terms, bool prefix)
	{
		var quoted = new List<string>(terms.Count);
		for (var i = 0; i < terms.Count; i++)
		{
			quoted.Add(prefix ? QuoteFts(terms[i]) + "*" : QuoteFts(terms[i]));
		}
		return quoted;
	}

	private static string QuoteFts(string value) =>
		"\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
