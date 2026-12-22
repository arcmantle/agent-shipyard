using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogRunnerTests
{
	[Test]
	public async Task RunAsync_BuildsFullAndIncrementalCatalogAndReusesUnchangedEntries()
	{
		using var scope = new CatalogSqliteStoreTests.TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);
		var runner = new CatalogRunner(graphStore, catalogStore);

		var (c1, nodeA) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/a.ts", "validateToken", "Validates JWT token");
		var (c2, nodeB) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/b.ts", "issueInvoice", "Creates billing invoice");

		var snap1 = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
			CancellationToken.None);

		var synopsisCalls = 0;
		var synopsisProvider = new DelegateSynopsisProvider(
			CatalogEmbeddingSource.Copilot,
			(input, _) =>
			{
				Interlocked.Increment(ref synopsisCalls);
				return ValueTask.FromResult($"AI summary for {input.Name}");
			});

		var embeddingCalls = 0;
		var embeddingProvider = new DelegateEmbeddingProvider((texts, _) =>
		{
			Interlocked.Increment(ref embeddingCalls);
			var vectors = new IReadOnlyList<float>[texts.Count];
			for (var i = 0; i < texts.Count; i++)
			{
				vectors[i] = texts[i].Contains("validateToken", StringComparison.Ordinal)
					? [1.0f, 0.0f]
					: [0.0f, 1.0f];
			}
			return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<float>>>(vectors);
		});

		var progressStages = new List<CatalogProgress>();
		var run1 = await runner.RunAsync(
			new CatalogRunRequest
			{
				Workspace = "/ws",
				Snapshot = snap1,
				SynopsisProvider = synopsisProvider,
				EmbeddingProvider = embeddingProvider,
				CheckpointUnits = 1,
				Progress = progressStages.Add,
			},
			CancellationToken.None);

		await Assert.That(run1.Task.State).IsEqualTo(CatalogTaskState.Complete);
		await Assert.That(run1.Task.CompletedUnits).IsEqualTo(2);
		await Assert.That(run1.Task.TotalUnits).IsEqualTo(2);
		await Assert.That(run1.Task.FinishedAt).IsNotNull();
		await Assert.That(run1.WrittenEntries).IsEqualTo(2);
		await Assert.That(run1.WrittenEmbeddings).IsEqualTo(4); // deterministic + copilot for 2 nodes
		await Assert.That(synopsisCalls).IsEqualTo(2);
		await Assert.That(progressStages.Count).IsGreaterThanOrEqualTo(3);

		// Incremental run on snapshot 2 where only src/a.ts changed.
		var (c1Updated, _) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/a.ts", "validateToken", "Validates JWT token and revocations");
		var snap2 = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1Updated, c2]) },
			CancellationToken.None);

		var run2 = await runner.RunAsync(
			new CatalogRunRequest
			{
				Workspace = "/ws",
				Snapshot = snap2,
				ChangedPaths = ["./src/a.ts"],
				SynopsisProvider = synopsisProvider,
				EmbeddingProvider = embeddingProvider,
			},
			CancellationToken.None);

		await Assert.That(run2.Task.State).IsEqualTo(CatalogTaskState.Complete);
		await Assert.That(run2.TotalUnits).IsEqualTo(1);
		await Assert.That(run2.Task.ChangedPaths.Count).IsEqualTo(1);
		await Assert.That(run2.Task.ChangedPaths[0]).IsEqualTo("src/a.ts");
		await Assert.That(synopsisCalls).IsEqualTo(3); // only 1 new synopsis call for changed src/a.ts

		// Running full catalog again on same snapshot 2 reuses both entries without calling providers again.
		var beforeSynopsisCalls = synopsisCalls;
		var beforeEmbeddingCalls = embeddingCalls;
		var run3 = await runner.RunAsync(
			new CatalogRunRequest
			{
				Workspace = "/ws",
				Snapshot = snap2,
				SynopsisProvider = synopsisProvider,
				EmbeddingProvider = embeddingProvider,
			},
			CancellationToken.None);

		await Assert.That(run3.Task.State).IsEqualTo(CatalogTaskState.Complete);
		await Assert.That(synopsisCalls).IsEqualTo(beforeSynopsisCalls);
		await Assert.That(embeddingCalls).IsEqualTo(beforeEmbeddingCalls);
		await Assert.That(run3.WrittenEmbeddings).IsEqualTo(0);

		var entries = await catalogStore.ReadCatalogEntriesAsync(
			snap2,
			new CatalogEntryReadRequest([nodeA.Id, nodeB.Id]),
			CancellationToken.None);
		await Assert.That(entries.Count).IsEqualTo(2);
	}

	[Test]
	public async Task RunAsync_PersistsInterruptedStateOnCancellation()
	{
		using var scope = new CatalogSqliteStoreTests.TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);
		var runner = new CatalogRunner(graphStore, catalogStore);

		var (c1, _) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/a.ts", "fnA", "Comment A");
		var (c2, _) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/b.ts", "fnB", "Comment B");
		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
			CancellationToken.None);

		using var cts = new CancellationTokenSource();
		var cancelledProvider = new DelegateEmbeddingProvider((_, ct) =>
		{
			cts.Cancel();
			ct.ThrowIfCancellationRequested();
			return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<float>>>([]);
		});

		await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await runner.RunAsync(
				new CatalogRunRequest
				{
					Workspace = "/ws",
					Snapshot = snapshot,
					CheckpointUnits = 1,
					EmbeddingProvider = cancelledProvider,
				},
				cts.Token));

		var (task, found) = await runner.ReadTaskStatusAsync("/ws", CancellationToken.None);
		await Assert.That(found).IsTrue();
		await Assert.That(task!.State).IsEqualTo(CatalogTaskState.Interrupted);
		await Assert.That(task.FinishedAt).IsNotNull();
	}

	[Test]
	public async Task RunAsync_DegradesGracefullyWhenProvidersFailAndPersistsFailedStateOnStoreError()
	{
		using var scope = new CatalogSqliteStoreTests.TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);
		var runner = new CatalogRunner(graphStore, catalogStore);

		var (c1, nodeA) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/a.ts", "fnA", "Comment A");
		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1]) },
			CancellationToken.None);

		var failingSynopsis = new DelegateSynopsisProvider(
			CatalogEmbeddingSource.Ollama,
			(_, _) => throw new InvalidOperationException("ollama offline"));
		var failingEmbedding = new DelegateEmbeddingProvider((_, _) => throw new InvalidOperationException("embed offline"));

		var degraded = await runner.RunAsync(
			new CatalogRunRequest
			{
				Workspace = "/ws",
				Snapshot = snapshot,
				SynopsisProvider = failingSynopsis,
				EmbeddingProvider = failingEmbedding,
			},
			CancellationToken.None);

		await Assert.That(degraded.Task.State).IsEqualTo(CatalogTaskState.Complete);
		await Assert.That(degraded.SynopsisUnavailableReason).Contains("ollama");
		await Assert.That(degraded.EmbeddingUnavailableReason).Contains("unavailable");
		var entries = await catalogStore.ReadCatalogEntriesAsync(snapshot, new CatalogEntryReadRequest([nodeA.Id]), CancellationToken.None);
		await Assert.That(entries.Count).IsEqualTo(1);

		// Invalid snapshot version causes a store error and persists CatalogTaskState.Failed.
		var invalidSnapshot = new Snapshot("/ws", 99, DateTimeOffset.UtcNow);
		await Assert.ThrowsAsync<StorageException>(async () =>
			await runner.RunAsync(
				new CatalogRunRequest
				{
					Workspace = "/ws",
					Snapshot = invalidSnapshot,
				},
				CancellationToken.None));

		var (failedTask, found) = await runner.ReadTaskStatusAsync("/ws", CancellationToken.None);
		await Assert.That(found).IsTrue();
		await Assert.That(failedTask!.State).IsEqualTo(CatalogTaskState.Failed);
		await Assert.That(failedTask.Failure).Contains("99");
	}

	private sealed class DelegateSynopsisProvider(
		string source,
		Func<CatalogSynopsisInput, CancellationToken, ValueTask<string>> handler)
		: ICatalogSynopsisProvider
	{
		public string Source { get; } = source;

		public ValueTask<string> GenerateSynopsisAsync(CatalogSynopsisInput input, CancellationToken cancellationToken) =>
			handler(input, cancellationToken);
	}

	private sealed class DelegateEmbeddingProvider(
		Func<IReadOnlyList<string>, CancellationToken, ValueTask<IReadOnlyList<IReadOnlyList<float>>>> handler)
		: IEmbeddingProvider
	{
		public string Name => "fake";

		public ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedAsync(
			IReadOnlyList<string> texts,
			CancellationToken cancellationToken) =>
			handler(texts, cancellationToken);
	}
}
