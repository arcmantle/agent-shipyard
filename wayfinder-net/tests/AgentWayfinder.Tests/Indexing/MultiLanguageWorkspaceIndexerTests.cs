using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Extraction.Go;
using AgentWayfinder.Core.Extraction.JavaScript;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Indexing;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Tests.Storage.Sqlite;

namespace AgentWayfinder.Tests.Indexing;

public sealed class MultiLanguageWorkspaceIndexerTests
{
	[Test]
	public async Task WorkspaceIndexer_IndexesAllFourLanguagesAndResolvesCrossProjectCSharpIncrementally()
	{
		using var scope = new SqliteStoreCapabilityTests.TestDbScope();
		var root = Path.Combine(Path.GetDirectoryName(scope.DbPath)!, "workspace");

		WriteFile(root, "web/package.json", """{"name":"web"}""");
		WriteFile(root, "web/src/ts_util.ts", "export function tsHelper(): number { return 1; }\n");
		WriteFile(root, "web/src/ts_app.ts", "import { tsHelper } from './ts_util';\nexport function tsRun(): number { return tsHelper(); }\n");
		WriteFile(root, "web/src/js_util.js", "export function jsHelper() { return 2; }\n");
		WriteFile(root, "web/src/js_app.js", "import { jsHelper } from './js_util.js';\nexport function jsRun() { return jsHelper(); }\n");

		WriteFile(root, "goapp/go.mod", "module example.com/goapp\n\ngo 1.24\n");
		WriteFile(root, "goapp/pkg/helper.go", "package pkg\nfunc GoHelper() int { return 3 }\n");
		WriteFile(root, "goapp/main.go", "package main\nimport \"example.com/goapp/pkg\"\nfunc main() { _ = pkg.GoHelper() }\n");

		WriteFile(
			root,
			"dotnet/Lib/Lib.csproj",
			"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>""");
		WriteFile(
			root,
			"dotnet/Lib/Service.cs",
			"namespace Demo.Lib;\npublic class Service { public static int Compute() => 42; }\n");
		WriteFile(
			root,
			"dotnet/App/App.csproj",
			"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup></Project>""");
		WriteFile(
			root,
			"dotnet/App/Runner.cs",
			"using Demo.Lib;\nnamespace Demo.App;\npublic class Runner { public int Run() => Demo.Lib.Service.Compute(); }\n");

		var registry = ExtractorRegistry.Create(
			new GoExtractor(),
			new JavaScriptExtractor(),
			new TypeScriptExtractor(),
			new CSharpExtractor());
		var indexer = new WorkspaceIndexer(registry);

		using var store = new SqliteContributionSessionStore(scope.DbPath);
		var result = await indexer.IndexAsync(store, new IndexRequest { Root = root }, CancellationToken.None);

		var counts = await store.GetFactCountsAsync(result.Snapshot, CancellationToken.None);
		await Assert.That(counts.Nodes).IsGreaterThan(8);
		await Assert.That(counts.Edges).IsGreaterThan(8);
		var schema = await store.GetGraphQuerySchemaAsync(result.Snapshot, CancellationToken.None);
		await Assert.That(schema.NodeKinds).Contains("typescript:function");
		await Assert.That(schema.NodeKinds).Contains("javascript:function");
		await Assert.That(schema.NodeKinds).Contains("go:function");
		await Assert.That(schema.NodeKinds).Contains("csharp:class");
		await Assert.That(schema.Relations).Contains("typescript:calls");
		await Assert.That(schema.Relations).Contains("javascript:calls");
		await Assert.That(schema.Relations).Contains("go:calls");
		await Assert.That(schema.Relations).Contains("csharp:imports_from");
		await Assert.That(schema.Relations).Contains("csharp:calls");

		// Now add a new type in Lib and ensure incremental PublishBatchAsync re-resolves App/Runner.cs when referenced.
		WriteFile(
			root,
			"dotnet/App/Runner.cs",
			"using Demo.Lib;\nnamespace Demo.App;\npublic class Runner { Demo.Lib.AddedType? added; public int Run() => Demo.Lib.Service.Compute(); }\n");
		var v2 = await indexer.PublishBatchAsync(
			store,
			new IndexBatchRequest { Root = root, ChangedPaths = ["dotnet/App/Runner.cs"] },
			CancellationToken.None);

		WriteFile(
			root,
			"dotnet/Lib/AddedType.cs",
			"namespace Demo.Lib;\npublic class AddedType { }\n");
		var v3 = await indexer.PublishBatchAsync(
			store,
			new IndexBatchRequest { Root = root, ChangedPaths = ["dotnet/Lib/AddedType.cs"] },
			CancellationToken.None);

		await Assert.That(v3.Version).IsEqualTo(v2.Version + 1UL);
		var addedMatches = await store.LookupNodesAsync(v3, new NodeLookupRequest { Text = "AddedType", Limit = 5 }, CancellationToken.None);
		await Assert.That(addedMatches.Count).IsGreaterThan(0);
		var explanation = await store.ExplainAsync(v3, new ExplainRequest(addedMatches[0].Node.Id), CancellationToken.None);
		var hasIncomingRefFromRunner = false;
		for (var i = 0; i < explanation.SupportingFacts.Edges.Count; i++)
		{
			var edge = explanation.SupportingFacts.Edges[i];
			if (string.Equals(edge.TargetId, addedMatches[0].Node.Id, StringComparison.Ordinal) &&
				string.Equals(edge.Evidence.Span.Path, "dotnet/App/Runner.cs", StringComparison.Ordinal))
			{
				hasIncomingRefFromRunner = true;
				break;
			}
		}
		await Assert.That(hasIncomingRefFromRunner).IsTrue();
	}

	private static void WriteFile(string root, string relativePath, string contents)
	{
		var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
		var dir = Path.GetDirectoryName(fullPath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}
		File.WriteAllText(fullPath, contents);
	}
}
