using System.Diagnostics;
using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Lexical;
using AgentWayfinder.Storage.Sqlite.Querying;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Graph;

public sealed class SqliteContributionSessionStore : IGraphStore
{
	private readonly sqlite3 _writeDb;
	private readonly sqlite3 _readDb;
	private readonly bool _sharedConnection;
	private readonly SemaphoreSlim _writeLock = new(1, 1);
	private readonly Lock _readLock = new();
	private readonly Func<DateTimeOffset> _now;
	private readonly ResolverProjectionCache _projectionCache;
	private int _disposed;

	public SqliteContributionSessionStore(string path, SqliteStoreOptions? options = null)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "open SQLite database: path is required");
		}

		options ??= new SqliteStoreOptions();
		if (options.MaxDatabaseBytes <= 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "open SQLite database: maximum database bytes must be positive");
		}
		if (options.MaxResolverProjectionCacheBytes <= 0)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "open SQLite database: maximum resolver projection cache bytes must be positive");
		}

		_now = options.Now ?? (() => DateTimeOffset.UtcNow);
		MaxDatabaseBytes = options.MaxDatabaseBytes;
		MemoryLimits = options.EffectiveMemoryLimits;
		NodeFtsEnabled = !options.DisableNodeFts;
		_projectionCache = new ResolverProjectionCache(options.MaxResolverProjectionCacheBytes);

		var isMemory = string.Equals(path, ":memory:", StringComparison.Ordinal);
		if (!isMemory)
		{
			var directory = Path.GetDirectoryName(Path.GetFullPath(path));
			if (!string.IsNullOrEmpty(directory))
			{
				Directory.CreateDirectory(directory);
			}
		}

		var flags = raw.SQLITE_OPEN_READWRITE | raw.SQLITE_OPEN_CREATE | raw.SQLITE_OPEN_FULLMUTEX;
		_writeDb = SqliteNative.Open(path, flags);
		try
		{
			SqliteSchema.ApplyPragmas(_writeDb, configureAutoVacuum: true);
			SqliteSchema.Migrate(_writeDb, _now());

			var vecLoadedWrite = SqliteNative.TryLoadSqliteVec(_writeDb);
			VariableLimit = Math.Max(64, raw.sqlite3_limit(_writeDb, raw.SQLITE_LIMIT_VARIABLE_NUMBER, -1));

			if (isMemory)
			{
				_readDb = _writeDb;
				_sharedConnection = true;
				SupportsVectorSearch = vecLoadedWrite;
			}
			else
			{
				_readDb = SqliteNative.Open(path, flags);
				SqliteSchema.ApplyPragmas(_readDb, configureAutoVacuum: false, cacheSizeKiB: 4_096);
				var vecLoadedRead = SqliteNative.TryLoadSqliteVec(_readDb);
				_sharedConnection = false;
				SupportsVectorSearch = vecLoadedWrite && vecLoadedRead;
			}
		}
		catch
		{
			if (!_sharedConnection && _readDb is not null && !ReferenceEquals(_readDb, _writeDb))
			{
				_readDb.Dispose();
			}
			_writeDb.Dispose();
			throw;
		}
	}

	public static SqliteContributionSessionStore Open(string path, SqliteStoreOptions? options = null) =>
		new(path, options);

	public StoreMemoryLimits MemoryLimits { get; }

	public bool NodeFtsEnabled { get; }

	public bool SupportsVectorSearch { get; }

	internal long MaxDatabaseBytes { get; }

	internal int VariableLimit { get; }

	internal ResolverProjectionCache ProjectionCache => _projectionCache;

	internal DateTimeOffset UtcNow() => _now().ToUniversalTime();

	internal void ReleaseWriteLock() => _writeLock.Release();

	internal string QueryPragmaText(string pragma)
	{
		ThrowIfDisposed();
		_writeLock.Wait();
		try
		{
			ThrowIfDisposed();
			return SqliteNative.QueryText(_writeDb, $"PRAGMA {pragma};");
		}
		finally
		{
			_writeLock.Release();
		}
	}

	internal long QueryPragmaInt64(string pragma)
	{
		ThrowIfDisposed();
		_writeLock.Wait();
		try
		{
			ThrowIfDisposed();
			return SqliteNative.QueryInt64(_writeDb, $"PRAGMA {pragma};");
		}
		finally
		{
			_writeLock.Release();
		}
	}

	internal string QueryVecVersion()
	{
		using var readScope = EnterReadLock();
		return SqliteNative.QueryText(_readDb, "SELECT vec_version();");
	}

	internal T WithWriteConnection<T>(Func<sqlite3, T> action)
	{
		ThrowIfDisposed();
		_writeLock.Wait();
		try
		{
			ThrowIfDisposed();
			return action(_writeDb);
		}
		finally
		{
			_writeLock.Release();
		}
	}

	internal async ValueTask<T> WithWriteConnectionAsync<T>(Func<sqlite3, T> action, CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ThrowIfDisposed();
			return action(_writeDb);
		}
		finally
		{
			_writeLock.Release();
		}
	}

	internal T WithReadConnection<T>(Func<sqlite3, T> action)
	{
		using var readScope = EnterReadLock();
		return action(_readDb);
	}

	public async ValueTask<IContributionSession> BeginContributionSessionAsync(
		string workspace,
		CancellationToken cancellationToken)
	{
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "begin contribution session: workspace is required");
		}

		await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ThrowIfDisposed();
			var beganTimestamp = Stopwatch.GetTimestamp();
			SqliteNative.Exec(_writeDb, "BEGIN IMMEDIATE;");
			try
			{
				var pendingVersion = AllocateNextVersion(_writeDb, workspace);
				SqliteNative.Exec(
					_writeDb,
					"""
					CREATE TEMP TABLE IF NOT EXISTS contribution_session_sources (
						workspace TEXT NOT NULL,
						pending_version INTEGER NOT NULL,
						source_path TEXT NOT NULL,
						contribution_written INTEGER NOT NULL DEFAULT 0,
						PRIMARY KEY (workspace, pending_version, source_path)
					);
					""");

				return new SqliteContributionSession(
					this,
					_writeDb,
					workspace,
					pendingVersion,
					beganTimestamp,
					MemoryLimits);
			}
			catch
			{
				try
				{
					SqliteNative.Exec(_writeDb, "ROLLBACK;");
				}
				catch
				{
					// Ignore rollback failure while surfacing root error.
				}
				throw;
			}
		}
		catch
		{
			_writeLock.Release();
			throw;
		}
	}

	public ValueTask<Snapshot> OpenSnapshotAsync(OpenSnapshotRequest request, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		if (string.IsNullOrEmpty(request.Workspace))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "open graph snapshot: workspace is required");
		}

		using (EnterReadLock())
		{
			var sql = request.Version.HasValue
				? "SELECT version, published_at FROM graph_versions WHERE workspace = ?1 AND version = ?2;"
				: "SELECT version, published_at FROM graph_versions WHERE workspace = ?1 ORDER BY version DESC LIMIT 1;";

			using var stmt = SqliteNative.Prepare(_readDb, sql);
			SqliteNative.BindText(_readDb, stmt, 1, request.Workspace);
			if (request.Version.HasValue)
			{
				SqliteNative.BindInt64(_readDb, stmt, 2, (long)request.Version.Value);
			}

			if (!SqliteNative.StepRow(_readDb, stmt))
			{
				if (request.Version.HasValue)
				{
					if (WasGraphVersionPruned(_readDb, request.Workspace, request.Version.Value))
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

			var version = (ulong)SqliteNative.GetInt64(stmt, 0);
			var publishedText = SqliteNative.GetText(stmt, 1);
			var publishedAt = DateTimeOffset.Parse(publishedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
			return ValueTask.FromResult(new Snapshot(request.Workspace, version, publishedAt));
		}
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

		await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ThrowIfDisposed();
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

			SqliteNative.Exec(_writeDb, "BEGIN IMMEDIATE;");
			try
			{
				version = AllocateNextVersion(_writeDb, request.Workspace);
				publishedAt = UtcNow();
				var publishedText = publishedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

				using (var wsStmt = SqliteNative.Prepare(_writeDb, "INSERT OR IGNORE INTO workspaces (workspace, created_at) VALUES (?1, ?2);"))
				{
					SqliteNative.BindText(_writeDb, wsStmt, 1, request.Workspace);
					SqliteNative.BindText(_writeDb, wsStmt, 2, publishedText);
					SqliteNative.StepDone(_writeDb, wsStmt);
				}

				using (var verStmt = SqliteNative.Prepare(_writeDb, "INSERT INTO graph_versions (workspace, version, published_at) VALUES (?1, ?2, ?3);"))
				{
					SqliteNative.BindText(_writeDb, verStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, verStmt, 2, (long)version);
					SqliteNative.BindText(_writeDb, verStmt, 3, publishedText);
					SqliteNative.StepDone(_writeDb, verStmt);
				}

				RetainUnchangedWorkspaceFacts(_writeDb, request.Workspace, version, request.ReplacedWorkspaceFactOwners, VariableLimit);

				using (var statements = new SqliteWriteStatements(_writeDb))
				{
					WriteWorkspaceFactsBatched(statements, request.Workspace, version, request.WorkspaceFacts, timings);
					WriteContributionsBatched(statements, request.Workspace, version, contributions, timings);
				}

				if (version > SqliteSchema.RetainedGraphVersions)
				{
					PruneVersionsInTransaction(_writeDb, request.Workspace, version - SqliteSchema.RetainedGraphVersions + 1);
				}

				if (NodeFtsEnabled)
				{
					_ = SqliteLexical.RebuildLexicalSnapshot(_writeDb, request.Workspace, version, MemoryLimits);
				}

				SqliteSchema.EnsureDatabaseBudget(_writeDb, MaxDatabaseBytes);

				request.Measurement?.Invoke(new PublishMeasurement(
					PublishMeasurementNames.StorageWrite,
					Stopwatch.GetElapsedTime(writeStarted)));

				var commitStarted = Stopwatch.GetTimestamp();
				SqliteNative.Exec(_writeDb, "COMMIT;");
				request.Measurement?.Invoke(new PublishMeasurement(
					PublishMeasurementNames.Commit,
					Stopwatch.GetElapsedTime(commitStarted)));
			}
			catch
			{
				try
				{
					SqliteNative.Exec(_writeDb, "ROLLBACK;");
				}
				catch
				{
					// Ignore rollback failure while surfacing root error.
				}
				throw;
			}

			SqliteWriteStatements.ReportWriteMeasurements(request.StorageWriteMeasurement, timings);
			OnVersionCommitted(request.Workspace, version);
			return new Snapshot(request.Workspace, version, publishedAt);
		}
		finally
		{
			_writeLock.Release();
		}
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

		await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ThrowIfDisposed();
			var targetLong = (long)request.Version;
			DateTimeOffset publishedAt;

			SqliteNative.Exec(_writeDb, "BEGIN IMMEDIATE;");
			try
			{
				using (var verStmt = SqliteNative.Prepare(
					_writeDb,
					"SELECT published_at FROM graph_versions WHERE workspace = ?1 AND version = ?2;"))
				{
					SqliteNative.BindText(_writeDb, verStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, verStmt, 2, targetLong);
					if (!SqliteNative.StepRow(_writeDb, verStmt))
					{
						if (WasGraphVersionPruned(_writeDb, request.Workspace, request.Version))
						{
							throw new StorageException(
								StorageErrorCode.GraphVersionPruned,
								$"rollback graph version: version {request.Version} for workspace \"{request.Workspace}\" was pruned");
						}
						throw new StorageException(
							StorageErrorCode.GraphVersionNotFound,
							$"rollback graph version: version {request.Version} not found for workspace \"{request.Workspace}\"");
					}
					var publishedText = SqliteNative.GetText(verStmt, 0);
					publishedAt = DateTimeOffset.Parse(publishedText, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
				}

				using (var delLexContrib = SqliteNative.Prepare(
					_writeDb,
					"DELETE FROM node_search WHERE rowid IN (SELECT rowid FROM contribution_nodes WHERE workspace = ?1 AND valid_from_version > ?2);"))
				{
					SqliteNative.BindText(_writeDb, delLexContrib, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delLexContrib, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delLexContrib);
				}

				using (var delLexWs = SqliteNative.Prepare(
					_writeDb,
					"DELETE FROM node_search WHERE rowid IN (SELECT -rowid FROM workspace_nodes WHERE workspace = ?1 AND version > ?2);"))
				{
					SqliteNative.BindText(_writeDb, delLexWs, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delLexWs, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delLexWs);
				}

				for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
				{
					var table = SqliteSchema.ContributionTables[i];
					using var delStmt = SqliteNative.Prepare(
						_writeDb,
						$"DELETE FROM {table} WHERE workspace = ?1 AND valid_from_version > ?2;");
					SqliteNative.BindText(_writeDb, delStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delStmt, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delStmt);
				}

				using (var delWsNodes = SqliteNative.Prepare(_writeDb, "DELETE FROM workspace_nodes WHERE workspace = ?1 AND version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, delWsNodes, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delWsNodes, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delWsNodes);
				}

				using (var delWsEdges = SqliteNative.Prepare(_writeDb, "DELETE FROM workspace_edges WHERE workspace = ?1 AND version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, delWsEdges, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delWsEdges, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delWsEdges);
				}

				using (var delCatEntries = SqliteNative.Prepare(_writeDb, "DELETE FROM catalog_entries WHERE workspace = ?1 AND version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, delCatEntries, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delCatEntries, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delCatEntries);
				}

				using (var delCatSearch = SqliteNative.Prepare(_writeDb, "DELETE FROM catalog_search WHERE workspace = ?1 AND version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, delCatSearch, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delCatSearch, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delCatSearch);
				}

				DeleteCatalogEmbeddingsByVersion(_writeDb, request.Workspace, ">", targetLong);

				for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
				{
					var table = SqliteSchema.ContributionTables[i];
					using var reopenStmt = SqliteNative.Prepare(
						_writeDb,
						$"UPDATE {table} SET valid_to_version = NULL WHERE workspace = ?1 AND valid_to_version >= ?2;");
					SqliteNative.BindText(_writeDb, reopenStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, reopenStmt, 2, targetLong);
					SqliteNative.StepDone(_writeDb, reopenStmt);
				}

				using (var reopenCatEntries = SqliteNative.Prepare(
					_writeDb,
					"UPDATE catalog_entries SET valid_to_version = NULL WHERE workspace = ?1 AND valid_to_version >= ?2;"))
				{
					SqliteNative.BindText(_writeDb, reopenCatEntries, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, reopenCatEntries, 2, targetLong);
					SqliteNative.StepDone(_writeDb, reopenCatEntries);
				}

				using (var reopenCatEmb = SqliteNative.Prepare(
					_writeDb,
					"UPDATE catalog_embeddings SET valid_to_version = NULL WHERE workspace = ?1 AND valid_to_version >= ?2;"))
				{
					SqliteNative.BindText(_writeDb, reopenCatEmb, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, reopenCatEmb, 2, targetLong);
					SqliteNative.StepDone(_writeDb, reopenCatEmb);
				}

				using (var delVersions = SqliteNative.Prepare(_writeDb, "DELETE FROM graph_versions WHERE workspace = ?1 AND version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, delVersions, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, delVersions, 2, targetLong);
					SqliteNative.StepDone(_writeDb, delVersions);
				}

				using (var lexState = SqliteNative.Prepare(
					_writeDb,
					"UPDATE lexical_state SET indexed_version = ?2 WHERE workspace = ?1 AND indexed_version > ?2;"))
				{
					SqliteNative.BindText(_writeDb, lexState, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, lexState, 2, targetLong);
					SqliteNative.StepDone(_writeDb, lexState);
				}

				SqliteNative.Exec(_writeDb, "COMMIT;");
			}
			catch
			{
				try
				{
					SqliteNative.Exec(_writeDb, "ROLLBACK;");
				}
				catch
				{
					// Ignore rollback failure while surfacing root error.
				}
				throw;
			}

			_projectionCache.InvalidateWorkspaceWhere(request.Workspace, v => v > request.Version);
			return new Snapshot(request.Workspace, request.Version, publishedAt);
		}
		finally
		{
			_writeLock.Release();
		}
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

		await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ThrowIfDisposed();
			int prunedVersions;

			SqliteNative.Exec(_writeDb, "BEGIN IMMEDIATE;");
			try
			{
				using (var checkStmt = SqliteNative.Prepare(
					_writeDb,
					"SELECT version FROM graph_versions WHERE workspace = ?1 AND version = ?2;"))
				{
					SqliteNative.BindText(_writeDb, checkStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, checkStmt, 2, (long)request.BeforeVersion);
					if (!SqliteNative.StepRow(_writeDb, checkStmt))
					{
						throw new StorageException(
							StorageErrorCode.GraphVersionNotFound,
							$"prune graph versions: retention boundary version {request.BeforeVersion} not found for workspace \"{request.Workspace}\"");
					}
				}

				using (var countStmt = SqliteNative.Prepare(
					_writeDb,
					"SELECT COUNT(*) FROM graph_versions WHERE workspace = ?1 AND version < ?2;"))
				{
					SqliteNative.BindText(_writeDb, countStmt, 1, request.Workspace);
					SqliteNative.BindInt64(_writeDb, countStmt, 2, (long)request.BeforeVersion);
					prunedVersions = SqliteNative.StepRow(_writeDb, countStmt) ? SqliteNative.GetInt(countStmt, 0) : 0;
				}

				PruneVersionsInTransaction(_writeDb, request.Workspace, request.BeforeVersion);
				SqliteNative.Exec(_writeDb, "COMMIT;");
			}
			catch
			{
				try
				{
					SqliteNative.Exec(_writeDb, "ROLLBACK;");
				}
				catch
				{
					// Ignore rollback failure while surfacing root error.
				}
				throw;
			}

			_projectionCache.InvalidateWorkspaceWhere(request.Workspace, v => v < request.BeforeVersion);
			return new PruneResult(prunedVersions);
		}
		finally
		{
			_writeLock.Release();
		}
	}

	public ValueTask<IReadOnlyList<string>> FindAffectedSourcesAsync(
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

		using (EnterReadLock())
		{
			var updates = request.Update.Contributions;
			var changedTargets = new HashSet<string>(updates.Count, StringComparer.Ordinal);
			for (var i = 0; i < updates.Count; i++)
			{
				var contribution = updates[i];
				if (contribution.Facts.Nodes.Count == 0)
				{
					changedTargets.Add(contribution.SourcePath);
					continue;
				}
				var (existingSurfaces, found) = ReadExportedSurfaces(_readDb, snapshot, contribution.SourcePath);
				if (!found || !AreSameSurfaces(existingSurfaces, contribution.ExportedSurfaces))
				{
					changedTargets.Add(contribution.SourcePath);
				}
			}

			if (changedTargets.Count == 0)
			{
				return ValueTask.FromResult<IReadOnlyList<string>>([]);
			}

			var sortedTargets = new List<string>(changedTargets);
			sortedTargets.Sort(StringComparer.Ordinal);

			var affected = new HashSet<string>(StringComparer.Ordinal);
			var maxPaths = Math.Max(1, VariableLimit - 3);
			for (var start = 0; start < sortedTargets.Count; start += maxPaths)
			{
				var count = Math.Min(maxPaths, sortedTargets.Count - start);
				var sqlBuilder = new StringBuilder(256 + (count * 2));
				sqlBuilder.Append("SELECT DISTINCT source_path FROM contribution_dependencies WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?) AND target_path IN (");
				SqliteRowReader.AppendPlaceholders(sqlBuilder, count);
				sqlBuilder.Append(") ORDER BY source_path;");

				using var stmt = SqliteNative.Prepare(_readDb, sqlBuilder.ToString());
				SqliteNative.BindText(_readDb, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(_readDb, stmt, 2, (long)snapshot.Version);
				SqliteNative.BindInt64(_readDb, stmt, 3, (long)snapshot.Version);
				for (var i = 0; i < count; i++)
				{
					SqliteNative.BindText(_readDb, stmt, 4 + i, sortedTargets[start + i]);
				}

				while (SqliteNative.StepRow(_readDb, stmt))
				{
					var dependent = SqliteNative.GetText(stmt, 0);
					if (!changedTargets.Contains(dependent))
					{
						affected.Add(dependent);
					}
				}
			}

			var result = new List<string>(affected);
			result.Sort(StringComparer.Ordinal);
			return ValueTask.FromResult<IReadOnlyList<string>>(result);
		}
	}

	public ValueTask<FactCounts> GetFactCountsAsync(Snapshot snapshot, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ThrowIfDisposed();
		ValidateSnapshot(snapshot, "count graph facts");

		using (EnterReadLock())
		{
			int nodes;
			using (var stmt = SqliteNative.Prepare(
				_readDb,
				"""
				SELECT COUNT(*) FROM (
					SELECT node_id FROM contribution_nodes
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					UNION
					SELECT node_id FROM workspace_nodes
					WHERE workspace = ?1 AND version = ?2
				);
				"""))
			{
				SqliteNative.BindText(_readDb, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(_readDb, stmt, 2, (long)snapshot.Version);
				nodes = SqliteNative.StepRow(_readDb, stmt) ? SqliteNative.GetInt(stmt, 0) : 0;
			}

			int edges;
			using (var stmt = SqliteNative.Prepare(
				_readDb,
				"""
				SELECT COUNT(*) FROM (
					SELECT source_id, target_id, relation FROM contribution_edges
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
					UNION
					SELECT source_id, target_id, relation FROM workspace_edges
					WHERE workspace = ?1 AND version = ?2
				);
				"""))
			{
				SqliteNative.BindText(_readDb, stmt, 1, snapshot.Workspace);
				SqliteNative.BindInt64(_readDb, stmt, 2, (long)snapshot.Version);
				edges = SqliteNative.StepRow(_readDb, stmt) ? SqliteNative.GetInt(stmt, 0) : 0;
			}

			return ValueTask.FromResult(new FactCounts(nodes, edges));
		}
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

		using (EnterReadLock())
		{
			const string sql = """
				WITH raw_nodes AS (
					SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
					FROM contribution_nodes
					WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
						AND (node_id = ?3 OR qualified_name = ?3 OR (kind = 'file' AND span_path = ?3))
					UNION ALL
					SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
					FROM workspace_nodes
					WHERE workspace = ?1 AND version = ?2
						AND (node_id = ?3 OR qualified_name = ?3 OR (kind = 'file' AND span_path = ?3))
				), ranked_nodes AS (
					SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
					FROM raw_nodes
				)
				SELECT 0.0, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM ranked_nodes
				WHERE rn = 1
				ORDER BY qualified_name, label, node_id;
				""";

			using var stmt = SqliteNative.Prepare(_readDb, sql);
			SqliteNative.BindText(_readDb, stmt, 1, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, 2, (long)snapshot.Version);
			SqliteNative.BindText(_readDb, stmt, 3, identifier);

			var matches = new List<NodeMatch>();
			while (SqliteNative.StepRow(_readDb, stmt))
			{
				matches.Add(new NodeMatch(SqliteRowReader.ReadNode(stmt, 1), SqliteNative.GetDouble(stmt, 0)));
			}
			return ValueTask.FromResult<IReadOnlyList<NodeMatch>>(matches);
		}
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

		using (EnterReadLock())
		{
			var term = request.Text;
			var folded = term.ToLowerInvariant();

			var hasProjectScope = request.ProjectIds.Count > 0;
			HashSet<string>? scopedNodeIds = hasProjectScope
				? ReadScopedNodeIds(_readDb, snapshot, request.ProjectIds)
				: null;
			if (scopedNodeIds is not null && scopedNodeIds.Count == 0)
			{
				return ValueTask.FromResult<IReadOnlyList<NodeMatch>>([]);
			}

			var kindFilter = string.Empty;
			if (request.Kinds.Count > 0)
			{
				var kb = new StringBuilder(" AND kind IN (");
				SqliteRowReader.AppendPlaceholders(kb, request.Kinds.Count);
				kb.Append(')');
				kindFilter = kb.ToString();
			}

			const string matchPredicate = """
				(
					node_id = ?
					OR qualified_name = ?
					OR LOWER(label) = ?
					OR SUBSTR(LOWER(label), 1, LENGTH(?)) = ?
					OR SUBSTR(LOWER(qualified_name), 1, LENGTH(?)) = ?
					OR LOWER(label) GLOB '*[^a-z0-9]' || ? || '*'
					OR LOWER(qualified_name) GLOB '*[^a-z0-9]' || ? || '*'
					OR INSTR(LOWER(span_path), ?) > 0
					OR INSTR(LOWER(node_id), ?) > 0
					OR INSTR(LOWER(qualified_name), ?) > 0
					OR INSTR(LOWER(label), ?) > 0
				)
				""";

			var sql = $"""
				WITH raw_nodes AS (
					SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
					FROM contribution_nodes
					WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
						AND {matchPredicate}{kindFilter}
					UNION ALL
					SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
					FROM workspace_nodes
					WHERE workspace = ? AND version = ?
						AND {matchPredicate}{kindFilter}
				),
				ranked_nodes AS (
					SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, span_path DESC) AS rn
					FROM raw_nodes
				),
				matched AS (
					SELECT
						CASE
							WHEN node_id = ? THEN 0
							WHEN qualified_name = ? THEN 1
							WHEN LOWER(label) = ? THEN 2
							WHEN SUBSTR(LOWER(label), 1, LENGTH(?)) = ? OR SUBSTR(LOWER(qualified_name), 1, LENGTH(?)) = ? OR LOWER(label) GLOB '*[^a-z0-9]' || ? || '*' OR LOWER(qualified_name) GLOB '*[^a-z0-9]' || ? || '*' THEN 3
							WHEN INSTR(LOWER(span_path), ?) > 0 THEN 4
							ELSE 5
						END AS match_rank,
						node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
					FROM ranked_nodes
					WHERE rn = 1
				)
				SELECT match_rank, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
				FROM matched
				ORDER BY match_rank, qualified_name, label, node_id
				{(scopedNodeIds is null ? "LIMIT ?" : string.Empty)};
				""";

			using var stmt = SqliteNative.Prepare(_readDb, sql);
			var p = 1;
			SqliteNative.BindText(_readDb, stmt, p++, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			BindMatchPredicate(_readDb, stmt, ref p, term, folded);
			for (var i = 0; i < request.Kinds.Count; i++)
			{
				SqliteNative.BindText(_readDb, stmt, p++, request.Kinds[i]);
			}

			SqliteNative.BindText(_readDb, stmt, p++, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			BindMatchPredicate(_readDb, stmt, ref p, term, folded);
			for (var i = 0; i < request.Kinds.Count; i++)
			{
				SqliteNative.BindText(_readDb, stmt, p++, request.Kinds[i]);
			}

			// CASE rank bindings (10 params)
			SqliteNative.BindText(_readDb, stmt, p++, term);
			SqliteNative.BindText(_readDb, stmt, p++, term);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);
			SqliteNative.BindText(_readDb, stmt, p++, folded);

			if (scopedNodeIds is null)
			{
				SqliteNative.BindInt(_readDb, stmt, p, request.Limit);
			}

			var matches = new List<NodeMatch>();
			while (SqliteNative.StepRow(_readDb, stmt))
			{
				var node = SqliteRowReader.ReadNode(stmt, 1);
				if (scopedNodeIds is not null && !scopedNodeIds.Contains(node.Id))
				{
					continue;
				}
				matches.Add(new NodeMatch(node, SqliteNative.GetDouble(stmt, 0)));
				if (matches.Count >= request.Limit)
				{
					break;
				}
			}
			return ValueTask.FromResult<IReadOnlyList<NodeMatch>>(matches);
		}
	}

	private static void BindMatchPredicate(sqlite3 db, sqlite3_stmt stmt, ref int p, string term, string folded)
	{
		SqliteNative.BindText(db, stmt, p++, term);
		SqliteNative.BindText(db, stmt, p++, term);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
		SqliteNative.BindText(db, stmt, p++, folded);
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

		var matchExpression = SqliteLexical.BuildMatchExpression(request);
		if (string.IsNullOrEmpty(matchExpression))
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "search graph nodes: search text, phrase, or token group is required");
		}

		return ValueTask.FromResult(ExecuteRead(() =>
		{
			HashSet<string>? scopedNodeIds = null;
			if (request.ProjectIds.Count > 0)
			{
				scopedNodeIds = ReadScopedNodeIds(_readDb, snapshot, request.ProjectIds);
				if (scopedNodeIds.Count == 0)
				{
					return (IReadOnlyList<LexicalMatch>)[];
				}
			}

			var extraFilters = new StringBuilder();
			if (request.Kinds.Count > 0)
			{
				extraFilters.Append(" AND visible_nodes.kind IN (");
				SqliteRowReader.AppendPlaceholders(extraFilters, request.Kinds.Count);
				extraFilters.Append(')');
			}
			if (!string.IsNullOrEmpty(request.SourcePath))
			{
				extraFilters.Append(" AND visible_nodes.span_path = ?");
			}

			var sql = $"""
				WITH visible_nodes AS (
					SELECT rowid AS lexical_rowid, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
					FROM contribution_nodes
					WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
					UNION ALL
					SELECT -rowid AS lexical_rowid, node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
					FROM workspace_nodes
					WHERE workspace = ? AND version = ?
				)
				SELECT -bm25(node_search, 10, 6, 3, 1, 5),
					visible_nodes.node_id, visible_nodes.kind, visible_nodes.label, visible_nodes.qualified_name,
					visible_nodes.span_path, visible_nodes.start_line, visible_nodes.start_column, visible_nodes.end_line, visible_nodes.end_column,
					visible_nodes.file_hash, visible_nodes.extractor, visible_nodes.provenance, visible_nodes.confidence
				FROM node_search
				JOIN visible_nodes ON visible_nodes.lexical_rowid = node_search.rowid
				WHERE node_search MATCH ?
					AND EXISTS (SELECT 1 FROM graph_versions WHERE workspace = ? AND version = ?){extraFilters}
				ORDER BY CASE WHEN replace(replace(replace(lower(visible_nodes.label), '_', ''), '-', ''), ' ', '') = replace(replace(replace(lower(?), '_', ''), '-', ''), ' ', '') THEN 0 ELSE 1 END,
					bm25(node_search, 10, 6, 3, 1, 5), visible_nodes.qualified_name, visible_nodes.node_id
				{(scopedNodeIds is null ? "LIMIT ?" : string.Empty)};
				""";

			using var stmt = SqliteNative.Prepare(_readDb, sql);
			var p = 1;
			SqliteNative.BindText(_readDb, stmt, p++, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			SqliteNative.BindText(_readDb, stmt, p++, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);
			SqliteNative.BindText(_readDb, stmt, p++, matchExpression);
			SqliteNative.BindText(_readDb, stmt, p++, snapshot.Workspace);
			SqliteNative.BindInt64(_readDb, stmt, p++, (long)snapshot.Version);

			for (var i = 0; i < request.Kinds.Count; i++)
			{
				SqliteNative.BindText(_readDb, stmt, p++, request.Kinds[i]);
			}
			if (!string.IsNullOrEmpty(request.SourcePath))
			{
				SqliteNative.BindText(_readDb, stmt, p++, request.SourcePath);
			}

			SqliteNative.BindText(_readDb, stmt, p++, request.Text);
			if (scopedNodeIds is null)
			{
				SqliteNative.BindInt(_readDb, stmt, p, request.Limit);
			}

			var matches = new List<LexicalMatch>();
			var seenNodeIds = new HashSet<string>(StringComparer.Ordinal);
			while (SqliteNative.StepRow(_readDb, stmt))
			{
				var score = SqliteNative.GetDouble(stmt, 0);
				var node = SqliteRowReader.ReadNode(stmt, 1);
				if (scopedNodeIds is not null && !scopedNodeIds.Contains(node.Id))
				{
					continue;
				}
				if (!seenNodeIds.Add(node.Id))
				{
					continue;
				}
				var tokens = SqliteLexical.BuildIdentifierTokens($"{node.Id} {node.Label} {node.QualifiedName} {node.Evidence.Span.Path} {node.Kind}");
				var matchedFields = SqliteLexical.GetMatchedFields(request, node, tokens);
				matches.Add(new LexicalMatch(node, score, matchedFields));
				if (matches.Count >= request.Limit)
				{
					break;
				}
			}
			return (IReadOnlyList<LexicalMatch>)matches;
		}));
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

		using (EnterReadLock())
		{
			var scopedNodeIds = request.ProjectIds.Count > 0
				? ReadScopedNodeIds(_readDb, snapshot, request.ProjectIds)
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

			for (var i = 0; i < startIds.Count; i++)
			{
				var nodeId = startIds[i];
				if (selectedNodes.ContainsKey(nodeId))
				{
					continue;
				}
				if (!TryReadNode(_readDb, snapshot, nodeId, out var node))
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
					return ValueTask.FromResult(new TraversalResult(
						new Facts(SortedNodes(selectedNodes), []),
						[TruncationReason.NodeLimit]));
				}
				selectedNodes[nodeId] = node;
				frontier.Add(nodeId);
			}

			var selectedEdges = new Dictionary<EdgeKey, Edge>();
			var truncationReasons = new List<string>(2);
			Node? scopeBoundary = null;

			for (var depth = 0; depth < request.MaxDepth && frontier.Count > 0; depth++)
			{
				var nextFrontier = new HashSet<string>(StringComparer.Ordinal);
				for (var i = 0; i < frontier.Count; i++)
				{
					var nodeId = frontier[i];
					var edges = ReadIncidentEdges(_readDb, snapshot, nodeId);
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
						if (!TryReadNode(_readDb, snapshot, neighborId, out var neighbor))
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
				for (var i = 0; i < frontier.Count; i++)
				{
					var nodeId = frontier[i];
					var edges = ReadIncidentEdges(_readDb, snapshot, nodeId);
					if (HasTraversableUnselectedNeighbor(edges, nodeId, request.Direction, relations, selectedNodes))
					{
						AddUnique(truncationReasons, TruncationReason.DepthLimit);
						break;
					}
				}
			}

			return ValueTask.FromResult(new TraversalResult(
				new Facts(SortedNodes(selectedNodes), SortedEdges(selectedEdges)),
				truncationReasons,
				scopeBoundary));
		}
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

		using (EnterReadLock())
		{
			if (!TryReadNode(_readDb, snapshot, request.NodeId, out var node))
			{
				throw new StorageException(StorageErrorCode.InvalidRequest, $"explain graph node: node \"{request.NodeId}\" not found");
			}

			var supportingNodes = new Dictionary<string, Node>(StringComparer.Ordinal) { [node.Id] = node };
			var supportingEdges = new Dictionary<EdgeKey, Edge>();
			var incident = ReadIncidentEdges(_readDb, snapshot, node.Id);
			for (var i = 0; i < incident.Count; i++)
			{
				var edge = incident[i];
				supportingEdges[EdgeKey.From(edge)] = edge;
				if (!supportingNodes.ContainsKey(edge.SourceId) && TryReadNode(_readDb, snapshot, edge.SourceId, out var source))
				{
					supportingNodes[source.Id] = source;
				}
				if (!supportingNodes.ContainsKey(edge.TargetId) && TryReadNode(_readDb, snapshot, edge.TargetId, out var target))
				{
					supportingNodes[target.Id] = target;
				}
			}

			return ValueTask.FromResult(new Explanation(
				node,
				new Facts(SortedNodes(supportingNodes), SortedEdges(supportingEdges))));
		}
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

		using (EnterReadLock())
		{
			if (request.IsUnfiltered)
			{
				ExportUnfiltered(_readDb, snapshot, sink, cancellationToken);
				return ValueTask.CompletedTask;
			}

			var allowedKinds = request.NodeKinds.Count > 0
				? new HashSet<string>(request.NodeKinds, StringComparer.Ordinal)
				: null;
			var allowedRelations = request.Relations.Count > 0
				? new HashSet<string>(request.Relations, StringComparer.Ordinal)
				: null;

			var exportedNodeIds = new HashSet<string>(StringComparer.Ordinal);
			StreamVisibleNodes(_readDb, snapshot, node =>
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (allowedKinds is not null && !allowedKinds.Contains(node.Kind))
				{
					return;
				}
				exportedNodeIds.Add(node.Id);
				sink.WriteNode(node);
			});

			StreamVisibleEdges(_readDb, snapshot, edge =>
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
			});

			return ValueTask.CompletedTask;
		}
	}

	public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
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
			return ValueTask.FromResult(cached);
		}

		using (EnterReadLock())
		{
			var page = SqliteRowReader.ReadResolverProjectionPage(
				_readDb,
				snapshot,
				request,
				stagedPendingVersion: null,
				VariableLimit);
			_projectionCache.PutProjectionPage(snapshot, request, page);
			return ValueTask.FromResult(page);
		}
	}

	public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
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
			return ValueTask.FromResult<(ResolverTarget?, bool)>((cached, true));
		}

		using (EnterReadLock())
		{
			var result = SqliteRowReader.TryReadResolverTarget(_readDb, snapshot, request, stagedPendingVersion: null);
			if (result.Found && result.Target is not null)
			{
				_projectionCache.PutTarget(snapshot, request, result.Target);
			}
			return ValueTask.FromResult(result);
		}
	}

	public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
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

		using (EnterReadLock())
		{
			var page = SqliteRowReader.ReadResolverPackagePage(
				_readDb,
				snapshot,
				request,
				stagedPendingVersion: null,
				VariableLimit);
			for (var i = 0; i < page.Count; i++)
			{
				var target = page[i];
				_projectionCache.PutTarget(
					snapshot,
					new ResolverTargetRequest(request.ProjectId, request.Language, target.SourcePath),
					target);
			}
			return ValueTask.FromResult(page);
		}
	}

	public ValueTask<GraphQuerySchema> GetGraphQuerySchemaAsync(Snapshot snapshot, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		using (EnterReadLock())
		{
			return ValueTask.FromResult(SqliteGraphQueryExecutor.ReadSchema(_readDb, snapshot));
		}
	}

	public ValueTask<GraphQueryResult> ExecuteGraphQueryAsync(
		Snapshot snapshot,
		GraphQueryRequest request,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		using (EnterReadLock())
		{
			return ValueTask.FromResult(SqliteGraphQueryExecutor.Execute(_readDb, snapshot, request));
		}
	}

	internal void OnVersionCommitted(string workspace, ulong version)
	{
		_projectionCache.InvalidateWorkspace(workspace, version);
		try
		{
			SqliteNative.Exec(_writeDb, "PRAGMA incremental_vacuum;");
		}
		catch
		{
			// Best-effort page reclamation.
		}
	}

	internal static void PruneVersionsInTransaction(sqlite3 db, string workspace, ulong retainedVersion)
	{
		var retainedLong = (long)retainedVersion;
		for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
		{
			var table = SqliteSchema.ContributionTables[i];
			using var rebaseStmt = SqliteNative.Prepare(
				db,
				$"UPDATE {table} SET valid_from_version = ?1 WHERE workspace = ?2 AND valid_from_version < ?1 AND (valid_to_version IS NULL OR valid_to_version >= ?1);");
			SqliteNative.BindInt64(db, rebaseStmt, 1, retainedLong);
			SqliteNative.BindText(db, rebaseStmt, 2, workspace);
			SqliteNative.StepDone(db, rebaseStmt);
		}

		using (var delLexContrib = SqliteNative.Prepare(
			db,
			"DELETE FROM node_search WHERE rowid IN (SELECT rowid FROM contribution_nodes WHERE workspace = ?1 AND valid_from_version < ?2);"))
		{
			SqliteNative.BindText(db, delLexContrib, 1, workspace);
			SqliteNative.BindInt64(db, delLexContrib, 2, retainedLong);
			SqliteNative.StepDone(db, delLexContrib);
		}

		using (var delLexWs = SqliteNative.Prepare(
			db,
			"DELETE FROM node_search WHERE rowid IN (SELECT -rowid FROM workspace_nodes WHERE workspace = ?1 AND version < ?2);"))
		{
			SqliteNative.BindText(db, delLexWs, 1, workspace);
			SqliteNative.BindInt64(db, delLexWs, 2, retainedLong);
			SqliteNative.StepDone(db, delLexWs);
		}

		for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
		{
			var table = SqliteSchema.ContributionTables[i];
			using var delStmt = SqliteNative.Prepare(
				db,
				$"DELETE FROM {table} WHERE workspace = ?1 AND valid_from_version < ?2;");
			SqliteNative.BindText(db, delStmt, 1, workspace);
			SqliteNative.BindInt64(db, delStmt, 2, retainedLong);
			SqliteNative.StepDone(db, delStmt);
		}

		using (var delWsNodes = SqliteNative.Prepare(db, "DELETE FROM workspace_nodes WHERE workspace = ?1 AND version < ?2;"))
		{
			SqliteNative.BindText(db, delWsNodes, 1, workspace);
			SqliteNative.BindInt64(db, delWsNodes, 2, retainedLong);
			SqliteNative.StepDone(db, delWsNodes);
		}

		using (var delWsEdges = SqliteNative.Prepare(db, "DELETE FROM workspace_edges WHERE workspace = ?1 AND version < ?2;"))
		{
			SqliteNative.BindText(db, delWsEdges, 1, workspace);
			SqliteNative.BindInt64(db, delWsEdges, 2, retainedLong);
			SqliteNative.StepDone(db, delWsEdges);
		}

		using (var delCatEntries = SqliteNative.Prepare(
			db,
			"DELETE FROM catalog_entries WHERE workspace = ?1 AND version < ?2 AND valid_to_version IS NOT NULL AND valid_to_version < ?2;"))
		{
			SqliteNative.BindText(db, delCatEntries, 1, workspace);
			SqliteNative.BindInt64(db, delCatEntries, 2, retainedLong);
			SqliteNative.StepDone(db, delCatEntries);
		}

		using (var delCatSearch = SqliteNative.Prepare(
			db,
			"DELETE FROM catalog_search WHERE workspace = ?1 AND NOT EXISTS (SELECT 1 FROM catalog_entries AS entry WHERE entry.workspace = catalog_search.workspace AND entry.version = catalog_search.version AND entry.node_id = catalog_search.node_id);"))
		{
			SqliteNative.BindText(db, delCatSearch, 1, workspace);
			SqliteNative.StepDone(db, delCatSearch);
		}

		DeleteCatalogEmbeddingVectorsForPrune(db, workspace, retainedLong);

		using (var delCatEmb = SqliteNative.Prepare(
			db,
			"DELETE FROM catalog_embeddings WHERE workspace = ?1 AND version < ?2 AND valid_to_version IS NOT NULL AND valid_to_version < ?2;"))
		{
			SqliteNative.BindText(db, delCatEmb, 1, workspace);
			SqliteNative.BindInt64(db, delCatEmb, 2, retainedLong);
			SqliteNative.StepDone(db, delCatEmb);
		}

		using (var delVersions = SqliteNative.Prepare(db, "DELETE FROM graph_versions WHERE workspace = ?1 AND version < ?2;"))
		{
			SqliteNative.BindText(db, delVersions, 1, workspace);
			SqliteNative.BindInt64(db, delVersions, 2, retainedLong);
			SqliteNative.StepDone(db, delVersions);
		}
	}

	internal static void DeleteCatalogEmbeddingVectors(sqlite3 db, IReadOnlyList<(long EmbeddingId, int Dimensions)> rows)
	{
		if (rows.Count == 0)
		{
			return;
		}

		var byDimension = new Dictionary<int, List<long>>();
		for (var i = 0; i < rows.Count; i++)
		{
			var (id, dim) = rows[i];
			if (!byDimension.TryGetValue(dim, out var list))
			{
				list = [];
				byDimension[dim] = list;
			}
			list.Add(id);
		}

		foreach (var (dim, ids) in byDimension)
		{
			var table = SqliteSchema.CatalogEmbeddingVectorTable(dim);
			if (!SqliteSchema.TableExists(db, table))
			{
				continue;
			}
			using var delStmt = SqliteNative.Prepare(db, $"DELETE FROM {table} WHERE rowid = ?1;");
			for (var i = 0; i < ids.Count; i++)
			{
				SqliteNative.BindInt64(db, delStmt, 1, ids[i]);
				SqliteNative.StepDone(db, delStmt);
				SqliteNative.ResetAndClear(delStmt);
			}
		}
	}

	private static void DeleteCatalogEmbeddingsByVersion(sqlite3 db, string workspace, string comparison, long version)
	{
		var rows = new List<(long EmbeddingId, int Dimensions)>();
		using (var selectStmt = SqliteNative.Prepare(
			db,
			$"SELECT embedding_id, dimensions FROM catalog_embeddings WHERE workspace = ?1 AND version {comparison} ?2;"))
		{
			SqliteNative.BindText(db, selectStmt, 1, workspace);
			SqliteNative.BindInt64(db, selectStmt, 2, version);
			while (SqliteNative.StepRow(db, selectStmt))
			{
				rows.Add((SqliteNative.GetInt64(selectStmt, 0), SqliteNative.GetInt(selectStmt, 1)));
			}
		}

		DeleteCatalogEmbeddingVectors(db, rows);

		using var delStmt = SqliteNative.Prepare(
			db,
			$"DELETE FROM catalog_embeddings WHERE workspace = ?1 AND version {comparison} ?2;");
		SqliteNative.BindText(db, delStmt, 1, workspace);
		SqliteNative.BindInt64(db, delStmt, 2, version);
		SqliteNative.StepDone(db, delStmt);
	}

	private static void DeleteCatalogEmbeddingVectorsForPrune(sqlite3 db, string workspace, long retainedVersion)
	{
		var rows = new List<(long EmbeddingId, int Dimensions)>();
		using (var selectStmt = SqliteNative.Prepare(
			db,
			"SELECT embedding_id, dimensions FROM catalog_embeddings WHERE workspace = ?1 AND version < ?2 AND valid_to_version IS NOT NULL AND valid_to_version < ?2;"))
		{
			SqliteNative.BindText(db, selectStmt, 1, workspace);
			SqliteNative.BindInt64(db, selectStmt, 2, retainedVersion);
			while (SqliteNative.StepRow(db, selectStmt))
			{
				rows.Add((SqliteNative.GetInt64(selectStmt, 0), SqliteNative.GetInt(selectStmt, 1)));
			}
		}

		DeleteCatalogEmbeddingVectors(db, rows);
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
		{
			return;
		}

		_writeLock.Wait();
		try
		{
			lock (_readLock)
			{
				if (!_sharedConnection)
				{
					_readDb.Dispose();
				}

				try
				{
					_ = raw.sqlite3_wal_checkpoint_v2(_writeDb, null, raw.SQLITE_CHECKPOINT_TRUNCATE, out _, out _);
				}
				catch
				{
					// Ignore checkpoint failure during teardown.
				}
				_writeDb.Dispose();
			}
		}
		finally
		{
			_writeLock.Release();
			_writeLock.Dispose();
		}
	}

	private ReadLockScope EnterReadLock() => new(this);

	private T ExecuteRead<T>(Func<T> action)
	{
		using var readScope = EnterReadLock();
		return action();
	}

	private readonly ref struct ReadLockScope : IDisposable
	{
		private readonly SqliteContributionSessionStore _store;
		private readonly bool _acquiredWrite;

		internal ReadLockScope(SqliteContributionSessionStore store)
		{
			_store = store;
			if (store._sharedConnection)
			{
				store._writeLock.Wait();
				_acquiredWrite = true;
			}
			store._readLock.Enter();
			try
			{
				store.ThrowIfDisposed();
			}
			catch
			{
				store._readLock.Exit();
				if (_acquiredWrite)
				{
					store._writeLock.Release();
				}
				throw;
			}
		}

		public void Dispose()
		{
			_store._readLock.Exit();
			if (_acquiredWrite)
			{
				_store._writeLock.Release();
			}
		}
	}

	private void WriteContributionsBatched(
		SqliteWriteStatements statements,
		string workspace,
		ulong version,
		IReadOnlyList<Contribution> contributions,
		Dictionary<string, TimeSpan> timings)
	{
		var buffer = new List<Contribution>(Math.Min(contributions.Count, MemoryLimits.ContributionBatchSources));
		var bufferedRows = 0;
		var bufferedBytes = 0;

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var (rows, bytes) = SqliteWriteStatements.EstimateContributionSize(contribution);
			if (buffer.Count > 0 &&
				((MemoryLimits.ContributionBatchRows > 0 && bufferedRows + rows > MemoryLimits.ContributionBatchRows) ||
				 (MemoryLimits.ContributionBatchBytes > 0 && bufferedBytes + bytes > MemoryLimits.ContributionBatchBytes)))
			{
				statements.FlushContributionBatch(workspace, version, buffer, timings);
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
				statements.FlushContributionBatch(workspace, version, buffer, timings);
				buffer.Clear();
				bufferedRows = 0;
				bufferedBytes = 0;
			}
		}

		if (buffer.Count > 0)
		{
			statements.FlushContributionBatch(workspace, version, buffer, timings);
		}
	}

	private void WriteWorkspaceFactsBatched(
		SqliteWriteStatements statements,
		string workspace,
		ulong version,
		Facts facts,
		Dictionary<string, TimeSpan> timings)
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
					statements.FlushWorkspaceNodes(workspace, version, nodeBuffer, timings);
					nodeBuffer.Clear();
					nodeBytes = 0;
				}
				nodeBuffer.Add(node);
				nodeBytes += size;
			}
			if (nodeBuffer.Count > 0)
			{
				statements.FlushWorkspaceNodes(workspace, version, nodeBuffer, timings);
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
					statements.FlushWorkspaceEdges(workspace, version, edgeBuffer, timings);
					edgeBuffer.Clear();
					edgeBytes = 0;
				}
				edgeBuffer.Add(edge);
				edgeBytes += size;
			}
			if (edgeBuffer.Count > 0)
			{
				statements.FlushWorkspaceEdges(workspace, version, edgeBuffer, timings);
			}
		}
	}

	private static void RetainUnchangedWorkspaceFacts(
		sqlite3 db,
		string workspace,
		ulong version,
		IReadOnlyList<string> replacedOwners,
		int variableLimit)
	{
		if (version <= 1 || replacedOwners.Count == 0)
		{
			return;
		}

		if (replacedOwners.Count <= Math.Max(1, variableLimit - 3))
		{
			var placeholders = new StringBuilder(replacedOwners.Count * 2);
			SqliteRowReader.AppendPlaceholders(placeholders, replacedOwners.Count);
			var inClause = placeholders.ToString();

			var edgeSql = $"""
				INSERT OR IGNORE INTO workspace_edges (
					workspace, version, source_id, target_id, relation,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence, resolved_fact_owner
				)
				SELECT workspace, ?, source_id, target_id, relation,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence, resolved_fact_owner
				FROM workspace_edges
				WHERE workspace = ? AND version = ? AND resolved_fact_owner NOT IN ({inClause});
				""";

			using (var stmt = SqliteNative.Prepare(db, edgeSql))
			{
				SqliteNative.BindInt64(db, stmt, 1, (long)version);
				SqliteNative.BindText(db, stmt, 2, workspace);
				SqliteNative.BindInt64(db, stmt, 3, (long)(version - 1));
				for (var i = 0; i < replacedOwners.Count; i++)
				{
					SqliteNative.BindText(db, stmt, 4 + i, replacedOwners[i]);
				}
				SqliteNative.StepDone(db, stmt);
			}

			var nodeSql = $"""
				INSERT OR IGNORE INTO workspace_nodes (
					workspace, version, node_id, kind, label, qualified_name,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence
				)
				SELECT workspace, ?, node_id, kind, label, qualified_name,
					span_path, start_line, start_column, end_line, end_column,
					file_hash, extractor, provenance, confidence
				FROM workspace_nodes
				WHERE workspace = ? AND version = ? AND span_path NOT IN ({inClause});
				""";

			using (var stmt = SqliteNative.Prepare(db, nodeSql))
			{
				SqliteNative.BindInt64(db, stmt, 1, (long)version);
				SqliteNative.BindText(db, stmt, 2, workspace);
				SqliteNative.BindInt64(db, stmt, 3, (long)(version - 1));
				for (var i = 0; i < replacedOwners.Count; i++)
				{
					SqliteNative.BindText(db, stmt, 4 + i, replacedOwners[i]);
				}
				SqliteNative.StepDone(db, stmt);
			}
			return;
		}

		SqliteNative.Exec(db, "CREATE TEMP TABLE IF NOT EXISTS _wf_replaced_owners (owner TEXT PRIMARY KEY); DELETE FROM _wf_replaced_owners;");
		using (var insertOwner = SqliteNative.Prepare(db, "INSERT OR IGNORE INTO _wf_replaced_owners (owner) VALUES (?1);"))
		{
			for (var i = 0; i < replacedOwners.Count; i++)
			{
				SqliteNative.BindText(db, insertOwner, 1, replacedOwners[i]);
				SqliteNative.StepDone(db, insertOwner);
				SqliteNative.ResetAndClear(insertOwner);
			}
		}

		const string tempEdgeSql = """
			INSERT OR IGNORE INTO workspace_edges (
				workspace, version, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence, resolved_fact_owner
			)
			SELECT workspace, ?1, source_id, target_id, relation,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence, resolved_fact_owner
			FROM workspace_edges
			WHERE workspace = ?2 AND version = ?3
				AND NOT EXISTS (SELECT 1 FROM _wf_replaced_owners WHERE owner = resolved_fact_owner);
			""";
		using (var stmt = SqliteNative.Prepare(db, tempEdgeSql))
		{
			SqliteNative.BindInt64(db, stmt, 1, (long)version);
			SqliteNative.BindText(db, stmt, 2, workspace);
			SqliteNative.BindInt64(db, stmt, 3, (long)(version - 1));
			SqliteNative.StepDone(db, stmt);
		}

		const string tempNodeSql = """
			INSERT OR IGNORE INTO workspace_nodes (
				workspace, version, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			)
			SELECT workspace, ?1, node_id, kind, label, qualified_name,
				span_path, start_line, start_column, end_line, end_column,
				file_hash, extractor, provenance, confidence
			FROM workspace_nodes
			WHERE workspace = ?2 AND version = ?3
				AND NOT EXISTS (SELECT 1 FROM _wf_replaced_owners WHERE owner = span_path);
			""";
		using (var stmt = SqliteNative.Prepare(db, tempNodeSql))
		{
			SqliteNative.BindInt64(db, stmt, 1, (long)version);
			SqliteNative.BindText(db, stmt, 2, workspace);
			SqliteNative.BindInt64(db, stmt, 3, (long)(version - 1));
			SqliteNative.StepDone(db, stmt);
		}

		SqliteNative.Exec(db, "DELETE FROM _wf_replaced_owners;");
	}

	private static ulong AllocateNextVersion(sqlite3 db, string workspace)
	{
		using var stmt = SqliteNative.Prepare(db, "SELECT COALESCE(MAX(version), 0) + 1 FROM graph_versions WHERE workspace = ?1;");
		SqliteNative.BindText(db, stmt, 1, workspace);
		return SqliteNative.StepRow(db, stmt) ? (ulong)SqliteNative.GetInt64(stmt, 0) : 1UL;
	}

	private static bool WasGraphVersionPruned(sqlite3 db, string workspace, ulong version)
	{
		using var stmt = SqliteNative.Prepare(db, "SELECT MIN(version) FROM graph_versions WHERE workspace = ?1;");
		SqliteNative.BindText(db, stmt, 1, workspace);
		if (!SqliteNative.StepRow(db, stmt) || SqliteNative.IsNull(stmt, 0))
		{
			return false;
		}
		var earliest = (ulong)SqliteNative.GetInt64(stmt, 0);
		return version > 0 && version < earliest;
	}

	private static (List<ExportedSurface> Surfaces, bool Found) ReadExportedSurfaces(
		sqlite3 db,
		Snapshot snapshot,
		string sourcePath)
	{
		using (var checkStmt = SqliteNative.Prepare(
			db,
			"SELECT 1 FROM file_contributions WHERE workspace = ?1 AND source_path = ?2 AND valid_from_version <= ?3 AND (valid_to_version IS NULL OR valid_to_version >= ?3) LIMIT 1;"))
		{
			SqliteNative.BindText(db, checkStmt, 1, snapshot.Workspace);
			SqliteNative.BindText(db, checkStmt, 2, sourcePath);
			SqliteNative.BindInt64(db, checkStmt, 3, (long)snapshot.Version);
			if (!SqliteNative.StepRow(db, checkStmt))
			{
				return ([], false);
			}
		}

		var surfaces = new List<ExportedSurface>();
		using (var stmt = SqliteNative.Prepare(
			db,
			"SELECT node_id, name FROM contribution_exported_surfaces WHERE workspace = ?1 AND source_path = ?2 AND valid_from_version <= ?3 AND (valid_to_version IS NULL OR valid_to_version >= ?3) ORDER BY node_id, name;"))
		{
			SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
			SqliteNative.BindText(db, stmt, 2, sourcePath);
			SqliteNative.BindInt64(db, stmt, 3, (long)snapshot.Version);
			while (SqliteNative.StepRow(db, stmt))
			{
				surfaces.Add(new ExportedSurface(SqliteNative.GetText(stmt, 0), SqliteNative.GetText(stmt, 1)));
			}
		}
		return (surfaces, true);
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

	private static bool TryReadNode(sqlite3 db, Snapshot snapshot, string nodeId, out Node node)
	{
		const string sql = """
			SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM workspace_nodes
			WHERE workspace = ?1 AND version = ?2 AND node_id = ?3
			UNION ALL
			SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM contribution_nodes
			WHERE workspace = ?1 AND node_id = ?3 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
			LIMIT 1;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		SqliteNative.BindText(db, stmt, 3, nodeId);

		if (SqliteNative.StepRow(db, stmt))
		{
			node = SqliteRowReader.ReadNode(stmt, 0);
			return true;
		}
		node = default;
		return false;
	}

	private static List<Edge> ReadIncidentEdges(sqlite3 db, Snapshot snapshot, string nodeId)
	{
		const string sql = """
			SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM contribution_edges
			WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
				AND (source_id = ?3 OR target_id = ?3)
			UNION ALL
			SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM workspace_edges
			WHERE workspace = ?1 AND version = ?2
				AND (source_id = ?3 OR target_id = ?3)
			ORDER BY source_id, target_id, relation;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		SqliteNative.BindText(db, stmt, 3, nodeId);

		var edges = new List<Edge>();
		while (SqliteNative.StepRow(db, stmt))
		{
			edges.Add(SqliteRowReader.ReadEdge(stmt, 0));
		}
		return edges;
	}

	private static HashSet<string> ReadScopedNodeIds(sqlite3 db, Snapshot snapshot, IReadOnlyList<string> projectIds)
	{
		var seeds = new StringBuilder("VALUES ");
		for (var i = 0; i < projectIds.Count; i++)
		{
			if (i > 0)
			{
				seeds.Append(", ");
			}
			seeds.Append("(?)");
		}

		var sql = $"""
			WITH RECURSIVE visible_edges AS (
				SELECT source_id, target_id, relation
				FROM contribution_edges
				WHERE workspace = ? AND valid_from_version <= ? AND (valid_to_version IS NULL OR valid_to_version >= ?)
				UNION ALL
				SELECT source_id, target_id, relation
				FROM workspace_edges
				WHERE workspace = ? AND version = ?
			),
			scope_seeds(node_id) AS ({seeds}),
			scoped(node_id) AS (
				SELECT node_id FROM scope_seeds
				UNION
				SELECT visible_edges.target_id
				FROM scoped JOIN visible_edges ON visible_edges.source_id = scoped.node_id
				WHERE visible_edges.relation = 'contains'
			)
			SELECT node_id FROM scoped;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		var p = 1;
		SqliteNative.BindText(db, stmt, p++, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, p++, (long)snapshot.Version);
		SqliteNative.BindInt64(db, stmt, p++, (long)snapshot.Version);
		SqliteNative.BindText(db, stmt, p++, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, p++, (long)snapshot.Version);
		for (var i = 0; i < projectIds.Count; i++)
		{
			SqliteNative.BindText(db, stmt, p++, projectIds[i]);
		}

		var scoped = new HashSet<string>(StringComparer.Ordinal);
		while (SqliteNative.StepRow(db, stmt))
		{
			scoped.Add(SqliteNative.GetText(stmt, 0));
		}
		return scoped;
	}

	private static void ExportUnfiltered(sqlite3 db, Snapshot snapshot, IExportSink sink, CancellationToken cancellationToken)
	{
		StreamVisibleNodes(db, snapshot, node =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			sink.WriteNode(node);
		});
		StreamVisibleEdges(db, snapshot, edge =>
		{
			cancellationToken.ThrowIfCancellationRequested();
			sink.WriteEdge(edge);
		});
	}

	private static void StreamVisibleNodes(sqlite3 db, Snapshot snapshot, Action<Node> onNode)
	{
		const string sql = """
			WITH visible_nodes AS (
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, source_path, 0 AS precedence
				FROM contribution_nodes
				WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
				UNION ALL
				SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, '' AS source_path, 1 AS precedence
				FROM workspace_nodes
				WHERE workspace = ?1 AND version = ?2
			), ranked_nodes AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY node_id ORDER BY precedence DESC, source_path DESC) AS rank
				FROM visible_nodes
			)
			SELECT node_id, kind, label, qualified_name, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_nodes
			WHERE rank = 1
			ORDER BY node_id;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		while (SqliteNative.StepRow(db, stmt))
		{
			onNode(SqliteRowReader.ReadNode(stmt, 0));
		}
	}

	private static void StreamVisibleEdges(sqlite3 db, Snapshot snapshot, Action<Edge> onEdge)
	{
		const string sql = """
			WITH visible_edges AS (
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 0 AS precedence
				FROM contribution_edges
				WHERE workspace = ?1 AND valid_from_version <= ?2 AND (valid_to_version IS NULL OR valid_to_version >= ?2)
				UNION ALL
				SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence, 1 AS precedence
				FROM workspace_edges
				WHERE workspace = ?1 AND version = ?2
			), ranked_edges AS (
				SELECT *, ROW_NUMBER() OVER (PARTITION BY source_id, target_id, relation ORDER BY precedence DESC) AS rank
				FROM visible_edges
			)
			SELECT source_id, target_id, relation, span_path, start_line, start_column, end_line, end_column, file_hash, extractor, provenance, confidence
			FROM ranked_edges
			WHERE rank = 1
			ORDER BY source_id, target_id, relation;
			""";

		using var stmt = SqliteNative.Prepare(db, sql);
		SqliteNative.BindText(db, stmt, 1, snapshot.Workspace);
		SqliteNative.BindInt64(db, stmt, 2, (long)snapshot.Version);
		while (SqliteNative.StepRow(db, stmt))
		{
			onEdge(SqliteRowReader.ReadEdge(stmt, 0));
		}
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

	private void ThrowIfDisposed() =>
		ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

	private readonly record struct EdgeKey(string SourceId, string TargetId, string Relation)
	{
		internal static EdgeKey From(Edge edge) => new(edge.SourceId, edge.TargetId, edge.Relation);
	}
}
