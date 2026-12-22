using System.Diagnostics;
using System.Globalization;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Storage.Sqlite.Lexical;
using SQLitePCL;

namespace AgentWayfinder.Storage.Sqlite.Graph;

internal sealed class SqliteContributionSession : IContributionSession
{
	private readonly SqliteContributionSessionStore _store;
	private readonly sqlite3 _db;
	private readonly string _workspace;
	private readonly ulong _pendingVersion;
	private readonly long _beganTimestamp;
	private readonly StoreMemoryLimits _limits;
	private readonly SqliteWriteStatements _statements;
	private readonly sqlite3_stmt _stageSourceStmt;
	private readonly sqlite3_stmt _markSourceWrittenStmt;
	private readonly sqlite3_stmt _checkSourceWrittenStmt;
	private readonly sqlite3_stmt _deleteDependenciesStmt;
	private readonly List<Contribution> _contributionBuffer = [];
	private readonly List<Node> _workspaceNodeBuffer = [];
	private readonly List<Edge> _workspaceEdgeBuffer = [];
	private readonly Dictionary<string, TimeSpan> _writeTimings = new(StringComparer.Ordinal);
	private int _bufferedContributionRows;
	private int _bufferedContributionBytes;
	private int _bufferedWorkspaceNodeBytes;
	private int _bufferedWorkspaceEdgeBytes;
	private bool _sealed;
	private bool _missingSourcesClosed;
	private bool _workspaceFactsWritten;
	private bool _workspaceFactsSealed;
	private bool _closed;

	internal SqliteContributionSession(
		SqliteContributionSessionStore store,
		sqlite3 db,
		string workspace,
		ulong pendingVersion,
		long beganTimestamp,
		StoreMemoryLimits limits)
	{
		_store = store;
		_db = db;
		_workspace = workspace;
		_pendingVersion = pendingVersion;
		_beganTimestamp = beganTimestamp;
		_limits = limits;

		try
		{
			_statements = new SqliteWriteStatements(db);
			_stageSourceStmt = SqliteNative.Prepare(
				db,
				"INSERT INTO contribution_session_sources (workspace, pending_version, source_path) VALUES (?1, ?2, ?3);");
			_markSourceWrittenStmt = SqliteNative.Prepare(
				db,
				"UPDATE contribution_session_sources SET contribution_written = 1 WHERE workspace = ?1 AND pending_version = ?2 AND source_path = ?3 AND contribution_written = 0;");
			_checkSourceWrittenStmt = SqliteNative.Prepare(
				db,
				"SELECT contribution_written FROM contribution_session_sources WHERE workspace = ?1 AND pending_version = ?2 AND source_path = ?3;");
			_deleteDependenciesStmt = SqliteNative.Prepare(
				db,
				"DELETE FROM contribution_dependencies WHERE workspace = ?1 AND source_path = ?2 AND valid_from_version = ?3;");
		}
		catch
		{
			_deleteDependenciesStmt?.Dispose();
			_checkSourceWrittenStmt?.Dispose();
			_markSourceWrittenStmt?.Dispose();
			_stageSourceStmt?.Dispose();
			_statements?.Dispose();
			throw;
		}
	}

	internal int ContributionFlushCount { get; private set; }

	internal int WorkspaceFactFlushCount { get; private set; }

	internal int LexicalFlushCount { get; private set; }

	public ValueTask StageSourceAsync(string sourcePath, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("stage contribution source");
		if (_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "stage contribution source: contributions are sealed");
		}
		if (string.IsNullOrEmpty(sourcePath))
		{
			FailAndThrow(new StorageException(StorageErrorCode.InvalidRequest, "stage contribution source: source path is required"));
		}

