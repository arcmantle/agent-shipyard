using System.Net.Sockets;
using AgentWayfinder.Core.Configuration;

namespace AgentWayfinder.Core.Daemon;

public static class IndexerLifecycle
{
	public static ValueTask<IndexerStatus> GetStatusAsync(
		string workspaceRoot,
		CancellationToken cancellationToken = default) =>
		GetStatusAsync(workspaceRoot, endpointOverride: null, cancellationToken);

	public static async ValueTask<IndexerStatus> GetStatusAsync(
		string workspaceRoot,
		string? endpointOverride,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		var fullRoot = Path.GetFullPath(workspaceRoot);

		try
		{
			return await IndexerControlClient.GetStatusAsync(fullRoot, endpointOverride, cancellationToken).ConfigureAwait(false);
		}
		catch (SocketException)
		{
			CleanupStaleSocketIfUnlocked(fullRoot, endpointOverride);
			return CreateStoppedStatus(fullRoot, endpointOverride);
		}
		catch (IOException)
		{
			CleanupStaleSocketIfUnlocked(fullRoot, endpointOverride);
			return CreateStoppedStatus(fullRoot, endpointOverride);
		}
	}

	public static ValueTask<IndexerStatus> StopAsync(
		string workspaceRoot,
		CancellationToken cancellationToken = default) =>
		StopAsync(workspaceRoot, endpointOverride: null, cancellationToken);

	public static async ValueTask<IndexerStatus> StopAsync(
		string workspaceRoot,
		string? endpointOverride,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		var fullRoot = Path.GetFullPath(workspaceRoot);

		try
		{
			return await IndexerControlClient.StopAsync(fullRoot, endpointOverride, cancellationToken).ConfigureAwait(false);
		}
		catch (SocketException)
		{
			CleanupStaleSocketIfUnlocked(fullRoot, endpointOverride);
			return CreateStoppedStatus(fullRoot, endpointOverride);
		}
		catch (IOException)
		{
			CleanupStaleSocketIfUnlocked(fullRoot, endpointOverride);
			return CreateStoppedStatus(fullRoot, endpointOverride);
		}
	}

	public static ValueTask<IndexerStatus> EnqueueAsync(
		string workspaceRoot,
		IReadOnlyList<string> paths,
		CancellationToken cancellationToken = default) =>
		IndexerControlClient.EnqueueAsync(workspaceRoot, paths, endpointOverride: null, cancellationToken);

	public static ValueTask<IndexerStatus> EnqueueAsync(
		string workspaceRoot,
		IReadOnlyList<string> paths,
		string? endpointOverride,
		CancellationToken cancellationToken = default) =>
		IndexerControlClient.EnqueueAsync(workspaceRoot, paths, endpointOverride, cancellationToken);

	private static void CleanupStaleSocketIfUnlocked(string fullRoot, string? endpointOverride)
	{
		var lockPath = Path.Combine(WayfinderPaths.Directory(fullRoot), WayfinderPaths.LockFileName);
		if (WorkspaceFileLock.IsLockHeld(lockPath))
		{
			return;
		}

		var canonical = IndexerSocketPath.CanonicalEndpoint(fullRoot);
		var resolved = IndexerSocketPath.Resolve(fullRoot);

		IndexerControlServer.TryDeleteSocketFile(canonical);
		if (!string.Equals(resolved, canonical, StringComparison.Ordinal))
		{
			IndexerControlServer.TryDeleteSocketFile(resolved);
		}

		if (!string.IsNullOrEmpty(endpointOverride))
		{
			IndexerControlServer.TryDeleteSocketFile(endpointOverride);
		}
	}

	private static IndexerStatus CreateStoppedStatus(string fullRoot, string? endpointOverride) =>
		new()
		{
			Workspace = fullRoot,
			State = IndexerStates.Stopped,
			Running = false,
			ProcessId = 0,
			Endpoint = !string.IsNullOrEmpty(endpointOverride)
				? endpointOverride
				: IndexerSocketPath.Resolve(fullRoot),
		};
}
