using System.Diagnostics;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Storage.Postgres.Lexical;
using Npgsql;
using NpgsqlTypes;

namespace AgentWayfinder.Storage.Postgres.Graph;

public sealed class PostgresContributionSession : IContributionSession
{
	private readonly PostgresGraphStore _store;
	private readonly NpgsqlConnection _connection;
	private readonly NpgsqlTransaction _transaction;
	private readonly string _workspace;
	private readonly ulong _pendingVersion;
	private readonly long _beganTimestamp;
	private readonly StoreMemoryLimits _limits;
	private readonly List<Contribution> _contributionBuffer = [];
	private readonly List<Node> _workspaceNodeBuffer = [];
	private readonly List<Edge> _workspaceEdgeBuffer = [];
	private readonly Dictionary<string, TimeSpan> _writeTimings = new(StringComparer.Ordinal);
	private readonly Dictionary<string, bool> _stagedSources = new(StringComparer.Ordinal);
	private readonly ResolverProjectionCache _sessionCache;
	private int _bufferedContributionRows;
	private int _bufferedContributionBytes;
	private int _bufferedWorkspaceNodeBytes;
	private int _bufferedWorkspaceEdgeBytes;
	private bool _stagedTableSynced;
	private bool _sealed;
	private bool _missingSourcesClosed;
	private bool _workspaceFactsWritten;
	private bool _workspaceFactsSealed;
	private bool _closed;

	internal PostgresContributionSession(
		PostgresGraphStore store,
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		ulong pendingVersion,
		long beganTimestamp,
		StoreMemoryLimits limits)
	{
		_store = store;
		_connection = connection;
		_transaction = transaction;
		_workspace = workspace;
		_pendingVersion = pendingVersion;
		_beganTimestamp = beganTimestamp;
		_limits = limits;
		_sessionCache = new ResolverProjectionCache(store.Database.Options.MaxResolverProjectionCacheBytes);
	}

	internal int ContributionFlushCount { get; private set; }

	internal int WorkspaceFactFlushCount { get; private set; }

	internal int LexicalFlushCount { get; private set; }

	public async ValueTask StageSourceAsync(string sourcePath, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("stage contribution source");
		if (_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "stage contribution source: contributions are sealed");
		}
		if (string.IsNullOrEmpty(sourcePath))
		{
			await FailRollbackAsync().ConfigureAwait(false);
			throw new StorageException(StorageErrorCode.InvalidRequest, "stage contribution source: source path is required");
		}

