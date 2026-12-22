using System.Text.Json;
using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;

namespace AgentWayfinder.Tests.Planning;

public sealed class PlanningAskEngineAndRankerTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.Create(
		new VocabularyDefinition(
			["Function", "Class"],
			[new RelationDefinition("calls", [new EndpointRule("Function", "Function")])]));

	private static FactEvidence CreateEvidence(string path, int line, string confidence) =>
		new(
			new Span(path, line, 1, line + 1, 1),
			"sha256-hash",
			"test",
			"source",
			confidence);

	[Test]
	public async Task AskEngine_SelectsBestCandidateByAgreementAndEvidenceQuality()
	{
		using var store = SqliteContributionSessionStore.Open(":memory:");
		var extracted = CreateEvidence("src/main.ts", 1, Confidence.Extracted);
		var inferred = CreateEvidence("src/worker.ts", 10, Confidence.Inferred);

		var mainNode = new Node("node:main", "Function", "main", "src/main.ts::main", extracted);
		var workerNode = new Node("node:worker", "Function", "worker", "src/worker.ts::worker", inferred);

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "/workspace",
				Update = GraphUpdate.Create(
				[
					Contribution.Create(
						TestVocabulary,
						new ContributionInput
						{
							SourcePath = "src/main.ts",
							ProjectId = "proj",
							Metadata = new ExtractorMetadata("test", "1", [".ts"]),
							Facts = new Facts([mainNode, workerNode], []),
						}),
				]),
			},
			CancellationToken.None);

		var mainQuery = """MATCH (n:Function {name: "main"}) RETURN n.name LIMIT 1""";
		var mainQueryAlt = """MATCH (entry:Function {name: "main"}) RETURN entry.name LIMIT 1""";
		var workerQuery = """MATCH (n:Function {name: "worker"}) RETURN n.name LIMIT 1""";
		var emptyQuery = """MATCH (n:Function {name: "missing"}) RETURN n.name LIMIT 1""";

		// 1. Agreement wins over single disagreeing candidate
		var agreementEngine = new AskEngine(
			store,
			planner: new StaticPlanner([workerQuery, mainQuery, mainQueryAlt]));
		var agreementResult = await agreementEngine.AskAsync(
			snapshot,
			new AskRequest { Question = "Find main", ExpandNeighborhood = false, IncludeDiagnostics = true },
			CancellationToken.None);

		await Assert.That(agreementResult.Plan.SelectedSource).IsEqualTo(mainQuery);
		await Assert.That(agreementResult.Rows.Count).IsEqualTo(1);
		await Assert.That(agreementResult.Rows[0][0]).IsEqualTo("main");
		await Assert.That(agreementResult.Diagnostics).IsNotNull();
		await Assert.That(agreementResult.Warnings.Count).IsGreaterThan(0);

		// 2. Evidence quality breaks ties when 2 valid candidates disagree
		var tieEngine = new AskEngine(
			store,
			planner: new StaticPlanner([workerQuery, mainQuery]));
		var tieResult = await tieEngine.AskAsync(
			snapshot,
			new AskRequest { Question = "Find entrypoint", ExpandNeighborhood = false },
			CancellationToken.None);

		await Assert.That(tieResult.Plan.SelectedSource).IsEqualTo(mainQuery);
		await Assert.That(agreementResult.Plan.Confidence).IsGreaterThan(tieResult.Plan.Confidence);

		// 3. Invalid candidate syntax/schema is rejected while valid candidate succeeds
		var partialInvalidEngine = new AskEngine(
			store,
			planner: new StaticPlanner(["DELETE n", """MATCH (n:UnknownKind) RETURN n LIMIT 1""", mainQuery]));
		var partialResult = await partialInvalidEngine.AskAsync(
			snapshot,
			new AskRequest { Question = "Find main", ExpandNeighborhood = false },
			CancellationToken.None);
		await Assert.That(partialResult.Plan.SelectedSource).IsEqualTo(mainQuery);
		await Assert.That(partialResult.ExecutedQueries.Count).IsEqualTo(3);
		await Assert.That(partialResult.ExecutedQueries[0].Succeeded).IsFalse();
		await Assert.That(partialResult.ExecutedQueries[1].Succeeded).IsFalse();
		await Assert.That(partialResult.ExecutedQueries[2].Succeeded).IsTrue();

		// 4. All empty returns zero confidence and warning
		var emptyEngine = new AskEngine(store, planner: new StaticPlanner([emptyQuery]));
		var emptyResult = await emptyEngine.AskAsync(
			snapshot,
			new AskRequest { Question = "Find missing", ExpandNeighborhood = false },
			CancellationToken.None);
		await Assert.That(emptyResult.Rows.Count).IsEqualTo(0);
		await Assert.That(emptyResult.Plan.Confidence).IsEqualTo(0.0);
		await Assert.That(emptyResult.Warnings.Count).IsGreaterThan(0);

		// 5. All invalid candidates fail with PlannerException
		var allInvalidEngine = new AskEngine(store, planner: new StaticPlanner(["DELETE n"]));
		var invalidEx = await Assert.ThrowsAsync<PlannerException>(async () =>
			await allInvalidEngine.AskAsync(snapshot, new AskRequest { Question = "Find main" }, CancellationToken.None));
		await Assert.That(invalidEx!.ErrorKind).IsEqualTo(PlannerErrorKind.InvalidResponse);
	}

	[Test]
	public async Task AskEngine_EndToEndAgainstIndexedTypeScriptGraph_WithFallbackAndNeighborhoodExpansion()
	{
		var runDir = Path.Combine(AppContext.BaseDirectory, "planning-test-runs", $"ask-e2e-{Guid.NewGuid():N}");
		var workspace = Path.Combine(runDir, "ws");
		var dbPath = Path.Combine(runDir, "graph.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		try
		{
			await File.WriteAllTextAsync(Path.Combine(workspace, "package.json"), """{"name":"ask-e2e","type":"module"}""");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "orderService.ts"),
				"""
				import { calculateTax } from './taxCalculator';
				export function processOrder(amount: number): number {
					return amount + calculateTax(amount);
				}
				""");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "taxCalculator.ts"),
				"""
				export function calculateTax(amount: number): number {
					return amount * 0.25;
				}
				""");

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var indexer = new WorkspaceIndexer(registry);
			using var store = SqliteContributionSessionStore.Open(dbPath);

			var indexed = await indexer.IndexAsync(store, new IndexRequest { Root = workspace });

			// Deterministic fallback (no AI planner configured) + neighborhood expansion
			var offlineEngine = new AskEngine(store);
			var result = await offlineEngine.AskAsync(
				indexed.Snapshot,
				new AskRequest
				{
					Question = "What does processOrder call?",
					MaxDepth = 2,
					MaxNodes = 50,
					ExpandNeighborhood = true,
				},
				CancellationToken.None);

			await Assert.That(result.Plan.UsedFallback).IsTrue();
			await Assert.That(result.Plan.Provider).IsEqualTo(DeterministicFallbackPlanner.ProviderName);
			await Assert.That(result.RankedNodes.Count).IsGreaterThan(0);
			await Assert.That(result.RankedNodes[0].Node.Label).IsEqualTo("processOrder");
			await Assert.That(result.Facts.Nodes.Any(static n => n.Label == "calculateTax")).IsTrue();
			await Assert.That(result.Facts.Edges.Count).IsGreaterThan(0);

			// Verify AOT-safe JSON serialization of AskResult
			var json = JsonSerializer.Serialize(result, PlanningJsonContext.Default.AskResult);
			await Assert.That(json).Contains("processOrder");

			// Failing AI provider with AllowDeterministicFallback = true falls back cleanly
			var resilientEngine = new AskEngine(store, planner: new FailingPlanner());
			var recovered = await resilientEngine.AskAsync(
				indexed.Snapshot,
				new AskRequest
				{
					Question = "Find calculateTax",
					AllowDeterministicFallback = true,
				},
				CancellationToken.None);
			await Assert.That(recovered.Plan.UsedFallback).IsTrue();
			await Assert.That(recovered.Warnings.Count).IsGreaterThan(0);
			await Assert.That(recovered.RankedNodes.Any(static n => n.Node.Label == "calculateTax")).IsTrue();

			// Failing AI provider with AllowDeterministicFallback = false throws
			await Assert.ThrowsAsync<PlannerException>(async () =>
				await resilientEngine.AskAsync(
					indexed.Snapshot,
					new AskRequest { Question = "Find calculateTax", AllowDeterministicFallback = false },
					CancellationToken.None));
		}
		finally
		{
			if (Directory.Exists(runDir))
			{
				Directory.Delete(runDir, recursive: true);
			}
		}
	}

	[Test]
	public async Task AskEngine_SupportsCatalogVectorSearchAndDeterministicNodeRanking()
	{
		using var store = SqliteContributionSessionStore.Open(":memory:");
		var exactNode = new Node(
			"node:auth",
			"Function",
			"authenticateUser",
			"auth.ts::authenticateUser",
			CreateEvidence("auth.ts", 10, Confidence.Extracted));
		var weakNode = new Node(
			"node:helper",
			"Function",
			"authHelper",
			"util.ts::authHelper",
			CreateEvidence("util.ts", 5, Confidence.Ambiguous));

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create(
				[
					Contribution.Create(
						TestVocabulary,
						new ContributionInput
						{
							SourcePath = "auth.ts",
							ProjectId = "p",
							Metadata = new ExtractorMetadata("test", "1", [".ts"]),
							Facts = new Facts([exactNode, weakNode], []),
						}),
				]),
			},
			CancellationToken.None);

		var fakeCatalog = new FakeCatalogStore(
		[
			new CatalogMatch(exactNode, new CatalogEntry { NodeId = exactNode.Id, Name = exactNode.Label }, 0.95),
			new CatalogMatch(weakNode, new CatalogEntry { NodeId = weakNode.Id, Name = weakNode.Label }, 0.40),
		]);
		var fakeEmbedder = new FakeEmbeddingProvider();

		var engine = new AskEngine(
			store,
			catalogStore: fakeCatalog,
			embeddingProvider: fakeEmbedder,
			planner: new StaticPlanner(["""SEARCH VECTOR "user authentication" AS n MATCH (n:Function) RETURN n.name LIMIT 5"""]));

		var result = await engine.AskAsync(
			snapshot,
			new AskRequest { Question = "Where is authenticateUser implemented?", ExpandNeighborhood = false },
			CancellationToken.None);

		await Assert.That(result.Rows.Count).IsEqualTo(2);
		await Assert.That(result.RankedNodes.Count).IsEqualTo(2);
		await Assert.That(result.RankedNodes[0].Node.Id).IsEqualTo("node:auth");
		await Assert.That(result.RankedNodes[0].Score).IsGreaterThan(result.RankedNodes[1].Score);
		await Assert.That(result.RankedNodes[0].MatchReasons).Contains("exact_name_match");
	}

	private sealed class StaticPlanner(IReadOnlyList<string> queries) : IPlannerProvider
	{
		public string Name => "fake";

		public ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult(new PlanResult
			{
				Provider = Name,
				Model = "fake-model",
				Queries = queries,
				SearchTerms = GraphPlanningProtocol.ExtractSearchTerms(request.Question, request.Hints),
			});
	}

	private sealed class FailingPlanner : IPlannerProvider
	{
		public string Name => "failing";

		public ValueTask<PlanResult> PlanAsync(PlanRequest request, CancellationToken cancellationToken) =>
			throw new PlannerException(PlannerErrorKind.Unavailable, "provider offline");
	}

	private sealed class FakeEmbeddingProvider : IEmbeddingProvider
	{
		public string Name => "fake-embed";

		public ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedAsync(
			IReadOnlyList<string> texts,
			CancellationToken cancellationToken)
		{
			var vectors = new IReadOnlyList<float>[texts.Count];
			for (var i = 0; i < texts.Count; i++)
			{
				vectors[i] = [1.0f, 0.0f, 0.0f];
			}
			return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<float>>>(vectors);
		}
	}

	private sealed class FakeCatalogStore(IReadOnlyList<CatalogMatch> matches) : ICatalogStore
	{
		public ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogAsync(
			Snapshot snapshot,
			CatalogSearchRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult(matches);

		public ValueTask<IReadOnlyList<CatalogMatch>> SearchCatalogVectorsAsync(
			Snapshot snapshot,
			CatalogVectorSearchRequest request,
			CancellationToken cancellationToken) =>
			ValueTask.FromResult(matches);

		public ValueTask WriteCatalogAsync(Snapshot snapshot, CatalogWriteRequest request, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public ValueTask<IReadOnlyList<CatalogEntry>> ReadCatalogEntriesAsync(Snapshot snapshot, CatalogEntryReadRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<CatalogEntry>>([]);

		public ValueTask DeleteCatalogEntriesAsync(Snapshot snapshot, IReadOnlyList<string> nodeIds, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public ValueTask WriteCatalogTaskAsync(CatalogTask task, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public ValueTask<(CatalogTask? Task, bool Found)> ReadCatalogTaskAsync(string workspace, CancellationToken cancellationToken) =>
			ValueTask.FromResult<(CatalogTask?, bool)>((null, false));

		public ValueTask WriteCatalogEmbeddingsAsync(Snapshot snapshot, CatalogEmbeddingWriteRequest request, CancellationToken cancellationToken) =>
			ValueTask.CompletedTask;

		public ValueTask<IReadOnlyList<CatalogEmbedding>> ReadCatalogEmbeddingsAsync(Snapshot snapshot, CatalogEmbeddingReadRequest request, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<CatalogEmbedding>>([]);

		public ValueTask<IReadOnlyList<CatalogSourceUnit>> ReadCatalogUnitsAsync(Snapshot snapshot, IReadOnlyList<string>? sourcePaths, CancellationToken cancellationToken) =>
			ValueTask.FromResult<IReadOnlyList<CatalogSourceUnit>>([]);

		public ValueTask<bool> AreCatalogUnitsCoveredAsync(Snapshot snapshot, CancellationToken cancellationToken) =>
			ValueTask.FromResult(true);
	}
}
