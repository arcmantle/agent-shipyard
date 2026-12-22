using System.Text;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;

namespace AgentWayfinder.Tests.Extraction.CSharp;

public sealed class CSharpReferencesAndInvalidationTests
{
	[Test]
	public async Task GetReferencedProjects_FollowsLocalProjectReferencesOnlyAndHandlesCycles()
	{
		using var workspace = TempWorkspace.Create(new Dictionary<string, string>
		{
			["App.sln"] = "Project(\"{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}\") = \"Other\", \"Other\\Other.csproj\", \"{1}\"\r\nEndProject\r\n",
			["src/App/App.csproj"] = """
				<Project Sdk="Microsoft.NET.Sdk">
				  <ItemGroup>
				    <ProjectReference Include="..\Mid\Mid.csproj" />
				    <ProjectReference Include="../Missing/Missing.csproj" />
				    <ProjectReference Include="$(Shared)\Shared.csproj" />
				    <ProjectReference Include="..\*\Glob.csproj" />
				    <ProjectReference Include="..\..\..\Outside\Outside.csproj" />
				    <ProjectReference Include="..\Legacy\Legacy.vbproj" />
				  </ItemGroup>
				</Project>
				""",
			["src/Mid/Mid.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj"/></ItemGroup></Project>""",
			["src/Lib/Lib.csproj"] = """<Project><ItemGroup><projectreference include="..\Mid\Mid.csproj"/><ProjectReference Include="..\App\App.csproj"/></ItemGroup></Project>""",
			["src/Legacy/Legacy.vbproj"] = "<Project />",
			["Other/Other.csproj"] = "<Project />",
			["Broken/Broken.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\src\Lib\Lib.csproj" """,
		});

		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:src/App").ToArray())
			.IsEquivalentTo(["project:src/Lib", "project:src/Mid"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:src/Mid").ToArray())
			.IsEquivalentTo(["project:src/App", "project:src/Lib"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:src/Lib").ToArray())
			.IsEquivalentTo(["project:src/App", "project:src/Mid"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:Other").Count).IsEqualTo(0);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:Broken").Count).IsEqualTo(0);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "project:Absent").Count).IsEqualTo(0);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspace.Root, "not-a-project").Count).IsEqualTo(0);
	}

	[Test]
	public async Task ParseProjectReferenceIncludes_HandlesXmlNamespacesAndMalformedXml()
	{
		var namespaced = Encoding.UTF8.GetBytes("""
			<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
			  <ItemGroup>
			    <ProjectReference Include=" ..\Core\Core.csproj " />
			    <ProjectReference Include="$(Dir)\Bad.csproj" />
			    <ProjectReference Include="..\?\Wild.csproj" />
			  </ItemGroup>
			</Project>
			""");
		await Assert.That(CSharpReferences.ParseProjectReferenceIncludes(namespaced).ToArray())
			.IsEquivalentTo([@"..\Core\Core.csproj"]);

		var malformed = Encoding.UTF8.GetBytes("<Project><ProjectReference Include=\"A.csproj\" /><Unclosed>");
		await Assert.That(CSharpReferences.ParseProjectReferenceIncludes(malformed).Count).IsEqualTo(0);
	}

	[Test]
	public async Task ResolverFileView_RoundTripsReferencedProjectsFromDisk()
	{
		using var workspace = TempWorkspace.Create(new Dictionary<string, string>
		{
			["src/App/App.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Mid\Mid.csproj" /></ItemGroup></Project>""",
			["src/Mid/Mid.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>""",
			["src/Lib/Lib.csproj"] = "<Project />",
		});

		var singleView = CSharpReferences.CreateResolverFileView(workspace.Root, "project:src/App");
		await Assert.That(CSharpReferences.GetReferencedProjects(singleView, "project:src/App").ToArray())
			.IsEquivalentTo(["project:src/Lib", "project:src/Mid"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(singleView, "project:src/Lib").Count).IsEqualTo(0);

		var workspaceView = CSharpReferences.CreateWorkspaceResolverFileView(
			workspace.Root,
			["project:src/App", "project:src/Mid", "project:src/Lib"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspaceView, "project:src/App").ToArray())
			.IsEquivalentTo(["project:src/Lib", "project:src/Mid"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspaceView, "project:src/Mid").ToArray())
			.IsEquivalentTo(["project:src/Lib"]);
		await Assert.That(CSharpReferences.GetReferencedProjects(workspaceView, "project:src/Lib").Count).IsEqualTo(0);
	}

	[Test]
	public async Task Invalidation_DetectsProjectFilesAndAllCSharpSources()
	{
		await Assert.That(CSharpInvalidation.IsProjectFileChanged(["src/App/Program.cs"])).IsFalse();
		await Assert.That(CSharpInvalidation.IsProjectFileChanged(["src/App/App.csproj"])).IsTrue();
		await Assert.That(CSharpInvalidation.IsProjectFileChanged(["All.SLN"])).IsTrue();

		DiscoveredSource[] discovered =
		[
			new("src/App/Program.cs", "project:src/App"),
			new("src/App/Util.CS", "project:src/App"),
			new("src/Web/index.ts", "project:src/Web"),
		];
		await Assert.That(CSharpInvalidation.GetAllCSharpPaths(discovered).ToArray())
			.IsEquivalentTo(["src/App/Program.cs", "src/App/Util.CS"]);
	}

	[Test]
	public async Task FindDeclarationAffectedPathsAsync_InvalidatesReferencingProjectsOnAddedOrRemovedDeclarations()
	{
		using var workspace = TempWorkspace.Create(new Dictionary<string, string>
		{
			["src/App/App.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>""",
			["src/Lib/Lib.csproj"] = "<Project />",
			["src/Other/Other.csproj"] = "<Project />",
		});

		var appCaller = Extract("project:src/App", "src/App/Caller.cs", "namespace App;\nclass Caller { Lib.NewType item; }\n");
		var appUnrelated = Extract("project:src/App", "src/App/Other.cs", "namespace App;\nclass Other { Lib.Existing existing; }\n");
		var libOld = Extract("project:src/Lib", "src/Lib/Types.cs", "namespace Lib;\npublic class Existing {}\n");
		var libAdded = Extract("project:src/Lib", "src/Lib/Types.cs", "namespace Lib;\npublic class Existing {}\npublic class NewType {}\n");
		var otherCaller = Extract("project:src/Other", "src/Other/Caller.cs", "namespace Other;\nclass Caller { Lib.NewType item; }\n");

		DiscoveredSource[] discovered =
		[
			new("src/App/Caller.cs", "project:src/App"),
			new("src/App/Other.cs", "project:src/App"),
			new("src/Lib/Types.cs", "project:src/Lib"),
			new("src/Other/Caller.cs", "project:src/Other"),
		];

		var previousIndex = new InMemoryResolverIndex([appCaller, appUnrelated, libOld, otherCaller]);
		var affectedOnAdd = await CSharpInvalidation.FindDeclarationAffectedPathsAsync(
			workspace.Root,
			previousIndex,
			discovered,
			[libAdded],
			CancellationToken.None);

		await Assert.That(affectedOnAdd.ToArray()).IsEquivalentTo(["src/App/Caller.cs"]);

		// Body-only edit without declaration changes invalidates nothing extra.
		var libBodyEdit = Extract("project:src/Lib", "src/Lib/Types.cs", "namespace Lib;\npublic class Existing { /* comment */ }\n");
		var affectedOnBodyEdit = await CSharpInvalidation.FindDeclarationAffectedPathsAsync(
			workspace.Root,
			previousIndex,
			discovered,
			[libBodyEdit],
			CancellationToken.None);
		await Assert.That(affectedOnBodyEdit.Count).IsEqualTo(0);

		// Deleted file (empty ProjectId) whose removed declaration is referenced by src/App/Other.cs.
		var deletedLib = Contribution.Create(
			CSharpKinds.ExtractorVocabulary,
			new ContributionInput
			{
				SourcePath = "src/Lib/Types.cs",
				Metadata = CSharpKinds.Metadata,
			});
		var affectedOnDelete = await CSharpInvalidation.FindDeclarationAffectedPathsAsync(
			workspace.Root,
			previousIndex,
			discovered,
			[deletedLib],
			CancellationToken.None);
		await Assert.That(affectedOnDelete.ToArray()).IsEquivalentTo(["src/App/Other.cs"]);

		// Newly declared namespace invalidates an unchanged file whose `using` directive names it.
		var appUsingFuture = Extract("project:src/App", "src/App/UsingFuture.cs", "using Future;\nnamespace App;\nclass Consumer {}\n");
		var libNewNamespace = Extract("project:src/Lib", "src/Lib/Future.cs", "namespace Future;\npublic class Feature {}\n");
		DiscoveredSource[] discoveredWithFuture = [.. discovered, new("src/App/UsingFuture.cs", "project:src/App"), new("src/Lib/Future.cs", "project:src/Lib")];
		var indexWithFuture = new InMemoryResolverIndex([appCaller, appUnrelated, appUsingFuture, libOld, otherCaller]);
		var affectedOnNamespaceAdd = await CSharpInvalidation.FindDeclarationAffectedPathsAsync(
			workspace.Root,
			indexWithFuture,
			discoveredWithFuture,
			[libNewNamespace],
			CancellationToken.None);
		await Assert.That(affectedOnNamespaceAdd.ToArray()).IsEquivalentTo(["src/App/UsingFuture.cs"]);
	}

	[Test]
	public async Task ResolveWorkspace_WithDiskBackedCsprojReferencesLinksTransitiveProjects()
	{
		using var workspace = TempWorkspace.Create(new Dictionary<string, string>
		{
			["src/App/App.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Mid\Mid.csproj" /></ItemGroup></Project>""",
			["src/Mid/Mid.csproj"] = """<Project><ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup></Project>""",
			["src/Lib/Lib.csproj"] = "<Project />",
			["src/Other/Other.csproj"] = "<Project />",
		});

		Contribution[] contributions =
		[
			Extract("project:src/App", "src/App/Program.cs", "using Lib;\nusing Other;\nnamespace App;\npublic class Program : Lib.Widget, Lib.IRunner, Other.Hidden\n{\n    Lib.Widget widget;\n    public void Run()\n    {\n        widget.Spin();\n        Other.Hidden.Go();\n    }\n}\n"),
			Extract("project:src/Mid", "src/Mid/Gadget.cs", "namespace Mid;\npublic class Gadget {}\n"),
			Extract("project:src/Lib", "src/Lib/Widget.cs", "namespace Lib;\npublic interface IRunner {}\npublic class Widget { public void Spin() {} }\n"),
			Extract("project:src/Other", "src/Other/Other.cs", "namespace Other;\npublic class Hidden { public static void Go() {} }\n"),
		];

		var fileView = CSharpReferences.CreateWorkspaceResolverFileView(
			workspace.Root,
			["project:src/App", "project:src/Mid", "project:src/Lib", "project:src/Other"]);

		var resolution = new CSharpExtractor().ResolveWorkspace(contributions, fileView);
		var names = contributions.SelectMany(static c => c.Facts.Nodes).ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);
		var links = resolution.Facts.Edges
			.Where(static e => e.Relation is CSharpKinds.CallsRelation or CSharpKinds.ReferencesRelation or CSharpKinds.ExtendsRelation or CSharpKinds.ImplementsRelation)
			.Select(e => $"{e.Relation} {names[e.SourceId]} -> {names[e.TargetId]}")
			.OrderBy(static s => s, StringComparer.Ordinal)
			.ToArray();

		string[] expected =
		[
			"csharp:calls src/App/Program.cs::App.Program.Run -> src/Lib/Widget.cs::Lib.Widget.Spin",
			"csharp:extends src/App/Program.cs::App.Program -> src/Lib/Widget.cs::Lib.Widget",
			"csharp:implements src/App/Program.cs::App.Program -> src/Lib/Widget.cs::Lib.IRunner",
			"references src/App/Program.cs::App.Program -> src/Lib/Widget.cs::Lib.Widget",
		];

		await Assert.That(links).IsEquivalentTo(expected);
	}

	private static Contribution Extract(string projectId, string path, string contents) =>
		CSharpExtractor.Extract(new SourceInput(projectId, path, Encoding.UTF8.GetBytes(contents)));

	private sealed class InMemoryResolverIndex(IReadOnlyList<Contribution> contributions) : IResolverIndex
	{
		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken)
		{
			for (var i = 0; i < contributions.Count; i++)
			{
				var c = contributions[i];
				if (c.ProjectId == request.ProjectId && c.SourcePath == request.SourcePath)
				{
					return ValueTask.FromResult<(ResolverTarget?, bool)>((ToTarget(c), true));
				}
			}
			return ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));
		}

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken)
		{
			var targets = new List<ResolverTarget>();
			for (var i = 0; i < contributions.Count; i++)
			{
				var c = contributions[i];
				if (c.ProjectId == request.ProjectId &&
					string.CompareOrdinal(c.SourcePath, request.AfterSourcePath) > 0)
				{
					targets.Add(ToTarget(c));
				}
			}
			targets.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.SourcePath, right.SourcePath));
			if (targets.Count > request.Limit)
			{
				targets.RemoveRange(request.Limit, targets.Count - request.Limit);
			}
			return ValueTask.FromResult<IReadOnlyList<ResolverTarget>>(targets);
		}

		private static ResolverTarget ToTarget(Contribution c) =>
			new(c.ProjectId, c.SourcePath, c.Metadata, c.Facts.Nodes, c.UnresolvedReferences, c.SymbolReferences, c.ExportedSurfaces, c.Diagnostics);
	}

	private sealed class TempWorkspace : IDisposable
	{
		public string Root { get; }

		private TempWorkspace(string root)
		{
			Root = root;
		}

		public static TempWorkspace Create(Dictionary<string, string> files)
		{
			var root = Path.Combine(AppContext.BaseDirectory, ".csharp-test-workspaces", Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(root);
			foreach (var (relativePath, content) in files)
			{
				var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
				var directory = Path.GetDirectoryName(fullPath);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
				File.WriteAllText(fullPath, content, Encoding.UTF8);
			}
			return new TempWorkspace(root);
		}

		public void Dispose()
		{
			try
			{
				if (Directory.Exists(Root))
				{
					Directory.Delete(Root, recursive: true);
				}
			}
			catch (IOException)
			{
				// Best-effort cleanup.
			}
		}
	}
}
