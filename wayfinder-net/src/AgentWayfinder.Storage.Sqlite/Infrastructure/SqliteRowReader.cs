using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

internal static class SqliteRowReader
{
	private static Node ReadNode(sqlite3_stmt stmt, int offset, Utf8StringPool pool) =>
		new(
			pool.GetText(stmt, offset),
			pool.GetText(stmt, offset + 1),
			SqliteNative.GetText(stmt, offset + 2),
			SqliteNative.GetText(stmt, offset + 3),
			ReadEvidence(stmt, offset + 4, pool));

	private static Edge ReadEdge(sqlite3_stmt stmt, int offset, Utf8StringPool pool) =>
		new(
			pool.GetText(stmt, offset),
			pool.GetText(stmt, offset + 1),
			pool.GetText(stmt, offset + 2),
			ReadEvidence(stmt, offset + 3, pool));

	private static FactEvidence ReadEvidence(sqlite3_stmt stmt, int offset, Utf8StringPool pool) =>
		new(
			new Span(
				pool.GetText(stmt, offset),
				SqliteNative.GetInt(stmt, offset + 1),
				SqliteNative.GetInt(stmt, offset + 2),
				SqliteNative.GetInt(stmt, offset + 3),
				SqliteNative.GetInt(stmt, offset + 4)),
			pool.GetText(stmt, offset + 5),
			pool.GetText(stmt, offset + 6),
			pool.GetText(stmt, offset + 7),
			pool.GetText(stmt, offset + 8));

	internal static Node ReadNode(sqlite3_stmt stmt, int offset) =>
		new(
			SqliteNative.GetText(stmt, offset),
			SqliteNative.GetText(stmt, offset + 1),
			SqliteNative.GetText(stmt, offset + 2),
			SqliteNative.GetText(stmt, offset + 3),
			ReadEvidence(stmt, offset + 4));

	internal static Edge ReadEdge(sqlite3_stmt stmt, int offset) =>
		new(
			SqliteNative.GetText(stmt, offset),
			SqliteNative.GetText(stmt, offset + 1),
			SqliteNative.GetText(stmt, offset + 2),
			ReadEvidence(stmt, offset + 3));

	internal static FactEvidence ReadEvidence(sqlite3_stmt stmt, int offset) =>
		new(
			new Span(
				SqliteNative.GetText(stmt, offset),
				SqliteNative.GetInt(stmt, offset + 1),
				SqliteNative.GetInt(stmt, offset + 2),
				SqliteNative.GetInt(stmt, offset + 3),
				SqliteNative.GetInt(stmt, offset + 4)),
			SqliteNative.GetText(stmt, offset + 5),
			SqliteNative.GetText(stmt, offset + 6),
			SqliteNative.GetText(stmt, offset + 7),
			SqliteNative.GetText(stmt, offset + 8));

	internal static void BindEvidence(sqlite3 db, sqlite3_stmt stmt, int offset, FactEvidence evidence)
	{
		SqliteNative.BindText(db, stmt, offset, evidence.Span.Path);
		SqliteNative.BindInt(db, stmt, offset + 1, evidence.Span.StartLine);
		SqliteNative.BindInt(db, stmt, offset + 2, evidence.Span.StartColumn);
		SqliteNative.BindInt(db, stmt, offset + 3, evidence.Span.EndLine);
		SqliteNative.BindInt(db, stmt, offset + 4, evidence.Span.EndColumn);
		SqliteNative.BindText(db, stmt, offset + 5, evidence.FileHash);
		SqliteNative.BindText(db, stmt, offset + 6, evidence.Extractor);
		SqliteNative.BindText(db, stmt, offset + 7, evidence.Provenance);
		SqliteNative.BindText(db, stmt, offset + 8, evidence.Confidence);
	}

