namespace AgentWayfinder.Core.Daemon;

public static class IndexerStates
{
	public const string Stopped = "stopped";
	public const string Starting = "starting";
	public const string Idle = "idle";
	public const string Indexing = "indexing";
	public const string Stopping = "stopping";
	public const string Failed = "failed";
}

public sealed record IndexerStatus
{
	public required string Workspace { get; init; }

	public required string State { get; init; }

	public bool Running { get; init; }

	public int ProcessId { get; init; }

	public string Endpoint { get; init; } = string.Empty;

	public ulong GraphVersion { get; init; }

	public int QueuedChanges { get; init; }

	public DateTimeOffset? StartedAt { get; init; }

	public DateTimeOffset? LastIndexedAt { get; init; }

	public string LastError { get; init; } = string.Empty;
}

public interface IWorkspaceFileLock : IDisposable
{
	string LockPath { get; }

	string Endpoint { get; }
}

public sealed class ExistingIndexerOwnerException : Exception
{
	public ExistingIndexerOwnerException()
	{
		Endpoint = string.Empty;
	}

	public ExistingIndexerOwnerException(string message)
		: base(message)
	{
		Endpoint = string.Empty;
	}

	public ExistingIndexerOwnerException(string message, Exception innerException)
		: base(message, innerException)
	{
		Endpoint = string.Empty;
	}

	public ExistingIndexerOwnerException(string endpoint, bool isEndpoint)
		: base($"workspace indexer is already running at \"{endpoint}\"")
	{
		Endpoint = isEndpoint ? endpoint : string.Empty;
	}

	public string Endpoint { get; }
}

public interface IIndexerCoordinator : IAsyncDisposable
{
	ValueTask StartAsync(CancellationToken cancellationToken);

	ValueTask EnqueueChangedPathsAsync(
		IReadOnlyList<string> paths,
		CancellationToken cancellationToken);

	ValueTask<IndexerStatus> GetStatusAsync(CancellationToken cancellationToken);

	ValueTask StopAsync(CancellationToken cancellationToken);
}
