using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public abstract class CatalogStoreContractTests
{
	protected abstract ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null);

	[Test]
	public async Task CatalogEntries_WriteReadDeleteAndVersionedVisibilityAcrossSnapshots()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var graphStore = bundle.Graph;
		var catalogStore = bundle.Catalog;

		var (c1, nodeA, _) = StorageContractFixtures.CreateContribution("src/auth.ts", "validateToken", comment: "Validates OAuth bearer token");
		var (c2, nodeB, _) = StorageContractFixtures.CreateContribution("src/billing.ts", "chargeInvoice", comment: "Charges customer invoice");

		var snap1 = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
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

		// Publish snapshot 2, update nodeA, and delete nodeB at v2.
		var (c1v2, _, _) = StorageContractFixtures.CreateContribution("src/auth.ts", "validateToken", comment: "Validates OAuth bearer token v2");
		var snap2 = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1v2, c2]) },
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

		// Snapshot 1 retains original v1 entries and search visibility.
		var historicalV1 = await catalogStore.ReadCatalogEntriesAsync(
			snap1,
			new CatalogEntryReadRequest([nodeA.Id, nodeB.Id]),
			CancellationToken.None);
		await Assert.That(historicalV1.Count).IsEqualTo(2);
		var histNodeA = historicalV1.Single(e => e.NodeId == nodeA.Id);
		await Assert.That(histNodeA.InputFingerprint).IsEqualTo("fp-a-1");
		await Assert.That(histNodeA.CopilotSynopsis).IsEqualTo("Checks token signature v1");

		var histSearch = await catalogStore.SearchCatalogAsync(snap1, new CatalogSearchRequest("chargeInvoice", 10), CancellationToken.None);
		await Assert.That(histSearch.Count).IsEqualTo(1);
		await Assert.That(histSearch[0].Node.Id).IsEqualTo(nodeB.Id);

		// Snapshot 2 sees updated nodeA and no nodeB.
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

		if (graphStore.SupportsVectorSearch)
		{
			var histVectors = await catalogStore.SearchCatalogVectorsAsync(snap1, new CatalogVectorSearchRequest([1.0f, 0.0f], 2), CancellationToken.None);
			await Assert.That(histVectors.Count).IsEqualTo(2);
			await Assert.That(histVectors[0].Node.Id).IsEqualTo(nodeA.Id);
			await Assert.That(histVectors[0].Entry.DeterministicSynopsis).Contains("v1");

			var v2Vectors = await catalogStore.SearchCatalogVectorsAsync(snap2, new CatalogVectorSearchRequest([0.0f, 1.0f], 5), CancellationToken.None);
			await Assert.That(v2Vectors.Count).IsEqualTo(1);
			await Assert.That(v2Vectors[0].Node.Id).IsEqualTo(nodeA.Id);
			await Assert.That(v2Vectors[0].Entry.DeterministicSynopsis).Contains("v2");
		}
	}

	[Test]
	public async Task CatalogTasks_WriteReadAndMonotonicGraphVersion()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var catalogStore = bundle.Catalog;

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

		// Newer graph version overwrites cleanly.
		var taskV3 = taskV2 with
		{
			GraphVersion = 3,
			State = CatalogTaskState.Running,
			CompletedUnits = 2,
			TotalUnits = 6,
			FinishedAt = null,
			Stage = "Embedding",
		};
		await catalogStore.WriteCatalogTaskAsync(taskV3, CancellationToken.None);

		var (loadedV3, foundV3) = await catalogStore.ReadCatalogTaskAsync("/ws", CancellationToken.None);
		await Assert.That(foundV3).IsTrue();
		await Assert.That(loadedV3!.GraphVersion).IsEqualTo(3UL);
		await Assert.That(loadedV3.State).IsEqualTo(CatalogTaskState.Running);
		await Assert.That(loadedV3.FinishedAt).IsNull();
		await Assert.That(loadedV3.CompletedUnits).IsEqualTo(2);
		await Assert.That(loadedV3.TotalUnits).IsEqualTo(6);
	}

	[Test]
	public async Task ReadCatalogUnitsAndCoverage_FilterBySourcePathsAndDetectOmittedUnits()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var graphStore = bundle.Graph;
		var catalogStore = bundle.Catalog;

		var (c1, _, _) = StorageContractFixtures.CreateContribution("src/a.ts", "alphaFn", comment: "Alpha function");
		var (c2, _, _) = StorageContractFixtures.CreateContribution("src/b.ts", "betaFn", comment: "Beta function");

		var coveredSnap = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
			CancellationToken.None);

		await Assert.That(await catalogStore.AreCatalogUnitsCoveredAsync(coveredSnap, CancellationToken.None)).IsTrue();

		var allUnits = await catalogStore.ReadCatalogUnitsAsync(coveredSnap, sourcePaths: null, CancellationToken.None);
		await Assert.That(allUnits.Count).IsEqualTo(2);
		await Assert.That(allUnits[0].SourcePath).IsEqualTo("src/a.ts");
		await Assert.That(allUnits[1].SourcePath).IsEqualTo("src/b.ts");

		var filteredUnits = await catalogStore.ReadCatalogUnitsAsync(coveredSnap, ["src/b.ts"], CancellationToken.None);
		await Assert.That(filteredUnits.Count).IsEqualTo(1);
		await Assert.That(filteredUnits[0].SourcePath).IsEqualTo("src/b.ts");
		await Assert.That(filteredUnits[0].Unit.Name).IsEqualTo("betaFn");

		var emptyFilter = await catalogStore.ReadCatalogUnitsAsync(coveredSnap, [], CancellationToken.None);
		await Assert.That(emptyFilter.Count).IsEqualTo(0);

		// Publish a contribution with CatalogUnitsOmitted = true.
		var (cOmitted, _, _) = StorageContractFixtures.CreateContribution("src/c.ts", "gammaFn", comment: "Gamma function", omitCatalogUnits: true);
		var uncoveredSnap = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2, cOmitted]) },
			CancellationToken.None);

		await Assert.That(await catalogStore.AreCatalogUnitsCoveredAsync(uncoveredSnap, CancellationToken.None)).IsFalse();
	}

	[Test]
	public async Task SearchCatalogAsync_MatchesNamesAndSynopsesAndRanksNameMatchesHigher()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var graphStore = bundle.Graph;
		var catalogStore = bundle.Catalog;

		var (c1, nodeNameMatch, _) = StorageContractFixtures.CreateContribution("src/token.ts", "refreshToken", comment: "Handles credential renewal");
		var (c2, nodeBodyMatch, _) = StorageContractFixtures.CreateContribution("src/session.ts", "openSession", comment: "Starts session and stores refresh token");
		var (c3, nodeAudit, _) = StorageContractFixtures.CreateContribution("src/audit.ts", "emitAudit", comment: "Writes compliance record");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2, c3]) },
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
				new CatalogEntry
				{
					NodeId = nodeAudit.Id,
					Name = "emitAudit",
					InputFingerprint = "fp-3",
					DeterministicSynopsis = "Writes telemetry event",
					CopilotSynopsis = "Records compliance ledger snapshot",
				},
			]),
			CancellationToken.None);

		var matches = await catalogStore.SearchCatalogAsync(
			snapshot,
			new CatalogSearchRequest("refreshToken", Limit: 10),
			CancellationToken.None);

		await Assert.That(matches.Count).IsEqualTo(2);
		await Assert.That(matches[0].Node.Id).IsEqualTo(nodeNameMatch.Id);
		await Assert.That(matches[0].Score).IsGreaterThan(matches[1].Score);
		await Assert.That(matches[1].Node.Id).IsEqualTo(nodeBodyMatch.Id);

		var copilotSynopsisMatches = await catalogStore.SearchCatalogAsync(
			snapshot,
			new CatalogSearchRequest("compliance ledger", Limit: 10),
			CancellationToken.None);

		await Assert.That(copilotSynopsisMatches.Count).IsEqualTo(1);
		await Assert.That(copilotSynopsisMatches[0].Node.Id).IsEqualTo(nodeAudit.Id);
	}

	[Test]
	public async Task CatalogEmbeddingsAndVectorSearch_RankByCosineFilterDeletedAndHandleDimensionMismatch()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var graphStore = bundle.Graph;
		var catalogStore = bundle.Catalog;

		var (c1, nodeAuth, _) = StorageContractFixtures.CreateContribution("src/auth.ts", "verifyJwt", comment: "Verifies JWT signature");
		var (c2, nodeCache, _) = StorageContractFixtures.CreateContribution("src/cache.ts", "evictCache", comment: "Evicts expired cache entries");
		var (c3, nodeMetrics, _) = StorageContractFixtures.CreateContribution("src/metrics.ts", "recordLatency", comment: "Records request latency");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2, c3]) },
			CancellationToken.None);

		// Invalid empty vector always throws InvalidRequest.
		var emptyVecError = await Assert.ThrowsAsync<StorageException>(async () =>
			await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest([], Limit: 5),
				CancellationToken.None));
		await Assert.That(emptyVecError!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);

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

		if (graphStore.SupportsVectorSearch)
		{
			var emptyBeforeWrite = await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest([1f, 0f, 0f], Limit: 5),
				CancellationToken.None);
			await Assert.That(emptyBeforeWrite.Count).IsEqualTo(0);
		}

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

		if (graphStore.SupportsVectorSearch)
		{
			var vectorMatches = await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 2),
				CancellationToken.None);

			await Assert.That(vectorMatches.Count).IsEqualTo(2);
			await Assert.That(vectorMatches[0].Node.Id).IsEqualTo(nodeAuth.Id);
			await Assert.That(vectorMatches[0].Score).IsGreaterThan(0.99);
			await Assert.That(vectorMatches[1].Node.Id).IsEqualTo(nodeMetrics.Id);
			await Assert.That(vectorMatches[1].Score).IsGreaterThan(0.79);

			// Dimension mismatch returns empty cleanly.
			var mismatchMatches = await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f, 0.0f], Limit: 5),
				CancellationToken.None);
			await Assert.That(mismatchMatches.Count).IsEqualTo(0);

			// Deleting nodeAuth removes its vector from KNN results.
			await catalogStore.DeleteCatalogEntriesAsync(snapshot, [nodeAuth.Id], CancellationToken.None);
			var afterDelete = await catalogStore.SearchCatalogVectorsAsync(
				snapshot,
				new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 5),
				CancellationToken.None);
			await Assert.That(afterDelete.Count).IsEqualTo(2);
			await Assert.That(afterDelete[0].Node.Id).IsEqualTo(nodeMetrics.Id);
		}
		else
		{
			// When native vector search is unavailable, backends either fall back to exact cosine ranking
			// or surface a StorageException parity error.
			try
			{
				var fallbackMatches = await catalogStore.SearchCatalogVectorsAsync(
					snapshot,
					new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 2),
					CancellationToken.None);
				await Assert.That(fallbackMatches.Count).IsEqualTo(2);
				await Assert.That(fallbackMatches[0].Node.Id).IsEqualTo(nodeAuth.Id);

				var mismatchMatches = await catalogStore.SearchCatalogVectorsAsync(
					snapshot,
					new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f, 0.0f], Limit: 5),
					CancellationToken.None);
				await Assert.That(mismatchMatches.Count).IsEqualTo(0);
			}
			catch (StorageException ex)
			{
				await Assert.That(ex.Message).IsNotEmpty();
			}
		}
	}
}
