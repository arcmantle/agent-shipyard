using System.Threading.Channels;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Daemon;

public sealed class IndexerControlTests
{
	[Test]
	public async Task ControlServer_HandlesStatusEnqueueAndStopOverLocalSocket()
	{
		using var workspace = new DaemonTestWorkspace();
		var publishedBatches = Channel.CreateUnbounded<IReadOnlyList<string>>();
		ulong version = 0;

		await using var coordinator = new IndexerCoordinator(
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				DebounceWindow = TimeSpan.FromMilliseconds(10),
				MaxBatchWait = TimeSpan.FromMilliseconds(50),
				EnableFileWatcher = false,
				PublishBatchOverride = (paths, _) =>
				{
					var next = Interlocked.Increment(ref version);
					publishedBatches.Writer.TryWrite(paths);
					return ValueTask.FromResult(new Snapshot(workspace.Root, next, DateTimeOffset.UtcNow));
				},
			});

		await using var server = new IndexerControlServer(coordinator, idleTimeout: TimeSpan.FromMinutes(1));
		await server.StartAsync(CancellationToken.None);

		var status = await IndexerLifecycle.GetStatusAsync(workspace.Root, CancellationToken.None);
		await Assert.That(status.Running).IsTrue();
		await Assert.That(status.Workspace).IsEqualTo(workspace.Root);
		await Assert.That(status.Endpoint).IsEqualTo(server.Endpoint);

		var enqueueResponse = await IndexerControlClient.EnqueueAsync(
			workspace.Root,
			["src/changed.ts", "src/other.ts"],
			CancellationToken.None);
		await Assert.That(enqueueResponse.Running).IsTrue();

		var batch = await publishedBatches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
		await Assert.That(batch.ToArray()).IsEquivalentTo(["src/changed.ts", "src/other.ts"]);

		var afterPublish = await IndexerControlClient.GetStatusAsync(workspace.Root, CancellationToken.None);
		await Assert.That(afterPublish.GraphVersion).IsEqualTo(1UL);

		var stopStatus = await IndexerLifecycle.StopAsync(workspace.Root, CancellationToken.None);
		await Assert.That(stopStatus.Running).IsFalse();
		await Assert.That(stopStatus.State).IsEqualTo(IndexerStates.Stopped);
		await Assert.That(File.Exists(server.Endpoint)).IsFalse();

		using var lockAfterStop = WorkspaceFileLock.Acquire(workspace.Root);
		await Assert.That(lockAfterStop.Endpoint).IsEqualTo(server.Endpoint);
	}

	[Test]
	public async Task ControlServer_ShutsDownCleanlyAfterIdleTimeout()
	{
		using var workspace = new DaemonTestWorkspace();

		await using var coordinator = new IndexerCoordinator(
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				EnableFileWatcher = false,
				PublishBatchOverride = (_, _) => ValueTask.FromResult(new Snapshot(workspace.Root, 1UL, DateTimeOffset.UtcNow)),
			});

		await using var server = new IndexerControlServer(coordinator, idleTimeout: TimeSpan.FromMilliseconds(50));
		await server.RunAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));

		var status = await coordinator.GetStatusAsync(CancellationToken.None);
		await Assert.That(status.Running).IsFalse();
		await Assert.That(File.Exists(server.Endpoint)).IsFalse();

		using var owner = WorkspaceFileLock.Acquire(workspace.Root);
		await Assert.That(owner.Endpoint).IsEqualTo(server.Endpoint);
	}

	[Test]
	public async Task Lifecycle_CleansUpStaleSocketWhenUnlocked_AndPreservesWhenLocked()
	{
		using var workspace = new DaemonTestWorkspace();
		var endpoint = IndexerSocketPath.Resolve(workspace.Root);
		var socketDir = Path.GetDirectoryName(endpoint);
		if (!string.IsNullOrEmpty(socketDir))
		{
			Directory.CreateDirectory(socketDir);
		}

		// Stale socket file with no lock held should be cleaned up.
		await File.WriteAllTextAsync(endpoint, "stale");
		await Assert.That(File.Exists(endpoint)).IsTrue();

		var stoppedStatus = await IndexerLifecycle.GetStatusAsync(workspace.Root, CancellationToken.None);
		await Assert.That(stoppedStatus.Running).IsFalse();
		await Assert.That(stoppedStatus.State).IsEqualTo(IndexerStates.Stopped);
		await Assert.That(File.Exists(endpoint)).IsFalse();

		// Calling StopAsync when no daemon is active also succeeds cleanly.
		var stopWhenStopped = await IndexerLifecycle.StopAsync(workspace.Root, CancellationToken.None);
		await Assert.That(stopWhenStopped.Running).IsFalse();
		await Assert.That(stopWhenStopped.State).IsEqualTo(IndexerStates.Stopped);

		// When a live lock IS held, stale socket cleanup must NOT delete the endpoint file.
		using var liveLock = WorkspaceFileLock.Acquire(workspace.Root);
		await File.WriteAllTextAsync(endpoint, "placeholder-while-starting");
		var statusWhileLocked = await IndexerLifecycle.GetStatusAsync(workspace.Root, CancellationToken.None);
		await Assert.That(statusWhileLocked.Running).IsFalse();
		await Assert.That(File.Exists(endpoint)).IsTrue();
	}

	[Test]
	public async Task SocketPath_UsesCanonicalForShortPathsAndShortHashForLongPaths()
	{
		var shortRoot = OperatingSystem.IsWindows() ? @"C:\wf" : "/wf";
		var shortResolved = IndexerSocketPath.Resolve(shortRoot);
		await Assert.That(shortResolved).IsEqualTo(IndexerSocketPath.CanonicalEndpoint(shortRoot));

		var longSegment = new string('a', 80);
		var longRoot = Path.Combine(AppContext.BaseDirectory, longSegment, longSegment);
		var longResolved = IndexerSocketPath.Resolve(longRoot);
		await Assert.That(System.Text.Encoding.UTF8.GetByteCount(longResolved))
			.IsLessThanOrEqualTo(IndexerSocketPath.MaxUnixSocketPathBytes);
		await Assert.That(longResolved).EndsWith(".sock");
	}
}
