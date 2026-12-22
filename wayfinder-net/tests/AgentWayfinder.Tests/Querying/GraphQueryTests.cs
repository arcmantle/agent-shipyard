using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Querying;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;

namespace AgentWayfinder.Tests.Querying;

public sealed class GraphQueryTests
{
	[Test]
	public async Task GraphQueryParser_ParsesSearchMatchWhereOrderByLimit()
	{
		var query = GraphQueryParser.Parse(
			"""SEARCH LEXICAL "alpha" AS src MATCH (src:typescript:function)<-[r:typescript:calls*1..2]-(caller) WHERE caller.name = "beta" RETURN src.id, caller.qualifiedName ORDER BY caller.qualifiedName DESC LIMIT 25""");

		await Assert.That(query.Search).IsNotNull();
		await Assert.That(query.Search!.Kind).IsEqualTo(GraphQuerySearchKind.Lexical);
		await Assert.That(query.Search.Text).IsEqualTo("alpha");
		await Assert.That(query.Search.Alias).IsEqualTo("src");
		await Assert.That(query.Match.Nodes.Count).IsEqualTo(2);
		await Assert.That(query.Match.Nodes[0].Label).IsEqualTo("typescript:function");
		await Assert.That(query.Match.Relationships.Count).IsEqualTo(1);
		await Assert.That(query.Match.Relationships[0].Incoming).IsTrue();
		await Assert.That(query.Match.Relationships[0].Type).IsEqualTo("typescript:calls");
		await Assert.That(query.Match.Relationships[0].MinHops).IsEqualTo(1);
		await Assert.That(query.Match.Relationships[0].MaxHops).IsEqualTo(2);
		await Assert.That(query.Where.Count).IsEqualTo(1);
		await Assert.That(query.Return.Count).IsEqualTo(2);
		await Assert.That(query.OrderBy.Count).IsEqualTo(1);
		await Assert.That(query.OrderBy[0].Descending).IsTrue();
		await Assert.That(query.Limit).IsEqualTo(25);
	}

	[Test]
	public async Task GraphQueryParser_InvalidSyntax_ThrowsFormatException()
	{
		var error = Assert.Throws<FormatException>(() => GraphQueryParser.Parse("MATCH (n RETURN n"));
		await Assert.That(error).IsNotNull();

		var badHops = Assert.Throws<FormatException>(() => GraphQueryParser.Parse("MATCH (a)-[:defines*..2]->(b) RETURN b LIMIT 5"));
		await Assert.That(badHops).IsNotNull();
	}

	[Test]
	public async Task GraphQueryParser_SupportsBareStarHopsAnonymousNodesAndBackticks()
	{
		var query = GraphQueryParser.Parse(
			"""MATCH (:file)-[:`typescript:calls`*]->(`target`:typescript:function) RETURN `target`.name LIMIT 10""");

		await Assert.That(query.Match.Nodes.Count).IsEqualTo(2);
		await Assert.That(query.Match.Nodes[0].Alias).IsEqualTo(string.Empty);
		await Assert.That(query.Match.Nodes[0].Label).IsEqualTo("file");
		await Assert.That(query.Match.Nodes[1].Alias).IsEqualTo("target");
		await Assert.That(query.Match.Relationships[0].Type).IsEqualTo("typescript:calls");
		await Assert.That(query.Match.Relationships[0].MinHops).IsEqualTo(1);
		await Assert.That(query.Match.Relationships[0].MaxHops).IsEqualTo(3);
		await Assert.That(query.Return[0].Alias).IsEqualTo("target");
		await Assert.That(query.Return[0].Property).IsEqualTo("name");
	}

	[Test]
	public async Task FindPathAndExplain_WorkAgainstPublishedSqliteGraph()
	{
		var runDir = Path.Combine(AppContext.BaseDirectory, "query-test-runs", Guid.NewGuid().ToString("N"));
		var workspace = Path.Combine(runDir, "ws");
		var dbPath = Path.Combine(runDir, "graph.db");
		Directory.CreateDirectory(Path.Combine(workspace, "src"));

		try
		{
			await File.WriteAllTextAsync(Path.Combine(workspace, "package.json"), """{"name":"query-test","type":"module"}""");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "a.ts"),
				"""
				import { targetFn } from './b';
				export function sourceFn(): number { return targetFn(); }
				""");
			await File.WriteAllTextAsync(
				Path.Combine(workspace, "src", "b.ts"),
				"""
				export function targetFn(): number { return 42; }
				""");

			var registry = ExtractorRegistry.Create(new TypeScriptExtractor());
			var indexer = new WorkspaceIndexer(registry);
			using var store = SqliteContributionSessionStore.Open(dbPath);

			var indexed = await indexer.IndexAsync(store, new IndexRequest { Root = workspace });

			var directed = await GraphQueryOperations.FindPathAsync(
				store,
				indexed.Snapshot,
				new PathRequest
				{
					Source = "src/a.ts::sourceFn",
					Target = "src/b.ts::targetFn",
					MaxDepth = 2,
					MaxNodes = 10,
				},
				CancellationToken.None);
			await Assert.That(directed.Nodes.Count).IsEqualTo(2);
			await Assert.That(directed.Edges.Count).IsEqualTo(1);
			await Assert.That(directed.UsedUndirectedFallback).IsFalse();

			var reverseFallback = await GraphQueryOperations.FindPathAsync(
				store,
				indexed.Snapshot,
				new PathRequest
				{
					Source = "src/b.ts::targetFn",
					Target = "src/a.ts::sourceFn",
					AllowUndirectedFallback = true,
					MaxDepth = 2,
					MaxNodes = 10,
				},
				CancellationToken.None);
			await Assert.That(reverseFallback.Nodes.Count).IsEqualTo(2);
			await Assert.That(reverseFallback.UsedUndirectedFallback).IsTrue();

			var selfPath = await GraphQueryOperations.FindPathAsync(
				store,
				indexed.Snapshot,
				new PathRequest
				{
					Source = "src/a.ts::sourceFn",
					Target = "src/a.ts::sourceFn",
					MaxDepth = 1,
					MaxNodes = 10,
				},
				CancellationToken.None);
			await Assert.That(selfPath.Nodes.Count).IsEqualTo(1);
			await Assert.That(selfPath.Edges.Count).IsEqualTo(0);

			var explanation = await GraphQueryOperations.ExplainTermAsync(
				store,
				indexed.Snapshot,
				"sourceFn",
				CancellationToken.None);
			await Assert.That(explanation.Node.Label).IsEqualTo("sourceFn");
			await Assert.That(explanation.SupportingFacts.Edges.Count).IsGreaterThan(0);
		}
		finally
		{
			if (Directory.Exists(runDir))
			{
				Directory.Delete(runDir, recursive: true);
			}
		}
	}
}
