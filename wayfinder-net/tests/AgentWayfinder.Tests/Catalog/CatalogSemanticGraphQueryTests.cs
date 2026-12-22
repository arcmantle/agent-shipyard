using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogSemanticGraphQueryTests
{
	[Test]
	public async Task SemanticGraphQuery_ExecutesSearchLexicalAndSearchVectorWithSeedRanking()
	{
		using var scope = new CatalogSqliteStoreTests.TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		await Assert.That(graphStore.SupportsVectorSearch).IsTrue();

		var catalogStore = new SqliteCatalogStore(graphStore);
		var executor = new SemanticGraphQueryExecutor(graphStore, catalogStore);

		var (cEntry, entryNode) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/entry.ts", "entryPoint", "Application entrypoint");
		var (cWorker, workerNode) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/worker.ts", "workerLoop", "Background job worker");
		var (cAudit, auditNode) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/audit.ts", "auditSink", "Audit event sink");

		var edgeEvidence = new FactEvidence(
			new Span("src/entry.ts", 3, 1, 3, 20),
			"hash-edge",
			"typescript",
			"resolver",
			Confidence.Extracted);

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest
			{
				Workspace = "/ws",
				Update = GraphUpdate.Create([cEntry, cWorker, cAudit]),
				WorkspaceFacts = new Facts(
					[],
					[
						new Edge(entryNode.Id, workerNode.Id, "typescript:calls", edgeEvidence),
						new Edge(workerNode.Id, auditNode.Id, "typescript:calls", edgeEvidence),
					]),
			},
			CancellationToken.None);

		await catalogStore.WriteCatalogAsync(
			snapshot,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = entryNode.Id,
					Name = "entryPoint",
					InputFingerprint = "fp-entry",
					DeterministicSynopsis = "Application entrypoint starting request dispatch",
				},
				new CatalogEntry
				{
					NodeId = workerNode.Id,
					Name = "workerLoop",
					InputFingerprint = "fp-worker",
					DeterministicSynopsis = "Background queue worker executing async jobs",
				},
				new CatalogEntry
				{
					NodeId = auditNode.Id,
					Name = "auditSink",
					InputFingerprint = "fp-audit",
					DeterministicSynopsis = "Writes immutable compliance audit logs",
				},
			]),
			CancellationToken.None);

		await catalogStore.WriteCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = entryNode.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Application entrypoint starting request dispatch",
					Vector = [0.5f, 0.866f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = workerNode.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Background queue worker executing async jobs",
					Vector = [1.0f, 0.0f, 0.0f],
				},
				new CatalogEmbedding
				{
					NodeId = auditNode.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Writes immutable compliance audit logs",
					Vector = [0.0f, 0.0f, 1.0f],
				},
			]),
			CancellationToken.None);

		var limits = new GraphQueryLimits(MaxDepth: 5, MaxNodes: 10);

		// 1. SEARCH LEXICAL single-node query
		var lexicalSingle = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH LEXICAL "entrypoint" AS seed RETURN seed.name LIMIT 1""",
			limits,
			cancellationToken: CancellationToken.None);
		await Assert.That(lexicalSingle.Rows.Count).IsEqualTo(1);
		await Assert.That(lexicalSingle.Rows[0][0]).IsEqualTo("entryPoint");

		// 2. SEARCH LEXICAL with no matching results returns empty cleanly
		var lexicalEmpty = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH LEXICAL "nonexistentkeyword" AS seed RETURN seed.name LIMIT 5""",
			limits,
			cancellationToken: CancellationToken.None);
		await Assert.That(lexicalEmpty.Rows.Count).IsEqualTo(0);

		// 3. SEARCH LEXICAL traversal with seed at start and at end
		var lexicalTraversal = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH LEXICAL "entrypoint" AS seed MATCH (seed)-[:typescript:calls]->(target) RETURN target.name LIMIT 10""",
			limits,
			cancellationToken: CancellationToken.None);
		await Assert.That(lexicalTraversal.Rows.Count).IsEqualTo(1);
		await Assert.That(lexicalTraversal.Rows[0][0]).IsEqualTo("workerLoop");

		var lexicalReverse = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH LEXICAL "entrypoint" AS seed MATCH (target)<-[:typescript:calls]-(seed) RETURN target.name LIMIT 10""",
			limits,
			cancellationToken: CancellationToken.None);
		await Assert.That(lexicalReverse.Rows.Count).IsEqualTo(1);
		await Assert.That(lexicalReverse.Rows[0][0]).IsEqualTo("workerLoop");

		// 4. SEARCH VECTOR single-node preserves vector KNN seed ranking (workerLoop > entryPoint > auditSink)
		var embedCallCount = 0;
		var fakeProvider = new FixedVectorProvider([1.0f, 0.0f, 0.0f], () => Interlocked.Increment(ref embedCallCount));

		var vectorRanked = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH VECTOR "async job queue" AS seed RETURN seed.name LIMIT 3""",
			limits,
			new SemanticGraphQueryOptions { EmbeddingProvider = fakeProvider, Diagnostics = true },
			CancellationToken.None);

		await Assert.That(embedCallCount).IsEqualTo(1);
		await Assert.That(vectorRanked.Rows.Count).IsEqualTo(3);
		// "workerLoop" ranks BEFORE "entryPoint" despite alphabetically coming after it.
		await Assert.That(vectorRanked.Rows[0][0]).IsEqualTo("workerLoop");
		await Assert.That(vectorRanked.Rows[1][0]).IsEqualTo("entryPoint");
		await Assert.That(vectorRanked.Rows[2][0]).IsEqualTo("auditSink");
		await Assert.That(vectorRanked.Diagnostics).IsNotNull();

		// 5. SEARCH VECTOR pattern traversal preserves seed ranking across multiple matched seeds
		var vectorPatternRanked = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH VECTOR "async job queue" AS seed MATCH (seed)-[:typescript:calls]->(target) RETURN seed.name, target.name LIMIT 10""",
			limits,
			new SemanticGraphQueryOptions { EmbeddingProvider = fakeProvider },
			CancellationToken.None);
		await Assert.That(vectorPatternRanked.Rows.Count).IsEqualTo(2);
		await Assert.That(vectorPatternRanked.Rows[0][0]).IsEqualTo("workerLoop");
		await Assert.That(vectorPatternRanked.Rows[0][1]).IsEqualTo("auditSink");
		await Assert.That(vectorPatternRanked.Rows[1][0]).IsEqualTo("entryPoint");
		await Assert.That(vectorPatternRanked.Rows[1][1]).IsEqualTo("workerLoop");

		// 6. Explicit ORDER BY overrides seed ranking
		var vectorOrdered = await executor.ExecuteAsync(
			snapshot,
			"""SEARCH VECTOR "async job queue" AS seed MATCH (seed)-[:typescript:calls]->(target) RETURN seed.name, target.name ORDER BY seed.name ASC LIMIT 10""",
			limits,
			new SemanticGraphQueryOptions { EmbeddingProvider = fakeProvider },
			CancellationToken.None);
		await Assert.That(vectorOrdered.Rows.Count).IsEqualTo(2);
		await Assert.That(vectorOrdered.Rows[0][0]).IsEqualTo("entryPoint");
		await Assert.That(vectorOrdered.Rows[1][0]).IsEqualTo("workerLoop");

		// 7. Missing embedding provider fails for SEARCH VECTOR
		var missingProviderErr = await Assert.ThrowsAsync<StorageException>(async () =>
			await executor.ExecuteAsync(
				snapshot,
				"""SEARCH VECTOR "async job queue" AS seed RETURN seed.name LIMIT 5""",
				limits,
				cancellationToken: CancellationToken.None));
		await Assert.That(missingProviderErr!.ErrorCode).IsEqualTo(StorageErrorCode.InvalidRequest);
		await Assert.That(missingProviderErr.Message).Contains("embedding provider");

		// 8. Schema validation fails BEFORE invoking embedding provider
		var callsBeforeInvalid = embedCallCount;
		var invalidKindErr = await Assert.ThrowsAsync<StorageException>(async () =>
			await executor.ExecuteAsync(
				snapshot,
				"""SEARCH VECTOR "async job queue" AS seed MATCH (seed:MissingKind) RETURN seed.name LIMIT 1""",
				limits,
				new SemanticGraphQueryOptions { EmbeddingProvider = fakeProvider },
				CancellationToken.None));
		await Assert.That(invalidKindErr!.Message).Contains("unknown node kind");
		await Assert.That(embedCallCount).IsEqualTo(callsBeforeInvalid);
	}

	[Test]
	public async Task CatalogRanker_SupportsLexicalRerankingAndVectorFallback()
	{
		using var scope = new CatalogSqliteStoreTests.TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		var catalogStore = new SqliteCatalogStore(graphStore);

		var (c1, nodeLexFirst) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/a.ts", "tokenCheck", "Checks token syntax");
		var (c2, nodeVecFirst) = CatalogSqliteStoreTests.CreateContributionWithUnit("src/b.ts", "verifySession", "Validates token cryptographic signature");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1, c2]) },
			CancellationToken.None);

		await catalogStore.WriteCatalogAsync(
			snapshot,
			new CatalogWriteRequest(
			[
				new CatalogEntry
				{
					NodeId = nodeLexFirst.Id,
					Name = "tokenCheck",
					InputFingerprint = "fp-1",
					DeterministicSynopsis = "Checks token syntax",
				},
				new CatalogEntry
				{
					NodeId = nodeVecFirst.Id,
					Name = "verifySession",
					InputFingerprint = "fp-2",
					DeterministicSynopsis = "Validates token cryptographic signature",
				},
			]),
			CancellationToken.None);

		await catalogStore.WriteCatalogEmbeddingsAsync(
			snapshot,
			new CatalogEmbeddingWriteRequest(
			[
				new CatalogEmbedding
				{
					NodeId = nodeLexFirst.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Checks token syntax",
					Vector = [0.0f, 1.0f],
				},
				new CatalogEmbedding
				{
					NodeId = nodeVecFirst.Id,
					Source = CatalogEmbeddingSource.Deterministic,
					Text = "Validates token cryptographic signature",
					Vector = [1.0f, 0.0f],
				},
			]),
			CancellationToken.None);

		var provider = new FixedVectorProvider([1.0f, 0.0f]);

		// Lexical + embedding rerank promotes nodeVecFirst above nodeLexFirst.
		var reranked = await CatalogRanker.RankAsync(
			catalogStore,
			snapshot,
			"token",
			new CatalogRankingOptions { EmbeddingProvider = provider },
			CancellationToken.None);

		await Assert.That(reranked.Retrieval.Method).IsEqualTo(CatalogRetrievalMethod.LexicalAndEmbeddings);
		await Assert.That(reranked.Matches.Count).IsEqualTo(2);
		await Assert.That(reranked.Matches[0].Node.Id).IsEqualTo(nodeVecFirst.Id);
		await Assert.That(reranked.Matches[1].Node.Id).IsEqualTo(nodeLexFirst.Id);

		// When lexical matches 0 entries, CatalogRanker falls back to vector KNN search.
		var vectorFallback = await CatalogRanker.RankAsync(
			catalogStore,
			snapshot,
			"cryptography nonexistentword",
			new CatalogRankingOptions { EmbeddingProvider = provider },
			CancellationToken.None);

		await Assert.That(vectorFallback.Retrieval.Method).IsEqualTo(CatalogRetrievalMethod.Embeddings);
		await Assert.That(vectorFallback.Matches.Count).IsEqualTo(2);
		await Assert.That(vectorFallback.Matches[0].Node.Id).IsEqualTo(nodeVecFirst.Id);
	}

	private sealed class FixedVectorProvider(float[] vector, Action? onCall = null) : IEmbeddingProvider
	{
		public string Name => "fixed";

		public ValueTask<IReadOnlyList<IReadOnlyList<float>>> EmbedAsync(
			IReadOnlyList<string> texts,
			CancellationToken cancellationToken)
		{
			onCall?.Invoke();
			var results = new IReadOnlyList<float>[texts.Count];
			for (var i = 0; i < texts.Count; i++)
			{
				results[i] = vector;
			}
			return ValueTask.FromResult<IReadOnlyList<IReadOnlyList<float>>>(results);
		}
	}
}