	internal static IReadOnlyList<ResolverProjection> ReadResolverProjectionPage(
		sqlite3 db,
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		ulong? stagedPendingVersion,
		int variableLimit)
	{
		var sql = stagedPendingVersion.HasValue
			? """
				SELECT contributions.source_path, contributions.project_id, contributions.extractor_name, contributions.extractor_version
				FROM file_contributions AS contributions
				JOIN contribution_session_sources AS sources
					ON sources.workspace = contributions.workspace
					AND sources.pending_version = ?1
					AND sources.source_path = contributions.source_path
				WHERE contributions.workspace = ?2
					AND contributions.valid_from_version <= ?3
					AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= ?3)
					AND contributions.project_id = ?4
					AND contributions.extractor_name = ?5
					AND contributions.source_path > ?6
				ORDER BY contributions.source_path
				LIMIT ?7;
				"""
			: """
				SELECT source_path, project_id, extractor_name, extractor_version
				FROM file_contributions
				WHERE workspace = ?1
					AND valid_from_version <= ?2
					AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					AND project_id = ?3
					AND extractor_name = ?4
					AND source_path > ?5
				ORDER BY source_path
				LIMIT ?6;
				""";

		var headers = new List<ProjectionBuilder>(request.Limit);
		using (var stmt = SqliteNative.Prepare(db, sql))
		{
			if (stagedPendingVersion.HasValue)
			{
				SqliteNative.BindInt64(db, stmt, 1, (long)stagedPendingVersion.Value);
				SqliteNative.BindText(db, stmt, 2, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 3, (long)snapshot.Version);
				SqliteNative.BindText(db, stmt, 4, request.ProjectId);
				SqliteNative.BindText(db, stmt, 5, request.Language);
				SqliteNative.BindText(db, stmt, 6, request.AfterSourcePath ?? string.Empty);
				SqliteNative.BindInt(db, stmt, 7, request.Limit);
			}
			else
			{
				SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
				SqliteNative.BindText(db, stmt, 3, request.ProjectId);
				SqliteNative.BindText(db, stmt, 4, request.Language);
				SqliteNative.BindText(db, stmt, 5, request.AfterSourcePath ?? string.Empty);
				SqliteNative.BindInt(db, stmt, 6, request.Limit);
			}

			while (SqliteNative.StepRow(db, stmt))
			{
				headers.Add(new ProjectionBuilder(
					SqliteNative.GetText(stmt, 1),
					SqliteNative.GetText(stmt, 0),
					SqliteNative.GetText(stmt, 2),
					SqliteNative.GetText(stmt, 3)));
			}
		}

		if (headers.Count == 0)
		{
			return [];
		}

		var bySource = new Dictionary<string, ProjectionBuilder>(headers.Count, StringComparer.Ordinal);
		for (var i = 0; i < headers.Count; i++)
		{
			bySource[headers[i].SourcePath] = headers[i];
		}

		PopulateProjectionCollections(db, snapshot, headers, bySource, variableLimit, includeEdges: true);

		var results = new ResolverProjection[headers.Count];
		for (var i = 0; i < headers.Count; i++)
		{
			results[i] = headers[i].BuildProjection();
		}
		return results;
	}

