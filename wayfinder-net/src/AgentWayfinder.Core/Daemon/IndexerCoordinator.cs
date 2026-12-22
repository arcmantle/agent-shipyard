using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Daemon;

public sealed class IndexerCoordinatorOptions
{
	public required string WorkspaceRoot { get; init; }

	public TimeSpan DebounceWindow { get; init; } = DebounceChangeQueue.DefaultDebounceWindow;

	public TimeSpan MaxBatchWait { get; init; } = DebounceChangeQueue.DefaultMaxBatchWait;

	public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(1);

	public TimeSpan RetryMaxDelay { get; init; } = TimeSpan.FromMinutes(1);

	public bool EnableFileWatcher { get; init; } = true;

	public bool RunInitialIndexOnStart { get; init; } = true;

	public bool RetainCatalogUnits { get; init; }

	public IReadOnlyList<string> ConfiguredRoots { get; init; } = [];

	public string? EndpointOverride { get; init; }

	public TimeProvider? TimeProvider { get; init; }

	public Func<IReadOnlyList<string>, CancellationToken, ValueTask<Snapshot>>? PublishBatchOverride { get; init; }
}

public sealed class IndexerCoordinator : IIndexerCoordinator
{
	private readonly IGraphStore? _store;
	private readonly WorkspaceIndexer? _indexer;
	private readonly IndexerCoordinatorOptions _options;
	private readonly string _workspaceRoot;
	private readonly TimeProvider _timeProvider;
	private readonly Lock _sync = new();
	private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

	private string _state = IndexerStates.Stopped;
	private bool _running;
	private bool _disposed;
	private ulong _graphVersion;
	private DateTimeOffset? _startedAt;
	private DateTimeOffset? _lastIndexedAt;
	private string _lastError = string.Empty;
	private string _lastEndpoint;
	private TimeSpan _currentRetryDelay;

	private WorkspaceFileLock? _fileLock;
	private DebounceChangeQueue? _queue;
	private FileSystemWatcher? _watcher;
	private CancellationTokenSource? _waitCts;
	private CancellationTokenSource? _publishCts;
	private Task? _loopTask;

	public IndexerCoordinator(
		IGraphStore store,
		WorkspaceIndexer indexer,
		IndexerCoordinatorOptions options)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(indexer);
		ArgumentNullException.ThrowIfNull(options);
		ArgumentException.ThrowIfNullOrEmpty(options.WorkspaceRoot);

