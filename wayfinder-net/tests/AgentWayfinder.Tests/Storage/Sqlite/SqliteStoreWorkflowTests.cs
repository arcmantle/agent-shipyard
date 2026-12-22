using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Core.Storage.Sqlite;

namespace AgentWayfinder.Tests.Storage.Sqlite;

public sealed class SqliteStoreWorkflowTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	[Test]
	public async Task ContributionSession_StagesReadsReplacesDependenciesCommitsAndReportsMeasurements()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var main = BuildContribution(
			"src/app/main.ts",
			"mainFn",
			unresolvedTarget: "./helper",
			dependencyTarget: "src/app/old.ts");
		var helper = BuildContribution("src/app/helper.ts", "helperFn");
		var nested = BuildContribution("src/app/sub/util.ts", "utilFn");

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

		// Paged resolver reads work inside the active staged transaction.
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

		// Replace dependencies for main.ts before sealing workspace facts.
		var updatedMain = main.WithDependencies([new Dependency("src/app/main.ts", "src/app/helper.ts")]);
		await session.ReplaceContributionDependenciesAsync([updatedMain], CancellationToken.None);

		var mainFnId = main.Facts.Nodes[2].Id;
		var helperFnId = helper.Facts.Nodes[2].Id;
		var utilFnId = nested.Facts.Nodes[2].Id;
		var callEdge1 = new Edge(mainFnId, helperFnId, "typescript:calls", main.Facts.Nodes[2].Evidence);
		var callEdge2 = new Edge(helperFnId, utilFnId, "typescript:calls", helper.Facts.Nodes[2].Evidence);

		// Write duplicate callEdge1 across two calls to verify deduplication.
		await session.WriteWorkspaceFactsAsync(new Facts([], [callEdge1]), CancellationToken.None);
		await session.WriteWorkspaceFactsAsync(new Facts([], [callEdge1, callEdge2]), CancellationToken.None);

		var sealedCounts = await session.SealWorkspaceFactsAsync(CancellationToken.None);
		await Assert.That(sealedCounts.Nodes).IsEqualTo(0);
		await Assert.That(sealedCounts.Edges).IsEqualTo(2);

		var writeMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);
		var lifecycleMeasurements = new Dictionary<string, PublishMeasurement>(StringComparer.Ordinal);

		var snapshot = await session.CommitAsync(
			new CommitRequest
			{
				Measurement = m => lifecycleMeasurements[m.Name] = m,
				SqliteWriteMeasurement = m => writeMeasurements[m.Name] = m,
			},
			CancellationToken.None);

		await Assert.That(snapshot.Version).IsEqualTo(1UL);
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.Commit)).IsTrue();
		await Assert.That(lifecycleMeasurements.ContainsKey(PublishMeasurementNames.StagedTransaction)).IsTrue();
		await Assert.That(writeMeasurements.Count).IsEqualTo(12);
		await Assert.That(writeMeasurements["file_contributions"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["contribution_nodes"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["workspace_edges"].NotApplicable).IsFalse();
		await Assert.That(writeMeasurements["workspace_nodes"].NotApplicable).IsTrue();

		// Verify replaced dependency is persisted on committed snapshot.
		var committedPage = await store.GetResolverProjectionPageAsync(
			snapshot,
			new ResolverProjectionPageRequest("project:.", "typescript", "src/app/helper.ts", 1),
			CancellationToken.None);
		await Assert.That(committedPage.Count).IsEqualTo(1);
		await Assert.That(committedPage[0].Dependencies.Count).IsEqualTo(1);
		await Assert.That(committedPage[0].Dependencies[0].TargetPath).IsEqualTo("src/app/helper.ts");
	}

	[Test]
	public async Task ContributionSession_RollbackLeaksNoPartialData()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		await using (var session = await store.BeginContributionSessionAsync("ws", CancellationToken.None))
		{
			var c = BuildContribution("src/temp.ts", "tempFn");
			await session.StageSourceAsync(c.SourcePath, CancellationToken.None);
			await session.WriteContributionAsync(c, CancellationToken.None);
			await session.SealContributionsAsync(CancellationToken.None);
			await session.RollbackAsync(CancellationToken.None);
		}

		var error = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None));
		await Assert.That(error!.ErrorCode).IsEqualTo(StorageErrorCode.WorkspaceNotFound);
	}

	[Test]
	public async Task IncrementalPublish_AndFindAffectedSources_RetainUnchangedFactsAndTrackSurfaceChanges()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var libV1 = BuildContribution("src/lib.ts", "computeV1");
		var appV1 = BuildContribution("src/app.ts", "runApp", dependencyTarget: "src/lib.ts");
		var otherV1 = BuildContribution("src/other.ts", "otherFn");

		var appCallsLib = new Edge(appV1.Facts.Nodes[2].Id, libV1.Facts.Nodes[2].Id, "typescript:calls", appV1.Facts.Nodes[2].Evidence);
		var otherCallsLib = new Edge(otherV1.Facts.Nodes[2].Id, libV1.Facts.Nodes[2].Id, "typescript:calls", otherV1.Facts.Nodes[2].Evidence);

		var v1 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([libV1, appV1, otherV1]),
				WorkspaceFacts = new Facts([], [appCallsLib, otherCallsLib]),
			},
			CancellationToken.None);

		// Unchanged exported surface -> no affected sources.
		var unaffected = await store.FindAffectedSourcesAsync(
			v1,
			new AffectedSourcesRequest(GraphUpdate.Create([libV1])),
			CancellationToken.None);
		await Assert.That(unaffected.Count).IsEqualTo(0);

		// Changed exported surface -> src/app.ts is affected.
		var libV2 = BuildContribution("src/lib.ts", "computeV2");
		var affected = await store.FindAffectedSourcesAsync(
			v1,
			new AffectedSourcesRequest(GraphUpdate.Create([libV2])),
			CancellationToken.None);
		await Assert.That(affected.Count).IsEqualTo(1);
		await Assert.That(affected[0]).IsEqualTo("src/app.ts");

		// Incremental publish v2 updating lib.ts + app.ts while retaining other.ts and otherCallsLib.
		var appV2 = BuildContribution("src/app.ts", "runApp", dependencyTarget: "src/lib.ts");
		var appCallsLibV2 = new Edge(appV2.Facts.Nodes[2].Id, libV2.Facts.Nodes[2].Id, "typescript:calls", appV2.Facts.Nodes[2].Evidence);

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

		// V1 still sees computeV1; V2 sees computeV2 and retains otherFn!
		var v1Matches = await store.LookupNodesAsync(v1, new NodeLookupRequest { Text = "computeV1", Limit = 5 }, CancellationToken.None);
		var v2OldMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "computeV1", Limit = 5 }, CancellationToken.None);
		var v2NewMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "computeV2", Limit = 5 }, CancellationToken.None);
		var v2OtherMatches = await store.LookupNodesAsync(v2, new NodeLookupRequest { Text = "otherFn", Limit = 5 }, CancellationToken.None);

		await Assert.That(v1Matches.Count).IsEqualTo(1);
		await Assert.That(v2OldMatches.Count).IsEqualTo(0);
		await Assert.That(v2NewMatches.Count).IsEqualTo(1);
		await Assert.That(v2OtherMatches.Count).IsEqualTo(1);

		var v2Counts = await store.GetFactCountsAsync(v2, CancellationToken.None);
		// 1 project + 3 files + 3 functions = 7 unique nodes; 3 contains + 3 defines + 2 retained/new calls = 8 unique edges.
		await Assert.That(v2Counts.Nodes).IsEqualTo(7);
		await Assert.That(v2Counts.Edges).IsEqualTo(8);
	}

	[Test]
	public async Task QueryTraverseExplainAndExport_ReturnDeterministicCompleteResults()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var cA = BuildContribution("src/a.ts", "entryPoint");
		var cB = BuildContribution("src/b.ts", "middleStep");
		var cC = BuildContribution("src/c.ts", "leafWorker");

		var fnA = cA.Facts.Nodes[2];
		var fnB = cB.Facts.Nodes[2];
		var fnC = cC.Facts.Nodes[2];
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

		// 1. GraphQuery schema + single-node MATCH + multi-hop MATCH + diagnostics
		var schema = await store.GetGraphQuerySchemaAsync(snapshot, CancellationToken.None);
		await Assert.That(schema.NodeKinds).Contains("typescript:function");
		await Assert.That(schema.Relations).Contains("typescript:calls");

		var singleQuery = GraphQueryParser.Parse("""MATCH (node {name: "entryPoint"}) RETURN node LIMIT 100""");
		var singleResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = singleQuery, Diagnostics = true },
			CancellationToken.None);

		await Assert.That(singleResult.Rows.Count).IsEqualTo(1);
		await Assert.That(singleResult.Rows[0][0]).IsEqualTo(fnA.Id);
		await Assert.That(singleResult.Facts.Nodes.Count).IsEqualTo(1);
		await Assert.That(singleResult.Diagnostics).IsNotNull();
		await Assert.That(singleResult.Diagnostics!.Parameters.Count).IsGreaterThan(0);

		var hopQuery = GraphQueryParser.Parse(
			"""MATCH (a:typescript:function {name: "entryPoint"})-[r:typescript:calls*1..2]->(b:typescript:function) RETURN a.name, b.name ORDER BY b.name ASC LIMIT 10""");
		var hopResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = hopQuery, Limits = new GraphQueryLimits(MaxDepth: 3, MaxNodes: 50) },
			CancellationToken.None);

		await Assert.That(hopResult.Rows.Count).IsEqualTo(2);
		await Assert.That(hopResult.Rows[0][1]).IsEqualTo("leafWorker");
		await Assert.That(hopResult.Rows[1][1]).IsEqualTo("middleStep");
		await Assert.That(hopResult.Facts.Edges.Count).IsEqualTo(2);

		// 2. Exact lookup
		var exact = await store.LookupExactNodesAsync(snapshot, fnB.QualifiedName, CancellationToken.None);
		await Assert.That(exact.Count).IsEqualTo(1);
		await Assert.That(exact[0].Node.Id).IsEqualTo(fnB.Id);

		// 3. Traversal with depth limit truncation and full traversal
		var depth1 = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnA.Id],
				Direction = TraversalDirection.Outgoing,
				Relations = ["typescript:calls"],
				MaxDepth = 1,
				MaxNodes = 10,
			},
			CancellationToken.None);

		await Assert.That(depth1.Facts.Nodes.Count).IsEqualTo(2);
		await Assert.That(depth1.Truncated).IsTrue();
		await Assert.That(depth1.TruncationReasons).Contains(TruncationReason.DepthLimit);

		var incoming = await store.TraverseAsync(
			snapshot,
			new TraversalRequest
			{
				StartNodeIds = [fnC.Id],
				Direction = TraversalDirection.Incoming,
				Relations = ["typescript:calls"],
				MaxDepth = 2,
				MaxNodes = 10,
			},
			CancellationToken.None);

		await Assert.That(incoming.Facts.Nodes.Count).IsEqualTo(3);
		await Assert.That(incoming.Truncated).IsFalse();

		// 4. Explain
		var explanation = await store.ExplainAsync(snapshot, new ExplainRequest(fnB.Id), CancellationToken.None);
		await Assert.That(explanation.Node.Id).IsEqualTo(fnB.Id);
		await Assert.That(explanation.SupportingFacts.Edges.Count).IsEqualTo(3); // defines + edgeAB + edgeBC

		// 5. Export (unfiltered deterministic ordering + filtered)
		var sink1 = new CollectingExportSink();
		var sink2 = new CollectingExportSink();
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

		var filteredSink = new CollectingExportSink();
		await store.ExportAsync(
			snapshot,
			new ExportRequest { NodeKinds = ["typescript:function"], Relations = ["typescript:calls"] },
			filteredSink,
			CancellationToken.None);

		await Assert.That(filteredSink.Nodes.Count).IsEqualTo(3);
		await Assert.That(filteredSink.Edges.Count).IsEqualTo(2);

		// 6. Deduplicated project node lookup across multiple files
		var exactProject = await store.LookupExactNodesAsync(snapshot, "project:.", CancellationToken.None);
		await Assert.That(exactProject.Count).IsEqualTo(1);
	}

	[Test]
	public async Task ContributionSession_ClosesMissingSourcesAndRetainsStagedUnwrittenSources()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var keep = BuildContribution("src/keep.ts", "keepFn");
		var remove = BuildContribution("src/remove.ts", "removeFn");
		var v1 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([keep, remove]),
			},
			CancellationToken.None);

		await using var session = await store.BeginContributionSessionAsync("ws", CancellationToken.None);
		// Stage keep.ts without rewriting it; omit remove.ts so it gets closed on commit.
		await session.StageSourceAsync("src/keep.ts", CancellationToken.None);
		var v2 = await session.CommitAsync(new CommitRequest(), CancellationToken.None);

		await Assert.That(v2.Version).IsEqualTo(v1.Version + 1UL);

		var (keepTarget, keepFound) = await store.TryGetResolverTargetAsync(
			v2,
			new ResolverTargetRequest("project:.", "typescript", "src/keep.ts"),
			CancellationToken.None);
		var (_, removeFound) = await store.TryGetResolverTargetAsync(
			v2,
			new ResolverTargetRequest("project:.", "typescript", "src/remove.ts"),
			CancellationToken.None);

		await Assert.That(keepFound).IsTrue();
		await Assert.That(keepTarget!.Nodes.Count).IsEqualTo(3);
		await Assert.That(removeFound).IsFalse();
	}

	[Test]
	public async Task RollbackAndPrune_MaintainVersionHistoryAndV27Tables()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		using var store = new SqliteContributionSessionStore(scope.DbPath);

		var expectedTables = new[]
		{
			"catalog_entries",
			"catalog_search",
			"catalog_embeddings",
			"catalog_tasks",
			"copilot_planner_metrics",
			"claude_planner_metrics",
			"spending_reservations",
		};
		store.WithReadConnection(db =>
		{
			foreach (var table in expectedTables)
			{
				if (!SqliteSchema.TableExists(db, table))
				{
					throw new InvalidOperationException($"Missing v27 table: {table}");
				}
			}
			return true;
		});

		var v1 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([BuildContribution("src/a.ts", "fnV1")]) },
			CancellationToken.None);
		var v2 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([BuildContribution("src/a.ts", "fnV2")]) },
			CancellationToken.None);
		var v3 = await store.PublishAsync(
			new PublishRequest { Workspace = "ws", Update = GraphUpdate.Create([BuildContribution("src/a.ts", "fnV3")]) },
			CancellationToken.None);

		var rolled = await store.RollbackAsync(new RollbackRequest("ws", v2.Version), CancellationToken.None);
		await Assert.That(rolled.Version).IsEqualTo(v2.Version);

		var latest = await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws"), CancellationToken.None);
		await Assert.That(latest.Version).IsEqualTo(v2.Version);
		var v2Matches = await store.LookupNodesAsync(latest, new NodeLookupRequest { Text = "fnV2", Limit = 5 }, CancellationToken.None);
		var v3Matches = await store.LookupNodesAsync(latest, new NodeLookupRequest { Text = "fnV3", Limit = 5 }, CancellationToken.None);
		await Assert.That(v2Matches.Count).IsEqualTo(1);
		await Assert.That(v3Matches.Count).IsEqualTo(0);

		var pruned = await store.PruneAsync(new PruneRequest("ws", v2.Version), CancellationToken.None);
		await Assert.That(pruned.PrunedVersions).IsEqualTo(1);

		var prunedError = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.OpenSnapshotAsync(new OpenSnapshotRequest("ws", v1.Version), CancellationToken.None));
		await Assert.That(prunedError!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionPruned);
	}

	[Test]
	public async Task NativeTreeSitterGrammars_ParseAllFourLanguagesWithoutErrors()
	{
		var samples = new (TreeSitterLanguage Language, string Code)[]
		{
			(TreeSitterLanguage.TypeScript(), "export function hello(name: string): string { return name; }"),
			(TreeSitterLanguage.Tsx(), "export const View = () => <div />;"),
			(TreeSitterLanguage.JavaScript(), "export function hello(name) { return name; }"),
			(TreeSitterLanguage.Go(), "package main\nfunc Hello(name string) string { return name }\n"),
			(TreeSitterLanguage.CSharp(), "namespace Demo; public class Greeter { public string Hello(string name) => name; }"),
		};

		using var parser = new TreeSitterParser();
		foreach (var (language, code) in samples)
		{
			parser.SetLanguage(language);
			int isNull;
			int hasError;
			using (var tree = parser.ParseUtf8(Encoding.UTF8.GetBytes(code)))
			{
				var root = tree.RootNode;
				isNull = TreeSitterNative.NodeIsNull(in root);
				hasError = TreeSitterNative.NodeHasError(in root);
			}
			await Assert.That(isNull).IsEqualTo(0);
			await Assert.That(hasError).IsEqualTo(0);
		}
	}

	private static Contribution BuildContribution(
		string path,
		string functionName,
		string? unresolvedTarget = null,
		string? dependencyTarget = null)
	{
		var evidence = SqliteStoreCapabilityTests.CreateEvidence(path);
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

		IReadOnlyList<UnresolvedReference> unresolved = unresolvedTarget is null
			? []
			:
			[
				new UnresolvedReference(
					fileNode.Id,
					unresolvedTarget,
					ModuleReferenceKind.Import,
					Ambiguous: false,
					[new ModuleBinding("helperFn", "helperFn", "helperFn")]),
			];

		IReadOnlyList<Dependency> dependencies = dependencyTarget is null
			? []
			: [new Dependency(path, dependencyTarget)];

		return Contribution.Create(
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
				UnresolvedReferences = unresolved,
				ExportedSurfaces = [new ExportedSurface(fnNode.Id, functionName)],
				Dependencies = dependencies,
				Diagnostics = [new Diagnostic(DiagnosticSeverity.Info, $"indexed {path}")],
			});
	}

	private sealed class CollectingExportSink : IExportSink
	{
		internal List<Node> Nodes { get; } = [];

		internal List<Edge> Edges { get; } = [];

		public void WriteNode(Node node) => Nodes.Add(node);

		public void WriteEdge(Edge edge) => Edges.Add(edge);
	}
}
