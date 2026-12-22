using System.Threading.Channels;
using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Daemon;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;

namespace AgentWayfinder.Tests.Daemon;

public sealed class IndexerCoordinatorTests
{
	[Test]
	public async Task Coordinator_RunsInitialIndexPublishesIncrementalBatchAndStopsGracefully()
	{
		using var workspace = new DaemonTestWorkspace();
		workspace.WriteFile("package.json", """{"name":"daemon-demo"}""");
		workspace.WriteFile("src/util.ts", "export function helper(): number { return 1; }\n");
		workspace.WriteFile("src/app.ts", "import { helper } from './util';\nexport function run(): number { return helper(); }\n");

		var dbPath = WayfinderPaths.DatabasePath(workspace.Root);
		WayfinderPaths.EnsureDirectory(workspace.Root);

		var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
		var indexer = new WorkspaceIndexer(registry);
		using var store = new SqliteContributionSessionStore(dbPath);

		await using var coordinator = new IndexerCoordinator(
			store,
			indexer,
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				DebounceWindow = TimeSpan.FromMilliseconds(15),
				MaxBatchWait = TimeSpan.FromMilliseconds(50),
				EnableFileWatcher = false,
			});

		await coordinator.StartAsync(CancellationToken.None);

		var initialStatus = await coordinator.GetStatusAsync(CancellationToken.None);
		await Assert.That(initialStatus.Running).IsTrue();
		await Assert.That(initialStatus.State).IsEqualTo(IndexerStates.Idle);
		await Assert.That(initialStatus.Workspace).IsEqualTo(workspace.Root);
		await Assert.That(initialStatus.ProcessId).IsEqualTo(Environment.ProcessId);
		await Assert.That(initialStatus.GraphVersion).IsEqualTo(1UL);
		await Assert.That(initialStatus.LastError).IsEqualTo(string.Empty);
		await Assert.That(initialStatus.StartedAt).IsNotNull();
		await Assert.That(initialStatus.LastIndexedAt).IsNotNull();

		workspace.WriteFile("src/util.ts", "export function helper(): number { return 2; }\nexport function extra(): number { return 3; }\n");
		await coordinator.EnqueueChangedPathsAsync(["src/util.ts"], CancellationToken.None);

		var updatedStatus = await WaitForStatusAsync(
			coordinator,
			static status => status.GraphVersion >= 2UL && status.State == IndexerStates.Idle,
			TimeSpan.FromSeconds(5));
		await Assert.That(updatedStatus.GraphVersion).IsGreaterThanOrEqualTo(2UL);
		await Assert.That(updatedStatus.LastError).IsEqualTo(string.Empty);

		await coordinator.StopAsync(CancellationToken.None);

		var stoppedStatus = await coordinator.GetStatusAsync(CancellationToken.None);
		await Assert.That(stoppedStatus.Running).IsFalse();
		await Assert.That(stoppedStatus.State).IsEqualTo(IndexerStates.Stopped);
		await Assert.That(stoppedStatus.ProcessId).IsEqualTo(0);

		using var reacquired = WorkspaceFileLock.Acquire(workspace.Root);
		await Assert.That(reacquired.Endpoint).IsEqualTo(stoppedStatus.Endpoint);
	}

	[Test]
	public async Task Coordinator_ThrowsExistingIndexerOwnerException_WhenWorkspaceLocked()
	{
		using var workspace = new DaemonTestWorkspace();
		using var existingOwner = WorkspaceFileLock.Acquire(workspace.Root);

		await using var coordinator = new IndexerCoordinator(
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				EnableFileWatcher = false,
				PublishBatchOverride = (paths, _) => ValueTask.FromResult(new Snapshot(workspace.Root, 1UL, DateTimeOffset.UtcNow)),
			});

		var exception = await Assert.ThrowsAsync<ExistingIndexerOwnerException>(async () =>
			await coordinator.StartAsync(CancellationToken.None));
		await Assert.That(exception).IsNotNull();
		await Assert.That(exception!.Endpoint).IsEqualTo(existingOwner.Endpoint);
	}

	[Test]
	public async Task Coordinator_SerializesBatchesAndRetriesFailedPublishWithDeduplication()
	{
		using var workspace = new DaemonTestWorkspace();

		var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var completedBatches = Channel.CreateUnbounded<IReadOnlyList<string>>();
		var activePublishes = 0;
		var maxConcurrentPublishes = 0;
		var attempts = 0;
		ulong version = 0;

		await using var coordinator = new IndexerCoordinator(
			new IndexerCoordinatorOptions
			{
				WorkspaceRoot = workspace.Root,
				DebounceWindow = TimeSpan.FromMilliseconds(5),
				MaxBatchWait = TimeSpan.FromMilliseconds(20),
				RetryBaseDelay = TimeSpan.FromMilliseconds(10),
				RetryMaxDelay = TimeSpan.FromMilliseconds(20),
				EnableFileWatcher = false,
				PublishBatchOverride = async (paths, ct) =>
				{
					var current = Interlocked.Increment(ref activePublishes);
					if (current > maxConcurrentPublishes)
					{
						Interlocked.Exchange(ref maxConcurrentPublishes, current);
					}

					try
					{
						var attempt = Interlocked.Increment(ref attempts);
						if (attempt == 1)
						{
							firstStarted.TrySetResult();
							await releaseFirst.Task.WaitAsync(ct);
							throw new InvalidOperationException("temporary publish failure");
						}

						var nextVersion = Interlocked.Increment(ref version);
						completedBatches.Writer.TryWrite(paths);
						return new Snapshot(workspace.Root, nextVersion, DateTimeOffset.UtcNow);
					}
					finally
					{
						Interlocked.Decrement(ref activePublishes);
					}
				},
			});

		await coordinator.StartAsync(CancellationToken.None);
		await coordinator.EnqueueChangedPathsAsync(["first.ts"], CancellationToken.None);

		await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
		// Enqueue duplicate of failed path plus a new trailing path while first publish is in flight.
		await coordinator.EnqueueChangedPathsAsync(["first.ts", "second.ts"], CancellationToken.None);
		releaseFirst.TrySetResult();

		var retriedBatch = await completedBatches.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
		await Assert.That(retriedBatch.ToArray()).IsEquivalentTo(["first.ts", "second.ts"]);
		await Assert.That(maxConcurrentPublishes).IsEqualTo(1);

		var finalStatus = await WaitForStatusAsync(
			coordinator,
			static status => status.GraphVersion == 1UL && string.IsNullOrEmpty(status.LastError),
			TimeSpan.FromSeconds(2));
		await Assert.That(finalStatus.LastError).IsEqualTo(string.Empty);
	}

	private static async Task<IndexerStatus> WaitForStatusAsync(
		IndexerCoordinator coordinator,
		Func<IndexerStatus, bool> predicate,
		TimeSpan timeout)
	{
		var deadline = DateTimeOffset.UtcNow + timeout;
		while (true)
		{
			var status = await coordinator.GetStatusAsync(CancellationToken.None);
			if (predicate(status))
			{
				return status;
			}
			if (DateTimeOffset.UtcNow >= deadline)
			{
				throw new TimeoutException($"Timed out waiting for coordinator status condition. Last status: {status}");
			}
			await Task.Delay(15);
		}
	}
}