		_store = store;
		_indexer = indexer;
		_options = options;
		_workspaceRoot = Path.GetFullPath(options.WorkspaceRoot);
		_timeProvider = options.TimeProvider ?? TimeProvider.System;
		_lastEndpoint = !string.IsNullOrEmpty(options.EndpointOverride)
			? options.EndpointOverride
			: IndexerSocketPath.Resolve(_workspaceRoot);
	}

	public IndexerCoordinator(IndexerCoordinatorOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		ArgumentException.ThrowIfNullOrEmpty(options.WorkspaceRoot);
		if (options.PublishBatchOverride is null)
		{
			throw new ArgumentException("PublishBatchOverride is required when no store and indexer are supplied.", nameof(options));
		}

		_options = options;
		_workspaceRoot = Path.GetFullPath(options.WorkspaceRoot);
		_timeProvider = options.TimeProvider ?? TimeProvider.System;
		_lastEndpoint = !string.IsNullOrEmpty(options.EndpointOverride)
			? options.EndpointOverride
			: IndexerSocketPath.Resolve(_workspaceRoot);
	}

	public async ValueTask StartAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			ObjectDisposedException.ThrowIf(_disposed, this);
			if (_running)
			{
				return;
			}

			lock (_sync)
			{
				_state = IndexerStates.Starting;
				_lastError = string.Empty;
			}

			WorkspaceFileLock? acquiredLock = null;
			DebounceChangeQueue? queue = null;
			FileSystemWatcher? watcher = null;
			CancellationTokenSource? waitCts = null;
			CancellationTokenSource? publishCts = null;

			try
			{
				acquiredLock = WorkspaceFileLock.Acquire(_workspaceRoot, _options.EndpointOverride);
				await InitializeSnapshotAsync(cancellationToken).ConfigureAwait(false);

				queue = new DebounceChangeQueue(
					_options.DebounceWindow,
					_options.MaxBatchWait,
					_workspaceRoot,
					_timeProvider);
				waitCts = new CancellationTokenSource();
				publishCts = new CancellationTokenSource();

				if (_options.EnableFileWatcher && Directory.Exists(_workspaceRoot))
				{
					watcher = CreateFileWatcher(queue);
				}

				var startedAt = _timeProvider.GetUtcNow();
				lock (_sync)
				{
					_fileLock = acquiredLock;
					_lastEndpoint = acquiredLock.Endpoint;
					_queue = queue;
					_watcher = watcher;
					_waitCts = waitCts;
					_publishCts = publishCts;
					_startedAt = startedAt;
					_currentRetryDelay = TimeSpan.Zero;
					_running = true;
					_state = IndexerStates.Idle;
				}

				var loopQueue = queue;
				var waitToken = waitCts.Token;
				var publishToken = publishCts.Token;
				_loopTask = Task.Run(() => RunLoopAsync(loopQueue, waitToken, publishToken), CancellationToken.None);

				acquiredLock = null;
				queue = null;
				watcher = null;
				waitCts = null;
				publishCts = null;
			}
			catch (OperationCanceledException)
			{
				lock (_sync)
				{
					_state = IndexerStates.Stopped;
				}
				throw;
			}
			catch (ExistingIndexerOwnerException)
			{
				lock (_sync)
				{
					_state = IndexerStates.Stopped;
				}
				throw;
			}
			catch (Exception ex)
			{
				lock (_sync)
				{
					_state = IndexerStates.Failed;
					_lastError = ex.Message;
				}
				throw;
			}
			finally
			{
				watcher?.Dispose();
				publishCts?.Dispose();
				waitCts?.Dispose();
				queue?.Dispose();
				acquiredLock?.Dispose();
			}
		}
		finally
		{
			_lifecycleGate.Release();
		}
	}

	public ValueTask EnqueueChangedPathsAsync(
		IReadOnlyList<string> paths,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(paths);
		cancellationToken.ThrowIfCancellationRequested();

		DebounceChangeQueue? queue;
		lock (_sync)
		{
			if (!_running || _queue is null || _state == IndexerStates.Stopping)
			{
				throw new InvalidOperationException("Workspace indexer is not running.");
			}
			queue = _queue;
		}

		queue.Enqueue(paths);
		return ValueTask.CompletedTask;
	}

	public ValueTask<IndexerStatus> GetStatusAsync(CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		lock (_sync)
		{
			return ValueTask.FromResult(new IndexerStatus
			{
				Workspace = _workspaceRoot,
				State = _state,
				Running = _running,
				ProcessId = _running ? Environment.ProcessId : 0,
				Endpoint = _fileLock?.Endpoint ?? _lastEndpoint,
				GraphVersion = _graphVersion,
				QueuedChanges = _queue?.PendingCount ?? 0,
				StartedAt = _startedAt,
				LastIndexedAt = _lastIndexedAt,
				LastError = _lastError,
			});
		}
	}

	public async ValueTask StopAsync(CancellationToken cancellationToken)
	{
		if (_disposed)
		{
			return;
		}

		await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			await StopCoreAsync(cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			_lifecycleGate.Release();
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (_disposed)
		{
			return;
		}

		await _lifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
		try
		{
			if (_disposed)
			{
				return;
			}
			await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
			_disposed = true;
		}
		finally
		{
			_lifecycleGate.Release();
		}

		_lifecycleGate.Dispose();
	}

	private async ValueTask InitializeSnapshotAsync(CancellationToken cancellationToken)
	{
		if (_store is null || _indexer is null || !_options.RunInitialIndexOnStart)
		{
			return;
		}

		try
		{
			var existing = await _store.OpenSnapshotAsync(new OpenSnapshotRequest(_workspaceRoot), cancellationToken).ConfigureAwait(false);
			lock (_sync)
			{
				_graphVersion = existing.Version;
				_lastIndexedAt = existing.PublishedAt;
			}
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.WorkspaceNotFound)
		{
			lock (_sync)
			{
				_state = IndexerStates.Indexing;
			}

			try
			{
				var result = await _indexer.IndexAsync(
					_store,
					new IndexRequest
					{
						Root = _workspaceRoot,
						ConfiguredRoots = _options.ConfiguredRoots,
						RetainCatalogUnits = _options.RetainCatalogUnits,
					},
					cancellationToken).ConfigureAwait(false);

				lock (_sync)
				{
					_graphVersion = result.Snapshot.Version;
					_lastIndexedAt = result.Snapshot.PublishedAt == default
						? _timeProvider.GetUtcNow()
						: result.Snapshot.PublishedAt;
				}
			}
			catch (InvalidOperationException indexEx) when (indexEx.Message.Contains("no supported source files", StringComparison.OrdinalIgnoreCase))
			{
				// Empty workspace: remain idle until source files are added.
			}
		}
	}

	private async Task RunLoopAsync(
		DebounceChangeQueue queue,
		CancellationToken waitToken,
		CancellationToken publishToken)
	{
		while (!waitToken.IsCancellationRequested)
		{
			IReadOnlyList<string> batch;
			try
			{
				batch = await queue.DequeueBatchAsync(waitToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (waitToken.IsCancellationRequested)
			{
				break;
			}

			if (batch.Count == 0)
			{
				break;
			}

			lock (_sync)
			{
				_state = IndexerStates.Indexing;
			}

			try
			{
				var snapshot = await PublishBatchCoreAsync(batch, publishToken).ConfigureAwait(false);
				var indexedAt = snapshot.PublishedAt == default ? _timeProvider.GetUtcNow() : snapshot.PublishedAt;
				lock (_sync)
				{
					_graphVersion = snapshot.Version;
					_lastIndexedAt = indexedAt;
					_lastError = string.Empty;
					_currentRetryDelay = TimeSpan.Zero;
					if (_state == IndexerStates.Indexing)
					{
						_state = IndexerStates.Idle;
					}
				}
			}
			catch (OperationCanceledException) when (publishToken.IsCancellationRequested || waitToken.IsCancellationRequested)
			{
				break;
			}
#pragma warning disable CA1031 // Background single-writer loop must retain failed batches and retry instead of crashing.
			catch (Exception ex)
#pragma warning restore CA1031
			{
				TimeSpan retryDelay;
				lock (_sync)
				{
					_lastError = ex.Message;
					if (_state == IndexerStates.Indexing)
					{
						_state = IndexerStates.Idle;
					}

					var baseDelay = _options.RetryBaseDelay > TimeSpan.Zero
						? _options.RetryBaseDelay
						: TimeSpan.FromMilliseconds(10);
					var maxDelay = _options.RetryMaxDelay >= baseDelay ? _options.RetryMaxDelay : baseDelay;
					if (_currentRetryDelay == TimeSpan.Zero)
					{
						_currentRetryDelay = baseDelay;
					}
					else
					{
						var doubled = _currentRetryDelay + _currentRetryDelay;
						_currentRetryDelay = doubled > maxDelay ? maxDelay : doubled;
					}
					retryDelay = _currentRetryDelay;
				}

				queue.RequeueFront(batch);

				try
				{
					await Task.Delay(retryDelay, _timeProvider, waitToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException) when (waitToken.IsCancellationRequested)
				{
					break;
				}
			}
		}
	}

	private ValueTask<Snapshot> PublishBatchCoreAsync(
		IReadOnlyList<string> batch,
		CancellationToken cancellationToken)
	{
		if (_options.PublishBatchOverride is not null)
		{
			return _options.PublishBatchOverride(batch, cancellationToken);
		}

		return _indexer!.PublishBatchAsync(
			_store!,
			new IndexBatchRequest
			{
				Root = _workspaceRoot,
				ConfiguredRoots = _options.ConfiguredRoots,
				RetainCatalogUnits = _options.RetainCatalogUnits,
				ChangedPaths = batch,
			},
			cancellationToken);
	}

	private async ValueTask StopCoreAsync(CancellationToken cancellationToken)
	{
		FileSystemWatcher? watcher;
		DebounceChangeQueue? queue;
		CancellationTokenSource? waitCts;
		CancellationTokenSource? publishCts;
		Task? loopTask;
		WorkspaceFileLock? fileLock;

		lock (_sync)
		{
			if (!_running && _fileLock is null)
			{
				_state = IndexerStates.Stopped;
				return;
			}

			_state = IndexerStates.Stopping;
			watcher = _watcher;
			_watcher = null;
			queue = _queue;
			waitCts = _waitCts;
			_waitCts = null;
			publishCts = _publishCts;
			_publishCts = null;
			loopTask = _loopTask;
			_loopTask = null;
			fileLock = _fileLock;
		}

		if (watcher is not null)
		{
			watcher.EnableRaisingEvents = false;
			watcher.Dispose();
		}

		queue?.Complete(dropPending: true);
		if (waitCts is not null)
		{
			await waitCts.CancelAsync().ConfigureAwait(false);
		}

		if (loopTask is not null)
		{
			using var registration = cancellationToken.Register(
				static state => TryCancel((CancellationTokenSource?)state),
				publishCts);

			try
			{
				await loopTask.ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				// Expected during shutdown cancellation.
			}
		}

		publishCts?.Dispose();
		waitCts?.Dispose();
		queue?.Dispose();
		fileLock?.Dispose();

		lock (_sync)
		{
			_fileLock = null;
			_queue = null;
			_running = false;
			_state = IndexerStates.Stopped;
		}
	}

	private FileSystemWatcher CreateFileWatcher(DebounceChangeQueue queue)
	{
		var watcher = new FileSystemWatcher(_workspaceRoot)
		{
			IncludeSubdirectories = true,
			NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName | NotifyFilters.Size,
		};

		FileSystemEventHandler onChanged = (_, e) => TryEnqueueWatcherPath(queue, e.FullPath);
		RenamedEventHandler onRenamed = (_, e) =>
		{
			TryEnqueueWatcherPath(queue, e.OldFullPath);
			TryEnqueueWatcherPath(queue, e.FullPath);
		};
		ErrorEventHandler onError = (_, e) =>
		{
			var message = e.GetException()?.Message ?? "file system watcher error";
			lock (_sync)
			{
				_lastError = message;
			}
		};

		watcher.Changed += onChanged;
		watcher.Created += onChanged;
		watcher.Deleted += onChanged;
		watcher.Renamed += onRenamed;
		watcher.Error += onError;
		watcher.EnableRaisingEvents = true;
		return watcher;
	}

	private void TryEnqueueWatcherPath(DebounceChangeQueue queue, string fullPath)
	{
		if (string.IsNullOrEmpty(fullPath))
		{
			return;
		}

		string relative;
		try
		{
			relative = DebounceChangeQueue.NormalizePath(_workspaceRoot, fullPath);
		}
		catch (ArgumentException)
		{
			return;
		}

		if (IsIgnoredWatcherPath(relative))
		{
			return;
		}

		queue.Enqueue([relative]);
	}

	private static bool IsIgnoredWatcherPath(string relativePath)
	{
		var segments = relativePath.Split('/');
		for (var i = 0; i < segments.Length; i++)
		{
			var segment = segments[i];
			if (segment is WayfinderPaths.ShipyardDirectory or ".git" or "node_modules" or "bin" or "obj")
			{
				return true;
			}
		}
		return false;
	}

	private static void TryCancel(CancellationTokenSource? cts)
	{
		if (cts is null)
		{
			return;
		}

		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// Already disposed during shutdown.
		}
	}
}
