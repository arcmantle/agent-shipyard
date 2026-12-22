using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Graph;

internal static class PostgresResolverProjectionReader
{
	internal static async Task<IReadOnlyList<ResolverProjection>> ReadResolverProjectionPageAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		ulong? stagedPendingVersion,
		CancellationToken cancellationToken)
	{
		var sql = stagedPendingVersion.HasValue
			? """
				SELECT contributions.source_path, contributions.project_id, contributions.extractor_name, contributions.extractor_version
				FROM file_contributions AS contributions
				JOIN contribution_session_sources AS sources
					ON sources.workspace = contributions.workspace
					AND sources.pending_version = @pendingVersion
					AND sources.source_path = contributions.source_path
				WHERE contributions.workspace = @workspace
					AND contributions.valid_from_version <= @version
					AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= @version)
					AND contributions.project_id = @projectId
					AND contributions.extractor_name = @language
					AND contributions.source_path COLLATE "C" > @afterSourcePath COLLATE "C"
				ORDER BY contributions.source_path COLLATE "C"
				LIMIT @limit;
				"""
			: """
				SELECT source_path, project_id, extractor_name, extractor_version
				FROM file_contributions
				WHERE workspace = @workspace
					AND valid_from_version <= @version
					AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND project_id = @projectId
					AND extractor_name = @language
					AND source_path COLLATE "C" > @afterSourcePath COLLATE "C"
				ORDER BY source_path COLLATE "C"
				LIMIT @limit;
				""";

		var headers = new List<ProjectionBuilder>(request.Limit);
		await using (var cmd = PostgresDatabase.CreateCommand(connection, transaction, sql))
		{
			if (stagedPendingVersion.HasValue)
			{
				cmd.Parameters.AddWithValue("pendingVersion", NpgsqlDbType.Bigint, (long)stagedPendingVersion.Value);
			}
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			cmd.Parameters.AddWithValue("projectId", NpgsqlDbType.Text, request.ProjectId);
			cmd.Parameters.AddWithValue("language", NpgsqlDbType.Text, request.Language);
			cmd.Parameters.AddWithValue("afterSourcePath", NpgsqlDbType.Text, request.AfterSourcePath ?? string.Empty);
			cmd.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, request.Limit);

			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				headers.Add(new ProjectionBuilder(
					reader.GetString(1),
					reader.GetString(0),
					reader.GetString(2),
					reader.GetString(3)));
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

		await PopulateProjectionCollectionsAsync(
			connection,
			transaction,
			snapshot,
			headers,
			bySource,
			includeEdges: true,
			cancellationToken).ConfigureAwait(false);

		var results = new ResolverProjection[headers.Count];
		for (var i = 0; i < headers.Count; i++)
		{
			results[i] = headers[i].BuildProjection();
		}
		return results;
	}

	internal static async Task<(ResolverTarget? Target, bool Found)> TryReadResolverTargetAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		Snapshot snapshot,
		ResolverTargetRequest request,
		ulong? stagedPendingVersion,
		CancellationToken cancellationToken)
	{
		var sql = stagedPendingVersion.HasValue
			? """
				SELECT contributions.extractor_name, contributions.extractor_version
				FROM file_contributions AS contributions
				JOIN contribution_session_sources AS sources
					ON sources.workspace = contributions.workspace
					AND sources.pending_version = @pendingVersion
					AND sources.source_path = contributions.source_path
				WHERE contributions.workspace = @workspace
					AND contributions.valid_from_version <= @version
					AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= @version)
					AND contributions.project_id = @projectId
					AND contributions.extractor_name = @language
					AND contributions.source_path = @sourcePath;
				"""
			: """
				SELECT extractor_name, extractor_version
				FROM file_contributions
				WHERE workspace = @workspace
					AND valid_from_version <= @version
					AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND project_id = @projectId
					AND extractor_name = @language
					AND source_path = @sourcePath;
				""";

		string extractorName;
		string extractorVersion;
		await using (var cmd = PostgresDatabase.CreateCommand(connection, transaction, sql))
		{
			if (stagedPendingVersion.HasValue)
			{
				cmd.Parameters.AddWithValue("pendingVersion", NpgsqlDbType.Bigint, (long)stagedPendingVersion.Value);
			}
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			cmd.Parameters.AddWithValue("projectId", NpgsqlDbType.Text, request.ProjectId);
			cmd.Parameters.AddWithValue("language", NpgsqlDbType.Text, request.Language);
			cmd.Parameters.AddWithValue("sourcePath", NpgsqlDbType.Text, request.SourcePath);

			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				return (null, false);
			}

			extractorName = reader.GetString(0);
			extractorVersion = reader.GetString(1);
		}

		var builder = new ProjectionBuilder(request.ProjectId, request.SourcePath, extractorName, extractorVersion);
		var single = new List<ProjectionBuilder>(1) { builder };
		var bySource = new Dictionary<string, ProjectionBuilder>(1, StringComparer.Ordinal)
		{
			[request.SourcePath] = builder,
		};

		await PopulateProjectionCollectionsAsync(
			connection,
			transaction,
			snapshot,
			single,
			bySource,
			includeEdges: false,
			cancellationToken).ConfigureAwait(false);

		return (builder.BuildTarget(), true);
	}

	internal static async Task<IReadOnlyList<ResolverTarget>> ReadResolverPackagePageAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		Snapshot snapshot,
		ResolverPackagePageRequest request,
		ulong? stagedPendingVersion,
		CancellationToken cancellationToken)
	{
		string pathFilter;
		string? prefixArg = null;
		if (request.Recursive)
		{
			if (string.Equals(request.PackagePath, ".", StringComparison.Ordinal))
			{
				pathFilter = "TRUE";
			}
			else
			{
				prefixArg = request.PackagePath + "/";
				pathFilter = "SUBSTR(contributions.source_path, 1, LENGTH(@prefix)) = @prefix";
			}
		}
		else if (string.Equals(request.PackagePath, ".", StringComparison.Ordinal))
		{
			pathFilter = "STRPOS(contributions.source_path, '/') = 0";
		}
		else
		{
			prefixArg = request.PackagePath + "/";
			pathFilter = "SUBSTR(contributions.source_path, 1, LENGTH(@prefix)) = @prefix AND STRPOS(SUBSTR(contributions.source_path, LENGTH(@prefix) + 1), '/') = 0";
		}

		var stagedJoin = stagedPendingVersion.HasValue
			? "JOIN contribution_session_sources AS sources ON sources.workspace = contributions.workspace AND sources.pending_version = @pendingVersion AND sources.source_path = contributions.source_path "
			: string.Empty;

		var sql = $"""
			SELECT contributions.source_path, contributions.project_id, contributions.extractor_name, contributions.extractor_version
			FROM file_contributions AS contributions
			{stagedJoin}WHERE contributions.workspace = @workspace
				AND contributions.valid_from_version <= @version
				AND (contributions.valid_to_version IS NULL OR contributions.valid_to_version >= @version)
				AND contributions.project_id = @projectId
				AND contributions.extractor_name = @language
				AND {pathFilter}
				AND contributions.source_path COLLATE "C" > @afterSourcePath COLLATE "C"
			ORDER BY contributions.source_path COLLATE "C"
			LIMIT @limit;
			""";

		var headers = new List<ProjectionBuilder>(request.Limit);
		await using (var cmd = PostgresDatabase.CreateCommand(connection, transaction, sql))
		{
			if (stagedPendingVersion.HasValue)
			{
				cmd.Parameters.AddWithValue("pendingVersion", NpgsqlDbType.Bigint, (long)stagedPendingVersion.Value);
			}
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			cmd.Parameters.AddWithValue("projectId", NpgsqlDbType.Text, request.ProjectId);
			cmd.Parameters.AddWithValue("language", NpgsqlDbType.Text, request.Language);
			if (prefixArg is not null)
			{
				cmd.Parameters.AddWithValue("prefix", NpgsqlDbType.Text, prefixArg);
			}
			cmd.Parameters.AddWithValue("afterSourcePath", NpgsqlDbType.Text, request.AfterSourcePath ?? string.Empty);
			cmd.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, request.Limit);

			await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				headers.Add(new ProjectionBuilder(
					reader.GetString(1),
					reader.GetString(0),
					reader.GetString(2),
					reader.GetString(3)));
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

		await PopulateProjectionCollectionsAsync(
			connection,
			transaction,
			snapshot,
			headers,
			bySource,
			includeEdges: false,
			cancellationToken).ConfigureAwait(false);

		var results = new ResolverTarget[headers.Count];
		for (var i = 0; i < headers.Count; i++)
		{
			results[i] = headers[i].BuildTarget();
		}
		return results;
	}

	private static async Task PopulateProjectionCollectionsAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		Snapshot snapshot,
		List<ProjectionBuilder> headers,
		Dictionary<string, ProjectionBuilder> bySource,
		bool includeEdges,
		CancellationToken cancellationToken)
	{
		var sourcePaths = new string[headers.Count];
		for (var i = 0; i < headers.Count; i++)
		{
			sourcePaths[i] = headers[i].SourcePath;
		}

		var versionLong = (long)snapshot.Version;
		await using var batch = new NpgsqlBatch(connection, transaction);

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, extension
			FROM contribution_extensions
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", extension COLLATE "C";
			""");

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM contribution_nodes
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", node_id COLLATE "C";
			""");

		if (includeEdges)
		{
			AddCollectionQuery(
				batch,
				snapshot.Workspace,
				versionLong,
				sourcePaths,
				"""
				SELECT source_path, source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM contribution_edges
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND source_path = ANY(@sourcePaths)
				ORDER BY source_path COLLATE "C", source_id COLLATE "C", target_id COLLATE "C", relation COLLATE "C";
				""");

			AddCollectionQuery(
				batch,
				snapshot.Workspace,
				versionLong,
				sourcePaths,
				"""
				SELECT source_path, target_path
				FROM contribution_dependencies
				WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					AND source_path = ANY(@sourcePaths)
				ORDER BY source_path COLLATE "C", target_path COLLATE "C";
				""");
		}

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, node_id, name
			FROM contribution_exported_surfaces
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", node_id COLLATE "C", name COLLATE "C";
			""");

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, severity, message
			FROM contribution_diagnostics
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", severity COLLATE "C", message COLLATE "C";
			""");

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, source_id, target, kind, ambiguous
			FROM contribution_unresolved_references
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", source_id COLLATE "C", target COLLATE "C", kind COLLATE "C";
			""");

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, source_id, target, kind, imported_name, exported_name, local_name
			FROM contribution_module_bindings
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", source_id COLLATE "C", target COLLATE "C", kind COLLATE "C", imported_name COLLATE "C", exported_name COLLATE "C", local_name COLLATE "C";
			""");

		AddCollectionQuery(
			batch,
			snapshot.Workspace,
			versionLong,
			sourcePaths,
			"""
			SELECT source_path, source_id, target, receiver_type, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM contribution_symbol_references
			WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND source_path = ANY(@sourcePaths)
			ORDER BY source_path COLLATE "C", source_id COLLATE "C", target COLLATE "C", relation COLLATE "C";
			""");

		await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

		// 1. extensions
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			bySource[reader.GetString(0)].Extensions.Add(reader.GetString(1));
		}

		// 2. nodes
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			bySource[reader.GetString(0)].Nodes.Add(PostgresRowReader.ReadNode(reader, 1));
		}

		if (includeEdges)
		{
			// 3. edges
			_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				bySource[reader.GetString(0)].Edges.Add(PostgresRowReader.ReadEdge(reader, 1));
			}

			// 4. dependencies
			_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				var sourcePath = reader.GetString(0);
				bySource[sourcePath].Dependencies.Add(new Dependency(sourcePath, reader.GetString(1)));
			}
		}

		// 5. exported surfaces
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			bySource[reader.GetString(0)].ExportedSurfaces.Add(PostgresRowReader.ReadExportedSurface(reader, 1));
		}

		// 6. diagnostics
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			bySource[reader.GetString(0)].Diagnostics.Add(PostgresRowReader.ReadDiagnostic(reader, 1));
		}

		// 7. unresolved references
		var unresolvedLookup = new Dictionary<UnresolvedKey, UnresolvedBuilder>();
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var sourcePath = reader.GetString(0);
			var sourceId = reader.GetString(1);
			var target = reader.GetString(2);
			var kind = reader.GetString(3);
			var ambiguous = reader.GetBoolean(4);
			var unresolved = new UnresolvedBuilder(sourceId, target, kind, ambiguous);
			bySource[sourcePath].UnresolvedReferences.Add(unresolved);
			unresolvedLookup[new UnresolvedKey(sourcePath, sourceId, target, kind)] = unresolved;
		}

		// 8. module bindings
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			var key = new UnresolvedKey(
				reader.GetString(0),
				reader.GetString(1),
				reader.GetString(2),
				reader.GetString(3));
			if (unresolvedLookup.TryGetValue(key, out var unresolved))
			{
				unresolved.Bindings.Add(PostgresRowReader.ReadModuleBinding(reader, 4));
			}
		}

		// 9. symbol references
		_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
		while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			bySource[reader.GetString(0)].SymbolReferences.Add(PostgresRowReader.ReadSymbolReference(reader, 1));
		}
	}

	private static void AddCollectionQuery(
		NpgsqlBatch batch,
		string workspace,
		long versionLong,
		string[] sourcePaths,
		string sql)
	{
		var command = new NpgsqlBatchCommand(sql);
		command.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		command.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, sourcePaths);
		batch.BatchCommands.Add(command);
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
