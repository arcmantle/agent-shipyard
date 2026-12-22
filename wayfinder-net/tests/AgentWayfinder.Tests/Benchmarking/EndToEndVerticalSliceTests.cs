using AgentWayfinder.Core.Benchmarking;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;

namespace AgentWayfinder.Tests.Benchmarking;

public sealed class EndToEndVerticalSliceTests
{
	[Test]
	public async Task FullVerticalSlice_ExactScale10Sources_MatchesExpectedCountsAndChecks()
	{
		var tempRoot = Path.Combine(Path.GetTempPath(), $"wayfinder-e2e-{Guid.NewGuid():N}");
		var workspace = Path.Combine(tempRoot, "workspace");
		var dbPath = Path.Combine(tempRoot, "bench.db");
		Directory.CreateDirectory(workspace);

		try
		{
			var spec = CorpusGenerator.ExactScaleCorpusSpec(10);
			var corpus = CorpusGenerator.GenerateCorpus(workspace, spec);

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var runner = new BenchmarkRunner(
				(path, ftsEnabled) => SqliteContributionSessionStore.Open(
					path,
					new SqliteStoreOptions { DisableNodeFts = !ftsEnabled }),
				registry,
				new WorkspaceDiscoverer());

			var sample = await runner.RunSampleAsync(new BenchmarkRunRequest
			{
				WorkspaceRoot = workspace,
				DatabasePath = dbPath,
				Corpus = corpus,
				FtsEnabled = true,
				ValidateSnapshot = true,
			});

			await Assert.That(sample.Run.SourceFiles).IsEqualTo(10);
			await Assert.That(sample.Run.NodeCount).IsEqualTo(1000);
			await Assert.That(sample.Run.EdgeCount).IsEqualTo(2000);
			await Assert.That(sample.Run.OutputChecksum).IsNotEmpty();
			await Assert.That(sample.Run.DatabaseBytes).IsGreaterThan(0);
			await Assert.That(sample.Run.PeakRssBytes).IsGreaterThan(0UL);
			await Assert.That(sample.Run.RetainedHeapBytes).IsGreaterThan(0UL);

			BenchmarkLimits.ValidateReport([sample.Run], 10);
		}
		finally
		{
			if (Directory.Exists(tempRoot))
			{
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Test]
	public async Task FullVerticalSlice_FtsDisabled_MatchesExactCountsAndChecksum()
	{
		var tempRoot = Path.Combine(Path.GetTempPath(), $"wayfinder-e2e-nofts-{Guid.NewGuid():N}");
		var workspace = Path.Combine(tempRoot, "workspace");
		var dbPath = Path.Combine(tempRoot, "bench.db");
		Directory.CreateDirectory(workspace);

		try
		{
			var spec = CorpusGenerator.ExactScaleCorpusSpec(6);
			var corpus = CorpusGenerator.GenerateCorpus(workspace, spec);

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var runner = new BenchmarkRunner(
				(path, ftsEnabled) => SqliteContributionSessionStore.Open(
					path,
					new SqliteStoreOptions { DisableNodeFts = !ftsEnabled }),
				registry,
				new WorkspaceDiscoverer());

			var sample = await runner.RunSampleAsync(new BenchmarkRunRequest
			{
				WorkspaceRoot = workspace,
				DatabasePath = dbPath,
				Corpus = corpus,
				FtsEnabled = false,
				ValidateSnapshot = true,
			});

			await Assert.That(sample.Run.NodeFtsEnabled).IsFalse();
			await Assert.That(sample.Run.NodeCount).IsEqualTo(600);
			await Assert.That(sample.Run.EdgeCount).IsEqualTo(1200);
			BenchmarkLimits.ValidateReport([sample.Run], 6);
		}
		finally
		{
			if (Directory.Exists(tempRoot))
			{
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Test]
	public async Task IncrementalDeletion_SideEffectModule_RemovesStaleDependentEdges()
	{
		var tempRoot = Path.Combine(Path.GetTempPath(), $"wayfinder-del-{Guid.NewGuid():N}");
		var workspace = Path.Combine(tempRoot, "workspace");
		var dbPath = Path.Combine(tempRoot, "graph.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		try
		{
			await File.WriteAllTextAsync(Path.Combine(workspace, "package.json"), """{"name":"del-test","type":"module"}""");
			await File.WriteAllTextAsync(Path.Combine(workspace, "src", "side.ts"), "const ready = 1;\n");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "main.ts"),
				"""
				import './side';
				export function run(): number { return 1; }
				""");

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var indexer = new WorkspaceIndexer(registry);
			using var store = SqliteContributionSessionStore.Open(dbPath);

			var v1 = await indexer.IndexAsync(store, new IndexRequest { Root = workspace });
			var v1Counts = await store.GetFactCountsAsync(v1.Snapshot, CancellationToken.None);
			await Assert.That(v1Counts.Edges).IsEqualTo(5); // 2 contains + 2 defines + 1 imports_from

			File.Delete(Path.Combine(workspace, "src", "side.ts"));
			var v2 = await indexer.PublishBatchAsync(
				store,
				new IndexBatchRequest
				{
					Root = workspace,
					ChangedPaths = ["src/side.ts"],
				});
			var v2Counts = await store.GetFactCountsAsync(v2, CancellationToken.None);
			await Assert.That(v2Counts.Edges).IsEqualTo(2); // 1 contains + 1 defines (stale imports_from removed)
		}
		finally
		{
			if (Directory.Exists(tempRoot))
			{
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Test]
	public async Task SqliteStore_Exceeding25Versions_PrunesOldestVersionsCleanly()
	{
		var tempRoot = Path.Combine(Path.GetTempPath(), $"wayfinder-prune-{Guid.NewGuid():N}");
		var workspace = Path.Combine(tempRoot, "workspace");
		var dbPath = Path.Combine(tempRoot, "graph.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		try
		{
			await File.WriteAllTextAsync(Path.Combine(workspace, "package.json"), """{"name":"prune-test","type":"module"}""");
			var filePath = Path.Combine(workspace, "src", "a.ts");
			await File.WriteAllTextAsync(filePath, "export function f(): number { return 0; }\n");

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var indexer = new WorkspaceIndexer(registry);
			using var store = SqliteContributionSessionStore.Open(dbPath);

			var latest = (await indexer.IndexAsync(store, new IndexRequest { Root = workspace })).Snapshot;
			for (var i = 1; i <= 26; i++)
			{
				await File.WriteAllTextAsync(filePath, $"export function f(): number {{ return {i}; }}\n");
				latest = await indexer.PublishBatchAsync(
					store,
					new IndexBatchRequest { Root = workspace, ChangedPaths = ["src/a.ts"] });
			}

			await Assert.That(latest.Version).IsEqualTo(27UL);
			var latestCounts = await store.GetFactCountsAsync(latest, CancellationToken.None);
			await Assert.That(latestCounts.Nodes).IsEqualTo(3);

			StorageException? prunedError = null;
			try
			{
				_ = await store.OpenSnapshotAsync(new OpenSnapshotRequest(workspace, Version: 1UL), CancellationToken.None);
			}
			catch (StorageException ex)
			{
				prunedError = ex;
			}
			await Assert.That(prunedError).IsNotNull();
			await Assert.That(prunedError!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionPruned);
		}
		finally
		{
			if (Directory.Exists(tempRoot))
			{
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}

	[Test]
	public async Task PagedResolution_BarrelReExport_EmitsImportSymbolEdgeWithoutFalseWarning()
	{
		var tempRoot = Path.Combine(Path.GetTempPath(), $"wayfinder-barrel-{Guid.NewGuid():N}");
		var workspace = Path.Combine(tempRoot, "workspace");
		var dbPath = Path.Combine(tempRoot, "graph.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		try
		{
			await File.WriteAllTextAsync(Path.Combine(workspace, "package.json"), """{"name":"barrel-test","type":"module"}""");
			await File.WriteAllTextAsync(Path.Combine(workspace, "src", "impl.ts"), "export function helper(): number { return 7; }\n");
			await File.WriteAllTextAsync(Path.Combine(workspace, "src", "index.ts"), "export { helper } from './impl';\n");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "app.ts"),
				"""
				import { helper } from './index';
				export function main(): number { return helper(); }
				""");

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var indexer = new WorkspaceIndexer(registry);
			using var store = SqliteContributionSessionStore.Open(dbPath);

			var result = await indexer.IndexAsync(store, new IndexRequest { Root = workspace });
			await Assert.That(result.Diagnostics.Count).IsEqualTo(0);

			var path = await Core.Querying.GraphQueryOperations.FindPathAsync(
				store,
				result.Snapshot,
				new Core.Querying.PathRequest
				{
					Source = "src/app.ts::main",
					Target = "src/impl.ts::helper",
					MaxDepth = 2,
					MaxNodes = 10,
				},
				CancellationToken.None);
			await Assert.That(path.Nodes.Count).IsEqualTo(2);
		}
		finally
		{
			if (Directory.Exists(tempRoot))
			{
				Directory.Delete(tempRoot, recursive: true);
			}
		}
	}
}
