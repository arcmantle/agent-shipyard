using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public abstract class GraphQueryContractTests
{
	protected abstract ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options = null);

	[Test]
	public async Task GetGraphQuerySchemaAsync_ReturnsSnapshotScopedKindsAndRelations()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "entryPoint");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "workerStep");
		var callEdge = new Edge(fnA.Id, fnB.Id, "typescript:calls", fnA.Evidence);

		var v1 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB]),
				WorkspaceFacts = new Facts([], [callEdge]),
			},
			CancellationToken.None);

		var schemaV1 = await store.GetGraphQuerySchemaAsync(v1, CancellationToken.None);
		await Assert.That(schemaV1.NodeKinds).Contains("project");
		await Assert.That(schemaV1.NodeKinds).Contains("file");
		await Assert.That(schemaV1.NodeKinds).Contains("typescript:function");
		await Assert.That(schemaV1.Relations).Contains("contains");
		await Assert.That(schemaV1.Relations).Contains("defines");
		await Assert.That(schemaV1.Relations).Contains("typescript:calls");
		await Assert.That(schemaV1.Relations).DoesNotContain("typescript:imports");

		var importEdge = new Edge(fnA.Id, fnB.Id, "typescript:imports", fnA.Evidence);
		var v2 = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB]),
				WorkspaceFacts = new Facts([], [callEdge, importEdge]),
			},
			CancellationToken.None);

		var schemaV2 = await store.GetGraphQuerySchemaAsync(v2, CancellationToken.None);
		await Assert.That(schemaV2.Relations).Contains("typescript:imports");

		var schemaV1After = await store.GetGraphQuerySchemaAsync(v1, CancellationToken.None);
		await Assert.That(schemaV1After.Relations).DoesNotContain("typescript:imports");

		var missingError = await Assert.ThrowsAsync<StorageException>(async () =>
			await store.GetGraphQuerySchemaAsync(new Snapshot("ws", 999, DateTimeOffset.UtcNow), CancellationToken.None));
		await Assert.That(missingError!.ErrorCode).IsEqualTo(StorageErrorCode.GraphVersionNotFound);
	}

	[Test]
	public async Task ExecuteGraphQueryAsync_SupportsSingleNodeFiltersWhereProjectionsOrderByLimitAndDiagnostics()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "alphaFn");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "betaFn");
		var (cC, fnC, _) = StorageContractFixtures.CreateContribution("src/c.ts", "gammaFn");

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB, cC]),
			},
			CancellationToken.None);

		// Inline property filter + diagnostics enabled
		var inlineFilter = GraphQueryParser.Parse(
			"""MATCH (n:typescript:function {name: "betaFn"}) RETURN n.id, n.name, n.qualifiedName LIMIT 10""");
		var inlineResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = inlineFilter, Diagnostics = true },
			CancellationToken.None);

		await Assert.That(inlineResult.Rows.Count).IsEqualTo(1);
		await Assert.That(inlineResult.Rows[0][0]).IsEqualTo(fnB.Id);
		await Assert.That(inlineResult.Rows[0][1]).IsEqualTo("betaFn");
		await Assert.That(inlineResult.Rows[0][2]).IsEqualTo(fnB.QualifiedName);
		await Assert.That(inlineResult.Facts.Nodes.Count).IsEqualTo(1);
		await Assert.That(inlineResult.Truncated).IsFalse();
		await Assert.That(inlineResult.Diagnostics).IsNotNull();
		await Assert.That(inlineResult.Diagnostics!.Sql).IsNotEmpty();
		await Assert.That(inlineResult.Diagnostics.Parameters.Count).IsGreaterThan(0);

		// WHERE predicate + diagnostics omitted
		var whereQuery = GraphQueryParser.Parse(
			"""MATCH (n:typescript:function) WHERE n.path = "src/c.ts" RETURN n.id, n.name LIMIT 10""");
		var whereResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = whereQuery, Diagnostics = false },
			CancellationToken.None);

		await Assert.That(whereResult.Rows.Count).IsEqualTo(1);
		await Assert.That(whereResult.Rows[0][0]).IsEqualTo(fnC.Id);
		await Assert.That(whereResult.Diagnostics).IsNull();

		// ORDER BY DESC + LIMIT truncation
		var orderedDesc = GraphQueryParser.Parse(
			"""MATCH (n:typescript:function) RETURN n.name ORDER BY n.name DESC LIMIT 2""");
		var descResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = orderedDesc },
			CancellationToken.None);

		await Assert.That(descResult.Rows.Count).IsEqualTo(2);
		await Assert.That(descResult.Rows[0][0]).IsEqualTo("gammaFn");
		await Assert.That(descResult.Rows[1][0]).IsEqualTo("betaFn");
		await Assert.That(descResult.Truncated).IsTrue();

		// ORDER BY ASC without truncation
		var orderedAsc = GraphQueryParser.Parse(
			"""MATCH (n:typescript:function) RETURN n.name ORDER BY n.name ASC LIMIT 10""");
		var ascResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest { Query = orderedAsc },
			CancellationToken.None);

		await Assert.That(ascResult.Rows.Count).IsEqualTo(3);
		await Assert.That(ascResult.Rows[0][0]).IsEqualTo("alphaFn");
		await Assert.That(ascResult.Rows[1][0]).IsEqualTo("betaFn");
		await Assert.That(ascResult.Rows[2][0]).IsEqualTo("gammaFn");
		await Assert.That(ascResult.Truncated).IsFalse();
		await Assert.That(ascResult.Facts.Nodes.Any(n => n.Id == fnA.Id)).IsTrue();
	}

	[Test]
	public async Task ExecuteGraphQueryAsync_SupportsRelationshipHopRangesDirectionsWhereAndTruncation()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "entryPoint");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "middleStep");
		var (cC, fnC, _) = StorageContractFixtures.CreateContribution("src/c.ts", "leafWorker");
		var (cD, fnD, _) = StorageContractFixtures.CreateContribution("src/d.ts", "finalSink");

		var edgeAB = new Edge(fnA.Id, fnB.Id, "typescript:calls", fnA.Evidence);
		var edgeBC = new Edge(fnB.Id, fnC.Id, "typescript:calls", fnB.Evidence);
		var edgeCD = new Edge(fnC.Id, fnD.Id, "typescript:calls", fnC.Evidence);

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB, cC, cD]),
				WorkspaceFacts = new Facts([], [edgeAB, edgeBC, edgeCD]),
			},
			CancellationToken.None);

		// Outgoing multi-hop 1..2 with ORDER BY ASC
		var outgoingMultiHop = GraphQueryParser.Parse(
			"""MATCH (a:typescript:function {name: "entryPoint"})-[r:typescript:calls*1..2]->(b:typescript:function) RETURN a.name, b.name ORDER BY b.name ASC LIMIT 10""");
		var outgoingResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = outgoingMultiHop,
				Limits = new GraphQueryLimits(MaxDepth: 3, MaxNodes: 50),
				Diagnostics = true,
			},
			CancellationToken.None);

		await Assert.That(outgoingResult.Rows.Count).IsEqualTo(2);
		await Assert.That(outgoingResult.Rows[0][0]).IsEqualTo("entryPoint");
		await Assert.That(outgoingResult.Rows[0][1]).IsEqualTo("leafWorker");
		await Assert.That(outgoingResult.Rows[1][1]).IsEqualTo("middleStep");
		await Assert.That(outgoingResult.Facts.Edges.Count).IsEqualTo(2);
		await Assert.That(outgoingResult.Truncated).IsFalse();
		await Assert.That(outgoingResult.Diagnostics).IsNotNull();
		await Assert.That(outgoingResult.Diagnostics!.Sql).IsNotEmpty();
		await Assert.That(outgoingResult.Diagnostics.Parameters.Count).IsGreaterThan(0);

		// Incoming multi-hop 1..2 from finalSink with WHERE predicate on edge relation and ORDER BY DESC
		var incomingMultiHop = GraphQueryParser.Parse(
			"""MATCH (dst:typescript:function {name: "finalSink"})<-[r:typescript:calls*1..2]-(caller:typescript:function) WHERE r.relation = "typescript:calls" RETURN caller.name, dst.name ORDER BY caller.name DESC LIMIT 10""");
		var incomingResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = incomingMultiHop,
				Limits = new GraphQueryLimits(MaxDepth: 3, MaxNodes: 50),
			},
			CancellationToken.None);

		await Assert.That(incomingResult.Rows.Count).IsEqualTo(2);
		await Assert.That(incomingResult.Rows[0][0]).IsEqualTo("middleStep");
		await Assert.That(incomingResult.Rows[1][0]).IsEqualTo("leafWorker");

		// Exact 2-hop range *2..2
		var exactTwoHop = GraphQueryParser.Parse(
			"""MATCH (a:typescript:function {name: "entryPoint"})-[:typescript:calls*2..2]->(b:typescript:function) RETURN b.name LIMIT 10""");
		var twoHopResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = exactTwoHop,
				Limits = new GraphQueryLimits(MaxDepth: 3, MaxNodes: 50),
			},
			CancellationToken.None);

		await Assert.That(twoHopResult.Rows.Count).IsEqualTo(1);
		await Assert.That(twoHopResult.Rows[0][0]).IsEqualTo("leafWorker");

		// LIMIT truncation on relationship query
		var limitedHop = GraphQueryParser.Parse(
			"""MATCH (a:typescript:function {name: "entryPoint"})-[:typescript:calls*1..3]->(b:typescript:function) RETURN b.name ORDER BY b.name ASC LIMIT 1""");
		var limitedResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = limitedHop,
				Limits = new GraphQueryLimits(MaxDepth: 3, MaxNodes: 50),
			},
			CancellationToken.None);

		await Assert.That(limitedResult.Rows.Count).IsEqualTo(1);
		await Assert.That(limitedResult.Truncated).IsTrue();
	}

	[Test]
	public async Task ExecuteGraphQueryAsync_UsesSeedNodeIdsForFilteringAndRankOrder()
	{
		await using var bundle = await OpenStoreBundleAsync();
		var store = bundle.Graph;

		var (cA, fnA, _) = StorageContractFixtures.CreateContribution("src/a.ts", "alphaSeed");
		var (cB, fnB, _) = StorageContractFixtures.CreateContribution("src/b.ts", "betaSeed");
		var (cC, fnC, _) = StorageContractFixtures.CreateContribution("src/c.ts", "gammaTarget");

		var edgeAC = new Edge(fnA.Id, fnC.Id, "typescript:calls", fnA.Evidence);
		var edgeBC = new Edge(fnB.Id, fnC.Id, "typescript:calls", fnB.Evidence);

		var snapshot = await store.PublishAsync(
			new PublishRequest
			{
				Workspace = "ws",
				Update = GraphUpdate.Create([cA, cB, cC]),
				WorkspaceFacts = new Facts([], [edgeAC, edgeBC]),
			},
			CancellationToken.None);

		// Single-node query with explicit SeedNodeIds preserves seed rank order (fnB before fnA)
		var singleSeedQuery = GraphQueryParser.Parse(
			"""SEARCH LEXICAL "seed" AS src MATCH (src:typescript:function) RETURN src.id, src.name LIMIT 10""");
		var singleSeedResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = singleSeedQuery,
				SeedNodeIds = [fnB.Id, fnA.Id],
			},
			CancellationToken.None);

		await Assert.That(singleSeedResult.Rows.Count).IsEqualTo(2);
		await Assert.That(singleSeedResult.Rows[0][0]).IsEqualTo(fnB.Id);
		await Assert.That(singleSeedResult.Rows[1][0]).IsEqualTo(fnA.Id);

		// Pattern query with SeedNodeIds filters starting nodes and preserves seed rank order
		var patternSeedQuery = GraphQueryParser.Parse(
			"""SEARCH LEXICAL "seed" AS src MATCH (src:typescript:function)-[:typescript:calls]->(dst:typescript:function) RETURN src.name, dst.name LIMIT 10""");
		var patternSeedResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = patternSeedQuery,
				Limits = new GraphQueryLimits(MaxDepth: 2, MaxNodes: 50),
				SeedNodeIds = [fnB.Id, fnA.Id],
			},
			CancellationToken.None);

		await Assert.That(patternSeedResult.Rows.Count).IsEqualTo(2);
		await Assert.That(patternSeedResult.Rows[0][0]).IsEqualTo("betaSeed");
		await Assert.That(patternSeedResult.Rows[0][1]).IsEqualTo("gammaTarget");
		await Assert.That(patternSeedResult.Rows[1][0]).IsEqualTo("alphaSeed");

		// Empty SeedNodeIds with SEARCH clause returns zero rows cleanly
		var emptySeedResult = await store.ExecuteGraphQueryAsync(
			snapshot,
			new GraphQueryRequest
			{
				Query = patternSeedQuery,
				Limits = new GraphQueryLimits(MaxDepth: 2, MaxNodes: 50),
				SeedNodeIds = [],
			},
			CancellationToken.None);

		await Assert.That(emptySeedResult.Rows.Count).IsEqualTo(0);
	}
}