		try
		{
			SqliteNative.BindText(_db, _stageSourceStmt, 1, _workspace);
			SqliteNative.BindInt64(_db, _stageSourceStmt, 2, (long)_pendingVersion);
			SqliteNative.BindText(_db, _stageSourceStmt, 3, sourcePath);
			SqliteNative.StepDone(_db, _stageSourceStmt);
			SqliteNative.ResetAndClear(_stageSourceStmt);
			return ValueTask.CompletedTask;
		}
		catch (Exception ex)
		{
			SqliteNative.ResetAndClear(_stageSourceStmt);
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"stage contribution source \"{sourcePath}\": {ex.Message}", ex);
		}
	}

	public ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(contribution);
		EnsureOpen("write contribution");
		if (_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "write contribution: contributions are sealed");
		}
		if (cancellationToken.IsCancellationRequested)
		{
			FailRollback();
			cancellationToken.ThrowIfCancellationRequested();
		}

		try
		{
			var sourcePath = contribution.SourcePath;
			SqliteNative.BindText(_db, _markSourceWrittenStmt, 1, _workspace);
			SqliteNative.BindInt64(_db, _markSourceWrittenStmt, 2, (long)_pendingVersion);
			SqliteNative.BindText(_db, _markSourceWrittenStmt, 3, sourcePath);
			SqliteNative.StepDone(_db, _markSourceWrittenStmt);
			SqliteNative.ResetAndClear(_markSourceWrittenStmt);

			if (raw.sqlite3_changes(_db) != 1)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"write contribution: source path \"{sourcePath}\" is not staged or already has a contribution");
			}

			var (rows, bytes) = SqliteWriteStatements.EstimateContributionSize(contribution);
			if (_contributionBuffer.Count > 0 &&
				((_limits.ContributionBatchRows > 0 && _bufferedContributionRows + rows > _limits.ContributionBatchRows) ||
				 (_limits.ContributionBatchBytes > 0 && _bufferedContributionBytes + bytes > _limits.ContributionBatchBytes)))
			{
				FlushContributions();
			}

			_contributionBuffer.Add(contribution);
			_bufferedContributionRows += rows;
			_bufferedContributionBytes += bytes;

			if ((_limits.ContributionBatchRows > 0 && _bufferedContributionRows >= _limits.ContributionBatchRows) ||
				(_limits.ContributionBatchBytes > 0 && _bufferedContributionBytes >= _limits.ContributionBatchBytes) ||
				(_limits.ContributionBatchSources > 0 && _contributionBuffer.Count >= _limits.ContributionBatchSources))
			{
				FlushContributions();
			}

			return ValueTask.CompletedTask;
		}
		catch (Exception ex)
		{
			SqliteNative.ResetAndClear(_markSourceWrittenStmt);
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"write contribution: {ex.Message}", ex);
		}
	}

	public ValueTask SealContributionsAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("seal contributions");
		if (_sealed)
		{
			return ValueTask.CompletedTask;
		}

		try
		{
			FlushContributions();
			_sealed = true;
			return ValueTask.CompletedTask;
		}
		catch (Exception ex)
		{
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"seal contributions: {ex.Message}", ex);
		}
	}

	public ValueTask ReplaceContributionDependenciesAsync(
		IReadOnlyList<Contribution> contributions,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("replace contribution dependencies");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "replace contribution dependencies: contributions are not sealed");
		}

		try
		{
			var seen = new HashSet<string>(contributions.Count, StringComparer.Ordinal);
			for (var i = 0; i < contributions.Count; i++)
			{
				var contribution = contributions[i];
				var sourcePath = contribution.SourcePath;
				if (!seen.Add(sourcePath))
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: duplicate source path \"{sourcePath}\"");
				}

				SqliteNative.BindText(_db, _checkSourceWrittenStmt, 1, _workspace);
				SqliteNative.BindInt64(_db, _checkSourceWrittenStmt, 2, (long)_pendingVersion);
				SqliteNative.BindText(_db, _checkSourceWrittenStmt, 3, sourcePath);
				var exists = SqliteNative.StepRow(_db, _checkSourceWrittenStmt);
				var written = exists ? SqliteNative.GetInt(_checkSourceWrittenStmt, 0) : 0;
				SqliteNative.ResetAndClear(_checkSourceWrittenStmt);

				if (!exists)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: source path \"{sourcePath}\" is not staged");
				}
				if (written != 1)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: source path \"{sourcePath}\" has no written contribution");
				}
			}

			var started = Stopwatch.GetTimestamp();
			var wroteAny = false;
			for (var i = 0; i < contributions.Count; i++)
			{
				var contribution = contributions[i];
				SqliteNative.BindText(_db, _deleteDependenciesStmt, 1, _workspace);
				SqliteNative.BindText(_db, _deleteDependenciesStmt, 2, contribution.SourcePath);
				SqliteNative.BindInt64(_db, _deleteDependenciesStmt, 3, (long)_pendingVersion);
				SqliteNative.StepDone(_db, _deleteDependenciesStmt);
				SqliteNative.ResetAndClear(_deleteDependenciesStmt);

				var dependencies = contribution.Dependencies;
				for (var j = 0; j < dependencies.Count; j++)
				{
					wroteAny = true;
					_statements.InsertDependency(_workspace, contribution.SourcePath, _pendingVersion, dependencies[j].TargetPath);
				}
			}

			if (wroteAny)
			{
				var elapsed = Stopwatch.GetElapsedTime(started);
				_writeTimings["contribution_dependencies"] = _writeTimings.GetValueOrDefault("contribution_dependencies") + elapsed;
			}

			return ValueTask.CompletedTask;
		}
		catch (Exception ex)
		{
			SqliteNative.ResetAndClear(_checkSourceWrittenStmt);
			SqliteNative.ResetAndClear(_deleteDependenciesStmt);
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"replace contribution dependencies: {ex.Message}", ex);
		}
	}

	public ValueTask WriteWorkspaceFactsAsync(Facts facts, CancellationToken cancellationToken)
	{
		EnsureOpen("write workspace facts");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "write workspace facts: contributions are not sealed");
		}
		if (_workspaceFactsSealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "write workspace facts: workspace facts are sealed");
		}
		if (cancellationToken.IsCancellationRequested)
		{
			FailRollback();
			cancellationToken.ThrowIfCancellationRequested();
		}

		try
		{
			var maxRows = _limits.WorkspaceFactBatchRows;
			var maxBytes = _limits.WorkspaceFactBatchBytes;

			for (var i = 0; i < facts.Nodes.Count; i++)
			{
				var node = facts.Nodes[i];
				var nodeBytes = (int)Math.Min(int.MaxValue, ResolverProjectionCache.EstimateNodeBytes(node));
				if (maxBytes > 0 && nodeBytes > maxBytes)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"store workspace nodes: workspace fact exceeds {maxBytes} byte limit");
				}
				if (_workspaceNodeBuffer.Count > 0 &&
					((maxRows > 0 && _workspaceNodeBuffer.Count >= maxRows) ||
					 (maxBytes > 0 && _bufferedWorkspaceNodeBytes + nodeBytes > maxBytes)))
				{
					FlushWorkspaceNodes();
				}
				_workspaceNodeBuffer.Add(node);
				_bufferedWorkspaceNodeBytes += nodeBytes;
			}

			for (var i = 0; i < facts.Edges.Count; i++)
			{
				var edge = facts.Edges[i];
				var edgeBytes = (int)Math.Min(int.MaxValue, ResolverProjectionCache.EstimateEdgeBytes(edge) + edge.Evidence.Span.Path.Length);
				if (maxBytes > 0 && edgeBytes > maxBytes)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"store workspace edges: workspace fact exceeds {maxBytes} byte limit");
				}
				if (_workspaceEdgeBuffer.Count > 0 &&
					((maxRows > 0 && _workspaceEdgeBuffer.Count >= maxRows) ||
					 (maxBytes > 0 && _bufferedWorkspaceEdgeBytes + edgeBytes > maxBytes)))
				{
					FlushWorkspaceEdges();
				}
				_workspaceEdgeBuffer.Add(edge);
				_bufferedWorkspaceEdgeBytes += edgeBytes;
			}

			if ((maxRows > 0 && _workspaceNodeBuffer.Count >= maxRows) ||
				(maxBytes > 0 && _bufferedWorkspaceNodeBytes >= maxBytes))
			{
				FlushWorkspaceNodes();
			}
			if ((maxRows > 0 && _workspaceEdgeBuffer.Count >= maxRows) ||
				(maxBytes > 0 && _bufferedWorkspaceEdgeBytes >= maxBytes))
			{
				FlushWorkspaceEdges();
			}

			_workspaceFactsWritten = true;
			return ValueTask.CompletedTask;
		}
		catch (Exception ex)
		{
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"write workspace facts: {ex.Message}", ex);
		}
	}

	public ValueTask<FactCounts> SealWorkspaceFactsAsync(CancellationToken cancellationToken)
	{
		EnsureOpen("seal workspace facts");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "seal workspace facts: contributions are not sealed");
		}
		if (cancellationToken.IsCancellationRequested)
		{
			FailRollback();
			cancellationToken.ThrowIfCancellationRequested();
		}

		try
		{
			FlushWorkspaceNodes();
			FlushWorkspaceEdges();
			CloseMissingSources();

			int nodeCount;
			using (var stmt = SqliteNative.Prepare(_db, "SELECT COUNT(*) FROM workspace_nodes WHERE workspace = ?1 AND version = ?2;"))
			{
				SqliteNative.BindText(_db, stmt, 1, _workspace);
				SqliteNative.BindInt64(_db, stmt, 2, (long)_pendingVersion);
				nodeCount = SqliteNative.StepRow(_db, stmt) ? SqliteNative.GetInt(stmt, 0) : 0;
			}

			int edgeCount;
			using (var stmt = SqliteNative.Prepare(_db, "SELECT COUNT(*) FROM workspace_edges WHERE workspace = ?1 AND version = ?2;"))
			{
				SqliteNative.BindText(_db, stmt, 1, _workspace);
				SqliteNative.BindInt64(_db, stmt, 2, (long)_pendingVersion);
				edgeCount = SqliteNative.StepRow(_db, stmt) ? SqliteNative.GetInt(stmt, 0) : 0;
			}

			_workspaceFactsSealed = true;
			return ValueTask.FromResult(new FactCounts(nodeCount, edgeCount));
		}
		catch (Exception ex)
		{
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"seal workspace facts: {ex.Message}", ex);
		}
	}

	public ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("commit contribution session");
		if (_workspaceFactsWritten && !_workspaceFactsSealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "commit contribution session: workspace facts are not sealed");
		}

		try
		{
			FlushContributions();
			FlushWorkspaceNodes();
			FlushWorkspaceEdges();
			CloseMissingSources();

			var publishedAt = _store.UtcNow();
			var publishedText = publishedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);

			using (var wsStmt = SqliteNative.Prepare(_db, "INSERT OR IGNORE INTO workspaces (workspace, created_at) VALUES (?1, ?2);"))
			{
				SqliteNative.BindText(_db, wsStmt, 1, _workspace);
				SqliteNative.BindText(_db, wsStmt, 2, publishedText);
				SqliteNative.StepDone(_db, wsStmt);
			}

			using (var verStmt = SqliteNative.Prepare(_db, "INSERT INTO graph_versions (workspace, version, published_at) VALUES (?1, ?2, ?3);"))
			{
				SqliteNative.BindText(_db, verStmt, 1, _workspace);
				SqliteNative.BindInt64(_db, verStmt, 2, (long)_pendingVersion);
				SqliteNative.BindText(_db, verStmt, 3, publishedText);
				SqliteNative.StepDone(_db, verStmt);
			}

			if (_pendingVersion > SqliteSchema.RetainedGraphVersions)
			{
				SqliteContributionSessionStore.PruneVersionsInTransaction(_db, _workspace, _pendingVersion - SqliteSchema.RetainedGraphVersions + 1);
			}

			if (_store.NodeFtsEnabled)
			{
				LexicalFlushCount = SqliteLexical.RebuildLexicalSnapshot(_db, _workspace, _pendingVersion, _limits);
			}

			SqliteSchema.EnsureDatabaseBudget(_db, _store.MaxDatabaseBytes);

			using (var cleanupStmt = SqliteNative.Prepare(
				_db,
				"DELETE FROM contribution_session_sources WHERE workspace = ?1 AND pending_version = ?2;"))
			{
				SqliteNative.BindText(_db, cleanupStmt, 1, _workspace);
				SqliteNative.BindInt64(_db, cleanupStmt, 2, (long)_pendingVersion);
				SqliteNative.StepDone(_db, cleanupStmt);
			}

			var commitStarted = Stopwatch.GetTimestamp();
			SqliteNative.Exec(_db, "COMMIT;");
			var commitDuration = Stopwatch.GetElapsedTime(commitStarted);
			var stagedDuration = Stopwatch.GetElapsedTime(_beganTimestamp);

			_store.OnVersionCommitted(_workspace, _pendingVersion);
			CloseResources(rollback: false);

			SqliteWriteStatements.ReportWriteMeasurements(request.StorageWriteMeasurement, _writeTimings);
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, commitDuration));
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StagedTransaction, stagedDuration));

			return ValueTask.FromResult(new Snapshot(_workspace, _pendingVersion, publishedAt));
		}
		catch (Exception ex)
		{
			FailRollback();
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"commit contribution session: {ex.Message}", ex);
		}
	}

	public ValueTask RollbackAsync(CancellationToken cancellationToken)
	{
		if (_closed)
		{
			return ValueTask.CompletedTask;
		}
		CloseResources(rollback: true);
		return ValueTask.CompletedTask;
	}

	public ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
		Snapshot snapshot,
		ResolverProjectionPageRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("read contribution session resolver projection page");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read contribution session resolver projection page: contributions are not sealed");
		}
		if (!string.Equals(snapshot.Workspace, _workspace, StringComparison.Ordinal) ||
			string.IsNullOrEmpty(request.ProjectId) ||
			string.IsNullOrEmpty(request.Language) ||
			request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read contribution session resolver projection page: snapshot, project, language, and positive limit are required");
		}

		var pendingSnapshot = new Snapshot(_workspace, _pendingVersion, snapshot.PublishedAt);
		var page = SqliteRowReader.ReadResolverProjectionPage(
			_db,
			pendingSnapshot,
			request,
			_pendingVersion,
			_store.VariableLimit);
		return ValueTask.FromResult(page);
	}

	public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
		Snapshot snapshot,
		ResolverTargetRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("read contribution session resolver target");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read contribution session resolver target: contributions are not sealed");
		}
		if (!string.Equals(snapshot.Workspace, _workspace, StringComparison.Ordinal) ||
			string.IsNullOrEmpty(request.ProjectId) ||
			string.IsNullOrEmpty(request.Language) ||
			string.IsNullOrEmpty(request.SourcePath))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read contribution session resolver target: snapshot, project, language, and source path are required");
		}

		var pendingSnapshot = new Snapshot(_workspace, _pendingVersion, snapshot.PublishedAt);
		var result = SqliteRowReader.TryReadResolverTarget(_db, pendingSnapshot, request, _pendingVersion);
		return ValueTask.FromResult(result);
	}

	public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
		Snapshot snapshot,
		ResolverPackagePageRequest request,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("read contribution session resolver package page");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "read contribution session resolver package page: contributions are not sealed");
		}
		if (!string.Equals(snapshot.Workspace, _workspace, StringComparison.Ordinal) ||
			string.IsNullOrEmpty(request.ProjectId) ||
			string.IsNullOrEmpty(request.Language) ||
			string.IsNullOrEmpty(request.PackagePath) ||
			request.Limit <= 0)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"read contribution session resolver package page: snapshot, project, language, package path, and positive limit are required");
		}

		var pendingSnapshot = new Snapshot(_workspace, _pendingVersion, snapshot.PublishedAt);
		var result = SqliteRowReader.ReadResolverPackagePage(
			_db,
			pendingSnapshot,
			request,
			_pendingVersion,
			_store.VariableLimit);
		return ValueTask.FromResult(result);
	}

	public void Dispose()
	{
		if (!_closed)
		{
			CloseResources(rollback: true);
		}
	}

	public ValueTask DisposeAsync()
	{
		Dispose();
		return ValueTask.CompletedTask;
	}

	private void FlushContributions()
	{
		if (_contributionBuffer.Count == 0)
		{
			return;
		}
		_statements.FlushContributionBatch(_workspace, _pendingVersion, _contributionBuffer, _writeTimings);
		_contributionBuffer.Clear();
		_bufferedContributionRows = 0;
		_bufferedContributionBytes = 0;
		ContributionFlushCount++;
	}

	private void FlushWorkspaceNodes()
	{
		if (_workspaceNodeBuffer.Count == 0)
		{
			return;
		}
		_statements.FlushWorkspaceNodes(_workspace, _pendingVersion, _workspaceNodeBuffer, _writeTimings);
		_workspaceNodeBuffer.Clear();
		_bufferedWorkspaceNodeBytes = 0;
		WorkspaceFactFlushCount++;
	}

	private void FlushWorkspaceEdges()
	{
		if (_workspaceEdgeBuffer.Count == 0)
		{
			return;
		}
		_statements.FlushWorkspaceEdges(_workspace, _pendingVersion, _workspaceEdgeBuffer, _writeTimings);
		_workspaceEdgeBuffer.Clear();
		_bufferedWorkspaceEdgeBytes = 0;
		WorkspaceFactFlushCount++;
	}

	private void CloseMissingSources()
	{
		if (_missingSourcesClosed)
		{
			return;
		}
		if (_pendingVersion <= 1)
		{
			_missingSourcesClosed = true;
			return;
		}

		var priorVersion = (long)(_pendingVersion - 1);
		for (var i = 0; i < SqliteSchema.ContributionTables.Length; i++)
		{
			var table = SqliteSchema.ContributionTables[i];
			using var stmt = SqliteNative.Prepare(
				_db,
				$"""
				UPDATE {table}
				SET valid_to_version = ?1
				WHERE workspace = ?2 AND valid_to_version IS NULL
					AND NOT EXISTS (
						SELECT 1
						FROM contribution_session_sources AS staged
						WHERE staged.workspace = ?2
							AND staged.pending_version = ?3
							AND staged.source_path = {table}.source_path
					);
				""");
			SqliteNative.BindInt64(_db, stmt, 1, priorVersion);
			SqliteNative.BindText(_db, stmt, 2, _workspace);
			SqliteNative.BindInt64(_db, stmt, 3, (long)_pendingVersion);
			SqliteNative.StepDone(_db, stmt);
		}
		_missingSourcesClosed = true;
	}

	private void EnsureOpen(string operation)
	{
		if (_closed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"{operation}: session is closed");
		}
	}

	private void FailAndThrow(StorageException exception)
	{
		FailRollback();
		throw exception;
	}

	private void FailRollback()
	{
		if (!_closed)
		{
			CloseResources(rollback: true);
		}
	}

	private void CloseResources(bool rollback)
	{
		if (_closed)
		{
			return;
		}
		_closed = true;

		try
		{
			if (rollback)
			{
				try
				{
					SqliteNative.Exec(_db, "ROLLBACK;");
				}
				catch
				{
					// Ignore rollback failure when already rolled back.
				}
			}
		}
		finally
		{
			_stageSourceStmt.Dispose();
			_markSourceWrittenStmt.Dispose();
			_checkSourceWrittenStmt.Dispose();
			_deleteDependenciesStmt.Dispose();
			_statements.Dispose();
			_store.ReleaseWriteLock();
		}
	}
}
