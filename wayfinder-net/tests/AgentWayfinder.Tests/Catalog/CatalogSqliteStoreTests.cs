using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogSqliteStoreTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	[Test]
	public async Task CatalogEntries_CrudAndTemporalVersioningAcrossSnapshots()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);

		var (c1, nodeA) = CreateContributionWithUnit("src/auth.ts", "validateToken", "Validates OAuth bearer token");
		var (c2, nodeB) = CreateContributionWithUnit("src/billing.ts", "chargeInvoice", "Charges customer invoice");

		var snap1 = await graphStore.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create([c1, c2]),
			},
			CancellationToken.None);

		var entryA1 = new CatalogEntry
		{
			NodeId = nodeA.Id,
			Name = "validateToken",
			InputFingerprint = "fp-a-1",
			DeterministicSynopsis = "validateToken v1 deterministic synopsis",
			CopilotSynopsis = "Checks token signature v1",
		};
		var entryB1 = new CatalogEntry
		{
			NodeId = nodeB.Id,
			Name = "chargeInvoice",
			InputFingerprint = "fp-b-1",
			DeterministicSynopsis = "chargeInvoice v1 deterministic synopsis",
		};

		await catalogStore.WriteCatalogAsync(snap1, new CatalogWriteRequest([entryA1, entryB1]), CancellationToken.None);
		await catalogStore.WriteCatalogEmbeddingsAsync(
			snap1,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = nodeA.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = entryA1.DeterministicSynopsis,
					Vector = [1.0f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeB.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = entryB1.DeterministicSynopsis,
					Vector = [0.0f, 1.0f],
				},
			]),
			CancellationToken.None);

		var readV1 = await catalogStore.ReadCatalogEntriesAsync(
			snap1,
			new CatalogEntryReadRequest([nodeA.Id, nodeB.Id]),
			CancellationToken.None);
		await Assert.That(readV1.Count).IsEqualTo(2);

		// Publish snapshot 2 and update nodeA while deleting nodeB from catalog at v2.
		var (c1v2, _) = CreateContributionWithUnit("src/auth.ts", "validateToken", "Validates OAuth bearer token v2");
		var snap2 = await graphStore.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create([c1v2, c2]),
			},
			CancellationToken.None);

		var entryA2 = entryA1 with
		{
			InputFingerprint = "fp-a-2",
			DeterministicSynopsis = "validateToken v2 deterministic synopsis",
			CopilotSynopsis = "Checks token signature v2",
		};

		await catalogStore.WriteCatalogAsync(snap2, new CatalogWriteRequest([entryA2]), CancellationToken.None);
		await catalogStore.WriteCatalogEmbeddingsAsync(
			snap2,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = nodeA.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = entryA2.DeterministicSynopsis,
					Vector = [0.0f, 1.0f],
				},
			]),
			CancellationToken.None);
		await catalogStore.DeleteCatalogEntriesAsync(snap2, [nodeB.Id], CancellationToken.None);

		// Snapshot 1 retains original v1 entries, FTS5 search, and v1 vector orientation.
		var historicalA = await catalogStore.ReadCatalogEntriesAsync(
			snap1,
			new CatalogEntryReadRequest([nodeA.Id, nodeB.Id]),
			CancellationToken.None);
		await Assert.That(historicalA.Count).IsEqualTo(2);
		var histNodeA = historicalA.Single(e => e.NodeId == nodeA.Id);
		await Assert.That(histNodeA.InputFingerprint).IsEqualTo("fp-a-1");
		await Assert.That(histNodeA.CopilotSynopsis).IsEqualTo("Checks token signature v1");

		var histSearch = await catalogStore.SearchCatalogAsync(snap1, new CatalogSearchRequest("chargeInvoice", 10), CancellationToken.None);
		await Assert.That(histSearch.Count).IsEqualTo(1);
		await Assert.That(histSearch[0].Node.Id).IsEqualTo(nodeB.Id);

		var histVectors = await catalogStore.SearchCatalogVectorsAsync(snap1, new CatalogVectorSearchRequest([1.0f, 0.0f], 2), CancellationToken.None);
		await Assert.That(histVectors.Count).IsEqualTo(2);
		await Assert.That(histVectors[0].Node.Id).IsEqualTo(nodeA.Id);
		await Assert.That(histVectors[0].Entry.DeterministicSynopsis).Contains("v1");

		// Snapshot 2 sees updated nodeA and no nodeB in reads, FTS5, and vec0.
		var currentV2 = await catalogStore.ReadCatalogEntriesAsync(
			snap2,
			new CatalogEntryReadRequest([nodeA.Id, nodeB.Id]),
			CancellationToken.None);
		await Assert.That(currentV2.Count).IsEqualTo(1);
		await Assert.That(currentV2[0].NodeId).IsEqualTo(nodeA.Id);
		await Assert.That(currentV2[0].InputFingerprint).IsEqualTo("fp-a-2");
		await Assert.That(currentV2[0].CopilotSynopsis).IsEqualTo("Checks token signature v2");

		var v2SearchDeleted = await catalogStore.SearchCatalogAsync(snap2, new CatalogSearchRequest("chargeInvoice", 10), CancellationToken.None);
		await Assert.That(v2SearchDeleted.Count).IsEqualTo(0);

		var v2Vectors = await catalogStore.SearchCatalogVectorsAsync(snap2, new CatalogVectorSearchRequest([0.0f, 1.0f], 5), CancellationToken.None);
		await Assert.That(v2Vectors.Count).IsEqualTo(1);
		await Assert.That(v2Vectors[0].Node.Id).IsEqualTo(nodeA.Id);
		await Assert.That(v2Vectors[0].Entry.DeterministicSynopsis).Contains("v2");
	}

	[Test]
	public async Task SearchCatalogAsync_RanksByFts5Bm25WeightsAndRespectsSnapshots()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);

		var (c1, nodeNameMatch) = CreateContributionWithUnit("src/token.ts", "refreshToken", "Handles credential renewal");
		var (c2, nodeBodyMatch) = CreateContributionWithUnit("src/session.ts", "openSession", "Starts session and stores refresh token");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create([c1, c2]),
			},
			CancellationToken.None);

		await catalogStore.WriteCatalogAsync(
			snapshot,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeNameMatch.Id,
					Name = "refreshToken",
					InputFingerprint = "fp-1",
					DeterministicSynopsis = "Handles credential renewal",
				},
				new CatalogEntry
				{
					NodeId = nodeBodyMatch.Id,
					Name = "openSession",
					InputFingerprint = "fp-2",
					DeterministicSynopsis = "Starts session and stores refreshToken value",
				},
			]),
			CancellationToken.None);

		var matches = await catalogStore.SearchCatalogAsync(
			snapshot,
			new CatalogSearchRequest("refreshToken", Limit: 10),
			CancellationToken.None);

		await Assert.That(matches.Count).IsEqualTo(2);
		// Weight 8 on name outranks weight 5 on deterministic_synopsis.
		await Assert.That(matches[0].Node.Id).IsEqualTo(nodeNameMatch.Id);
		await Assert.That(matches[0].Score).IsGreaterThan(matches[1].Score);
		await Assert.That(matches[1].Node.Id).IsEqualTo(nodeBodyMatch.Id);
	}

	[Test]
	public async Task SearchCatalogVectorsAsync_UsesVec0CosineKnnAndFiltersStaleAndDeletedEmbeddings()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		await Assert.That(graphStore.SupportsVectorSearch).IsTrue();

		var catalogStore = new SqliteCatalogStore(graphStore);
		var (c1, nodeAuth) = CreateContributionWithUnit("src/auth.ts", "verifyJwt", "Verifies JWT signature");
		var (c2, nodeCache) = CreateContributionWithUnit("src/cache.ts", "evictCache", "Evicts expired cache entries");
		var (c3, nodeMetrics) = CreateContributionWithUnit("src/metrics.ts", "recordLatency", "Records request latency");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create([c1, c2, c3]),
			},
			CancellationToken.None);

		// Missing vector table before any writes returns empty cleanly.
		var emptyBeforeWrite = await catalogStore.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1f, 0f, 0f], Limit: 5),
			CancellationToken.None);
		await Assert.That(emptyBeforeWrite.Count).IsEqualTo(0);

		await catalogStore.WriteCatalogAsync(
			snapshot,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeAuth.Id,
					Name = "verifyJwt",
					InputFingerprint = "fp-auth",
					DeterministicSynopsis = "Verifies JWT signature",
					CopilotSynopsis = "Validates bearer token claims",
				},
				new CatalogEntry
				{
					NodeId = nodeCache.Id,
					Name = "evictCache",
					InputFingerprint = "fp-cache",
					DeterministicSynopsis = "Evicts expired cache entries",
				},
				new CatalogEntry
				{
					NodeId = nodeMetrics.Id,
					Name = "recordLatency",
					InputFingerprint = "fp-metrics",
					DeterministicSynopsis = "Records request latency",
				},
			]),
			CancellationToken.None);

		await catalogStore.WriteCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = nodeAuth.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Verifies JWT signature",
					Vector = [0.6f, 0.8f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeAuth.Id,
					Source = CatalogEmbeddingSource.Copilot,
					Text = "Validates bearer token claims",
					Vector = [1.0f, 0.0f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeCache.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Evicts expired cache entries",
					Vector = [0.0f, 1.0f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeMetrics.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Records request latency",
					Vector = [0.8f, 0.6f, 0.0f],
				},
			]),
			CancellationToken.None);

		var storedEmbeddings = await catalogStore.ReadCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingReadRequest([nodeAuth.Id, nodeCache.Id]),
			CancellationToken.None);
		await Assert.That(storedEmbeddings.Count).IsEqualTo(3);

		var vectorMatches = await catalogStore.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 2),
			CancellationToken.None);

		await Assert.That(vectorMatches.Count).IsEqualTo(2);
		await Assert.That(vectorMatches[0].Node.Id).IsEqualTo(nodeAuth.Id);
		await Assert.That(vectorMatches[0].Score).IsGreaterThan(0.99);
		await Assert.That(vectorMatches[1].Node.Id).IsEqualTo(nodeMetrics.Id);
		await Assert.That(vectorMatches[1].Score).IsGreaterThan(0.79);

		// Deleting nodeAuth removes its vector from KNN results.
		await catalogStore.DeleteCatalogEntriesAsync(snapshot, [nodeAuth.Id], CancellationToken.None);
		var afterDelete = await catalogStore.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 5),
			CancellationToken.None);
		await Assert.That(afterDelete.Count).IsEqualTo(2);
		await Assert.That(afterDelete[0].Node.Id).IsEqualTo(nodeMetrics.Id);
	}

	[Test]
	public async Task CatalogTasks_PersistRoundTripAndEnforceMonotonicGraphVersion()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);

		var (_, foundBefore) = await catalogStore.ReadCatalogTaskAsync("/ws", CancellationToken.None);
		await Assert.That(foundBefore).IsFalse();

		var started = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);
		var finished = started.AddSeconds(12);

		var taskV2 = new CatalogTask
		{
			Workspace = "/ws",
			GraphVersion = 2,
			State = CatalogTaskState.Complete,
			ProcessId = 4242,
			StartedAt = started,
			FinishedAt = finished,
			CompletedUnits = 5,
			TotalUnits = 5,
			Stage = "Complete",
			ChangedPaths = ["src/a.ts", "src/b.ts"],
			Failure = string.Empty,
		};
		await catalogStore.WriteCatalogTaskAsync(taskV2, CancellationToken.None);

		// Attempting to overwrite with an older graph version is ignored.
		var staleTaskV1 = taskV2 with
		{
			GraphVersion = 1,
			State = CatalogTaskState.Failed,
			Failure = "stale failure",
		};
		await catalogStore.WriteCatalogTaskAsync(staleTaskV1, CancellationToken.None);

		var (loaded, found) = await catalogStore.ReadCatalogTaskAsync("/ws", CancellationToken.None);
		await Assert.That(found).IsTrue();
		await Assert.That(loaded).IsNotNull();
		await Assert.That(loaded!.GraphVersion).IsEqualTo(2UL);
		await Assert.That(loaded.State).IsEqualTo(CatalogTaskState.Complete);
		await Assert.That(loaded.ProcessId).IsEqualTo(4242);
		await Assert.That(loaded.FinishedAt).IsEqualTo(finished);
		await Assert.That(loaded.ChangedPaths.Count).IsEqualTo(2);
		await Assert.That(loaded.ChangedPaths[0]).IsEqualTo("src/a.ts");
		await Assert.That(loaded.Failure).IsEqualTo(string.Empty);
	}

	[Test]
	public async Task ReadCatalogUnitsAndCoverage_FilterBySourcePathsAndDetectOmittedUnits()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);

		var (c1, _) = CreateContributionWithUnit("src/a.ts", "alphaFn", "Alpha function");
		var (c2, _) = CreateContributionWithUnit("src/b.ts", "betaFn", "Beta function");

		var coveredSnap = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
			CancellationToken.None);

		await Assert.That(await catalogStore.AreCatalogUnitsCoveredAsync(coveredSnap, CancellationToken.None)).IsTrue();

		var allUnits = await catalogStore.ReadCatalogUnitsAsync(coveredSnap, sourcePaths: null, CancellationToken.None);
		await Assert.That(allUnits.Count).IsEqualTo(2);

		var filteredUnits = await catalogStore.ReadCatalogUnitsAsync(coveredSnap, ["src/b.ts"], CancellationToken.None);
		await Assert.That(filteredUnits.Count).IsEqualTo(1);
		await Assert.That(filteredUnits[0].SourcePath).IsEqualTo("src/b.ts");
		await Assert.That(filteredUnits[0].Unit.Name).IsEqualTo("betaFn");

		// Publish a contribution with CatalogUnitsOmitted = true.
		var (cOmitted, _) = CreateContributionWithUnit("src/c.ts", "gammaFn", "Gamma function", omitCatalogUnits: true);
		var uncoveredSnap = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2, cOmitted]) },
			CancellationToken.None);

		await Assert.That(await catalogStore.AreCatalogUnitsCoveredAsync(uncoveredSnap, CancellationToken.None)).IsFalse();
	}

	internal static (Contribution Contribution, Node FunctionNode) CreateContributionWithUnit(
		string path,
		string functionName,
		string comment,
		bool omitCatalogUnits = false)
	{
		var evidence = new FactEvidence(
			new Span(path, 1, 1, 5, 1),
			"hash-" + path + "-" + comment.Length,
			"typescript",
			"tree-sitter",
			Confidence.Extracted);
		var projectNode = new Node("project:.", "project", "project:.", "project:.", evidence);
		var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", path, path, evidence);
		var fnSpan = new Span(path, 2, 1, 4, 1);
		var fnEvidence = evidence with { Span = fnSpan };
		var fnNode = new Node(
			NodeId.Create("typescript:function", fnSpan),
			"typescript:function",
			functionName,
			$"{path}::{functionName}",
			fnEvidence);

		var unit = new CatalogUnit(
			NodeId: fnNode.Id,
			Name: functionName,
			Kind: fnNode.Kind,
			Owner: string.Empty,
			Signature: $"export function {functionName}()",
			DeclarationSource: $"export function {functionName}() {{ /* {comment} */ }}",
			Comments: [comment],
			IdentifierTokens: CatalogSynopsisGenerator.SplitIdentifierTokens(functionName));

		var contribution = Contribution.Create(
			TestVocabulary,
			new ContributionInput
			{
				ProjectId = "project:.",
				SourcePath = path,
				Metadata = new ExtractorMetadata("typescript", "v1", [".ts"]),
				Facts = new Facts(
					[projectNode, fileNode, fnNode],
					[
						new Edge(projectNode.Id, fileNode.Id, "contains", evidence),
						new Edge(fileNode.Id, fnNode.Id, "defines", fnEvidence),
					]),
				CatalogUnits = omitCatalogUnits ? [] : [unit],
				CatalogUnitsOmitted = omitCatalogUnits,
				ExportedSurfaces = [new ExportedSurface(fnNode.Id, functionName)],
			});

		return (contribution, fnNode);
	}

	internal sealed class TestCatalogDbScope : IDisposable
	{
		internal TestCatalogDbScope()
		{
			Directory = Path.Combine(AppContext.BaseDirectory, "catalog-test-runs", Guid.NewGuid().ToString("N"));
			System.IO.Directory.CreateDirectory(Directory);
			DbPath = Path.Combine(Directory, "wayfinder.db");
		}

		internal string Directory { get; }

		internal string DbPath { get; }

		public void Dispose()
		{
			try
			{
				if (System.IO.Directory.Exists(Directory))
				{
					System.IO.Directory.Delete(Directory, recursive: true);
				}
			}
			catch
			{
				// Ignore teardown races.
			}
		}
	}
}
