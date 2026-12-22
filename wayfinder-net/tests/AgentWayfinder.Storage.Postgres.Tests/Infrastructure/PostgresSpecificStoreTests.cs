using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Tests.Storage.Contracts;

namespace AgentWayfinder.Storage.Postgres.Tests.Infrastructure;

public sealed class PostgresSpecificStoreTests
{
	[Test]
	public async Task SchemaIsolation_SameWorkspaceAcrossDistinctSchemas_KeepsGraphsCatalogAndSpendIsolated()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schemaA = PostgresContainerFixture.CreateSchemaName("iso_a");
		var schemaB = PostgresContainerFixture.CreateSchemaName("iso_b");

		var fixedNow = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.Zero);
		var options = new StorageContractOptions { Now = () => fixedNow };

		await using var bundleA = PostgresContainerFixture.OpenBundle(
			connectionString,
			schemaA,
			options,
			dropSchemaOnDispose: true);
		await using var bundleB = PostgresContainerFixture.OpenBundle(
			connectionString,
			schemaB,
			options,
			dropSchemaOnDispose: true);

		const string sharedWorkspace = "/shared-workspace";

		var (contribA, nodeA, _) = StorageContractFixtures.CreateContribution(
			"src/alpha.ts",
			"alphaOnlyFunction",
			comment: "Schema A handler");
		var (contribB, nodeB, _) = StorageContractFixtures.CreateContribution(
			"src/beta.ts",
			"betaOnlyFunction",
			comment: "Schema B handler");

		var snapA = await bundleA.Graph.PublishAsync(
			new PublishRequest { Workspace = sharedWorkspace, Update = GraphUpdate.Create([contribA]) },
			CancellationToken.None);
		var snapB = await bundleB.Graph.PublishAsync(
			new PublishRequest { Workspace = sharedWorkspace, Update = GraphUpdate.Create([contribB]) },
			CancellationToken.None);

		await Assert.That(snapA.Version).IsEqualTo(1UL);
		await Assert.That(snapB.Version).IsEqualTo(1UL);

		// Graph isolation
		var lookupAInA = await bundleA.Graph.LookupNodesAsync(
			snapA,
			new NodeLookupRequest { Text = "alphaOnlyFunction", Limit = 5 },
			CancellationToken.None);
		var lookupBInA = await bundleA.Graph.LookupNodesAsync(
			snapA,
			new NodeLookupRequest { Text = "betaOnlyFunction", Limit = 5 },
			CancellationToken.None);
		var lookupBInB = await bundleB.Graph.LookupNodesAsync(
			snapB,
			new NodeLookupRequest { Text = "betaOnlyFunction", Limit = 5 },
			CancellationToken.None);
		var lookupAInB = await bundleB.Graph.LookupNodesAsync(
			snapB,
			new NodeLookupRequest { Text = "alphaOnlyFunction", Limit = 5 },
			CancellationToken.None);

		await Assert.That(lookupAInA.Count).IsEqualTo(1);
		await Assert.That(lookupBInA.Count).IsEqualTo(0);
		await Assert.That(lookupBInB.Count).IsEqualTo(1);
		await Assert.That(lookupAInB.Count).IsEqualTo(0);

		// Catalog isolation
		await bundleA.Catalog.WriteCatalogAsync(
			snapA,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeA.Id,
					Name = "alphaOnlyFunction",
					InputFingerprint = "fp-a",
					DeterministicSynopsis = "Schema A exclusive synopsis",
				},
			]),
			CancellationToken.None);
		await bundleB.Catalog.WriteCatalogAsync(
			snapB,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeB.Id,
					Name = "betaOnlyFunction",
					InputFingerprint = "fp-b",
					DeterministicSynopsis = "Schema B exclusive synopsis",
				},
			]),
			CancellationToken.None);

		var searchA = await bundleA.Catalog.SearchCatalogAsync(
			snapA,
			new CatalogSearchRequest("exclusive synopsis", 10),
			CancellationToken.None);
		var searchB = await bundleB.Catalog.SearchCatalogAsync(
			snapB,
			new CatalogSearchRequest("exclusive synopsis", 10),
			CancellationToken.None);

		await Assert.That(searchA.Count).IsEqualTo(1);
		await Assert.That(searchA[0].Node.Id).IsEqualTo(nodeA.Id);
		await Assert.That(searchB.Count).IsEqualTo(1);
		await Assert.That(searchB[0].Node.Id).IsEqualTo(nodeB.Id);

		// Spend and planner metrics isolation
		var limits = new SpendLimits(Daily: 1.00, Weekly: 1.00, Monthly: 1.00);
		var reservedA = await bundleA.Spend.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 1.00, 1.00, limits),
			CancellationToken.None);
		await Assert.That(reservedA.Amount).IsEqualTo(1.00);

		// Schema A is now exhausted, while Schema B still has its full daily budget.
		var exhaustedA = await Assert.ThrowsAsync<StorageException>(async () =>
			await bundleA.Spend.ReserveSpendAsync(
				new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.25, 0.25, limits),
				CancellationToken.None));
		await Assert.That(exhaustedA!.ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);

		var reservedB = await bundleB.Spend.ReserveSpendAsync(
			new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 1.00, 1.00, limits),
			CancellationToken.None);
		await Assert.That(reservedB.Amount).IsEqualTo(1.00);

		await bundleA.PlannerMetrics.RecordCopilotPlannerMetricAsync(
			new CopilotPlannerMetric
			{
				RecordedAt = fixedNow,
				Model = "model-a",
				ActualModel = "model-a",
				MaxAiCredits = 10,
				Outcome = CopilotPlannerOutcome.Success,
				Duration = TimeSpan.FromMilliseconds(100),
				PromptBytes = 100,
				ResponseBytes = 50,
				PremiumRequestCredits = MetricValue.Exact(1),
			},
			CancellationToken.None);

		var metricsA = await bundleA.PlannerMetrics.ReadCopilotPlannerDailyMetricsAsync(fixedNow, CancellationToken.None);
		var metricsB = await bundleB.PlannerMetrics.ReadCopilotPlannerDailyMetricsAsync(fixedNow, CancellationToken.None);
		await Assert.That(metricsA.Count).IsEqualTo(1);
		await Assert.That(metricsB.Count).IsEqualTo(0);
	}

	[Test]
	public async Task ConcurrentWorkspacePublishes_DirectAndContributionSessions_ProduceMonotonicVersionsWithoutDeadlocks()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("conc_pub");
		const string workspace = "/concurrent-ws";
		const int workerCount = 10;

		// Initialize schema once before concurrent opens.
		await using var ownerBundle = PostgresContainerFixture.OpenBundle(
			connectionString,
			schema,
			dropSchemaOnDispose: true);

		var workerBundles = new ScopedPostgresStoreBundle[workerCount];
		try
		{
			for (var i = 0; i < workerCount; i++)
			{
				workerBundles[i] = PostgresContainerFixture.OpenBundle(connectionString, schema, dropSchemaOnDispose: false);
			}

			var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var tasks = new Task<ulong>[workerCount];

			for (var i = 0; i < workerCount; i++)
			{
				var workerIndex = i;
				var workerBundle = workerBundles[i];
				tasks[i] = Task.Run(async () =>
				{
					await startGate.Task.ConfigureAwait(false);
					var sourcePath = $"src/worker_{workerIndex}.ts";
					var (contribution, _, _) = StorageContractFixtures.CreateContribution(
						sourcePath,
						$"workerFn{workerIndex}");

					if (workerIndex % 2 == 0)
					{
						var snapshot = await workerBundle.Graph.PublishAsync(
							new PublishRequest
							{
								Workspace = workspace,
								Update = GraphUpdate.Create([contribution]),
							},
							CancellationToken.None).ConfigureAwait(false);
						return snapshot.Version;
					}

					await using var session = await workerBundle.Graph.BeginContributionSessionAsync(
						workspace,
						CancellationToken.None).ConfigureAwait(false);
					await session.StageSourceAsync(sourcePath, CancellationToken.None).ConfigureAwait(false);
					await session.WriteContributionAsync(contribution, CancellationToken.None).ConfigureAwait(false);
					await session.SealContributionsAsync(CancellationToken.None).ConfigureAwait(false);
					_ = await session.SealWorkspaceFactsAsync(CancellationToken.None).ConfigureAwait(false);
					var committed = await session.CommitAsync(
						new CommitRequest(),
						CancellationToken.None).ConfigureAwait(false);
					return committed.Version;
				});
			}

			startGate.SetResult();
			var versions = await Task.WhenAll(tasks);
			Array.Sort(versions);

			for (var i = 0; i < workerCount; i++)
			{
				await Assert.That(versions[i]).IsEqualTo((ulong)(i + 1));
			}

			var latest = await ownerBundle.Graph.OpenSnapshotAsync(
				new OpenSnapshotRequest(workspace),
				CancellationToken.None);
			await Assert.That(latest.Version).IsEqualTo((ulong)workerCount);
		}
		finally
		{
			for (var i = 0; i < workerBundles.Length; i++)
			{
				if (workerBundles[i] is not null)
				{
					await workerBundles[i].DisposeAsync();
				}
			}
		}
	}

	[Test]
	public async Task ConcurrentSpendReservations_AcrossMultipleConnections_NeverExceedSpendLimits()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("conc_spend");
		var fixedUtc = new DateTimeOffset(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);
		var options = new StorageContractOptions { Now = () => fixedUtc };

		await using var ownerBundle = PostgresContainerFixture.OpenBundle(
			connectionString,
			schema,
			options,
			dropSchemaOnDispose: true);

		const int connectionCount = 12;
		var bundles = new ScopedPostgresStoreBundle[connectionCount];
		try
		{
			for (var i = 0; i < connectionCount; i++)
			{
				bundles[i] = PostgresContainerFixture.OpenBundle(
					connectionString,
					schema,
					options,
					dropSchemaOnDispose: false);
			}

			var limits = new SpendLimits(Daily: 1.00, Weekly: 1.00, Monthly: 1.00);
			var startGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var tasks = new Task<(bool Succeeded, double Amount, StorageErrorCode? ErrorCode)>[connectionCount];

			for (var i = 0; i < connectionCount; i++)
			{
				var spendStore = bundles[i].Spend;
				tasks[i] = Task.Run(async () =>
				{
					await startGate.Task.ConfigureAwait(false);
					try
					{
						var reserved = await spendStore.ReserveSpendAsync(
							new SpendReservationRequest(PlannerProviderNames.Claude, SpendUnits.Usd, 0.25, 0.25, limits),
							CancellationToken.None).ConfigureAwait(false);
						return (true, reserved.Amount, (StorageErrorCode?)null);
					}
					catch (StorageException ex)
					{
						return (false, 0.0, ex.ErrorCode);
					}
				});
			}

			startGate.SetResult();
			var results = await Task.WhenAll(tasks);

			var succeededCount = 0;
			var totalReserved = 0.0;
			var limitExceededCount = 0;

			for (var i = 0; i < results.Length; i++)
			{
				if (results[i].Succeeded)
				{
					succeededCount++;
					totalReserved += results[i].Amount;
				}
				else
				{
					await Assert.That(results[i].ErrorCode).IsEqualTo(StorageErrorCode.SpendLimitExceeded);
					limitExceededCount++;
				}
			}

			await Assert.That(succeededCount).IsEqualTo(4);
			await Assert.That(limitExceededCount).IsEqualTo(connectionCount - 4);
			await Assert.That(Math.Round(totalReserved, 4)).IsEqualTo(1.00);
		}
		finally
		{
			for (var i = 0; i < bundles.Length; i++)
			{
				if (bundles[i] is not null)
				{
					await bundles[i].DisposeAsync();
				}
			}
		}
	}

	[Test]
	public async Task PgVectorContainer_EnablesNativeVectorSearch_AndDisableOptionFallsBackToCosineRanking()
	{
		await using var nativeBundle = await PostgresContainerFixture.OpenIsolatedBundleAsync(
			enableVectorExtension: true,
			usePlainPostgres: false);
		await Assert.That(nativeBundle.Graph.SupportsVectorSearch).IsTrue();

		await using var disabledBundle = await PostgresContainerFixture.OpenIsolatedBundleAsync(
			enableVectorExtension: false,
			usePlainPostgres: false);
		await Assert.That(disabledBundle.Graph.SupportsVectorSearch).IsFalse();

		await VerifyVectorSearchFallbackAsync(disabledBundle);
	}

	[Test]
	public async Task NonPgVectorPostgres_InitializesCleanly_ReportsSupportsVectorSearchFalse_AndFallsBackToExactCosine()
	{
		await using var plainBundle = await PostgresContainerFixture.OpenIsolatedBundleAsync(
			enableVectorExtension: true,
			usePlainPostgres: true);

		await Assert.That(plainBundle.Graph.SupportsVectorSearch).IsFalse();

		await VerifyVectorSearchFallbackAsync(plainBundle);
	}

	[Test]
	public async Task SafeLocationFormatting_NeverExposesConnectionStringPasswords()
	{
		const string secretPassword = "SuperSecretPassword_98765!";

		var keyValueFormatted = PostgresStoreOptions.FormatSafeLocation(
			$"Host=db.internal.example;Port=5433;Database=wayfinder_prod;Username=appuser;Password={secretPassword};SSL Mode=Require",
			"team_alpha");
		await Assert.That(keyValueFormatted).IsEqualTo("postgres://db.internal.example:5433/wayfinder_prod?schema=team_alpha");
		await Assert.That(keyValueFormatted).DoesNotContain(secretPassword);
		await Assert.That(keyValueFormatted).DoesNotContain("appuser");

		var uriFormatted = PostgresStoreOptions.FormatSafeLocation(
			$"postgres://appuser:{Uri.EscapeDataString(secretPassword)}@db.internal.example:5434/wayfinder_prod?sslmode=require",
			"team_beta");
		await Assert.That(uriFormatted).IsEqualTo("postgres://db.internal.example:5434/wayfinder_prod?schema=team_beta");
		await Assert.That(uriFormatted).DoesNotContain(secretPassword);
		await Assert.That(uriFormatted).DoesNotContain("appuser");

		await using var liveBundle = await PostgresContainerFixture.OpenIsolatedBundleAsync();
		await Assert.That(liveBundle.ProviderName).IsEqualTo(StorageProviderNames.Postgres);
		await Assert.That(liveBundle.Location).StartsWith("postgres://");
		await Assert.That(liveBundle.Location).Contains("?schema=");
		await Assert.That(liveBundle.Location).DoesNotContain("wayfinder_test_pw");
	}

	[Test]
	public async Task MixedCaseSchema_QuotesSearchPathAndMeasuresStorageBytes()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var mixedSchema = $"MixedCase_{Guid.NewGuid():N}"[..24];

		await using var bundle = PostgresContainerFixture.OpenBundle(
			connectionString,
			mixedSchema,
			options: null,
			dropSchemaOnDispose: true);

		var (contrib, fn, _) = StorageContractFixtures.CreateContribution("src/mixed.ts", "MixedSchemaFn");
		var snapshot = await bundle.Graph.PublishAsync(
			new PublishRequest { Workspace = "/mixed-ws", Update = GraphUpdate.Create([contrib]) },
			CancellationToken.None);

		var found = await bundle.Graph.LookupExactNodesAsync(snapshot, fn.Id, CancellationToken.None);
		await Assert.That(found.Count).IsEqualTo(1);
		await Assert.That(found[0].Node.Id).IsEqualTo(fn.Id);

		var storageBytes = await bundle.GetStorageSizeBytesAsync(CancellationToken.None);
		await Assert.That(storageBytes).IsGreaterThan(0L);
	}

	[Test]
	public async Task ConcurrentVectorTableCreation_AcrossWorkspacesInSameSchema_Succeeds()
	{
		var connectionString = await PostgresContainerFixture.GetPgVectorConnectionStringAsync();
		var schema = PostgresContainerFixture.CreateSchemaName("vec_race");

		await using var ownerBundle = PostgresContainerFixture.OpenBundle(
			connectionString,
			schema,
			options: null,
			dropSchemaOnDispose: true);

		const int workspaceCount = 4;
		var bundles = new IWayfinderStoreBundle[workspaceCount];
		var snapshots = new Snapshot[workspaceCount];
		var nodeIds = new string[workspaceCount];

		try
		{
			for (var i = 0; i < workspaceCount; i++)
			{
				bundles[i] = PostgresContainerFixture.OpenBundle(
					connectionString,
					schema,
					options: null,
					dropSchemaOnDispose: false);
				var (contrib, node, _) = StorageContractFixtures.CreateContribution($"src/w{i}.ts", $"fn{i}");
				snapshots[i] = await bundles[i].Graph.PublishAsync(
					new PublishRequest { Workspace = $"/ws-vec-{i}", Update = GraphUpdate.Create([contrib]) },
					CancellationToken.None);
				nodeIds[i] = node.Id;
				await bundles[i].Catalog.WriteCatalogAsync(
					snapshots[i],
					new CatalogWriteRequest([new CatalogEntry { NodeId = node.Id, Name = $"fn{i}", DeterministicSynopsis = $"Synopsis {i}" }]),
					CancellationToken.None);
			}

			var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var tasks = new Task[workspaceCount];
			for (var i = 0; i < workspaceCount; i++)
			{
				var index = i;
				tasks[i] = Task.Run(async () =>
				{
					await gate.Task.ConfigureAwait(false);
					await bundles[index].Catalog.WriteCatalogEmbeddingsAsync(
						snapshots[index],
						new CatalogEmbeddingWriteRequest(
						[
							new CatalogEmbedding
							{
								NodeId = nodeIds[index],
								Source = CatalogEmbeddingSource.Deterministic,
								Text = $"Synopsis {index}",
								Vector = [1f, 0f, 0f, 0f, 0f, 0f, (float)(index + 1)],
							},
						]),
						CancellationToken.None).ConfigureAwait(false);
				});
			}

			gate.SetResult();
			await Task.WhenAll(tasks);

			for (var i = 0; i < workspaceCount; i++)
			{
				var matches = await bundles[i].Catalog.SearchCatalogVectorsAsync(
					snapshots[i],
					new CatalogVectorSearchRequest([1f, 0f, 0f, 0f, 0f, 0f, (float)(i + 1)], 5),
					CancellationToken.None);
				await Assert.That(matches.Count).IsEqualTo(1);
				await Assert.That(matches[0].Node.Id).IsEqualTo(nodeIds[i]);
			}
		}
		finally
		{
			for (var i = 0; i < bundles.Length; i++)
			{
				if (bundles[i] is not null)
				{
					await bundles[i].DisposeAsync();
				}
			}
		}
	}

	private static async Task VerifyVectorSearchFallbackAsync(IWayfinderStoreBundle bundle)
	{
		var (cAuth, nodeAuth, _) = StorageContractFixtures.CreateContribution(
			"src/auth.ts",
			"verifyJwt",
			comment: "Verifies JWT signature");
		var (cMetrics, nodeMetrics, _) = StorageContractFixtures.CreateContribution(
			"src/metrics.ts",
			"recordLatency",
			comment: "Records latency metric");
		var (cCache, nodeCache, _) = StorageContractFixtures.CreateContribution(
			"src/cache.ts",
			"evictCache",
			comment: "Evicts cache entries");

		var snapshot = await bundle.Graph.PublishAsync(
			new PublishRequest
			{
				Workspace = "/fallback-ws",
				Update = GraphUpdate.Create([cAuth, cMetrics, cCache]),
			},
			CancellationToken.None);

		await bundle.Catalog.WriteCatalogAsync(
			snapshot,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeAuth.Id,
					Name = "verifyJwt",
					InputFingerprint = "fp-auth",
					DeterministicSynopsis = "Verifies JWT signature",
				},
				new CatalogEntry
				{
					NodeId = nodeMetrics.Id,
					Name = "recordLatency",
					InputFingerprint = "fp-metrics",
					DeterministicSynopsis = "Records latency metric",
				},
				new CatalogEntry
				{
					NodeId = nodeCache.Id,
					Name = "evictCache",
					InputFingerprint = "fp-cache",
					DeterministicSynopsis = "Evicts cache entries",
				},
			]),
			CancellationToken.None);

		await bundle.Catalog.WriteCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = nodeAuth.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Verifies JWT signature",
					Vector = [1.0f, 0.0f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeMetrics.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Records latency metric",
					Vector = [0.8f, 0.6f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeCache.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Evicts cache entries",
					Vector = [0.0f, 1.0f, 0.0f],
				},
			]),
			CancellationToken.None);

		var ranked = await bundle.Catalog.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 2),
			CancellationToken.None);

		await Assert.That(ranked.Count).IsEqualTo(2);
		await Assert.That(ranked[0].Node.Id).IsEqualTo(nodeAuth.Id);
		await Assert.That(ranked[0].Score).IsGreaterThan(0.99);
		await Assert.That(ranked[1].Node.Id).IsEqualTo(nodeMetrics.Id);
		await Assert.That(ranked[1].Score).IsGreaterThan(0.79);

		// Dimension mismatch returns empty cleanly.
		var mismatch = await bundle.Catalog.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f, 0.0f], Limit: 5),
			CancellationToken.None);
		await Assert.That(mismatch.Count).IsEqualTo(0);

		// Deleting nodeAuth excludes it from fallback cosine results.
		await bundle.Catalog.DeleteCatalogEntriesAsync(snapshot, [nodeAuth.Id], CancellationToken.None);
		var afterDelete = await bundle.Catalog.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 5),
			CancellationToken.None);
		await Assert.That(afterDelete.Count).IsEqualTo(2);
		await Assert.That(afterDelete[0].Node.Id).IsEqualTo(nodeMetrics.Id);
	}
}
