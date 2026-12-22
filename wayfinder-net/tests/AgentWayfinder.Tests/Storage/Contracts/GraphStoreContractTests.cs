using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public abstract class GraphStoreContractTests
{
	protected virtual bool SupportsConcurrentConnections => true;

	protected abstract ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null);

	[Test]
	public async Task SnapshotLifecycle_PublishOpenRollbackPruneAndFactCounts()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var missingWs = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None));
		await Assert.That(missingWs!.ErrorCode).IsEqualTo(StorageErrorCode.WorkspaceNotFound);

		var (cV1, fnV1, _) = StorageContractFixtures.CreateContribution("src/a.ts", "fnV1");
		var (cOther, fnOther, _) = StorageContractFixtures.CreateContribution("src/b.ts", "otherFn");
		var callEdge = new Edge(fnV1.Id, fnOther.Id, "typescript:calls", fnV1.Evidence);

		var measurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);
		var writeMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);

		var v1 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cV1, cOther]),
				WorkspaceFacts = new Facts([], [callEdge]),
				Measurement = m => measurements[m.Name] = m,
				StorageWriteMeasurement = m => writeMeasurements[m.Name] = m,
			},
			CancellationToken.None);

		await Assert.That(v1.Version).IsEqualTo(1UL);
		await Assert.That(measurements.ContainsKey(PublishMeasurementNames.StorageWrite)).IsTrue();
		await Assert.That(measurements.ContainsKey(PublishMeasurementNames.Commit)).IsTrue();
		await Assert.That(writeMeasurements.Count).IsGreaterThan(0);

		var countsV1 = await store.GetFactCountsAsync(v1, CancellationToken.None);
		// 1 project + 2 files + 2 functions = 5 unique nodes; 2 contains + 2 defines + 1 call = 5 unique edges.
		await Assert.That(countsV1.Nodes).IsEqualTo(5);
		await Assert.That(countsV1.Edges).IsEqualTo(5);

		var (cV2, _, _) = StorageContractFixtures.CreateContribution("src/a.ts", "fnV2");
		var v2 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cV2]) },
			CancellationToken.None);
		await Assert.That(v2.Version).IsEqualTo(2UL);

		var (cV3, _, _) = StorageContractFixtures.CreateContribution("src/a.ts", "fnV3");
		var v3 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cV3]) },
			CancellationToken.None);
		await Assert.That(v3.Version).IsEqualTo(3UL);

		// Open latest and specific versions
		var latestBeforeRollback = await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None);
		await Assert.That(latestBeforeRollback.Version).IsEqualTo(v3.Version);

		var specificV1 = await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", v1.Version), CancellationToken.None);
		await Assert.That(specificV1.Version).IsEqualTo(v1.Version);

		var missingVersion = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", 999), CancellationToken.None));
		await Assert.That(missingVersion!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionNotFound);

		// Rollback to v2 removes v3 and preserves v2
		var rolled = await store.RollbackAsync(new RollbackRequest("ws", v2.Version), CancellationToken.None);
		await Assert.That(rolled.Version).IsEqualTo(v2.Version);

		var latestAfterRollback = await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None);
		await Assert.That(latestAfterRollback.Version).IsEqualTo(v2.Version);

		var v2Matches = await store.LookupNodesAsync(latestAfterRollback, new NodeLookupRequest { Text = "fnV2", Limit = 5 }, CancellationToken.None);
		var v3Matches = await store.LookupNodesAsync(latestAfterRollback, new NodeLookupRequest { Text = "fnV3", Limit = 5 }, CancellationToken.None);
		await Assert.That(v2Matches.Count).IsEqualTo(1);
		await Assert.That(v3Matches.Count).IsEqualTo(0);

		var missingV3 = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", v3.Version), CancellationToken.None));
		await Assert.That(missingV3!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionNotFound);

		// Prune versions before v2 marks v1 as GraphVersionPruned
		var pruned = await store.PruneAsync(new PruneRequest("ws", v2.Version), CancellationToken.None);
		await Assert.That(pruned.PrunedVersions).IsEqualTo(1);

		var prunedError = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", v1.Version), CancellationToken.None));
		await Assert.That(prunedError!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionPruned);

		var stillOpenV2 = await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", v2.Version), CancellationToken.None);
		await Assert.That(stillOpenV2.Version).IsEqualTo(v2.Version);
	}

	[Test]
	public async Task ContributionSession_StagesWritesSealsReplacesDependenciesCommitsAndMeasures()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (main, mainFn, _) = StorageContractFixtures.CreateContribution(
			"src/app/main.ts",
			"mainFn",
			unresolvedTarget: "./helper",
			dependencyTargets: ["src/app/old.ts"]);
		var (helper, helperFn, _) = StorageContractFixtures.CreateContribution("src/app/helper.ts", "helperFn");
		var (nested, utilFn, _) = StorageContractFixtures.CreateContribution("src/app/sub/util.ts", "utilFn");

		await using var session = await store.BeginContributionSessionAsync("ws", CancellationToken.None);
		await session.StageSourceAsync(main.SourcePath, CancellationToken.None);
		await session.StageSourceAsync(helper.SourcePath, CancellationToken.None);
		await session.StageSourceAsync(nested.SourcePath, CancellationToken.None);

		await session.WriteContributionAsync(main, CancellationToken.None);
		await session.WriteContributionAsync(helper, CancellationToken.None);
		await session.WriteContributionAsync(nested, CancellationToken.None);

		// External readers must not see uncommitted session data.
		var beforeCommitError = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None));
		await Assert.That(beforeCommitError!.ErrorCode).IsEqualTo(StorageErrorCode.WorkspaceNotFound);

		await session.SealContributionsAsync(CancellationToken.None);

		// Paged resolver reads work inside the active staged session.
		var pendingSnapshot = new Snapshot("ws", 1, DateTimeOffset.UtcNow);
		var page1 = await session.GetResolverProjectionPageAsync(
			pendingSnapshot,
			new ResolverProjectionPageRequest("project:.", "typescript", string.Empty, 2),
			CancellationToken.None);
		await Assert.That(page1.Count).IsEqualTo(2);
		await Assert.That(page1[0].SourcePath).IsEqualTo("src/app/helper.ts");
		await Assert.That(page1[1].SourcePath).IsEqualTo("src/app/main.ts");
		await Assert.That(page1[1].UnresolvedReferences.Count).IsEqualTo(1);
		await Assert.That(page1[1].UnresolvedReferences[0].Bindings.Count).IsEqualTo(1);

		var page2 = await session.GetResolverProjectionPageAsync(
			pendingSnapshot,
			new ResolverProjectionPageRequest("project:.", "typescript", page1[^1].SourcePath, 2),
			CancellationToken.None);
		await Assert.That(page2.Count).IsEqualTo(1);
		await Assert.That(page2[0].SourcePath).IsEqualTo("src/app/sub/util.ts");

		var (target, found) = await session.TryGetResolverTargetAsync(
			pendingSnapshot,
			new ResolverTargetRequest("project:.", "typescript", "src/app/helper.ts"),
			CancellationToken.None);
		await Assert.That(found).IsTrue();
		await Assert.That(target!.Nodes.Count).IsEqualTo(3);

		var shallowPkg = await session.GetResolverPackagePageAsync(
			pendingSnapshot,
			new ResolverPackagePageRequest("project:.", "typescript", "src/app", Recursive: false, string.Empty, 10),
			CancellationToken.None);
		await Assert.That(shallowPkg.Count).IsEqualTo(2);

		var recursivePkg = await session.GetResolverPackagePageAsync(
			pendingSnapshot,
			new ResolverPackagePageRequest("project:.", "typescript", "src/app", Recursive: true, string.Empty, 10),
			CancellationToken.None);
		await Assert.That(recursivePkg.Count).IsEqualTo(3);

		// Replace dependencies before sealing workspace facts.
		var updatedMain = main.WithDependencies([new Dependency("src/app/main.ts", "src/app/helper.ts")]);
		await session.ReplaceContributionDependenciesAsync([updatedMain], CancellationToken.None);

		var callEdge1 = new Edge(mainFn.Id, helperFn.Id, "typescript:calls", mainFn.Evidence);
		var callEdge2 = new Edge(helperFn.Id, utilFn.Id, "typescript:calls", helperFn.Evidence);

		// Duplicate edge across calls must be deduplicated.
		await session.WriteWorkspaceFactsAsync(new Facts([], [callEdge1]), CancellationToken.None);
		await session.WriteWorkspaceFactsAsync(new Facts([], [callEdge1, callEdge2]), CancellationToken.None);

		var sealedCounts = await session.SealWorkspaceFactsAsync(CancellationToken.None);
		await Assert.That(sealedCounts.Nodes).IsEqualTo(0);
		await Assert.That(sealedCounts.Edges).IsEqualTo(2);

		var lifecycleMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);
		var writeMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);

		var snapshot = await session.CommitAsync(
			new CommitRequest
			{
				Measurement = m => lifecycleMeasurements[m.Name] = m,
				StorageWriteMeasurement = m => writeMeasurements[m.Name] = m,
			},
			CancellationToken.None);

		await Assert.That(snapshot.Version).IsEqualTo(1UL);
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.Commit)).IsTrue();
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.StagedTransaction)).IsTrue();
		await Assert.That(writeMeasurements.Count).IsGreaterThan(0);

		// Verify replaced dependency persisted on committed snapshot.
		var committedPage = await store.GetResolverProjectionPageAsync(
			snapshot,
			new ResolverProjectionPageRequest("project:.", "typescript", "src/app/helper.ts", 1),
			CancellationToken.None);
		await Assert.That(committedPage.Count).IsEqualTo(1);
		await Assert.That(committedPage[0].Dependencies.Count).IsEqualTo(1);
		await Assert.That(committedPage[0].Dependencies[0].TargetPath).IsEqualTo("src/app/helper.ts");
	}

	[Test]
	public async Task ContributionSession_RollbackLeaksNoData_AndClosesUnstagedSources()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		// Rolled-back session leaves no partial workspace.
		await using (var rolledBackSession = await store.BeginContributionSessionAsync("ws", CancellationToken.None))
		{
			var (temp, _, _) = StorageContractFixtures.CreateContribution("src/temp.ts", "tempFn");
			await rolledBackSession.StageSourceAsync(temp.SourcePath, CancellationToken.None);
			await rolledBackSession.WriteContributionAsync(temp, CancellationToken.None);
			await rolledBackSession.SealContributionsAsync(CancellationToken.None);
			await rolledBackSession.RollbackAsync(CancellationToken.None);
		}

		var error = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None));
		await Assert.That(error!.ErrorCode).IsEqualTo(StorageErrorCode.WorkspaceNotFound);

		// Commit v1 with keep.ts + remove.ts, then stage only keep.ts in v2 without rewriting it.
		var (keep, _, _) = StorageContractFixtures.CreateContribution("src/keep.ts", "keepFn");
		var (remove, _, _) = StorageContractFixtures.CreateContribution("src/remove.ts", "removeFn");
		var v1 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([keep, remove]) },
			CancellationToken.None);

		await using var v2Session = await store.BeginContributionSessionAsync("ws", CancellationToken.None);
		await v2Session.StageSourceAsync("src/keep.ts", CancellationToken.None);
		var v2 = await v2Session.CommitAsync(new CommitRequest(), CancellationToken.None);

		await Assert.That(v2.Version).IsEqualTo(v1.Version + 1UL);

		var (keepTarget, keepFound) = await store.TryGetResolverTargetAsync(
			v2,
			new ResolverTargetRequest("project:.", "typescript", "src/keep.ts"),
			CancellationToken.None);
		var (_, removeFoundV2) = await store.TryGetResolverTargetAsync(
			v2,
			new ResolverTargetRequest("project:.", "typescript", "src/remove.ts"),
			CancellationToken.None);
		var (_, removeFoundV1) = await store.TryGetResolverTargetAsync(
			v1,
			new ResolverTargetRequest("project:.", "typescript", "src/remove.ts"),
			CancellationToken.None);

		await Assert.That(keepFound).IsTrue();
		await Assert.That(keepTarget!.Nodes.Count).IsEqualTo(3);
		await Assert.That(removeFoundV2).IsFalse();
		await Assert.That(removeFoundV1).IsTrue();
	}

	[Test]
	public async Task IncrementalPublish_AndFindAffectedSources_HandlesChangedDeletedAndReverseDependents()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (libV1, libFnV1, _) = StorageContractFixtures.CreateContribution("src/lib.ts", "computeV1");
		var (appV1, appFnV1, _) = StorageContractFixtures.CreateContribution("src/app.ts", "runApp", dependencyTargets: ["src/lib.ts"]);
		var (cliV1, _, _) = StorageContractFixtures.CreateContribution("src/cli.ts", "runCli", dependencyTargets: ["src/lib.ts"]);
		var (otherV1, otherFnV1, _) = StorageContractFixtures.CreateContribution("src/other.ts", "otherFn");

		var appCallsLib = new Edge(appFnV1.Id, libFnV1.Id, "typescript:calls", appFnV1.Evidence);
		var otherCallsLib = new Edge(otherFnV1.Id, libFnV1.Id, "typescript:calls", otherFnV1.Evidence);

		var v1 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([libV1, appV1, cliV1, otherV1]),
				WorkspaceFacts = new Facts([], [appCallsLib, otherCallsLib]),
			},
			CancellationToken.None);

		// Unchanged exported surface -> no affected sources.
		var unaffected = await store.FindAffectedSourcesAsync(
			v1,
			new AffectedSourcesRequest(GraphUpdate.Create([libV1])),
			CancellationToken.None);
		await Assert.That(unaffected.Count).IsEqualTo(0);

		// Changed exported surface -> reverse dependents src/app.ts and src/cli.ts are affected (sorted).
		var (libV2, libFnV2, _) = StorageContractFixtures.CreateContribution("src/lib.ts", "computeV2");
		var affectedByChange = await store.FindAffectedSourcesAsync(
			v1,
			new AffectedSourcesRequest(GraphUpdate.Create([libV2])),
			CancellationToken.None);
		await Assert.That(affectedByChange.Count).IsEqualTo(2);
		await Assert.That(affectedByChange[0]).IsEqualTo("src/app.ts");
		await Assert.That(affectedByChange[1]).IsEqualTo("src/cli.ts");

		// Deleted source (empty facts) -> reverse dependents are affected.
		var deletedLib = StorageContractFixtures.CreateDeletedContribution("src/lib.ts");
		var affectedByDelete = await store.FindAffectedSourcesAsync(
			v1,
			new AffectedSourcesRequest(GraphUpdate.Create([deletedLib])),
			CancellationToken.None);
		await Assert.That(affectedByDelete.Count).IsEqualTo(2);
		await Assert.That(affectedByDelete[0]).IsEqualTo("src/app.ts");
		await Assert.That(affectedByDelete[1]).IsEqualTo("src/cli.ts");

		// Incremental publish v2 updating lib.ts + app.ts retains cli.ts, other.ts, and otherCallsLib.
		var (appV2, appFnV2, _) = StorageContractFixtures.CreateContribution("src/app.ts", "runApp", dependencyTargets: ["src/lib.ts"]);
		var appCallsLibV2 = new Edge(appFnV2.Id, libFnV2.Id, "typescript:calls", appFnV2.Evidence);

		var v2 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([libV2, appV2]),
				WorkspaceFacts = new Facts([], [appCallsLibV2]),
				ReplacedWorkspaceFactOwners = ["src/lib.ts", "src/app.ts"],
			},
			CancellationToken.None);

		await Assert.That(v2.Version).IsEqualTo(2UL);

		var v1Matches = await store.LookupNodesAsync(v1, new NodeLookupRequest { Text = "computeV1", Limit = 5 }, CancellationToken.None);
		var v2OldMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "computeV1", Limit = 5 }, CancellationToken.None);
		var v2NewMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "computeV2", Limit = 5 }, CancellationToken.None);
		var v2OtherMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "otherFn", Limit = 5 }, CancellationToken.None);

		await Assert.That(v1Matches.Count).IsEqualTo(1);
		await Assert.That(v2OldMatches.Count).IsEqualTo(0);
		await Assert.That(v2NewMatches.Count).IsEqualTo(1);
		await Assert.That(v2OtherMatches.Count).IsEqualTo(1);

		var v2Counts = await store.GetFactCountsAsync(v2, CancellationToken.None);
		// 1 project + 4 files + 4 functions = 9 unique nodes; 4 contains + 4 defines + 2 call edges = 10 unique edges.
		await Assert.That(v2Counts.Nodes).IsEqualTo(9);
		await Assert.That(v2Counts.Edges).IsEqualTo(10);
	}

	[Test]
	public async Task ResolverProjections_PagingTargetLookupPackagePagingAndCacheInvalidationAcrossVersions()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA1, _, _) = StorageContractFixtures.CreateContribution("src/app/a.ts", "fnA_v1");
		var (cB1, _, _) = StorageContractFixtures.CreateContribution("src/app/b.ts", "fnB_v1");
		var (cSub1, _, _) = StorageContractFixtures.CreateContribution("src/app/sub/c.ts", "fnC_v1");

		var v1 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cA1, cB1, cSub1]) },
			CancellationToken.None);

		// Projection paging
		var page1 = await store.GetResolverProjectionPageAsync(
			v1,
			new ResolverProjectionPageRequest("project:.", "typescript", string.Empty, 2),
			CancellationToken.None);
		await Assert.That(page1.Count).IsEqualTo(2);
		await Assert.That(page1[0].SourcePath).IsEqualTo("src/app/a.ts");
		await Assert.That(page1[1].SourcePath).IsEqualTo("src/app/b.ts");

		var page2 = await store.GetResolverProjectionPageAsync(
			v1,
			new ResolverProjectionPageRequest("project:.", "typescript", page1[^1].SourcePath, 2),
			CancellationToken.None);
		await Assert.That(page2.Count).IsEqualTo(1);
		await Assert.That(page2[0].SourcePath).IsEqualTo("src/app/sub/c.ts");

		// Target lookup hit and miss
		var reqA = new ResolverTargetRequest("project:.", "typescript", "src/app/a.ts");
		var (targetV1, foundV1) = await store.TryGetResolverTargetAsync(v1, reqA, CancellationToken.None);
		await Assert.That(foundV1).IsTrue();
		await Assert.That(targetV1!.ExportedSurfaces[0].Name).IsEqualTo("fnA_v1");

		var (_, foundMissing) = await store.TryGetResolverTargetAsync(
			v1,
			new ResolverTargetRequest("project:.", "typescript", "src/app/missing.ts"),
			CancellationToken.None);
		await Assert.That(foundMissing).IsFalse();

		// Package paging (shallow vs recursive + paging)
		var shallow = await store.GetResolverPackagePageAsync(
			v1,
			new ResolverPackagePageRequest("project:.", "typescript", "src/app", Recursive: false, string.Empty, 10),
			CancellationToken.None);
		await Assert.That(shallow.Count).IsEqualTo(2);

		var recursivePage1 = await store.GetResolverPackagePageAsync(
			v1,
			new ResolverPackagePageRequest("project:.", "typescript", "src/app", Recursive: true, string.Empty, 2),
			CancellationToken.None);
		await Assert.That(recursivePage1.Count).IsEqualTo(2);

		var recursivePage2 = await store.GetResolverPackagePageAsync(
			v1,
			new ResolverPackagePageRequest("project:.", "typescript", "src/app", Recursive: true, recursivePage1[^1].SourcePath, 2),
			CancellationToken.None);
		await Assert.That(recursivePage2.Count).IsEqualTo(1);
		await Assert.That(recursivePage2[0].SourcePath).IsEqualTo("src/app/sub/c.ts");

		// Publish v2 updating src/app/a.ts -> v2 sees updated data while v1 retains v1 data.
		var (cA2, _, _) = StorageContractFixtures.CreateContribution("src/app/a.ts", "fnA_v2");
		var v2 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cA2]) },
			CancellationToken.None);

		var (targetV2, foundV2) = await store.TryGetResolverTargetAsync(v2, reqA, CancellationToken.None);
		await Assert.That(foundV2).IsTrue();
		await Assert.That(targetV2!.ExportedSurfaces[0].Name).IsEqualTo("fnA_v2");

		var (targetV1Again, foundV1Again) = await store.TryGetResolverTargetAsync(v1, reqA, CancellationToken.None);
		await Assert.That(foundV1Again).IsTrue();
		await Assert.That(targetV1Again!.ExportedSurfaces[0].Name).IsEqualTo("fnA_v1");

		// Rollback to v1 and publish a new v2 -> projection cache must invalidate rolled-back v2 entries!
		_ = await store.RollbackAsync(new RollbackRequest("ws", v1.Version), CancellationToken.None);
		var (cA2Reborn, _, _) = StorageContractFixtures.CreateContribution("src/app/a.ts", "fnA_v2_reborn");
		var v2Reborn = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cA2Reborn]) },
			CancellationToken.None);

		var (targetReborn, foundReborn) = await store.TryGetResolverTargetAsync(v2Reborn, reqA, CancellationToken.None);
		await Assert.That(foundReborn).IsTrue();
		await Assert.That(targetReborn!.ExportedSurfaces[0].Name).IsEqualTo("fnA_v2_reborn");
	}

	[Test]
	public async Task LexicalSearch_LookupLookupExactAndSearchNodes_SupportsPhrasesGroupsPrefixesFiltersAndScoring()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cAuth, fnAuth, fileAuth) = StorageContractFixtures.CreateContribution(
			"src/auth/tokenService.ts",
			"validateAccessToken",
			projectId: "project:alpha");
		var (cOrder, fnOrder, _) = StorageContractFixtures.CreateContribution(
			"src/auth/accessHelper.ts",
			"tokenForAccess",
			projectId: "project:alpha");
		var (cBilling, fnBilling, fileBilling) = StorageContractFixtures.CreateContribution(
			"src/billing/invoiceService.ts",
			"validateInvoiceAmount",
			projectId: "project:beta");

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cAuth, cOrder, cBilling]),
			},
			CancellationToken.None);

		// LookupExactNodesAsync by ID, qualified name, file path, and deduplicated project node
		var exactById = await store.LookupExactNodesAsync(snapshot, fnAuth.Id, CancellationToken.None);
		await Assert.That(exactById.Count).IsEqualTo(1);
		await Assert.That(exactById[0].Node.Id).IsEqualTo(fnAuth.Id);

		var exactByQualified = await store.LookupExactNodesAsync(snapshot, fnBilling.QualifiedName, CancellationToken.None);
		await Assert.That(exactByQualified.Count).IsEqualTo(1);
		await Assert.That(exactByQualified[0].Node.Id).IsEqualTo(fnBilling.Id);

		var exactByFilePath = await store.LookupExactNodesAsync(snapshot, fileAuth.Evidence.Span.Path, CancellationToken.None);
		await Assert.That(exactByFilePath.Count).IsEqualTo(1);
		await Assert.That(exactByFilePath[0].Node.Id).IsEqualTo(fileAuth.Id);

		var exactProject = await store.LookupExactNodesAsync(snapshot, "project:alpha", CancellationToken.None);
		await Assert.That(exactProject.Count).IsEqualTo(1);

		// LookupNodesAsync with kind and project filters
		var lookupAllValidate = await store.LookupNodesAsync(
			snapshot,
			new NodeLookupRequest { Text = "validate", Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(lookupAllValidate.Count).IsEqualTo(2);

		var lookupScopedBeta = await store.LookupNodesAsync(
			snapshot,
			new NodeLookupRequest { Text = "service", ProjectIds = ["project:beta"], Kinds = ["file"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(lookupScopedBeta.Count).IsEqualTo(1);
		await Assert.That(lookupScopedBeta[0].Node.Id).IsEqualTo(fileBilling.Id);

		// SearchNodesAsync: free text, MatchedFields, and exact-label scoring priority
		var freeText = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "access token", Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(freeText.Count).IsEqualTo(2);
		var authFreeTextMatch = freeText.Single(m => m.Node.Id == fnAuth.Id);
		await Assert.That(authFreeTextMatch.MatchedFields).Contains("label");

		var exactLabelOrder = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "validateAccessToken", Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(exactLabelOrder.Count).IsGreaterThanOrEqualTo(2);
		await Assert.That(exactLabelOrder[0].Node.Id).IsEqualTo(fnAuth.Id);
		await Assert.That(exactLabelOrder[0].MatchedFields).Contains("label");

		// SearchNodesAsync: phrase matching distinguishes token order ("access token" matches validateAccessToken, not tokenForAccess)
		var phraseMatches = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Phrases = ["access token"], Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(phraseMatches.Count).IsEqualTo(1);
		await Assert.That(phraseMatches[0].Node.Id).IsEqualTo(fnAuth.Id);

		// SearchNodesAsync: token groups + prefix matching
		var groupMatches = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { TokenGroups = [["valid", "invo"]], Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(groupMatches.Count).IsEqualTo(1);
		await Assert.That(groupMatches[0].Node.Id).IsEqualTo(fnBilling.Id);

		// SearchNodesAsync: project filter and source path filter
		var projectFiltered = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "service", ProjectIds = ["project:alpha"], Kinds = ["file"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(projectFiltered.Count).IsEqualTo(1);
		await Assert.That(projectFiltered[0].Node.Id).IsEqualTo(fileAuth.Id);

		var sourceFiltered = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "access", SourcePath = "src/auth/accessHelper.ts", Kinds = ["typescript:function"], Limit = 10 },
			CancellationToken.None);
		await Assert.That(sourceFiltered.Count).IsEqualTo(1);
		await Assert.That(sourceFiltered[0].Node.Id).IsEqualTo(fnOrder.Id);
	}

	[Test]
	public async Task LexicalSearch_DisableNodeFts_ReturnsNoMatches()
	{
		await using var bundle = await OpenStoreBundleAsync(new StorageContractOptions { DisableNodeFts = true });
		var store = bundle.Graph;

		await Assert.That(store.NodeFtsEnabled).IsFalse();

		var (cAuth, _, _) = StorageContractFixtures.CreateContribution("src/authService.ts", "validateAccessToken");
		var snapshot = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([cAuth]) },
			CancellationToken.None);

		var matches = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "access token", Limit = 10 },
			CancellationToken.None);
		await Assert.That(matches.Count).IsEqualTo(0);
	}

	[Test]
	public async Task TraverseAsync_HandlesDirectionsRelationsProjectScopeCyclesAndTruncation()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "nodeA", projectId: "project:alpha");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "nodeB", projectId: "project:alpha");
		var (cC, fnC, fileC) = StorageContractFixtures.CreateContribution("src/c.ts", "nodeC", projectId: "project:alpha");
		var (cD, fnD, _) = StorageContractFixtures.CreateContribution("src/d.ts", "nodeD", projectId: "project:alpha");
		var (cBeta1, fnBeta1, fileBeta1) = StorageContractFixtures.CreateContribution("src/beta1.ts", "betaEntry", projectId: "project:beta");
		var (cBeta2, fnBeta2, fileBeta2) = StorageContractFixtures.CreateContribution("src/beta2.ts", "betaInternal", projectId: "project:beta");

		var edges = new[]
		{
			new Edge(fnA.Id, fnB.Id, "typescript:calls", fnA.Evidence),
			new Edge(fnB.Id, fnC.Id, "typescript:calls", fnB.Evidence),
			new Edge(fnC.Id, fnD.Id, "typescript:calls", fnC.Evidence),
			new Edge(fnD.Id, fnB.Id, "typescript:calls", fnD.Evidence), // cycle D -> B
			new Edge(fnC.Id, fnBeta1.Id, "typescript:calls", fnC.Evidence),
			new Edge(fnBeta1.Id, fnBeta2.Id, "typescript:calls", fnBeta1.Evidence),
			new Edge(fileC.Id, fileBeta1.Id, "typescript:imports", fileC.Evidence), // cross-project file boundary
			new Edge(fileBeta1.Id, fileBeta2.Id, "typescript:imports", fileBeta1.Evidence),
		};

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB, cC, cD, cBeta1, cBeta2]),
				WorkspaceFacts = new Facts([], edges),
			},
			CancellationToken.None);

		// Outgoing with DepthLimit truncation
		var depthLimited = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnA.Id],
				Direction = TraversalDirection.Outgoing,
				Relations = ["typescript:calls"],
				MaxDepth = 1,
				MaxNodes = 20,
			},
			CancellationToken.None);
		await Assert.That(depthLimited.Facts.Nodes.Count).IsEqualTo(2);
		await Assert.That(depthLimited.Truncated).IsTrue();
		await Assert.That(depthLimited.TruncationReasons).Contains(TruncationReason.DepthLimit);

		// Outgoing with NodeLimit truncation
		var nodeLimited = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnA.Id],
				Direction = TraversalDirection.Outgoing,
				Relations = ["typescript:calls"],
				MaxDepth = 10,
				MaxNodes = 2,
			},
			CancellationToken.None);
		await Assert.That(nodeLimited.Facts.Nodes.Count).IsEqualTo(2);
		await Assert.That(nodeLimited.Truncated).IsTrue();
		await Assert.That(nodeLimited.TruncationReasons).Contains(TruncationReason.NodeLimit);

		// Cycle handling: terminates cleanly with all reachable nodes and cycle edge included
		var cyclic = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnA.Id],
				Direction = TraversalDirection.Outgoing,
				Relations = ["typescript:calls"],
				MaxDepth = 10,
				MaxNodes = 20,
			},
			CancellationToken.None);
		await Assert.That(cyclic.Facts.Nodes.Count).IsEqualTo(6);
		await Assert.That(cyclic.Facts.Edges.Count).IsEqualTo(6);
		await Assert.That(cyclic.Truncated).IsFalse();

		// Incoming traversal from fnC depth 2 -> {fnA, fnB, fnC, fnD}
		var incoming = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnC.Id],
				Direction = TraversalDirection.Incoming,
				Relations = ["typescript:calls"],
				MaxDepth = 2,
				MaxNodes = 20,
			},
			CancellationToken.None);
		await Assert.That(incoming.Facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(incoming.Facts.Nodes.Any(n => n.Id == fnA.Id)).IsTrue();
		await Assert.That(incoming.Facts.Nodes.Any(n => n.Id == fnD.Id)).IsTrue();
		await Assert.That(incoming.Truncated).IsFalse();

		// Both directions from fnB depth 1 -> incoming {fnA, fnD} + outgoing {fnC} + {fnB}
		var both = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnB.Id],
				Direction = TraversalDirection.Both,
				Relations = ["typescript:calls"],
				MaxDepth = 1,
				MaxNodes = 20,
			},
			CancellationToken.None);
		await Assert.That(both.Facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(both.Facts.Edges.All(e => e.Relation == "typescript:calls")).IsTrue();

		// Project scope stops at cross-project boundary (includes fileBeta1 as ScopeBoundary, does not expand to fileBeta2)
		var projectScoped = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fileC.Id],
				ProjectIds = ["project:alpha"],
				Direction = TraversalDirection.Outgoing,
				Relations = ["typescript:imports"],
				MaxDepth = 4,
				MaxNodes = 20,
			},
			CancellationToken.None);
		await Assert.That(projectScoped.ScopeBoundary).IsNotNull();
		await Assert.That(projectScoped.ScopeBoundary!.Value.Id).IsEqualTo(fileBeta1.Id);
		await Assert.That(projectScoped.Facts.Nodes.Any(n => n.Id == fileBeta1.Id)).IsTrue();
		await Assert.That(projectScoped.Facts.Nodes.Any(n => n.Id == fileBeta2.Id)).IsFalse();
	}

	[Test]
	public async Task ExplainAndExport_ReturnsSupportingFactsAndDeterministicFilteredExports()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "entryPoint");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "middleStep");
		var (cC, fnC, _) = StorageContractFixtures.CreateContribution("src/c.ts", "leafWorker");

		var edgeAB = new Edge(fnA.Id, fnB.Id, "typescript:calls", fnA.Evidence);
		var edgeBC = new Edge(fnB.Id, fnC.Id, "typescript:calls", fnB.Evidence);

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB, cC]),
				WorkspaceFacts = new Facts([], [edgeAB, edgeBC]),
			},
			CancellationToken.None);

		// Explain existing node
		var explanation = await store.ExplainAsync(snapshot, new ExplainRequest(fnB.Id), CancellationToken.None);
		await Assert.That(explanation.Node.Id).IsEqualTo(fnB.Id);
		await Assert.That(explanation.SupportingFacts.Edges.Count).IsEqualTo(3); // defines + edgeAB + edgeBC

		// Explain missing node throws InvalidRequest
		var explainMissing = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.ExplainAsync(snapshot, new ExplainRequest("node:does-not-exist"), CancellationToken.None));
		await Assert.That(explainMissing!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);

		// Unfiltered export is complete and deterministically ordered
		var sink1 = new StorageContractFixtures.CollectingExportSink();
		var sink2 = new StorageContractFixtures.CollectingExportSink();
		await store.ExportAsync(snapshot, new ExportRequest(), sink1, CancellationToken.None);
		await store.ExportAsync(snapshot, new ExportRequest(), sink2, CancellationToken.None);

		await Assert.That(sink1.Nodes.Count).IsEqualTo(7);
		await Assert.That(sink1.Edges.Count).IsEqualTo(8);
		for (var i = 0; i < sink1.Nodes.Count; i++)
		{
			await Assert.That(sink1.Nodes[i].Id).IsEqualTo(sink2.Nodes[i].Id);
			if (i > 0)
			{
				await Assert.That(string.CompareOrdinal(sink1.Nodes[i - 1].Id, sink1.Nodes[i].Id)).IsLessThan(0);
			}
		}

		// Filtered export restricts node kinds and relations
		var filteredSink = new StorageContractFixtures.CollectingExportSink();
		await store.ExportAsync(
			snapshot,
			new ExportRequest { NodeKinds = ["typescript:function"], Relations = ["typescript:calls"] },
			filteredSink,
			CancellationToken.None);

		await Assert.That(filteredSink.Nodes.Count).IsEqualTo(3);
		await Assert.That(filteredSink.Edges.Count).IsEqualTo(2);
		await Assert.That(filteredSink.Nodes.All(n => n.Kind == "typescript:function")).IsTrue();
		await Assert.That(filteredSink.Edges.All(e => e.Relation == "typescript:calls")).IsTrue();
	}

	[Test]
	public async Task LexicalSearchAndMissingSnapshotParity_MatchesCompoundCamelCaseAndErrorCodes()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (contrib, orderFn, _) = StorageContractFixtures.CreateContribution("src/orders.ts", "OrderService");
		var snapshot = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([contrib]) },
			CancellationToken.None);

		var compoundMatches = await store.SearchNodesAsync(
			snapshot,
			new LexicalSearchRequest { Text = "orderservice", Limit = 5 },
			CancellationToken.None);
		await Assert.That(compoundMatches.Any(m => m.Node.Id == orderFn.Id)).IsTrue();

		var missingSnapshotMatches = await store.SearchNodesAsync(
			new Snapshot("missing-workspace", 1, DateTimeOffset.UtcNow),
			new LexicalSearchRequest { Text = "orderservice", Limit = 5 },
			CancellationToken.None);
		await Assert.That(missingSnapshotMatches.Count).IsEqualTo(0);

		var openMissingVersion = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("missing-workspace", Version: 1), CancellationToken.None));
		await Assert.That(openMissingVersion!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionNotFound);

		var rollbackMissing = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.RollbackAsync(new RollbackRequest("missing-workspace", 1), CancellationToken.None));
		await Assert.That(rollbackMissing!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionNotFound);
	}
}
