using System.Diagnostics;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Storage.Postgres.Lexical;
using AgentWayfinder.Storage.Postgres.Querying;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Graph;

public sealed class PostgresGraphStore : IGraphStore, IAsyncDisposable
{
	private readonly PostgresDatabase _database;
	private readonly bool _ownsDatabase;
	private readonly ResolverProjectionCache _projectionCache;
	private readonly PostgresGraphQueryExecutor _queryExecutor;
	private int _disposed;

	internal PostgresGraphStore(PostgresDatabase database, bool ownsDatabase)
	{
		ArgumentNullException.ThrowIfNull(database);
		if (database.Options.MaxResolverProjectionCacheBytes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"open PostgreSQL database: maximum resolver projection cache bytes must be positive");
		}

		_database = database;
		_ownsDatabase = ownsDatabase;
		_projectionCache = new ResolverProjectionCache(database.Options.MaxResolverProjectionCacheBytes);
		_queryExecutor = new PostgresGraphQueryExecutor(database);
	}

	public static PostgresGraphStore Open(PostgresStoreOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		if (options.MaxResolverProjectionCacheBytes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"open PostgreSQL database: maximum resolver projection cache bytes must be positive");
		}

		var database = PostgresDatabase.Open(options);
		try
		{
			return new PostgresGraphStore(database, ownsDatabase: true);
		}
		catch
		{
			database.Dispose();
			throw;
		}
	}

	internal PostgresDatabase Database => _database;

	internal ResolverProjectionCache ProjectionCache => _projectionCache;

	public StoreMemoryLimits MemoryLimits => _database.MemoryLimits;

	public bool NodeFtsEnabled => !_database.Options.DisableNodeFts;

	public bool SupportsVectorSearch => _database.SupportsVectorSearch;

	public async ValueTask<IContributionSession> BeginContributionSessionAsync(
		string workspace,
		CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "begin contribution session: workspace is required");
		}

		var beganTimestamp = Stopwatch.GetTimestamp();
		var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		NpgsqlTransaction? transaction = null;
		try
		{
			transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
			await _database.AcquireWorkspaceWriteLockAsync(connection, transaction, workspace, cancellationToken).ConfigureAwait(false);

			var pendingVersion = await AllocateNextVersionAsync(connection, transaction, workspace, cancellationToken).ConfigureAwait(false);

			return new PostgresContributionSession(
				this,
				connection,
				transaction,
				workspace,
				pendingVersion,
				beganTimestamp,
				MemoryLimits);
		}
		catch
		{
			if (transaction is not null)
			{
				try
				{
					await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
				}
				catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
				{
					// Ignore rollback failure while surfacing root error.
				}
				await transaction.DisposeAsync().ConfigureAwait(false);
			}
			await connection.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	public async ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(request.Workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "open graph snapshot: workspace is required");
		}

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		var sql = request.Version.HasValue
			? "SELECT version, published_at FROM graph_versions WHERE workspace = @workspace AND version = @version;"
			: "SELECT version, published_at FROM graph_versions WHERE workspace = @workspace ORDER BY version DESC LIMIT 1;";

		await using var cmd = PostgresDatabase.CreateCommand(connection, null, sql);
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
		if (request.Version.HasValue)
		{
			cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)request.Version.Value);
		}

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			await reader.CloseAsync().ConfigureAwait(false);
			if (request.Version.HasValue)
			{
				if (await WasGraphVersionPrunedAsync(connection, null, request.Workspace, request.Version.Value, cancellationToken).ConfigureAwait(false))
				{
					throw new StorageException(
						StorageErrorCode.GraphVersionPruned,
						$"open graph snapshot: version {request.Version.Value} for workspace \"{request.Workspace}\" was pruned");
				}
				throw new StorageException(
					StorageErrorCode.GraphVersionNotFound,
					$"open graph snapshot: version {request.Version.Value} not found for workspace \"{request.Workspace}\"");
			}
			throw new StorageException(
				StorageErrorCode.WorkspaceNotFound,
				$"open graph snapshot: workspace \"{request.Workspace}\" not found");
		}

		var version = (ulong)reader.GetInt64(0);
		var publishedAt = PostgresRowReader.ReadUtcDateTimeOffset(reader, 1);
		return new Snapshot(request.Workspace, version, publishedAt);
	}

	public async ValueTask<Snapshot> PublishAsync(PublishRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(request.Workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "publish graph update: workspace is required");
		}
		if (request.Update is null || request.Update.Contributions.Count == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "publish graph update: update contributions are required");
		}

		var writeStarted = Stopwatch.GetTimestamp();
		var prepStarted = Stopwatch.GetTimestamp();

		var contributions = request.Update.Contributions;
		var seenPaths = new HashSet<string>(contributions.Count, StringComparer.Ordinal);
		for (var i = 0; i < contributions.Count; i++)
		{
			if (!seenPaths.Add(contributions[i].SourcePath))
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"publish graph update: duplicate source path \"{contributions[i].SourcePath}\"");
			}
		}

		request.Measurement?.Invoke(new PublishMeasurement(
			PublishMeasurementNames.PublicationPreparation,
			Stopwatch.GetElapsedTime(prepStarted)));

		var timings = new Dictionary<string, TimeSpan>(StringComparer.Ordinal);
		ulong version;
		DateTimeOffset publishedAt;

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await _database.AcquireWorkspaceWriteLockAsync(connection, transaction, request.Workspace, cancellationToken).ConfigureAwait(false);

			version = await AllocateNextVersionAsync(connection, transaction, request.Workspace, cancellationToken).ConfigureAwait(false);
			publishedAt = _database.UtcNow();

			await using (var batch = new NpgsqlBatch(connection, transaction))
			{
				var wsCmd = new NpgsqlBatchCommand(
					"INSERT INTO workspaces (workspace, created_at) VALUES (@workspace, @createdAt) ON CONFLICT (workspace) DO NOTHING;");
				wsCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
				wsCmd.Parameters.AddWithValue("createdAt", NpgsqlDbType.TimestampTz, publishedAt);
				batch.BatchCommands.Add(wsCmd);

				var verCmd = new NpgsqlBatchCommand(
					"INSERT INTO graph_versions (workspace, version, published_at) VALUES (@workspace, @version, @publishedAt);");
				verCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
				verCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)version);
				verCmd.Parameters.AddWithValue("publishedAt", NpgsqlDbType.TimestampTz, publishedAt);
				batch.BatchCommands.Add(verCmd);

				_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
			}

			await RetainUnchangedWorkspaceFactsAsync(
				connection,
				transaction,
				request.Workspace,
				version,
				request.ReplacedWorkspaceFactOwners,
				cancellationToken).ConfigureAwait(false);

			await WriteWorkspaceFactsBatchedAsync(
				connection,
				transaction,
				request.Workspace,
				version,
				request.WorkspaceFacts,
				timings,
				cancellationToken).ConfigureAwait(false);

			await WriteContributionsBatchedAsync(
				connection,
				transaction,
				request.Workspace,
				version,
				contributions,
				timings,
				cancellationToken).ConfigureAwait(false);

			if (version > PostgresSchema.RetainedGraphVersions)
			{
				await PruneVersionsInTransactionAsync(
					connection,
					transaction,
					request.Workspace,
					version - PostgresSchema.RetainedGraphVersions + 1,
					cancellationToken).ConfigureAwait(false);
			}

			if (NodeFtsEnabled)
			{
				_ = await PostgresLexical.RebuildLexicalSnapshotAsync(
					connection,
					transaction,
					request.Workspace,
					version,
					MemoryLimits,
					cancellationToken).ConfigureAwait(false);
			}

			request.Measurement?.Invoke(new PublishMeasurement(
				PublishMeasurementNames.StorageWrite,
				Stopwatch.GetElapsedTime(writeStarted)));

			var commitStarted = Stopwatch.GetTimestamp();
			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
			request.Measurement?.Invoke(new PublishMeasurement(
				PublishMeasurementNames.Commit,
				Stopwatch.GetElapsedTime(commitStarted)));
		}
		catch
		{
			try
			{
				await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
			{
				// Ignore rollback failure while surfacing root error.
			}
			throw;
		}

		PostgresGraphWriteHelper.ReportWriteMeasurements(request.StorageWriteMeasurement, timings);
		OnVersionCommitted(request.Workspace, version);
		return new Snapshot(request.Workspace, version, publishedAt);
	}

	public async ValueTask<Snapshot> RollbackAsync(RollbackRequest request, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(request.Workspace) || request.Version == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"rollback graph version: workspace and positive target version are required");
		}

		var targetLong = (long)request.Version;
		var publishedAt = await _database.ExecuteInTransactionAsync(
			async (connection, transaction, ct) =>
			{
				await _database.AcquireWorkspaceWriteLockAsync(connection, transaction, request.Workspace, ct).ConfigureAwait(false);

				DateTimeOffset targetPublishedAt;
				await using (var verCmd = PostgresDatabase.CreateCommand(
					connection,
					transaction,
					"SELECT published_at FROM graph_versions WHERE workspace = @workspace AND version = @version;"))
				{
					verCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
					verCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, targetLong);

					await using var reader = await verCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
					if (!await reader.ReadAsync(ct).ConfigureAwait(false))
					{
						await reader.CloseAsync().ConfigureAwait(false);
						if (await WasGraphVersionPrunedAsync(connection, transaction, request.Workspace, request.Version, ct).ConfigureAwait(false))
						{
							throw new StorageException(
								StorageErrorCode.GraphVersionPruned,
								$"rollback graph version: version {request.Version} for workspace \"{request.Workspace}\" was pruned");
						}
						throw new StorageException(
							StorageErrorCode.GraphVersionNotFound,
							$"rollback graph version: version {request.Version} not found for workspace \"{request.Workspace}\"");
					}

					targetPublishedAt = PostgresRowReader.ReadUtcDateTimeOffset(reader, 0);
				}

				await using (var batch = new NpgsqlBatch(connection, transaction))
				{
					AddWorkspaceVersionCommand(
						batch,
						"""
						DELETE FROM node_search
						WHERE workspace = @workspace
							AND row_key IN (
								SELECT row_id FROM contribution_nodes
								WHERE workspace = @workspace AND valid_from_version > @target
							);
						""",
						request.Workspace,
						targetLong);

					AddWorkspaceVersionCommand(
						batch,
						"""
						DELETE FROM node_search
						WHERE workspace = @workspace
							AND row_key IN (
								SELECT -row_id FROM workspace_nodes
								WHERE workspace = @workspace AND version > @target
							);
						""",
						request.Workspace,
						targetLong);

					for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
					{
						var table = PostgresSchema.ContributionTables[i];
						AddWorkspaceVersionCommand(
							batch,
							$"DELETE FROM {table} WHERE workspace = @workspace AND valid_from_version > @target;",
							request.Workspace,
							targetLong);
					}

					AddWorkspaceVersionCommand(batch, "DELETE FROM workspace_nodes WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "DELETE FROM workspace_edges WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "DELETE FROM catalog_entries WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "DELETE FROM catalog_search WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "DELETE FROM catalog_embeddings WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);

					for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
					{
						var table = PostgresSchema.ContributionTables[i];
						AddWorkspaceVersionCommand(
							batch,
							$"UPDATE {table} SET valid_to_version = NULL WHERE workspace = @workspace AND valid_to_version >= @target;",
							request.Workspace,
							targetLong);
					}

					AddWorkspaceVersionCommand(batch, "UPDATE catalog_entries SET valid_to_version = NULL WHERE workspace = @workspace AND valid_to_version >= @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "UPDATE catalog_embeddings SET valid_to_version = NULL WHERE workspace = @workspace AND valid_to_version >= @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "DELETE FROM graph_versions WHERE workspace = @workspace AND version > @target;", request.Workspace, targetLong);
					AddWorkspaceVersionCommand(batch, "UPDATE lexical_state SET indexed_version = @target WHERE workspace = @workspace AND indexed_version > @target;", request.Workspace, targetLong);

					_ = await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
				}

				if (NodeFtsEnabled)
				{
					_ = await PostgresLexical.RebuildLexicalSnapshotAsync(
						connection,
						transaction,
						request.Workspace,
						request.Version,
						MemoryLimits,
						ct).ConfigureAwait(false);
				}

				return targetPublishedAt;
			},
			cancellationToken).ConfigureAwait(false);

		_projectionCache.InvalidateWorkspaceWhere(request.Workspace, v => v > request.Version);
		return new Snapshot(request.Workspace, request.Version, publishedAt);
	}

	public async ValueTask<PruneResult> PruneAsync(PruneRequest request, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(request.Workspace) || request.BeforeVersion == 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"prune graph versions: workspace and positive retention boundary are required");
		}

		var prunedVersions = await _database.ExecuteInTransactionAsync(
			async (connection, transaction, ct) =>
			{
				await _database.AcquireWorkspaceWriteLockAsync(connection, transaction, request.Workspace, ct).ConfigureAwait(false);

				var beforeLong = (long)request.BeforeVersion;
				await using (var checkCmd = PostgresDatabase.CreateCommand(
					connection,
					transaction,
					"SELECT 1 FROM graph_versions WHERE workspace = @workspace AND version = @beforeVersion LIMIT 1;"))
				{
					checkCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
					checkCmd.Parameters.AddWithValue("beforeVersion", NpgsqlDbType.Bigint, beforeLong);
					if (await checkCmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
					{
						throw new StorageException(
							StorageErrorCode.GraphVersionNotFound,
							$"prune graph versions: retention boundary version {request.BeforeVersion} not found for workspace \"{request.Workspace}\"");
					}
				}

				int count;
				await using (var countCmd = PostgresDatabase.CreateCommand(
					connection,
					transaction,
					"SELECT COUNT(*) FROM graph_versions WHERE workspace = @workspace AND version < @beforeVersion;"))
				{
					countCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, request.Workspace);
					countCmd.Parameters.AddWithValue("beforeVersion", NpgsqlDbType.Bigint, beforeLong);
					var scalar = await countCmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
					count = scalar is long l ? checked((int)l) : 0;
				}

				await PruneVersionsInTransactionAsync(connection, transaction, request.Workspace, request.BeforeVersion, ct).ConfigureAwait(false);
				return count;
			},
			cancellationToken).ConfigureAwait(false);

		_projectionCache.InvalidateWorkspaceWhere(request.Workspace, v => v < request.BeforeVersion);
		return new PruneResult(prunedVersions);
	}

	public async ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(
		Snapshot snapshot,
		AffectedSourcesRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();

		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0 || request.Update.Contributions.Count == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "find affected sources: snapshot and update are required");
		}

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

		var updates = request.Update.Contributions;
		var changedTargets = new HashSet<string>(updates.Count, StringComparer.Ordinal);
		var nonEmptyUpdates = new List<Contribution>(updates.Count);

		for (var i = 0; i < updates.Count; i++)
		{
			var contribution = updates[i];
			if (contribution.Facts.Nodes.Count == 0)
			{
				changedTargets.Add(contribution.SourcePath);
			}
			else
			{
				nonEmptyUpdates.Add(contribution);
			}
		}

		if (nonEmptyUpdates.Count > 0)
		{
			var pathsToCheck = new string[nonEmptyUpdates.Count];
			for (var i = 0; i < nonEmptyUpdates.Count; i++)
			{
				pathsToCheck[i] = nonEmptyUpdates[i].SourcePath;
			}

			var versionLong = (long)snapshot.Version;
			var existingSources = new HashSet<string>(nonEmptyUpdates.Count, StringComparer.Ordinal);
			var surfacesBySource = new Dictionary<string, List<ExportedSurface>>(nonEmptyUpdates.Count, StringComparer.Ordinal);

			await using (var batch = new NpgsqlBatch(connection))
			{
				var existsCmd = new NpgsqlBatchCommand(
					"""
					SELECT source_path
					FROM file_contributions
					WHERE workspace = @workspace
						AND valid_from_version <= @version
						AND (valid_to_version IS NULL OR valid_to_version >= @version)
						AND source_path = ANY(@sourcePaths);
					""");
				existsCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
				existsCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
				existsCmd.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, pathsToCheck);
				batch.BatchCommands.Add(existsCmd);

				var surfacesCmd = new NpgsqlBatchCommand(
					"""
					SELECT source_path, node_id, name
					FROM contribution_exported_surfaces
					WHERE workspace = @workspace
						AND valid_from_version <= @version
						AND (valid_to_version IS NULL OR valid_to_version >= @version)
						AND source_path = ANY(@sourcePaths)
					ORDER BY source_path COLLATE "C", node_id COLLATE "C", name COLLATE "C";
					""");
				surfacesCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
				surfacesCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
				surfacesCmd.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, pathsToCheck);
				batch.BatchCommands.Add(surfacesCmd);

				await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
				while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				{
					existingSources.Add(reader.GetString(0));
				}

				_ = await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
				while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				{
					var sourcePath = reader.GetString(0);
					if (!surfacesBySource.TryGetValue(sourcePath, out var list))
					{
						list = [];
						surfacesBySource[sourcePath] = list;
					}
					list.Add(PostgresRowReader.ReadExportedSurface(reader, 1));
				}
			}

			for (var i = 0; i < nonEmptyUpdates.Count; i++)
			{
				var contribution = nonEmptyUpdates[i];
				if (!existingSources.Contains(contribution.SourcePath))
				{
					changedTargets.Add(contribution.SourcePath);
					continue;
				}

				var existingSurfaces = surfacesBySource.TryGetValue(contribution.SourcePath, out var foundSurfaces)
					? foundSurfaces
					: [];
				if (!AreSameSurfaces(existingSurfaces, contribution.ExportedSurfaces))
				{
					changedTargets.Add(contribution.SourcePath);
				}
			}
		}

		if (changedTargets.Count == 0)
		{
			return [];
		}

		var targetsArray = new string[changedTargets.Count];
		changedTargets.CopyTo(targetsArray);

		var affected = new List<string>();
		await using (var depCmd = PostgresDatabase.CreateCommand(
			connection,
			null,
			"""
			SELECT DISTINCT source_path
			FROM contribution_dependencies
			WHERE workspace = @workspace
				AND valid_from_version <= @version
				AND (valid_to_version IS NULL OR valid_to_version >= @version)
				AND target_path = ANY(@targets);
			"""))
		{
			depCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
			depCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);
			depCmd.Parameters.AddWithValue("targets", NpgsqlDbType.Array | NpgsqlDbType.Text, targetsArray);

			await using var reader = await depCmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
			while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
			{
				var dependent = reader.GetString(0);
				if (!changedTargets.Contains(dependent))
				{
					affected.Add(dependent);
				}
			}
		}

		affected.Sort(StringComparer.Ordinal);
		return affected;
	}

	public async ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "count graph facts");

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var cmd = PostgresDatabase.CreateCommand(
			connection,
			null,
			"""
			SELECT
				(SELECT COUNT(*) FROM (
					SELECT node_id FROM contribution_nodes
					WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					UNION
					SELECT node_id FROM workspace_nodes
					WHERE workspace = @workspace AND version = @version
				) AS visible_nodes),
				(SELECT COUNT(*) FROM (
					SELECT source_id, target_id, relation FROM contribution_edges
					WHERE workspace = @workspace AND valid_from_version <= @version AND (valid_to_version IS NULL OR valid_to_version >= @version)
					UNION
					SELECT source_id, target_id, relation FROM workspace_edges
					WHERE workspace = @workspace AND version = @version
				) AS visible_edges);
			""");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, snapshot.Workspace);
		cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)snapshot.Version);

		await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
		if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
		{
			return new FactCounts(
				checked((int)reader.GetInt64(0)),
				checked((int)reader.GetInt64(1)));
		}

		return new FactCounts(0, 0);
	}

	public ValueTask<IReadOnlyList<NodeMatch>> LookupNodesAsync(
		Snapshot snapshot,
		NodeLookupRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "look up graph nodes");
		if (string.IsNullOrEmpty(request.Text) || request.Limit <= 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "look up graph nodes: search text and positive limit are required");
		}

		return new ValueTask<IReadOnlyList<NodeMatch>>(
			PostgresLexical.LookupNodesAsync(_database, snapshot, request, cancellationToken));
	}

	public ValueTask<IReadOnlyList<NodeMatch>> LookupExactNodesAsync(
		Snapshot snapshot,
		string identifier,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "look up exact graph nodes");
		if (string.IsNullOrEmpty(identifier))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "look up exact graph nodes: identifier is required");
		}

		return new ValueTask<IReadOnlyList<NodeMatch>>(
			PostgresLexical.LookupExactNodesAsync(_database, snapshot, identifier, cancellationToken));
	}

	public ValueTask<IReadOnlyList<LexicalMatch>> SearchNodesAsync(
		Snapshot snapshot,
		LexicalSearchRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "search graph nodes");
		if (request.Limit <= 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "search graph nodes: positive limit is required");
		}

		return new ValueTask<IReadOnlyList<LexicalMatch>>(
			PostgresLexical.SearchNodesAsync(_database, snapshot, request, cancellationToken));
	}

	public ValueTask<TraversalResult> TraverseAsync(
		Snapshot snapshot,
		TraversalRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "traverse graph");
		if (request.StartNodeIds.Count == 0 || request.MaxDepth < 0 || request.MaxNodes <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"traverse graph: start nodes, nonnegative depth, and positive node limit are required");
		}

		return new ValueTask<TraversalResult>(
			PostgresGraphTraversal.TraverseAsync(_database, snapshot, request, cancellationToken));
	}

	public ValueTask<Explanation> ExplainAsync(
		Snapshot snapshot,
		ExplainRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "explain graph node");
		if (string.IsNullOrEmpty(request.NodeId))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "explain graph node: node ID is required");
		}

		return new ValueTask<Explanation>(
			PostgresGraphTraversal.ExplainAsync(_database, snapshot, request, cancellationToken));
	}

	public ValueTask ExportAsync(
		Snapshot snapshot,
		ExportRequest request,
		IExportSink sink,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(sink);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "export graph");

		return new ValueTask(
			PostgresGraphTraversal.ExportAsync(_database, snapshot, request, sink, cancellationToken));
	}

	public async ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "read resolver projection page");
		if (string.IsNullOrEmpty(request.ProjectId) || string.IsNullOrEmpty(request.Language) || request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read resolver projection page: snapshot, project, language, and positive limit are required");
		}

		if (_projectionCache.TryGetProjectionPage(snapshot, request, out var cached) && cached is not null)
		{
			return cached;
		}

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		var page = await PostgresResolverProjectionReader.ReadResolverProjectionPageAsync(
			connection,
			null,
			snapshot,
			request,
			stagedPendingVersion: null,
			cancellationToken).ConfigureAwait(false);
		_projectionCache.PutProjectionPage(snapshot, request, page);
		for (var i = 0; i < page.Count; i++)
		{
			var projection = page[i];
			_projectionCache.PutTarget(
				snapshot,
				new ResolverTargetRequest(projection.ProjectId, projection.Metadata.Name, projection.SourcePath),
				new ResolverTarget(
					projection.ProjectId,
					projection.SourcePath,
					projection.Metadata,
					projection.Nodes,
					projection.UnresolvedReferences,
					projection.SymbolReferences,
					projection.ExportedSurfaces,
					projection.Diagnostics));
		}
		return page;
	}

	public async ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
		Snapshot snapshot,
		ResolverTargetRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "read resolver target");
		if (string.IsNullOrEmpty(request.ProjectId) || string.IsNullOrEmpty(request.Language) || string.IsNullOrEmpty(request.SourcePath))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read resolver target: snapshot, project, language, and source path are required");
		}

		if (_projectionCache.TryGetTarget(snapshot, request, out var cached) && cached is not null)
		{
			return (cached, true);
		}

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		var result = await PostgresResolverProjectionReader.TryReadResolverTargetAsync(
			connection,
			null,
			snapshot,
			request,
			stagedPendingVersion: null,
			cancellationToken).ConfigureAwait(false);
		if (result.Found && result.Target is not null)
		{
			_projectionCache.PutTarget(snapshot, request, result.Target);
		}
		return result;
	}

	public async ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
		Snapshot snapshot,
		ResolverPackagePageRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "read resolver package page");
		if (string.IsNullOrEmpty(request.ProjectId) ||
			string.IsNullOrEmpty(request.Language) ||
			string.IsNullOrEmpty(request.PackagePath) ||
			request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read resolver package page: snapshot, project, language, package path, and positive limit are required");
		}

		await using var connection = await _database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		var page = await PostgresResolverProjectionReader.ReadResolverPackagePageAsync(
			connection,
			null,
			snapshot,
			request,
			stagedPendingVersion: null,
			cancellationToken).ConfigureAwait(false);
		for (var i = 0; i < page.Count; i++)
		{
			var target = page[i];
			_projectionCache.PutTarget(
				snapshot,
				new ResolverTargetRequest(request.ProjectId, request.Language, target.SourcePath),
				target);
		}
		return page;
	}

	public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(Snapshot snapshot, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		return _queryExecutor.GetGraphQuerySchemaAsync(snapshot, cancellationToken);
	}

	public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(
		Snapshot snapshot,
		GraphQueryRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		return _queryExecutor.ExecuteGraphQueryAsync(snapshot, request, cancellationToken);
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0 && _ownsDatabase)
		{
			_database.Dispose();
		}
	}

	public ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0 && _ownsDatabase)
		{
			return _database.DisposeAsync();
		}

		return ValueTask.CompletedTask;
	}

	internal void OnVersionCommitted(string workspace, ulong version) =>
		_projectionCache.InvalidateWorkspace(workspace, version);

	internal static async Task PruneVersionsInTransactionAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong retainedVersion,
		CancellationToken cancellationToken)
	{
		var retainedLong = (long)retainedVersion;

		await using var batch = new NpgsqlBatch(connection, transaction);

		for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
		{
			var table = PostgresSchema.ContributionTables[i];
			AddWorkspaceVersionCommand(
				batch,
				$"UPDATE {table} SET valid_from_version = @target WHERE workspace = @workspace AND valid_from_version < @target AND (valid_to_version IS NULL OR valid_to_version >= @target);",
				workspace,
				retainedLong);
		}

		AddWorkspaceVersionCommand(
			batch,
			"""
			DELETE FROM node_search
			WHERE workspace = @workspace
				AND row_key IN (
					SELECT row_id FROM contribution_nodes
					WHERE workspace = @workspace AND valid_from_version < @target
				);
			""",
			workspace,
			retainedLong);

		AddWorkspaceVersionCommand(
			batch,
			"""
			DELETE FROM node_search
			WHERE workspace = @workspace
				AND row_key IN (
					SELECT -row_id FROM workspace_nodes
					WHERE workspace = @workspace AND version < @target
				);
			""",
			workspace,
			retainedLong);

		for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
		{
			var table = PostgresSchema.ContributionTables[i];
			AddWorkspaceVersionCommand(
				batch,
				$"DELETE FROM {table} WHERE workspace = @workspace AND valid_from_version < @target;",
				workspace,
				retainedLong);
		}

		AddWorkspaceVersionCommand(batch, "DELETE FROM workspace_nodes WHERE workspace = @workspace AND version < @target;", workspace, retainedLong);
		AddWorkspaceVersionCommand(batch, "DELETE FROM workspace_edges WHERE workspace = @workspace AND version < @target;", workspace, retainedLong);
		AddWorkspaceVersionCommand(batch, "DELETE FROM catalog_entries WHERE workspace = @workspace AND version < @target AND valid_to_version IS NOT NULL AND valid_to_version < @target;", workspace, retainedLong);

		var delCatSearch = new NpgsqlBatchCommand(
			"""
			DELETE FROM catalog_search
			WHERE workspace = @workspace
				AND NOT EXISTS (
					SELECT 1 FROM catalog_entries AS entry
					WHERE entry.workspace = catalog_search.workspace
						AND entry.version = catalog_search.version
						AND entry.node_id = catalog_search.node_id
				);
			""");
		delCatSearch.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		batch.BatchCommands.Add(delCatSearch);

		AddWorkspaceVersionCommand(batch, "DELETE FROM catalog_embeddings WHERE workspace = @workspace AND version < @target AND valid_to_version IS NOT NULL AND valid_to_version < @target;", workspace, retainedLong);
		AddWorkspaceVersionCommand(batch, "DELETE FROM graph_versions WHERE workspace = @workspace AND version < @target;", workspace, retainedLong);

		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private async Task WriteContributionsBatchedAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		IReadOnlyList<Contribution> contributions,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		var buffer = new List<Contribution>(Math.Min(contributions.Count, MemoryLimits.ContributionBatchSources));
		var bufferedRows = 0;
		var bufferedBytes = 0;

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var (rows, bytes) = PostgresGraphWriteHelper.EstimateContributionSize(contribution);
			if (buffer.Count > 0 &&
				((MemoryLimits.ContributionBatchRows > 0 && bufferedRows + rows > MemoryLimits.ContributionBatchRows) ||
				 (MemoryLimits.ContributionBatchBytes > 0 && bufferedBytes + bytes > MemoryLimits.ContributionBatchBytes)))
			{
				await PostgresGraphWriteHelper.FlushContributionBatchAsync(connection, transaction, workspace, version, buffer, timings, cancellationToken).ConfigureAwait(false);
				buffer.Clear();
				bufferedRows = 0;
				bufferedBytes = 0;
			}

			buffer.Add(contribution);
			bufferedRows += rows;
			bufferedBytes += bytes;

			if ((MemoryLimits.ContributionBatchRows > 0 && bufferedRows >= MemoryLimits.ContributionBatchRows) ||
				(MemoryLimits.ContributionBatchBytes > 0 && bufferedBytes >= MemoryLimits.ContributionBatchBytes) ||
				(MemoryLimits.ContributionBatchSources > 0 && buffer.Count >= MemoryLimits.ContributionBatchSources))
			{
				await PostgresGraphWriteHelper.FlushContributionBatchAsync(connection, transaction, workspace, version, buffer, timings, cancellationToken).ConfigureAwait(false);
				buffer.Clear();
				bufferedRows = 0;
				bufferedBytes = 0;
			}
		}

		if (buffer.Count > 0)
		{
			await PostgresGraphWriteHelper.FlushContributionBatchAsync(connection, transaction, workspace, version, buffer, timings, cancellationToken).ConfigureAwait(false);
		}
	}

	private async Task WriteWorkspaceFactsBatchedAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		Facts facts,
		Dictionary<string, TimeSpan> timings,
		CancellationToken cancellationToken)
	{
		var maxRows = MemoryLimits.WorkspaceFactBatchRows;
		var maxBytes = MemoryLimits.WorkspaceFactBatchBytes;

		if (facts.Nodes.Count > 0)
		{
			var nodeBuffer = new List<Node>(Math.Min(facts.Nodes.Count, maxRows));
			var nodeBytes = 0;
			for (var i = 0; i < facts.Nodes.Count; i++)
			{
				var node = facts.Nodes[i];
				var size = (int)Math.Min(int.MaxValue, ResolverProjectionCache.EstimateNodeBytes(node));
				if (maxBytes > 0 && size > maxBytes)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"store workspace nodes: workspace fact exceeds {maxBytes} byte limit");
				}
				if (nodeBuffer.Count > 0 &&
					((maxRows > 0 && nodeBuffer.Count >= maxRows) ||
					 (maxBytes > 0 && nodeBytes + size > maxBytes)))
				{
					await PostgresGraphWriteHelper.FlushWorkspaceNodesAsync(connection, transaction, workspace, version, nodeBuffer, timings, cancellationToken).ConfigureAwait(false);
					nodeBuffer.Clear();
					nodeBytes = 0;
				}
				nodeBuffer.Add(node);
				nodeBytes += size;
			}
			if (nodeBuffer.Count > 0)
			{
				await PostgresGraphWriteHelper.FlushWorkspaceNodesAsync(connection, transaction, workspace, version, nodeBuffer, timings, cancellationToken).ConfigureAwait(false);
			}
		}

		if (facts.Edges.Count > 0)
		{
			var edgeBuffer = new List<Edge>(Math.Min(facts.Edges.Count, maxRows));
			var edgeBytes = 0;
			for (var i = 0; i < facts.Edges.Count; i++)
			{
				var edge = facts.Edges[i];
				var size = (int)Math.Min(int.MaxValue, ResolverProjectionCache.EstimateEdgeBytes(edge) + edge.Evidence.Span.Path.Length);
				if (maxBytes > 0 && size > maxBytes)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"store workspace edges: workspace fact exceeds {maxBytes} byte limit");
				}
				if (edgeBuffer.Count > 0 &&
					((maxRows > 0 && edgeBuffer.Count >= maxRows) ||
					 (maxBytes > 0 && edgeBytes + size > maxBytes)))
				{
					await PostgresGraphWriteHelper.FlushWorkspaceEdgesAsync(connection, transaction, workspace, version, edgeBuffer, timings, cancellationToken).ConfigureAwait(false);
					edgeBuffer.Clear();
					edgeBytes = 0;
				}
				edgeBuffer.Add(edge);
				edgeBytes += size;
			}
			if (edgeBuffer.Count > 0)
			{
				await PostgresGraphWriteHelper.FlushWorkspaceEdgesAsync(connection, transaction, workspace, version, edgeBuffer, timings, cancellationToken).ConfigureAwait(false);
			}
		}
	}

	private static async Task RetainUnchangedWorkspaceFactsAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong version,
		IReadOnlyList<string> replacedOwners,
		CancellationToken cancellationToken)
	{
		if (version <= 1 || replacedOwners.Count == 0)
		{
			return;
		}

		var replacedArray = new string[replacedOwners.Count];
		for (var i = 0; i < replacedOwners.Count; i++)
		{
			replacedArray[i] = replacedOwners[i];
		}

		var versionLong = (long)version;
		var priorLong = (long)(version - 1);

		await using var batch = new NpgsqlBatch(connection, transaction);

		var edgeCmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO workspace_edges (
				workspace, version, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence, resolved_fact_owner
			)
			SELECT workspace, @version, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence, resolved_fact_owner
			FROM workspace_edges
			WHERE workspace = @workspace AND version = @priorVersion
				AND NOT (resolved_fact_owner = ANY(@replacedOwners))
			ON CONFLICT (workspace, version, source_id, target_id, relation) DO NOTHING;
			""");
		edgeCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		edgeCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		edgeCmd.Parameters.AddWithValue("priorVersion", NpgsqlDbType.Bigint, priorLong);
		edgeCmd.Parameters.AddWithValue("replacedOwners", NpgsqlDbType.Array | NpgsqlDbType.Text, replacedArray);
		batch.BatchCommands.Add(edgeCmd);

		var nodeCmd = new NpgsqlBatchCommand(
			"""
			INSERT INTO workspace_nodes (
				workspace, version, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			)
			SELECT workspace, @version, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			FROM workspace_nodes
			WHERE workspace = @workspace AND version = @priorVersion
				AND NOT (span_path = ANY(@replacedOwners))
			ON CONFLICT (workspace, version, node_id) DO NOTHING;
			""");
		nodeCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, versionLong);
		nodeCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		nodeCmd.Parameters.AddWithValue("priorVersion", NpgsqlDbType.Bigint, priorLong);
		nodeCmd.Parameters.AddWithValue("replacedOwners", NpgsqlDbType.Array | NpgsqlDbType.Text, replacedArray);
		batch.BatchCommands.Add(nodeCmd);

		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	private static async Task<ulong> AllocateNextVersionAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		CancellationToken cancellationToken)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			connection,
			transaction,
			"SELECT COALESCE(MAX(version), 0) + 1 FROM graph_versions WHERE workspace = @workspace;");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		var scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
		return scalar is long value ? (ulong)value : 1UL;
	}

	private static async Task<bool> WasGraphVersionPrunedAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		string workspace,
		ulong version,
		CancellationToken cancellationToken)
	{
		await using var cmd = PostgresDatabase.CreateCommand(
			connection,
			transaction,
			"SELECT MIN(version) FROM graph_versions WHERE workspace = @workspace;");
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		var scalar = await cmd.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
		if (scalar is null || scalar is DBNull)
		{
			return false;
		}
		var earliest = (ulong)(long)scalar;
		return version > 0 && version < earliest;
	}

	private static bool AreSameSurfaces(List<ExportedSurface> existing, IReadOnlyList<ExportedSurface> incoming)
	{
		if (existing.Count != incoming.Count)
		{
			return false;
		}
		var sortedIncoming = new List<ExportedSurface>(incoming);
		sortedIncoming.Sort(static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.NodeId, right.NodeId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Name, right.Name);
		});
		for (var i = 0; i < existing.Count; i++)
		{
			if (!string.Equals(existing[i].NodeId, sortedIncoming[i].NodeId, StringComparison.Ordinal) ||
				!string.Equals(existing[i].Name, sortedIncoming[i].Name, StringComparison.Ordinal))
			{
				return false;
			}
		}
		return true;
	}

	private static void AddWorkspaceVersionCommand(NpgsqlBatch batch, string sql, string workspace, long targetVersion)
	{
		var cmd = new NpgsqlBatchCommand(sql);
		cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, workspace);
		cmd.Parameters.AddWithValue("target", NpgsqlDbType.Bigint, targetVersion);
		batch.BatchCommands.Add(cmd);
	}

	private static void ValidateSnapshot(Snapshot snapshot, string operation)
	{
		if (string.IsNullOrEmpty(snapshot.Workspace) || snapshot.Version == 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"{operation}: snapshot is required");
		}
	}

	private void ThrowIfDisposed() =>
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
}