	internal static (ResolverTarget? Target, bool Found) TryReadResolverTarget(
		sqlite3 db,
		Snapshot snapshot,
		ResolverTargetRequest request,
		ulong? stagedPendingVersion)
	{
		var sql = stagedPendingVersion.HasValue
			? """
				SELECT contributions.extractor_name, contributions.extractor_version
				FROM file_contributions AS contributions
				JOIN contribution_session_sources AS sources
					ON sources.workspace = contributions.workspace
					AND sources.pending_version = ?1
					AND sources.source_path = contributions.source_path
				WHERE contributions.workspace = ?2
					AND contributions.valid_from_version <= ?3
					AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= ?3)
					AND contributions.project_id = ?4
					AND contributions.extractor_name = ?5
					AND contributions.source_path = ?6;
				"""
			: """
				SELECT extractor_name, extractor_version
				FROM file_contributions
				WHERE workspace = ?1
					AND valid_from_version <= ?2
					AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					AND project_id = ?3
					AND extractor_name = ?4
					AND source_path = ?5;
				""";

		string extractorName;
		string extractorVersion;
		using (var stmt = SqliteNative.Prepare(db, sql))
		{
			if (stagedPendingVersion.HasValue)
			{
				SqliteNative.BindInt64(db, stmt, 1, (long)stagedPendingVersion.Value);
				SqliteNative.BindText(db, stmt, 2, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 3, (long)snapshot.Version);
				SqliteNative.BindText(db, stmt, 4, request.ProjectId);
				SqliteNative.BindText(db, stmt, 5, request.Language);
				SqliteNative.BindText(db, stmt, 6, request.SourcePath);
			}
			else
			{
				SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
				SqliteNative.BindText(db, stmt, 3, request.ProjectId);
				SqliteNative.BindText(db, stmt, 4, request.Language);
				SqliteNative.BindText(db, stmt, 5, request.SourcePath);
			}

			if (!SqliteNative.StepRow(db, stmt))
			{
				return (null, false);
			}

			extractorName = SqliteNative.GetText(stmt, 0);
			extractorVersion = SqliteNative.GetText(stmt, 1);
		}

		var builder = new ProjectionBuilder(request.ProjectId, request.SourcePath, extractorName, extractorVersion);
		var single = new List<ProjectionBuilder>(1) { builder };
		var bySource = new Dictionary<string, ProjectionBuilder>(1, StringComparer.Ordinal)
		{
			[request.SourcePath] = builder,
		};
		PopulateProjectionCollections(db, snapshot, single, bySource, variableLimit: 999, includeEdges: false);
		return (builder.BuildTarget(), true);
	}

	internal static IReadOnlyList<ResolverTarget> ReadResolverPackagePage(
		sqlite3 db,
		Snapshot snapshot,
		ResolverPackagePageRequest request,
		ulong? stagedPendingVersion,
		int variableLimit)
	{
		string pathFilter;
		string? prefixArg = null;
		string? remainderPrefixArg = null;
		if (request.Recursive)
		{
			if (string.Equals(request.PackagePath, ".", StringComparison.Ordinal))
			{
				pathFilter = "1 = 1";
			}
			else
			{
				prefixArg = request.PackagePath + "/";
				pathFilter = "SUBSTR(contributions.source_path, 1, LENGTH(?)) = ?";
			}
		}
		else if (string.Equals(request.PackagePath, ".", StringComparison.Ordinal))
		{
			pathFilter = "INSTR(contributions.source_path, '/') = 0";
		}
		else
		{
			prefixArg = request.PackagePath + "/";
			remainderPrefixArg = prefixArg;
			pathFilter = "SUBSTR(contributions.source_path, 1, LENGTH(?)) = ? AND INSTR(SUBSTR(contributions.source_path, LENGTH(?) + 1), '/') = 0";
		}

		var sql = stagedPendingVersion.HasValue
			? "SELECT contributions.source_path, contributions.project_id, contributions.extractor_name, contributions.extractor_version "
				+ "FROM file_contributions AS contributions "
				+ "JOIN contribution_session_sources AS sources ON sources.workspace = contributions.workspace AND sources.pending_version = ? AND sources.source_path = contributions.source_path "
				+ "WHERE contributions.workspace = ? AND contributions.valid_from_version <= ? AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= ?) "
				+ "AND contributions.project_id = ? AND contributions.extractor_name = ? AND " + pathFilter + " AND contributions.source_path > ? "
				+ "ORDER BY contributions.source_path LIMIT ?;"
			: "SELECT contributions.source_path, contributions.project_id, contributions.extractor_name, contributions.extractor_version "
				+ "FROM file_contributions AS contributions "
				+ "WHERE contributions.workspace = ? AND contributions.valid_from_version <= ? AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= ?) "
				+ "AND contributions.project_id = ? AND contributions.extractor_name = ? AND " + pathFilter + " AND contributions.source_path > ? "
				+ "ORDER BY contributions.source_path LIMIT ?;";

		var headers = new List<ProjectionBuilder>(request.Limit);
		using (var stmt = SqliteNative.Prepare(db, sql))
		{
			var param = 1;
			if (stagedPendingVersion.HasValue)
			{
				SqliteNative.BindInt64(db, stmt, param++, (long)stagedPendingVersion.Value);
			}
			SqliteNative.BindText(db, stmt, param++, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, param++, (long)snapshot.Version);
			SqliteNative.BindInt64(db, stmt, param++, (long)snapshot.Version);
			SqliteNative.BindText(db, stmt, param++, request.ProjectId);
			SqliteNative.BindText(db, stmt, param++, request.Language);
			if (prefixArg is not null)
			{
				SqliteNative.BindText(db, stmt, param++, prefixArg);
				SqliteNative.BindText(db, stmt, param++, prefixArg);
			}
			if (remainderPrefixArg is not null)
			{
				SqliteNative.BindText(db, stmt, param++, remainderPrefixArg);
			}
			SqliteNative.BindText(db, stmt, param++, request.AfterSourcePath ?? string.Empty);
			SqliteNative.BindInt(db, stmt, param, request.Limit);

			while (SqliteNative.StepRow(db, stmt))
			{
				headers.Add(new ProjectionBuilder(
					SqliteNative.GetText(stmt, 1),
					SqliteNative.GetText(stmt, 0),
					SqliteNative.GetText(stmt, 2),
					SqliteNative.GetText(stmt, 3)));
			}
		}

		if (headers.Count == 0)
		{
			return [];
		}

		var bySource = new Dictionary<string, ProjectionBuilder>(headers.Count, StringComparer.Ordinal);
		for (var i = 0; i < headers.Count; i++)
		{
			bySource[headers[i].SourcePath] = headers[i];
		}

		PopulateProjectionCollections(db, snapshot, headers, bySource, variableLimit, includeEdges: false);

		var results = new ResolverTarget[headers.Count];
		for (var i = 0; i < headers.Count; i++)
		{
			results[i] = headers[i].BuildTarget();
		}
		return results;
	}