		if (!_stagedSources.TryAdd(sourcePath, false))
		{
			await FailRollbackAsync().ConfigureAwait(false);
			throw new StorageException(
				StorageErrorCode.Unknown,
				$"stage contribution source \"{sourcePath}\": duplicate staged source path");
		}
	}

	public async ValueTask WriteContributionAsync(Contribution contribution, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(contribution);
		EnsureOpen("write contribution");
		if (_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "write contribution: contributions are sealed");
		}
		if (cancellationToken.IsCancellationRequested)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
		}

		try
		{
			var sourcePath = contribution.SourcePath;
			if (!_stagedSources.TryGetValue(sourcePath, out var alreadyWritten) || alreadyWritten)
			{
				throw new StorageException(
					StorageErrorCode.InvalidRequest,
					$"write contribution: source path \"{sourcePath}\" is not staged or already has a contribution");
			}
			_stagedSources[sourcePath] = true;

			var pendingSnapshot = new Snapshot(_workspace, _pendingVersion, DateTimeOffset.MinValue);
			var target = BuildCanonicalResolverTarget(contribution);
			_sessionCache.PutTarget(
				pendingSnapshot,
				new ResolverTargetRequest(contribution.ProjectId, contribution.Metadata.Name, contribution.SourcePath),
				target);

			var (rows, bytes) = PostgresGraphWriteHelper.EstimateContributionSize(contribution);
			if (_contributionBuffer.Count > 0 &&
				((_limits.ContributionBatchRows > 0 && _bufferedContributionRows + rows > _limits.ContributionBatchRows) ||
				 (_limits.ContributionBatchBytes > 0 && _bufferedContributionBytes + bytes > _limits.ContributionBatchBytes)))
			{
				await FlushContributionsAsync(cancellationToken).ConfigureAwait(false);
			}

			_contributionBuffer.Add(contribution);
			_bufferedContributionRows += rows;
			_bufferedContributionBytes += bytes;

			if ((_limits.ContributionBatchRows > 0 && _bufferedContributionRows >= _limits.ContributionBatchRows) ||
				(_limits.ContributionBatchBytes > 0 && _bufferedContributionBytes >= _limits.ContributionBatchBytes) ||
				(_limits.ContributionBatchSources > 0 && _contributionBuffer.Count >= _limits.ContributionBatchSources))
			{
				await FlushContributionsAsync(cancellationToken).ConfigureAwait(false);
			}
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"write contribution: {ex.Message}", ex);
		}
	}

	public async ValueTask SealContributionsAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		EnsureOpen("seal contributions");
		if (_sealed)
		{
			return;
		}

		try
		{
			await FlushContributionsAsync(cancellationToken).ConfigureAwait(false);
			_sealed = true;
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"seal contributions: {ex.Message}", ex);
		}
	}

	public async ValueTask ReplaceContributionDependenciesAsync(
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
			if (contributions.Count == 0)
			{
				return;
			}

			var seen = new HashSet<string>(contributions.Count, StringComparer.Ordinal);
			var sourcePaths = new string[contributions.Count];
			for (var i = 0; i < contributions.Count; i++)
			{
				var sourcePath = contributions[i].SourcePath;
				if (!seen.Add(sourcePath))
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: duplicate source path \"{sourcePath}\"");
				}
				if (!_stagedSources.TryGetValue(sourcePath, out var written))
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: source path \"{sourcePath}\" is not staged");
				}
				if (!written)
				{
					throw new StorageException(StorageErrorCode.InvalidRequest, $"replace contribution dependencies: source path \"{sourcePath}\" has no written contribution");
				}
				sourcePaths[i] = sourcePath;
			}

			await PostgresGraphWriteHelper.ReplaceDependenciesAsync(
				_connection,
				_transaction,
				_workspace,
				_pendingVersion,
				contributions,
				sourcePaths,
				_writeTimings,
				cancellationToken).ConfigureAwait(false);
			_sessionCache.InvalidateWorkspace(_workspace, _pendingVersion);
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"replace contribution dependencies: {ex.Message}", ex);
		}
	}

	public async ValueTask WriteWorkspaceFactsAsync(Facts facts, CancellationToken cancellationToken)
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
			await FailRollbackAsync().ConfigureAwait(false);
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
					await FlushWorkspaceNodesAsync(cancellationToken).ConfigureAwait(false);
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
					await FlushWorkspaceEdgesAsync(cancellationToken).ConfigureAwait(false);
				}
				_workspaceEdgeBuffer.Add(edge);
				_bufferedWorkspaceEdgeBytes += edgeBytes;
			}

			if ((maxRows > 0 && _workspaceNodeBuffer.Count >= maxRows) ||
				(maxBytes > 0 && _bufferedWorkspaceNodeBytes >= maxBytes))
			{
				await FlushWorkspaceNodesAsync(cancellationToken).ConfigureAwait(false);
			}
			if ((maxRows > 0 && _workspaceEdgeBuffer.Count >= maxRows) ||
				(maxBytes > 0 && _bufferedWorkspaceEdgeBytes >= maxBytes))
			{
				await FlushWorkspaceEdgesAsync(cancellationToken).ConfigureAwait(false);
			}

			_workspaceFactsWritten = true;
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"write workspace facts: {ex.Message}", ex);
		}
	}

	public async ValueTask<FactCounts> SealWorkspaceFactsAsync(CancellationToken cancellationToken)
	{
		EnsureOpen("seal workspace facts");
		if (!_sealed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, "seal workspace facts: contributions are not sealed");
		}
		if (cancellationToken.IsCancellationRequested)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
		}

		try
		{
			await FlushWorkspaceNodesAsync(cancellationToken).ConfigureAwait(false);
			await FlushWorkspaceEdgesAsync(cancellationToken).ConfigureAwait(false);
			await CloseMissingSourcesAsync(cancellationToken).ConfigureAwait(false);

			int nodeCount;
			int edgeCount;
			await using (var cmd = PostgresDatabase.CreateCommand(
				_connection,
				_transaction,
				"""
				SELECT
					(SELECT COUNT(*) FROM workspace_nodes WHERE workspace = @workspace AND version = @version),
					(SELECT COUNT(*) FROM workspace_edges WHERE workspace = @workspace AND version = @version);
				"""))
			{
				cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, _workspace);
				cmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)_pendingVersion);
				await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
				if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
				{
					nodeCount = checked((int)reader.GetInt64(0));
					edgeCount = checked((int)reader.GetInt64(1));
				}
				else
				{
					nodeCount = 0;
					edgeCount = 0;
				}
			}

			_workspaceFactsSealed = true;
			return new FactCounts(nodeCount, edgeCount);
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"seal workspace facts: {ex.Message}", ex);
		}
	}

	public async ValueTask<Snapshot> CommitAsync(CommitRequest request, CancellationToken cancellationToken)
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
			await FlushContributionsAsync(cancellationToken).ConfigureAwait(false);
			await FlushWorkspaceNodesAsync(cancellationToken).ConfigureAwait(false);
			await FlushWorkspaceEdgesAsync(cancellationToken).ConfigureAwait(false);
			await CloseMissingSourcesAsync(cancellationToken).ConfigureAwait(false);

			var publishedAt = _store.Database.UtcNow();

			await using (var batch = new NpgsqlBatch(_connection, _transaction))
			{
				var wsCmd = new NpgsqlBatchCommand(
					"INSERT INTO workspaces (workspace, created_at) VALUES (@workspace, @createdAt) ON CONFLICT (workspace) DO NOTHING;");
				wsCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, _workspace);
				wsCmd.Parameters.AddWithValue("createdAt", NpgsqlDbType.TimestampTz, publishedAt);
				batch.BatchCommands.Add(wsCmd);

				var verCmd = new NpgsqlBatchCommand(
					"INSERT INTO graph_versions (workspace, version, published_at) VALUES (@workspace, @version, @publishedAt);");
				verCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, _workspace);
				verCmd.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, (long)_pendingVersion);
				verCmd.Parameters.AddWithValue("publishedAt", NpgsqlDbType.TimestampTz, publishedAt);
				batch.BatchCommands.Add(verCmd);

				_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
			}

			if (_pendingVersion > PostgresSchema.RetainedGraphVersions)
			{
				await PostgresGraphStore.PruneVersionsInTransactionAsync(
					_connection,
					_transaction,
					_workspace,
					_pendingVersion - PostgresSchema.RetainedGraphVersions + 1,
					cancellationToken).ConfigureAwait(false);
			}

			if (_store.NodeFtsEnabled)
			{
				LexicalFlushCount = await PostgresLexical.RebuildLexicalSnapshotAsync(
					_connection,
					_transaction,
					_workspace,
					_pendingVersion,
					_limits,
					cancellationToken).ConfigureAwait(false);
			}

			var commitStarted = Stopwatch.GetTimestamp();
			await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
			var commitDuration = Stopwatch.GetElapsedTime(commitStarted);
			var stagedDuration = Stopwatch.GetElapsedTime(_beganTimestamp);

			_store.OnVersionCommitted(_workspace, _pendingVersion);
			await CloseResourcesAsync(rollback: false).ConfigureAwait(false);

			PostgresGraphWriteHelper.ReportWriteMeasurements(request.StorageWriteMeasurement, _writeTimings);
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.Commit, commitDuration));
			request.Measurement?.Invoke(new PublishMeasurement(PublishMeasurementNames.StagedTransaction, stagedDuration));

			return new Snapshot(_workspace, _pendingVersion, publishedAt);
		}
		catch (Exception ex)
		{
			await FailRollbackAsync().ConfigureAwait(false);
			if (ex is StorageException)
			{
				throw;
			}
			throw new StorageException(StorageErrorCode.Unknown, $"commit contribution session: {ex.Message}", ex);
		}
	}

	public async ValueTask RollbackAsync(CancellationToken cancellationToken)
	{
		if (_closed)
		{
			return;
		}
		await CloseResourcesAsync(rollback: true).ConfigureAwait(false);
	}

	public async ValueTask<IReadOnlyList<ResolverProjection>> GetResolverProjectionPageAsync(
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
		if (_sessionCache.TryGetProjectionPage(pendingSnapshot, request, out var cachedPage) && cachedPage is not null)
		{
			return cachedPage;
		}

		ulong? stagedFilter = null;
		if (_pendingVersion > 1)
		{
			await EnsureStagedSourcesSyncedAsync(cancellationToken).ConfigureAwait(false);
			stagedFilter = _pendingVersion;
		}

		var page = await PostgresResolverProjectionReader.ReadResolverProjectionPageAsync(
			_connection,
			_transaction,
			pendingSnapshot,
			request,
			stagedFilter,
			cancellationToken).ConfigureAwait(false);

		_sessionCache.PutProjectionPage(pendingSnapshot, request, page);
		for (var i = 0; i < page.Count; i++)
		{
			var projection = page[i];
			_sessionCache.PutTarget(
				pendingSnapshot,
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

		if (!_stagedSources.TryGetValue(request.SourcePath, out var written))
		{
			return (null, false);
		}
		if (!written && _pendingVersion == 1)
		{
			return (null, false);
		}

		var pendingSnapshot = new Snapshot(_workspace, _pendingVersion, snapshot.PublishedAt);
		if (_sessionCache.TryGetTarget(pendingSnapshot, request, out var cachedTarget) && cachedTarget is not null)
		{
			return (cachedTarget, true);
		}

		ulong? stagedFilter = null;
		if (_pendingVersion > 1)
		{
			await EnsureStagedSourcesSyncedAsync(cancellationToken).ConfigureAwait(false);
			stagedFilter = _pendingVersion;
		}

		var result = await PostgresResolverProjectionReader.TryReadResolverTargetAsync(
			_connection,
			_transaction,
			pendingSnapshot,
			request,
			stagedFilter,
			cancellationToken).ConfigureAwait(false);
		if (result.Found && result.Target is not null)
		{
			_sessionCache.PutTarget(pendingSnapshot, request, result.Target);
		}
		return result;
	}

	public async ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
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
		ulong? stagedFilter = null;
		if (_pendingVersion > 1)
		{
			await EnsureStagedSourcesSyncedAsync(cancellationToken).ConfigureAwait(false);
			stagedFilter = _pendingVersion;
		}

		var targets = await PostgresResolverProjectionReader.ReadResolverPackagePageAsync(
			_connection,
			_transaction,
			pendingSnapshot,
			request,
			stagedFilter,
			cancellationToken).ConfigureAwait(false);
		for (var i = 0; i < targets.Count; i++)
		{
			var target = targets[i];
			_sessionCache.PutTarget(
				pendingSnapshot,
				new ResolverTargetRequest(target.ProjectId, target.Metadata.Name, target.SourcePath),
				target);
		}
		return targets;
	}

	public void Dispose()
	{
		if (!_closed)
		{
			CloseResourcesSync(rollback: true);
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (!_closed)
		{
			await CloseResourcesAsync(rollback: true).ConfigureAwait(false);
		}
	}

	private async Task FlushContributionsAsync(CancellationToken cancellationToken)
	{
		if (_contributionBuffer.Count == 0)
		{
			return;
		}
		await PostgresGraphWriteHelper.FlushContributionBatchAsync(
			_connection,
			_transaction,
			_workspace,
			_pendingVersion,
			_contributionBuffer,
			_writeTimings,
			cancellationToken).ConfigureAwait(false);
		_contributionBuffer.Clear();
		_bufferedContributionRows = 0;
		_bufferedContributionBytes = 0;
		ContributionFlushCount++;
	}

	private async Task FlushWorkspaceNodesAsync(CancellationToken cancellationToken)
	{
		if (_workspaceNodeBuffer.Count == 0)
		{
			return;
		}
		await PostgresGraphWriteHelper.FlushWorkspaceNodesAsync(
			_connection,
			_transaction,
			_workspace,
			_pendingVersion,
			_workspaceNodeBuffer,
			_writeTimings,
			cancellationToken).ConfigureAwait(false);
		_workspaceNodeBuffer.Clear();
		_bufferedWorkspaceNodeBytes = 0;
		WorkspaceFactFlushCount++;
	}

	private async Task FlushWorkspaceEdgesAsync(CancellationToken cancellationToken)
	{
		if (_workspaceEdgeBuffer.Count == 0)
		{
			return;
		}
		await PostgresGraphWriteHelper.FlushWorkspaceEdgesAsync(
			_connection,
			_transaction,
			_workspace,
			_pendingVersion,
			_workspaceEdgeBuffer,
			_writeTimings,
			cancellationToken).ConfigureAwait(false);
		_workspaceEdgeBuffer.Clear();
		_bufferedWorkspaceEdgeBytes = 0;
		WorkspaceFactFlushCount++;
	}

	private async Task CloseMissingSourcesAsync(CancellationToken cancellationToken)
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
		var stagedPaths = new string[_stagedSources.Count];
		var idx = 0;
		foreach (var path in _stagedSources.Keys)
		{
			stagedPaths[idx++] = path;
		}

		await using var batch = new NpgsqlBatch(_connection, _transaction);
		for (var i = 0; i < PostgresSchema.ContributionTables.Length; i++)
		{
			var table = PostgresSchema.ContributionTables[i];
			var sql = stagedPaths.Length == 0
				? $"UPDATE {table} SET valid_to_version = @priorVersion WHERE workspace = @workspace AND valid_to_version IS NULL;"
				: $"UPDATE {table} SET valid_to_version = @priorVersion WHERE workspace = @workspace AND valid_to_version IS NULL AND NOT (source_path = ANY(@stagedPaths));";
			var cmd = new NpgsqlBatchCommand(sql);
			cmd.Parameters.AddWithValue("priorVersion", NpgsqlDbType.Bigint, priorVersion);
			cmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, _workspace);
			if (stagedPaths.Length > 0)
			{
				cmd.Parameters.AddWithValue("stagedPaths", NpgsqlDbType.Array | NpgsqlDbType.Text, stagedPaths);
			}
			batch.BatchCommands.Add(cmd);
		}

		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		_missingSourcesClosed = true;
	}

	private async Task EnsureStagedSourcesSyncedAsync(CancellationToken cancellationToken)
	{
		if (_stagedTableSynced)
		{
			return;
		}

		var stagedPaths = new string[_stagedSources.Count];
		var writtenFlags = new bool[_stagedSources.Count];
		var idx = 0;
		foreach (var pair in _stagedSources)
		{
			stagedPaths[idx] = pair.Key;
			writtenFlags[idx] = pair.Value;
			idx++;
		}

		await using var batch = new NpgsqlBatch(_connection, _transaction);
		batch.BatchCommands.Add(new NpgsqlBatchCommand(
			"""
			CREATE TEMP TABLE IF NOT EXISTS contribution_session_sources (
				workspace TEXT COLLATE "C" NOT NULL,
				pending_version BIGINT NOT NULL,
				source_path TEXT COLLATE "C" NOT NULL,
				contribution_written BOOLEAN NOT NULL DEFAULT FALSE,
				PRIMARY KEY (workspace, pending_version, source_path)
			) ON COMMIT DROP;
			"""));

		if (stagedPaths.Length > 0)
		{
			var insertCmd = new NpgsqlBatchCommand(
				"""
				INSERT INTO contribution_session_sources (workspace, pending_version, source_path, contribution_written)
				SELECT @workspace, @pendingVersion, u.source_path, u.written
				FROM UNNEST(@sourcePaths, @writtenFlags) AS u(source_path, written)
				ON CONFLICT (workspace, pending_version, source_path) DO UPDATE
					SET contribution_written = EXCLUDED.contribution_written;
				""");
			insertCmd.Parameters.AddWithValue("workspace", NpgsqlDbType.Text, _workspace);
			insertCmd.Parameters.AddWithValue("pendingVersion", NpgsqlDbType.Bigint, (long)_pendingVersion);
			insertCmd.Parameters.AddWithValue("sourcePaths", NpgsqlDbType.Array | NpgsqlDbType.Text, stagedPaths);
			insertCmd.Parameters.AddWithValue("writtenFlags", NpgsqlDbType.Array | NpgsqlDbType.Boolean, writtenFlags);
			batch.BatchCommands.Add(insertCmd);
		}

		_ = await batch.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
		_stagedTableSynced = true;
	}

	private static ResolverTarget BuildCanonicalResolverTarget(Contribution contribution)
	{
		var extensions = DeduplicateSortedStrings(contribution.Metadata.Extensions);
		var metadata = new ExtractorMetadata(contribution.Metadata.Name, contribution.Metadata.Version, extensions);

		var nodes = DeduplicateSortedNodes(contribution.Facts.Nodes);
		var unresolved = DeduplicateSortedUnresolved(contribution.UnresolvedReferences);
		var symbolRefs = DeduplicateSortedSymbolRefs(contribution.SymbolReferences);
		var surfaces = DeduplicateSortedSurfaces(contribution.ExportedSurfaces);
		var diagnostics = DeduplicateSortedDiagnostics(contribution.Diagnostics);

		return new ResolverTarget(
			contribution.ProjectId,
			contribution.SourcePath,
			metadata,
			nodes,
			unresolved,
			symbolRefs,
			surfaces,
			diagnostics);
	}

	private static string[] DeduplicateSortedStrings(IReadOnlyList<string> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		var set = new HashSet<string>(values.Count, StringComparer.Ordinal);
		var list = new List<string>(values.Count);
		for (var i = 0; i < values.Count; i++)
		{
			if (set.Add(values[i]))
			{
				list.Add(values[i]);
			}
		}
		list.Sort(StringComparer.Ordinal);
		return [.. list];
	}

	private static Node[] DeduplicateSortedNodes(IReadOnlyList<Node> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		var set = new HashSet<string>(values.Count, StringComparer.Ordinal);
		var list = new List<Node>(values.Count);
		for (var i = 0; i < values.Count; i++)
		{
			if (set.Add(values[i].Id))
			{
				list.Add(values[i]);
			}
		}
		list.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
		return [.. list];
	}

	private static UnresolvedReference[] DeduplicateSortedUnresolved(IReadOnlyList<UnresolvedReference> values)
	{
		if (values.Count == 0)
		{
			return [];
		}

		var grouped = new Dictionary<(string SourceId, string Target, string Kind), (bool Ambiguous, HashSet<(string Imported, string Exported, string Local)> SeenBindings, List<ModuleBinding> Bindings)>(values.Count);
		var order = new List<(string SourceId, string Target, string Kind)>(values.Count);

		for (var i = 0; i < values.Count; i++)
		{
			var r = values[i];
			var key = (r.SourceId, r.Target, r.Kind);
			if (!grouped.TryGetValue(key, out var entry))
			{
				entry = (
					r.Ambiguous,
					new HashSet<(string Imported, string Exported, string Local)>(r.Bindings.Count),
					new List<ModuleBinding>(r.Bindings.Count));
				grouped[key] = entry;
				order.Add(key);
			}

			for (var j = 0; j < r.Bindings.Count; j++)
			{
				var b = r.Bindings[j];
				if (entry.SeenBindings.Add((b.ImportedName, b.ExportedName, b.LocalName)))
				{
					entry.Bindings.Add(b);
				}
			}
		}

		var list = new List<UnresolvedReference>(order.Count);
		for (var i = 0; i < order.Count; i++)
		{
			var key = order[i];
			var entry = grouped[key];
			entry.Bindings.Sort(static (a, b) =>
			{
				var cmp = StringComparer.Ordinal.Compare(a.ImportedName, b.ImportedName);
				if (cmp != 0)
				{
					return cmp;
				}
				cmp = StringComparer.Ordinal.Compare(a.ExportedName, b.ExportedName);
				return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.LocalName, b.LocalName);
			});
			list.Add(new UnresolvedReference(key.SourceId, key.Target, key.Kind, entry.Ambiguous, entry.Bindings));
		}

		list.Sort(static (a, b) =>
		{
			var cmp = StringComparer.Ordinal.Compare(a.SourceId, b.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = StringComparer.Ordinal.Compare(a.Target, b.Target);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Kind, b.Kind);
		});
		return [.. list];
	}

	private static SymbolReference[] DeduplicateSortedSymbolRefs(IReadOnlyList<SymbolReference> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		var seen = new HashSet<(string SourceId, string Target, string Relation)>(values.Count);
		var list = new List<SymbolReference>(values.Count);
		for (var i = 0; i < values.Count; i++)
		{
			var s = values[i];
			if (seen.Add((s.SourceId, s.Target, s.Relation)))
			{
				list.Add(s);
			}
		}
		list.Sort(static (a, b) =>
		{
			var cmp = StringComparer.Ordinal.Compare(a.SourceId, b.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = StringComparer.Ordinal.Compare(a.Target, b.Target);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Relation, b.Relation);
		});
		return [.. list];
	}

	private static ExportedSurface[] DeduplicateSortedSurfaces(IReadOnlyList<ExportedSurface> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		var seen = new HashSet<(string NodeId, string Name)>(values.Count);
		var list = new List<ExportedSurface>(values.Count);
		for (var i = 0; i < values.Count; i++)
		{
			var s = values[i];
			if (seen.Add((s.NodeId, s.Name)))
			{
				list.Add(s);
			}
		}
		list.Sort(static (a, b) =>
		{
			var cmp = StringComparer.Ordinal.Compare(a.NodeId, b.NodeId);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Name, b.Name);
		});
		return [.. list];
	}

	private static Diagnostic[] DeduplicateSortedDiagnostics(IReadOnlyList<Diagnostic> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		var seen = new HashSet<(string Severity, string Message)>(values.Count);
		var list = new List<Diagnostic>(values.Count);
		for (var i = 0; i < values.Count; i++)
		{
			var d = values[i];
			if (seen.Add((d.Severity, d.Message)))
			{
				list.Add(d);
			}
		}
		list.Sort(static (a, b) =>
		{
			var cmp = StringComparer.Ordinal.Compare(a.Severity, b.Severity);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Message, b.Message);
		});
		return [.. list];
	}

	private void EnsureOpen(string operation)
	{
		if (_closed)
		{
			throw new StorageException(StorageErrorCode.InvalidRequest, $"{operation}: session is closed");
		}
	}

	private Task FailRollbackAsync() =>
		_closed ? Task.CompletedTask : CloseResourcesAsync(rollback: true);

	private async Task CloseResourcesAsync(bool rollback)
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
					await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
				}
				catch (NpgsqlException)
				{
					// Ignore rollback failure when already rolled back or connection closed.
				}
				catch (InvalidOperationException)
				{
					// Ignore rollback failure when transaction is already completed.
				}
			}
		}
		finally
		{
			await _transaction.DisposeAsync().ConfigureAwait(false);
			await _connection.DisposeAsync().ConfigureAwait(false);
		}
	}

	private void CloseResourcesSync(bool rollback)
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
					_transaction.Rollback();
				}
				catch (NpgsqlException)
				{
					// Ignore rollback failure when already rolled back or connection closed.
				}
				catch (InvalidOperationException)
				{
					// Ignore rollback failure when transaction is already completed.
				}
			}
		}
		finally
		{
			_transaction.Dispose();
			_connection.Dispose();
		}
	}
}
