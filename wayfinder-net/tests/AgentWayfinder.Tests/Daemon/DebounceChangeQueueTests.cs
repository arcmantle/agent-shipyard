using AgentWayfinder.Core.Daemon;

namespace AgentWayfinder.Tests.Daemon;

public sealed class DebounceChangeQueueTests
{
	[Test]
	public async Task Enqueue_DeduplicatesAndNormalizesWorkspacePaths()
	{
		using var workspace = new DaemonTestWorkspace();
		using var queue = new DebounceChangeQueue(
			debounceWindow: TimeSpan.FromMilliseconds(10),
			maxBatchWait: TimeSpan.FromMilliseconds(100),
			workspaceRoot: workspace.Root);

		queue.Enqueue([
			"src/main.ts",
			Path.Combine(workspace.Root, "src", "main.ts"),
			"src/util.ts",
		]);

		await Assert.That(queue.PendingCount).IsEqualTo(2);

		var batch = await queue.DequeueBatchAsync(CancellationToken.None);
		await Assert.That(batch.ToArray()).IsEquivalentTo(["src/main.ts", "src/util.ts"]);
		await Assert.That(queue.PendingCount).IsEqualTo(0);

		Assert.Throws<ArgumentException>(() => queue.Enqueue(["../outside.ts"]));
	}

	[Test]
	public async Task DequeueBatchAsync_CoalescesBurstsWithinDebounceWindow()
	{
		using var queue = new DebounceChangeQueue(
			debounceWindow: TimeSpan.FromMilliseconds(60),
			maxBatchWait: TimeSpan.FromMilliseconds(500));

		var dequeueTask = queue.DequeueBatchAsync(CancellationToken.None).AsTask();

		queue.Enqueue(["a.ts"]);
		await Task.Delay(15);
		queue.Enqueue(["b.ts", "a.ts"]);
		await Task.Delay(15);
		queue.Enqueue(["c.ts"]);

		var batch = await dequeueTask.WaitAsync(TimeSpan.FromSeconds(2));
		await Assert.That(batch.ToArray()).IsEquivalentTo(["a.ts", "b.ts", "c.ts"]);
	}

	[Test]
	public async Task DequeueBatchAsync_HonorsMaxBatchWaitDuringContinuousBurst()
	{
		using var queue = new DebounceChangeQueue(
			debounceWindow: TimeSpan.FromMilliseconds(80),
			maxBatchWait: TimeSpan.FromMilliseconds(120));

		var dequeueTask = queue.DequeueBatchAsync(CancellationToken.None).AsTask();

		using var cts = new CancellationTokenSource();
		var producer = Task.Run(async () =>
		{
			var counter = 0;
			while (!cts.Token.IsCancellationRequested)
			{
				queue.Enqueue([$"file-{counter++}.ts"]);
				try
				{
					await Task.Delay(20, cts.Token);
				}
				catch (OperationCanceledException)
				{
					break;
				}
			}
		});

		try
		{
			var batch = await dequeueTask.WaitAsync(TimeSpan.FromSeconds(2));
			await Assert.That(batch.Count).IsGreaterThan(0);
		}
		finally
		{
			await cts.CancelAsync();
			await producer;
		}
	}

	[Test]
	public async Task DequeueBatchAsync_FlushesOnCompleteAndRespectsCancellation()
	{
		using var queue = new DebounceChangeQueue(
			debounceWindow: TimeSpan.FromSeconds(10),
			maxBatchWait: TimeSpan.FromSeconds(30));

		queue.Enqueue(["pending.ts"]);
		var dequeueTask = queue.DequeueBatchAsync(CancellationToken.None).AsTask();
		queue.Complete();

		var flushed = await dequeueTask.WaitAsync(TimeSpan.FromSeconds(2));
		await Assert.That(flushed.ToArray()).IsEquivalentTo(["pending.ts"]);

		var afterComplete = await queue.DequeueBatchAsync(CancellationToken.None);
		await Assert.That(afterComplete.Count).IsEqualTo(0);

		using var cancelQueue = new DebounceChangeQueue(debounceWindow: TimeSpan.FromSeconds(10));
		using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
		await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await cancelQueue.DequeueBatchAsync(cts.Token));
	}
}