	private static void PopulateProjectionCollections(
		sqlite3 db,
		Snapshot snapshot,
		List<ProjectionBuilder> headers,
		Dictionary<string, ProjectionBuilder> bySource,
		int variableLimit,
		bool includeEdges)
	{
		var pool = new Utf8StringPool(headers.Count * 16);
		for (var i = 0; i < headers.Count; i++)
		{
			pool.Seed(headers[i].SourcePath);
			pool.Seed(headers[i].ProjectId);
			pool.Seed(headers[i].ExtractorName);
		}

		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, extension FROM contribution_extensions",
			"extension",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				bySource[sourcePath].Extensions.Add(pool.GetText(stmt, 1));
			});

		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence FROM contribution_nodes",
			"node_id",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				bySource[sourcePath].Nodes.Add(ReadNode(stmt, 1, pool));
			});

		if (includeEdges)
		{
			ReadChunked(
				db, snapshot, headers, variableLimit,
				"SELECT source_path, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence FROM contribution_edges",
				"source_id, target_id, relation",
				stmt =>
				{
					var sourcePath = pool.GetText(stmt, 0);
					bySource[sourcePath].Edges.Add(ReadEdge(stmt, 1, pool));
				});

			ReadChunked(
				db, snapshot, headers, variableLimit,
				"SELECT source_path, target_path FROM contribution_dependencies",
				"target_path",
				stmt =>
				{
					var sourcePath = pool.GetText(stmt, 0);
					var targetPath = pool.GetText(stmt, 1);
					bySource[sourcePath].Dependencies.Add(new Dependency(sourcePath, targetPath));
				});
		}

		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, node_id, name FROM contribution_exported_surfaces",
			"node_id, name",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				bySource[sourcePath].ExportedSurfaces.Add(new ExportedSurface(
					pool.GetText(stmt, 1),
					SqliteNative.GetText(stmt, 2)));
			});

		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, severity, message FROM contribution_diagnostics",
			"severity, message",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				bySource[sourcePath].Diagnostics.Add(new Diagnostic(
					pool.GetText(stmt, 1),
					SqliteNative.GetText(stmt, 2)));
			});

		var unresolvedLookup = new Dictionary<UnresolvedKey, UnresolvedBuilder>();
		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, source_id, target, kind, ambiguous FROM contribution_unresolved_references",
			"source_id, target, kind",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				var sourceId = pool.GetText(stmt, 1);
				var target = pool.GetText(stmt, 2);
				var kind = pool.GetText(stmt, 3);
				var ambiguous = SqliteNative.GetInt(stmt, 4) != 0;
				var unresolved = new UnresolvedBuilder(sourceId, target, kind, ambiguous);
				bySource[sourcePath].UnresolvedReferences.Add(unresolved);
				unresolvedLookup[new UnresolvedKey(sourcePath, sourceId, target, kind)] = unresolved;
			});

		if (unresolvedLookup.Count > 0)
		{
			ReadChunked(
				db, snapshot, headers, variableLimit,
				"SELECT source_path, source_id, target, kind, imported_name, exported_name, local_name FROM contribution_module_bindings",
				"source_id, target, kind, imported_name, exported_name, local_name",
				stmt =>
				{
					var key = new UnresolvedKey(
						pool.GetText(stmt, 0),
						pool.GetText(stmt, 1),
						pool.GetText(stmt, 2),
						pool.GetText(stmt, 3));
					if (unresolvedLookup.TryGetValue(key, out var unresolved))
					{
						unresolved.Bindings.Add(new ModuleBinding(
							SqliteNative.GetText(stmt, 4),
							SqliteNative.GetText(stmt, 5),
							SqliteNative.GetText(stmt, 6)));
					}
				});
		}

		ReadChunked(
			db, snapshot, headers, variableLimit,
			"SELECT source_path, source_id, target, receiver_type, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence FROM contribution_symbol_references",
			"source_id, target, relation",
			stmt =>
			{
				var sourcePath = pool.GetText(stmt, 0);
				bySource[sourcePath].SymbolReferences.Add(new SymbolReference(
					pool.GetText(stmt, 1),
					SqliteNative.GetText(stmt, 2),
					pool.GetText(stmt, 3),
					pool.GetText(stmt, 4),
					ReadEvidence(stmt, 5, pool)));
			});
	}

	private sealed class Utf8StringPool
	{
		private readonly Dictionary<string, string> _strings;
		private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _lookup;

		internal Utf8StringPool(int capacity)
		{
			_strings = new Dictionary<string, string>(Math.Max(64, capacity), StringComparer.Ordinal);
			_lookup = _strings.GetAlternateLookup<ReadOnlySpan<char>>();
		}

		internal void Seed(string value)
		{
			if (!string.IsNullOrEmpty(value))
			{
				_strings.TryAdd(value, value);
			}
		}

		internal string GetText(sqlite3_stmt stmt, int column)
		{
			var utf8 = raw.sqlite3_column_blob(stmt, column);
			if (utf8.IsEmpty)
			{
				return string.Empty;
			}
			if (utf8.Length <= 256)
			{
				System.Span<char> chars = stackalloc char[256];
				var count = Encoding.UTF8.GetChars(utf8, chars);
				var slice = chars[..count];
				if (_lookup.TryGetValue(slice, out var existing))
				{
					return existing;
				}
				var created = new string(slice);
				_strings[created] = created;
				return created;
			}
			var text = Encoding.UTF8.GetString(utf8);
			if (_strings.TryGetValue(text, out var found))
			{
				return found;
			}
			_strings[text] = text;
			return text;
		}
	}

	private static void ReadChunked(
		sqlite3 db,
		Snapshot snapshot,
		List<ProjectionBuilder> headers,
		int variableLimit,
		string selectSql,
		string orderBy,
		Action<sqlite3_stmt> onRow)
	{
		var maxPaths = Math.Max(1, variableLimit - 3);
		for (var start = 0; start < headers.Count; start += maxPaths)
		{
			var count = Math.Min(maxPaths, headers.Count - start);
			var sql = BuildInClauseSql(selectSql, orderBy, count);
			using var stmt = SqliteNative.Prepare(db, sql);
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
			SqliteNative.BindInt64(db, stmt, 3, (long)snapshot.Version);
			for (var i = 0; i < count; i++)
			{
				SqliteNative.BindText(db, stmt, 4 + i, headers[start + i].SourcePath);
			}
			while (SqliteNative.StepRow(db, stmt))
			{
				onRow(stmt);
			}
		}
	}

	internal static string BuildInClauseSql(string selectSql, string orderBy, int count)
	{
		var builder = new StringBuilder(selectSql.Length + orderBy.Length + (count * 2) + 140);
		builder.Append(selectSql);
		builder.Append(" WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?) AND source_path IN (");
		AppendPlaceholders(builder, count);
		builder.Append(") ORDER BY source_path, ");
		builder.Append(orderBy);
		builder.Append(';');
		return builder.ToString();
	}

	internal static void AppendPlaceholders(StringBuilder builder, int count)
	{
		for (var i = 0; i < count; i++)
		{
			if (i > 0)
			{
				builder.Append(',');
			}
			builder.Append('?');
		}
	}

	private readonly record struct UnresolvedKey(
		string SourcePath,
		string SourceId,
		string Target,
		string Kind);

	private sealed class UnresolvedBuilder(string sourceId, string target, string kind, bool ambiguous)
	{
		internal string SourceId { get; } = sourceId;

		internal string Target { get; } = target;

		internal string Kind { get; } = kind;

		internal bool Ambiguous { get; } = ambiguous;

		internal List<ModuleBinding> Bindings { get; } = [];

		internal UnresolvedReference Build() =>
			new(SourceId, Target, Kind, Ambiguous, Bindings);
	}

	private sealed class ProjectionBuilder(
		string projectId,
		string sourcePath,
		string extractorName,
		string extractorVersion)
	{
		internal string ProjectId { get; } = projectId;

		internal string SourcePath { get; } = sourcePath;

		internal string ExtractorName { get; } = extractorName;

		internal string ExtractorVersion { get; } = extractorVersion;

		internal List<string> Extensions { get; } = [];

		internal List<Node> Nodes { get; } = [];

		internal List<Edge> Edges { get; } = [];

		internal List<UnresolvedBuilder> UnresolvedReferences { get; } = [];

		internal List<SymbolReference> SymbolReferences { get; } = [];

		internal List<ExportedSurface> ExportedSurfaces { get; } = [];

		internal List<Dependency> Dependencies { get; } = [];

		internal List<Diagnostic> Diagnostics { get; } = [];

		internal ResolverProjection BuildProjection()
		{
			var metadata = new ExtractorMetadata(ExtractorName, ExtractorVersion, Extensions);
			metadata.Validate();
			return new ResolverProjection(
				ProjectId,
				SourcePath,
				metadata,
				Nodes,
				Edges,
				BuildUnresolved(),
				SymbolReferences,
				ExportedSurfaces,
				Dependencies,
				Diagnostics);
		}

		internal ResolverTarget BuildTarget()
		{
			var metadata = new ExtractorMetadata(ExtractorName, ExtractorVersion, Extensions);
			metadata.Validate();
			return new ResolverTarget(
				ProjectId,
				SourcePath,
				metadata,
				Nodes,
				BuildUnresolved(),
				SymbolReferences,
				ExportedSurfaces,
				Diagnostics);
		}

		private UnresolvedReference[] BuildUnresolved()
		{
			if (UnresolvedReferences.Count == 0)
			{
				return [];
			}
			var result = new UnresolvedReference[UnresolvedReferences.Count];
			for (var i = 0; i < UnresolvedReferences.Count; i++)
			{
				result[i] = UnresolvedReferences[i].Build();
			}
			return result;
		}
	}
}
