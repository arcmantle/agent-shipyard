using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Infrastructure;

namespace AgentWayfinder.Tests.Catalog;

public sealed class CatalogSqliteStoreTests
{
	private static readonly Vocabulary TestVocabulary = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	[Test]
	public async Task SqliteCatalogStore_CreatesVec0VirtualTableForEmbeddingDimensions()
	{
		using var scope = new TestCatalogDbScope();
		using var graphStore = SqliteContributionSessionStore.Open(scope.DbPath);
		await Assert.That(graphStore.SupportsVectorSearch).IsTrue();

		var catalogStore = new SqliteCatalogStore(graphStore);
		var (c1, nodeAuth) = CreateContributionWithUnit("src/auth.ts", "verifyJwt", "Verifies JWT signature");

		var snapshot = await graphStore.PublishAsync(
			new PublishRequest { Workspace = "/ws", Update = GraphUpdate.Create([c1]) },
			CancellationToken.None);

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
					Vector = [1.0f, 0.0f, 0.0f],
				},
			]),
			CancellationToken.None);

		var vecTable = SqliteSchema.CatalogEmbeddingVectorTable(3);
		var vecTableExists = graphStore.WithReadConnection(db => SqliteSchema.TableExists(db, vecTable));
		await Assert.That(vecTableExists).IsTrue();

		var matches = await catalogStore.SearchCatalogVectorsAsync(
			snapshot,
			new CatalogVectorSearchRequest([1.0f, 0.0f, 0.0f], Limit: 5),
			CancellationToken.None);
		await Assert.That(matches.Count).IsEqualTo(1);
		await Assert.That(matches[0].Node.Id).IsEqualTo(nodeAuth.Id);
		await Assert.That(matches[0].Score).IsGreaterThan(0.99);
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
