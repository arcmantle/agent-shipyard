using System.Diagnostics.CodeAnalysis;

namespace AgentWayfinder.Core.Daemon;

[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Type explicitly models a debounced change queue.")]
public sealed class DebounceChangeQueue : IDisposable
{
	public static readonly TimeSpan DefaultDebounceWindow = TimeSpan.FromMilliseconds(250);
	public static readonly TimeSpan DefaultMaxBatchWait = TimeSpan.FromSeconds(2);

	private readonly Lock _sync = new();
	private readonly List<string> _pending = [];
	private readonly HashSet<string> _pendingSet = new(StringComparer.Ordinal);
	private readonly TimeSpan _debounceWindow;
	private readonly TimeSpan _maxBatchWait;
	private readonly string? _workspaceRoot;
	private readonly TimeProvider _timeProvider;
	private readonly SemaphoreSlim _itemSignal = new(0, 1);
	private readonly CancellationTokenSource _completeCts = new();

	private long _firstEnqueuedTimestamp;
	private long _lastEnqueuedTimestamp;
	private bool _completed;
	private bool _disposed;

	public DebounceChangeQueue(
		TimeSpan? debounceWindow = null,
		TimeSpan? maxBatchWait = null,
		string? workspaceRoot = null,
		TimeProvider? timeProvider = null)
	{
		var resolvedDebounce = debounceWindow ?? DefaultDebounceWindow;
		if (resolvedDebounce < TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(debounceWindow), "Debounce window cannot be negative.");
		}

		var resolvedMaxWait = maxBatchWait ?? DefaultMaxBatchWait;
		if (resolvedMaxWait < TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(maxBatchWait), "Max batch wait cannot be negative.");
		}

		if (resolvedMaxWait < resolvedDebounce)
		{
			resolvedMaxWait = resolvedDebounce;
		}

		_debounceWindow = resolvedDebounce;
		_maxBatchWait = resolvedMaxWait;
		_workspaceRoot = string.IsNullOrEmpty(workspaceRoot) ? null : Path.GetFullPath(workspaceRoot);
		_timeProvider = timeProvider ?? TimeProvider.System;
	}

	public int PendingCount
	{
		get
		{
			lock (_sync)
			{
				return _pending.Count;
			}
		}
	}

	public void Enqueue(IReadOnlyList<string> paths)
	{
		ArgumentNullException.ThrowIfNull(paths);
		if (paths.Count == 0)
		{
			return;
		}

		var normalized = new List<string>(paths.Count);
		for (var i = 0; i < paths.Count; i++)
		{
			normalized.Add(NormalizePath(_workspaceRoot, paths[i]));
		}

		var shouldSignal = false;
		lock (_sync)
		{
			if (_completed || _disposed)
			{
				return;
			}

			var now = _timeProvider.GetTimestamp();
			var wasEmpty = _pending.Count == 0;
			var addedAny = false;
			for (var i = 0; i < normalized.Count; i++)
			{
				var path = normalized[i];
				if (_pendingSet.Add(path))
				{
					_pending.Add(path);
					addedAny = true;
				}
			}

			if (addedAny || _pending.Count > 0)
			{
				if (wasEmpty && _pending.Count > 0)
				{
					_firstEnqueuedTimestamp = now;
					shouldSignal = true;
				}
				_lastEnqueuedTimestamp = now;
			}
		}

		if (shouldSignal)
		{
			SignalItem();
		}
	}

	internal void RequeueFront(IReadOnlyList<string> paths)
	{
		ArgumentNullException.ThrowIfNull(paths);
		if (paths.Count == 0)
		{
			return;
		}

		var shouldSignal = false;
		lock (_sync)
		{
			if (_completed || _disposed)
			{
				return;
			}

			var wasEmpty = _pending.Count == 0;
			var merged = new List<string>(paths.Count + _pending.Count);
			var seen = new HashSet<string>(paths.Count + _pending.Count, StringComparer.Ordinal);
			for (var i = 0; i < paths.Count; i++)
			{
				if (seen.Add(paths[i]))
				{
					merged.Add(paths[i]);
				}
			}
			for (var i = 0; i < _pending.Count; i++)
			{
				if (seen.Add(_pending[i]))
				{
					merged.Add(_pending[i]);
				}
			}

			_pending.Clear();
			_pending.AddRange(merged);
			_pendingSet.Clear();
			foreach (var item in merged)
			{
				_pendingSet.Add(item);
			}

			var now = _timeProvider.GetTimestamp();
			if (wasEmpty && _pending.Count > 0)
			{
				_firstEnqueuedTimestamp = now;
				shouldSignal = true;
			}
			_lastEnqueuedTimestamp = now;
		}

		if (shouldSignal)
		{
			SignalItem();
		}
	}

	public async ValueTask<IReadOnlyList<string>> DequeueBatchAsync(CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			bool hasItems;
			bool isCompleted;
			lock (_sync)
			{
				hasItems = _pending.Count > 0;
				isCompleted = _completed;
			}

			if (hasItems)
			{
				break;
			}

			if (isCompleted)
			{
				return [];
			}

			using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _completeCts.Token);
			try
			{
				await _itemSignal.WaitAsync(waitCts.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completed)
			{
				// Queue completed while waiting; re-check pending items in the next iteration.
			}
		}

		while (true)
		{
			cancellationToken.ThrowIfCancellationRequested();

			TimeSpan remainingWait;
			lock (_sync)
			{
				if (_pending.Count == 0)
				{
					return [];
				}

				if (_completed || _debounceWindow == TimeSpan.Zero)
				{
					return DrainLocked();
				}

				var now = _timeProvider.GetTimestamp();
				var sinceLast = _timeProvider.GetElapsedTime(_lastEnqueuedTimestamp, now);
				var sinceFirst = _timeProvider.GetElapsedTime(_firstEnqueuedTimestamp, now);
				var remainingDebounce = _debounceWindow - sinceLast;
				var remainingMaxWait = _maxBatchWait - sinceFirst;
				remainingWait = remainingDebounce < remainingMaxWait ? remainingDebounce : remainingMaxWait;

				if (remainingWait <= TimeSpan.Zero)
				{
					return DrainLocked();
				}
			}

			using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _completeCts.Token);
			try
			{
				await Task.Delay(remainingWait, _timeProvider, delayCts.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _completed)
			{
				lock (_sync)
				{
					return DrainLocked();
				}
			}
		}
	}

	public void Complete()
	{
		Complete(dropPending: false);
	}

	internal void Complete(bool dropPending)
	{
		var shouldSignal = false;
		lock (_sync)
		{
			if (dropPending)
			{
				_pending.Clear();
				_pendingSet.Clear();
				_firstEnqueuedTimestamp = 0;
				_lastEnqueuedTimestamp = 0;
			}

			if (!_completed)
			{
				_completed = true;
				shouldSignal = true;
			}
		}

		if (shouldSignal && !_disposed)
		{
			try
			{
				_completeCts.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// Disposed concurrently.
			}
			SignalItem();
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;

		lock (_sync)
		{
			_completed = true;
		}

		_completeCts.Cancel();
		_completeCts.Dispose();
		_itemSignal.Dispose();
	}

	internal static string NormalizePath(string? workspaceRoot, string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			throw new ArgumentException("Event path is required.", nameof(path));
		}

		if (workspaceRoot is null)
		{
			return path.Replace('\\', '/').Trim();
		}

		var candidate = Path.IsPathRooted(path)
			? Path.GetFullPath(path)
			: Path.GetFullPath(Path.Combine(workspaceRoot, path));
		var relative = Path.GetRelativePath(workspaceRoot, candidate);
		if (relative == "." ||
			relative == ".." ||
			Path.IsPathRooted(relative) ||
			relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
			relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
		{
			throw new ArgumentException($"Event path \"{path}\" is outside workspace \"{workspaceRoot}\".", nameof(path));
		}

		return relative.Replace('\\', '/');
	}

	private string[] DrainLocked()
	{
		if (_pending.Count == 0)
		{
			return [];
		}

		var batch = _pending.ToArray();
		_pending.Clear();
		_pendingSet.Clear();
		_firstEnqueuedTimestamp = 0;
		_lastEnqueuedTimestamp = 0;
		return batch;
	}

	private void SignalItem()
	{
		try
		{
			if (_itemSignal.CurrentCount == 0)
			{
				_itemSignal.Release();
			}
		}
		catch (SemaphoreFullException)
		{
			// Already signaled.
		}
		catch (ObjectDisposedException)
		{
			// Disposed concurrently.
		}
	}
}
