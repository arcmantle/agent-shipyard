using AgentWayfinder.Core.Discovery;

namespace AgentWayfinder.Tests.Discovery;

public sealed class WorkspaceDiscovererTests
{
	[Test]
	public async Task Discover_FindsManifestsAndAssignsMostSpecificRootDeterministically()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = """{"name":"root"}""",
			["src/root.ts"] = "export const root = 1;\n",
			["packages/app/package.json"] = """{"name":"app"}""",
			["packages/app/src/main.ts"] = "export const main = 1;\n",
			["packages/app/src/ignored.txt"] = "not source\n",
			["packages/app/nested/secondary.ts"] = "export const secondary = 1;\n",
			["packages/utility/src/utility.js"] = "export const utility = 1;\n",
			["packages/types/tsconfig.json"] = "{}",
			["packages/types/src/types.ts"] = "export type Item = string;\n",
			["packages/web/jsconfig.json"] = "{}",
			["packages/web/src/client.jsx"] = "export const Client = () => null;\n",
			["services/api/go.mod"] = "module example.com/api\n",
			["services/api/main.go"] = "package main\n",
		});

		var discoverer = new WorkspaceDiscoverer();
		var options = new DiscoverOptions(["packages/utility"]);

		var first = discoverer.Discover(fixture.Root, options);
		var second = discoverer.Discover(fixture.Root, options);

		await Assert.That(first.Projects).IsEquivalentTo(second.Projects);
		await Assert.That(first.Sources).IsEquivalentTo(second.Sources);

		DiscoveredProject[] expectedProjects =
		[
			new("project:.", "."),
			new("project:packages/app", "packages/app"),
			new("project:packages/types", "packages/types"),
			new("project:packages/utility", "packages/utility"),
			new("project:packages/web", "packages/web"),
			new("project:services/api", "services/api"),
		];
		await Assert.That(first.Projects.ToArray()).IsEquivalentTo(expectedProjects);

		DiscoveredSource[] expectedSources =
		[
			new("packages/app/nested/secondary.ts", "project:packages/app"),
			new("packages/app/src/main.ts", "project:packages/app"),
			new("packages/types/src/types.ts", "project:packages/types"),
			new("packages/utility/src/utility.js", "project:packages/utility"),
			new("packages/web/src/client.jsx", "project:packages/web"),
			new("services/api/main.go", "project:services/api"),
			new("src/root.ts", "project:."),
		];
		await Assert.That(first.Sources.ToArray()).IsEquivalentTo(expectedSources);
	}

	[Test]
	public async Task DiscoverStreamAsync_MatchesMaterializedAndRespectsCancellation()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			["a.ts"] = "export const a = 1;\n",
			["b.ts"] = "export const b = 1;\n",
			["c.ts"] = "export const c = 1;\n",
		});

		var discoverer = new WorkspaceDiscoverer();
		var materialized = discoverer.Discover(fixture.Root);
		var streamed = new List<DiscoveredSource>();

		var (projects, count) = await discoverer.DiscoverStreamAsync(
			fixture.Root,
			DiscoverOptions.Default,
			(source, _) =>
			{
				streamed.Add(source);
				return ValueTask.CompletedTask;
			},
			CancellationToken.None);

		await Assert.That(projects.ToArray()).IsEquivalentTo(materialized.Projects.ToArray());
		await Assert.That(streamed.ToArray()).IsEquivalentTo(materialized.Sources.ToArray());
		await Assert.That(count).IsEqualTo(materialized.Sources.Count);

		using var cts = new CancellationTokenSource();
		var emittedBeforeCancel = 0;
		await Assert.ThrowsAsync<OperationCanceledException>(async () =>
			await discoverer.DiscoverStreamAsync(
				fixture.Root,
				DiscoverOptions.Default,
				(_, _) =>
				{
					emittedBeforeCancel++;
					cts.Cancel();
					return ValueTask.CompletedTask;
				},
				cts.Token));

		await Assert.That(emittedBeforeCancel).IsEqualTo(1);
	}

	[Test]
	public async Task Discover_ExcludesInternalDirectories()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			["src/keep.ts"] = "export const keep = 1;\n",
			[".git/hooks/ignored.ts"] = "export const git = 1;\n",
			["node_modules/pkg/index.js"] = "module.exports = {};\n",
			[".agent-shipyard/wayfinder/cache/cached.ts"] = "export const cache = 1;\n",
			[".shipyard/wayfinder/legacy.ts"] = "export const legacy = 1;\n",
		});

		var result = new WorkspaceDiscoverer().Discover(fixture.Root);

		await Assert.That(result.Sources.Count).IsEqualTo(1);
		await Assert.That(result.Sources[0]).IsEqualTo(new DiscoveredSource("src/keep.ts", "project:."));
	}

	[Test]
	public async Task Discover_AppliesNestedGitIgnoreAndNegationRules()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			[".gitignore"] = "# comment\n\ndist/\nrestored/\n!restored/\n*.generated.ts\n",
			["core/dist/dropped.ts"] = "export const d = 1;\n",
			["restored/keep.ts"] = "export const k = 1;\n",
			["packages/client/package.json"] = "{}",
			["packages/client/.gitignore"] = "local-gen/\n!dist/still-dropped.js\n!important.generated.ts\n",
			["packages/client/dist/still-dropped.js"] = "export const x = 1;\n",
			["packages/client/local-gen/out.ts"] = "export const o = 1;\n",
			["packages/client/src/important.generated.ts"] = "export const imp = 1;\n",
			["packages/client/src/other.generated.ts"] = "export const oth = 1;\n",
			["packages/client/src/client.ts"] = "export const c = 1;\n",
		});

		var result = new WorkspaceDiscoverer().Discover(fixture.Root);

		DiscoveredSource[] expected =
		[
			new("packages/client/src/client.ts", "project:packages/client"),
			new("packages/client/src/important.generated.ts", "project:packages/client"),
			new("restored/keep.ts", "project:."),
		];
		await Assert.That(result.Sources.ToArray()).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Discover_ExcludesBareGitIgnoreDirectoryEvenWithLaterNegation()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			[".gitignore"] = "dist\n!**/packages/**\n",
			["dist/packages/generated.d.ts"] = "export declare const generated: boolean;\n",
			["src/main.ts"] = "export const main = true;\n",
		});

		var result = new WorkspaceDiscoverer().Discover(fixture.Root);

		await Assert.That(result.Sources.Count).IsEqualTo(1);
		await Assert.That(result.Sources[0].Path).IsEqualTo("src/main.ts");
	}

	[Test]
	public async Task Discover_HandlesCSharpSolutionsAndExcludesBuildOrGeneratedFiles()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["App.sln"] =
				"Microsoft Visual Studio Solution File\r\n" +
				"Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"App\", \"src\\App\\App.csproj\", \"{1}\"\r\nEndProject\r\n" +
				"Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Missing\", \"src\\Missing\\Missing.csproj\", \"{2}\"\r\nEndProject\r\n" +
				"Project(\"{2150E333-8FDC-42A3-9474-1A3956D46DE8}\") = \"Items\", \"Items\", \"{3}\"\r\nEndProject\r\n",
			["src/App/App.csproj"] = "<Project />\n",
			["src/App/Program.cs"] = "class Program {}\n",
			["src/App/Script.csx"] = "var x = 1;\n",
			["src/App/Form.Designer.cs"] = "partial class Form {}\n",
			["src/App/Model.g.cs"] = "partial class Model {}\n",
			["src/App/View.g.i.cs"] = "partial class View {}\n",
			["src/App/Auto.generated.cs"] = "partial class Auto {}\n",
			["src/App/TemporaryGeneratedFile_1234.cs"] = "class Temp {}\n",
			["src/App/obj/Debug/Temp.cs"] = "class ObjTemp {}\n",
			["src/App/bin/Debug/Out.cs"] = "class BinOut {}\n",
		});

		var result = new WorkspaceDiscoverer().Discover(fixture.Root);

		await Assert.That(result.Projects.Count).IsEqualTo(1);
		await Assert.That(result.Projects[0]).IsEqualTo(new DiscoveredProject("project:src/App", "src/App"));
		await Assert.That(result.Sources.Count).IsEqualTo(1);
		await Assert.That(result.Sources[0]).IsEqualTo(new DiscoveredSource("src/App/Program.cs", "project:src/App"));
	}

	[Test]
	public async Task Discover_AppliesDoublestarIncludeAndExcludeConfig()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			[".agent-shipyard/wayfinder/config.json"] =
				"""{"sources":{"include":["src/**/*.ts","packages/*/src/**/*.ts"],"exclude":["**/*.test.ts","**/generated/**"]}}""",
			["root-only.ts"] = "export const rootOnly = 1;\n",
			["src/main.ts"] = "export const main = 1;\n",
			["src/main.test.ts"] = "export const test = 1;\n",
			["packages/app/package.json"] = "{}",
			["packages/app/src/app.ts"] = "export const app = 1;\n",
			["packages/app/src/generated/gen.ts"] = "export const gen = 1;\n",
		});

		var result = new WorkspaceDiscoverer().Discover(fixture.Root);

		DiscoveredSource[] expected =
		[
			new("packages/app/src/app.ts", "project:packages/app"),
			new("src/main.ts", "project:."),
		];
		await Assert.That(result.Sources.ToArray()).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Discover_RejectsUnknownFieldInSourceSelectionConfig()
	{
		using var fixture = TempWorkspace.Create(new Dictionary<string, string>
		{
			["package.json"] = "{}",
			[".agent-shipyard/wayfinder/config.json"] = """{"sources":{"unknown":["*.ts"]}}""",
			["src/main.ts"] = "export const main = 1;\n",
		});

		var error = Assert.Throws<FormatException>(() => new WorkspaceDiscoverer().Discover(fixture.Root));
		await Assert.That(error).IsNotNull();
		await Assert.That(error!.Message).Contains("unknown");
	}

	private sealed class TempWorkspace : IDisposable
	{
		private TempWorkspace(string root)
		{
			Root = root;
		}

		public string Root { get; }

		public static TempWorkspace Create(IReadOnlyDictionary<string, string> files)
		{
			var root = Path.Combine(
				AppContext.BaseDirectory,
				".test-workspaces",
				"discovery-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);

			foreach (var pair in files)
			{
				var fullPath = Path.Combine(root, pair.Key.Replace('/', Path.DirectorySeparatorChar));
				var directory = Path.GetDirectoryName(fullPath);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
				File.WriteAllText(fullPath, pair.Value);
			}

			return new TempWorkspace(root);
		}

		public void Dispose()
		{
			if (Directory.Exists(Root))
			{
				Directory.Delete(Root, recursive: true);
			}
		}
	}
}
