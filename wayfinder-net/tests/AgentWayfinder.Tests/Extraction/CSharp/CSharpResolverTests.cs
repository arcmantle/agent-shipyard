using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.CSharp;

public sealed class CSharpResolverTests
{
	private readonly record struct SourceFile(string ProjectId, string Path, string Contents);

	private static List<Contribution> ExtractFiles(IReadOnlyList<SourceFile> files)
	{
		using var worker = new CSharpExtractionWorker();
		var contributions = new List<Contribution>(files.Count);
		for (var i = 0; i < files.Count; i++)
		{
			var file = files[i];
			contributions.Add(worker.Extract(new SourceInput(file.ProjectId, file.Path, Encoding.UTF8.GetBytes(file.Contents))));
		}
		return contributions;
	}

	private static string[] DescribeEdges(List<Contribution> contributions, IReadOnlyList<Edge> edges)
	{
		var names = new Dictionary<string, string>(StringComparer.Ordinal);
		for (var i = 0; i < contributions.Count; i++)
		{
			var nodes = contributions[i].Facts.Nodes;
			for (var j = 0; j < nodes.Count; j++)
			{
				names[nodes[j].Id] = nodes[j].QualifiedName;
			}
		}

		var lines = new string[edges.Count];
		for (var i = 0; i < edges.Count; i++)
		{
			var edge = edges[i];
			lines[i] = $"{edge.Relation} {names[edge.SourceId]} -> {names[edge.TargetId]}";
		}
		Array.Sort(lines, StringComparer.Ordinal);
		return lines;
	}

	private static string[] ShortenPaths(IEnumerable<string> lines, params string[] prefixes)
	{
		var shortened = new List<string>();
		foreach (var raw in lines)
		{
			var line = raw;
			for (var i = 0; i < prefixes.Length; i++)
			{
				line = line.Replace(prefixes[i], string.Empty, StringComparison.Ordinal);
			}
			shortened.Add(line);
		}
		shortened.Sort(StringComparer.Ordinal);
		return shortened.ToArray();
	}

	private static readonly SourceFile[] ResolutionFixture =
	[
		new("project:app", "app/Caller.cs", """
			namespace App;
			class Caller
			{
			    Helper helper;
			    void Run(Widget widget)
			    {
			        Local();
			        this.Local();
			        helper.Assist();
			        widget.Spin();
			        Util.Stat();
			        Dup.Twice();
			        Overloaded();
			        System.Console.WriteLine();
			        Missing.Go();
			    }
			    void Local() {}
			    void Overloaded() {}
			    void Overloaded(int value) {}
			}

			"""),
		new("project:app", "app/Helper.cs", "namespace App;\nclass Helper { public void Assist() {} }\n"),
		new("project:app", "app/deep/Widget.cs", "namespace App;\nclass Widget { public void Spin() {} }\nstatic class Util { public static void Stat() {} }\n"),
		new("project:app", "app/Dup1.cs", "namespace App;\nclass Dup { public void Twice() {} }\n"),
		new("project:app", "app/Dup2.cs", "namespace App;\nclass Dup { public void Twice() {} }\n"),
		new("project:other", "other/Helper.cs", "namespace App;\nclass Helper { public void Assist() {} }\n"),
	];

	private static readonly string[] ExpectedResolutionEdges =
	[
		"csharp:calls Caller.cs::App.Caller.Run -> Helper.cs::App.Helper.Assist",
		"csharp:calls Caller.cs::App.Caller.Run -> Widget.cs::App.Util.Stat",
		"csharp:calls Caller.cs::App.Caller.Run -> Widget.cs::App.Widget.Spin",
		"csharp:calls Caller.cs::App.Caller.Run -> Caller.cs::App.Caller.Local",
		"csharp:calls Caller.cs::App.Caller.Run -> Caller.cs::App.Caller.Local",
		"references Caller.cs::App.Caller -> Helper.cs::App.Helper",
		"references Caller.cs::App.Caller.Run -> Widget.cs::App.Widget",
	];

	private static readonly SourceFile[] CrossProjectFixture =
	[
		new("project:app", "app/Program.cs", """
			using Lib;
			using Mid;
			using Other;
			using System;
			using static Lib.Util;
			using W = Lib.Widget;
			namespace App;
			class Program
			{
			    Lib.Widget widget;
			    void Run(Mid.Gadget gadget)
			    {
			        widget.Spin();
			        gadget.Run();
			        Lib.Util.Stat();
			        Other.Hidden.Go();
			        System.Console.WriteLine();
			    }
			}

			"""),
		new("project:mid", "mid/Mid.cs", "namespace Mid;\npublic class Gadget { public void Run() {} }\n"),
		new("project:lib", "lib/Lib.cs", "namespace Lib;\npublic class Widget { public void Spin() {} }\npublic static class Util { public static void Stat() {} }\n"),
		new("project:other", "other/Other.cs", "namespace Other;\npublic class Hidden { public static void Go() {} }\n"),
	];

	[Test]
	public async Task Resolve_LinksUniqueSameProjectTargetsAndLeavesOthersUnresolved()
	{
		var contributions = ExtractFiles(ResolutionFixture);
		var resolution = CSharpResolver.ResolveWorkspace(contributions);

		var got = ShortenPaths(DescribeEdges(contributions, resolution.Facts.Edges), "app/deep/", "app/", "other/");
		var expected = ShortenPaths(ExpectedResolutionEdges);
		await Assert.That(got).IsEquivalentTo(expected);

		var messages = resolution.Diagnostics.Select(static d => d.Message).ToList();
		await Assert.That(messages.Any(static m => m.Contains("\"Dup.Twice\"", StringComparison.Ordinal) && m.Contains("ambiguous", StringComparison.Ordinal))).IsTrue();
		await Assert.That(messages.Any(static m => m.Contains("\"Overloaded\"", StringComparison.Ordinal) && m.Contains("ambiguous", StringComparison.Ordinal))).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_AgreesWithWorkspaceResolution()
	{
		var contributions = ExtractFiles(ResolutionFixture);
		var workspace = CSharpResolver.ResolveWorkspace(contributions);
		var caller = contributions.Where(static c => c.SourcePath == "app/Caller.cs").ToList();

		var page = await CSharpResolver.ResolvePageAsync(
			caller,
			"project:app",
			new ContributionResolverIndex(contributions),
			fileView: null,
			CancellationToken.None);

		var got = ShortenPaths(DescribeEdges(contributions, page.Facts.Edges), "app/deep/", "app/", "other/");
		var expected = ShortenPaths(DescribeEdges(contributions, workspace.Facts.Edges), "app/deep/", "app/", "other/");
		await Assert.That(got).IsEquivalentTo(expected);
		await Assert.That(page.Diagnostics.Count).IsEqualTo(workspace.Diagnostics.Count);
	}

	[Test]
	public async Task Resolve_FindsTypesInEnclosingNamespacesAndNestedScopes()
	{
		var contributions = ExtractFiles([
			new("project:.", "A.cs", "namespace Outer.Inner;\nclass User { Shared shared; Nested nested; Sub.Leaf leaf; class Nested {} }\n"),
			new("project:.", "B.cs", "namespace Outer;\nclass Shared {}\nnamespace Sub { class Leaf {} }\n"),
			new("project:.", "C.cs", "namespace Outer.Inner;\nclass Shared {}\n"),
		]);

		var resolution = CSharpResolver.Resolve(contributions);
		var got = DescribeEdges(contributions, resolution.Facts.Edges);
		string[] expected =
		[
			"references A.cs::Outer.Inner.User -> A.cs::Outer.Inner.User.Nested",
			"references A.cs::Outer.Inner.User -> B.cs::Outer.Sub.Leaf",
			"references A.cs::Outer.Inner.User -> C.cs::Outer.Inner.Shared",
		];
		await Assert.That(got).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Resolve_RejectsForeignAndMixedProjectContributions()
	{
		var foreignVocabulary = Vocabulary.CreateLanguageVocabulary("go", ["go:function"]);
		var foreign = Contribution.Create(
			foreignVocabulary,
			new ContributionInput
			{
				ProjectId = "project:.",
				SourcePath = "a.go",
				Metadata = new ExtractorMetadata("go", "v0", [".go"]),
			});

		Assert.Throws<ArgumentException>(() => CSharpResolver.Resolve([foreign]));
		Assert.Throws<ArgumentException>(() => CSharpResolver.ResolveWorkspace([foreign]));

		var cross = ExtractFiles(CrossProjectFixture);
		Assert.Throws<ArgumentException>(() => CSharpResolver.Resolve(cross));
		Assert.Throws<ArgumentException>(() => CSharpResolver.Resolve([cross[0]], [cross[0]]));
	}

	[Test]
	public async Task Resolve_ImportsWithinOneProjectMatchBetweenWorkspaceAndPages()
	{
		var contributions = ExtractFiles([
			new("project:.", "A.cs", "using Lib;\nusing static Lib.Util;\nusing U = Lib.Util;\nusing Ns = Lib.Deep;\nusing System;\nusing static Lib.Dup;\nusing Missing.Thing;\nnamespace App { class Program {} }\n"),
			new("project:.", "B.cs", "namespace Lib { class Util {} class Dup {} }\n"),
			new("project:.", "C.cs", "namespace Lib { class Dup {} }\nnamespace Lib.Deep { class Leaf {} }\n"),
			new("project:.", "D.cs", "namespace App {\n using Deep;\n using Lib.Deep;\n}\nnamespace App.Deep { class Near {} }\n"),
			new("project:.", "E.cs", "global using Lib;\n"),
		]);

		var expected = new Dictionary<string, string[]>(StringComparer.Ordinal)
		{
			["A.cs:1"] = ["B.cs::Lib", "C.cs::Lib"],
			["A.cs:2"] = ["B.cs::Lib.Util"],
			["A.cs:3"] = ["B.cs::Lib.Util"],
			["A.cs:4"] = ["C.cs::Lib.Deep"],
			["D.cs:2"] = ["D.cs::App.Deep"],
			["D.cs:3"] = ["C.cs::Lib.Deep"],
			["E.cs:1"] = ["B.cs::Lib", "C.cs::Lib"],
		};

		var workspace = CSharpResolver.Resolve(contributions);
		var index = new ContributionResolverIndex(contributions);
		var page1 = await CSharpResolver.ResolvePageAsync(contributions.Take(2).ToList(), "project:.", index, null, CancellationToken.None);
		var page2 = await CSharpResolver.ResolvePageAsync(contributions.Skip(2).ToList(), "project:.", index, null, CancellationToken.None);
		var pageEdges = page1.Facts.Edges.Concat(page2.Facts.Edges).ToList();

		foreach (var edges in new IReadOnlyList<Edge>[] { workspace.Facts.Edges, pageEdges })
		{
			var got = CollectImportLinks(contributions, edges);
			await Assert.That(got.Count).IsEqualTo(expected.Count);
			foreach (var (key, targets) in expected)
			{
				await Assert.That(got.TryGetValue(key, out var actual)).IsTrue();
				await Assert.That(actual!).IsEquivalentTo(targets);
			}
		}

		await Assert.That(workspace.Diagnostics.Count).IsEqualTo(1);
	}

	[Test]
	public async Task Resolve_FollowsDirectAndTransitiveProjectReferencesOnly()
	{
		var contributions = ExtractFiles(CrossProjectFixture);
		var referenceMap = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
		{
			["project:app"] = ["project:mid", "project:lib"],
			["project:mid"] = ["project:lib"],
		};
		var fileView = CSharpReferences.CreateWorkspaceResolverFileView(referenceMap);
		var extractor = new CSharpExtractor();

		var workspace = extractor.ResolveWorkspace(contributions, fileView);
		var pageResult = await ResolveAllPagesAsync(extractor, contributions, fileView);

		string[] expected =
		[
			"csharp:calls Program.cs::App.Program.Run -> Lib.cs::Lib.Util.Stat",
			"csharp:calls Program.cs::App.Program.Run -> Lib.cs::Lib.Widget.Spin",
			"csharp:calls Program.cs::App.Program.Run -> Mid.cs::Mid.Gadget.Run",
			"csharp:imports_from Program.cs -> Lib.cs",
			"csharp:imports_from Program.cs -> Mid.cs",
			"csharp:imports_from Program.cs::W -> Lib.cs::Lib.Widget",
			"csharp:imports_from Program.cs::using Lib -> Lib.cs::Lib",
			"csharp:imports_from Program.cs::using Mid -> Mid.cs::Mid",
			"csharp:imports_from Program.cs::using static Lib.Util -> Lib.cs::Lib.Util",
			"references Program.cs::App.Program -> Lib.cs::Lib.Widget",
			"references Program.cs::App.Program.Run -> Mid.cs::Mid.Gadget",
		];
		var sortedExpected = ShortenPaths(expected);

		foreach (var resolution in new[] { workspace, pageResult })
		{
			var got = ShortenPaths(DescribeEdges(contributions, resolution.Facts.Edges), "app/", "mid/", "lib/", "other/");
			await Assert.That(got).IsEquivalentTo(sortedExpected);
		}
	}

	[Test]
	public async Task Resolve_DoesNotLinkProjectsWithoutReference()
	{
		var contributions = ExtractFiles(CrossProjectFixture);
		var extractor = new CSharpExtractor();

		var workspace = extractor.ResolveWorkspace(contributions);
		var pageResult = await ResolveAllPagesAsync(extractor, contributions, fileView: null);

		foreach (var resolution in new[] { workspace, pageResult })
		{
			foreach (var edge in DescribeEdges(contributions, resolution.Facts.Edges))
			{
				await Assert.That(edge.Contains("lib/", StringComparison.Ordinal)).IsFalse();
				await Assert.That(edge.Contains("mid/", StringComparison.Ordinal)).IsFalse();
				await Assert.That(edge.Contains("other/", StringComparison.Ordinal)).IsFalse();
			}
		}
	}

	[Test]
	public async Task Resolve_OwnDeclarationsWinAndDuplicateReferencedDeclarationsAreAmbiguous()
	{
		var contributions = ExtractFiles([
			new("project:app", "app/Caller.cs", "namespace Shared;\nclass Caller { Twin twin; Mine mine; }\n"),
			new("project:app", "app/Mine.cs", "namespace Shared;\nclass Mine {}\n"),
			new("project:one", "one/Twin.cs", "namespace Shared;\nclass Twin {}\nclass Mine {}\n"),
			new("project:two", "two/Twin.cs", "namespace Shared;\nclass Twin {}\n"),
		]);
		var fileView = CSharpReferences.CreateWorkspaceResolverFileView(
			new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
			{
				["project:app"] = ["project:one", "project:two"],
			});
		var extractor = new CSharpExtractor();

		var workspace = extractor.ResolveWorkspace(contributions, fileView);
		var pages = await ResolveAllPagesAsync(extractor, contributions, fileView);

		foreach (var resolution in new[] { workspace, pages })
		{
			var got = DescribeEdges(contributions, resolution.Facts.Edges);
			await Assert.That(got).IsEquivalentTo(["references app/Caller.cs::Shared.Caller -> app/Mine.cs::Shared.Mine"]);
			await Assert.That(resolution.Diagnostics.Count).IsEqualTo(1);
		}
	}

	[Test]
	public async Task Resolve_OwnTypeShadowsReferencedTypeForUnqualifiedCalls()
	{
		var contributions = ExtractFiles([
			new("project:app", "app/T.cs", "namespace N;\nclass T { void Run() { Helper(); } }\n"),
			new("project:lib", "lib/T.cs", "namespace N;\nclass T { void Helper() {} }\n"),
		]);
		var fileView = CSharpReferences.CreateWorkspaceResolverFileView(
			new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
			{
				["project:app"] = ["project:lib"],
			});
		var extractor = new CSharpExtractor();

		var workspace = extractor.ResolveWorkspace(contributions, fileView);
		var pages = await ResolveAllPagesAsync(extractor, contributions, fileView);

		await Assert.That(workspace.Facts.Edges.Count).IsEqualTo(0);
		await Assert.That(pages.Facts.Edges.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Resolve_LinksTypeRelationsWithinAndAcrossProjects()
	{
		var contributions = ExtractFiles([
			new("project:app", "app/Types.cs", """
				namespace App;
				interface IRoot {}
				interface IChild : IRoot {}
				class Base {}
				class Derived : Base, IChild {}
				class Plain : IRoot {}
				struct Value : IRoot {}
				record BaseRecord;
				record DerivedRecord : BaseRecord, IRoot;
				record struct ValueRecord : IRoot;
				class Wrong : Value {}
				struct WrongStruct : Base {}
				class External : System.Object, IDisposable {}
				class Twin : Pair {}
				class Pair {}

				"""),
			new("project:app", "app/Pair2.cs", "namespace App;\nclass Pair {}\n"),
			new("project:app", "app/Cross.cs", "namespace App;\nclass Cross : LibBase, ILib, Hidden {}\n"),
			new("project:lib", "lib/Lib.cs", "namespace App;\npublic class LibBase {}\npublic interface ILib {}\n"),
			new("project:other", "other/Other.cs", "namespace App;\npublic class Hidden {}\n"),
		]);

		var fileView = CSharpReferences.CreateWorkspaceResolverFileView(
			new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
			{
				["project:app"] = ["project:lib"],
			});
		var extractor = new CSharpExtractor();

		string[] expected =
		[
			"csharp:extends Cross.cs::App.Cross -> Lib.cs::App.LibBase",
			"csharp:extends Types.cs::App.Derived -> Types.cs::App.Base",
			"csharp:extends Types.cs::App.DerivedRecord -> Types.cs::App.BaseRecord",
			"csharp:extends Types.cs::App.IChild -> Types.cs::App.IRoot",
			"csharp:implements Cross.cs::App.Cross -> Lib.cs::App.ILib",
			"csharp:implements Types.cs::App.Derived -> Types.cs::App.IChild",
			"csharp:implements Types.cs::App.DerivedRecord -> Types.cs::App.IRoot",
			"csharp:implements Types.cs::App.Plain -> Types.cs::App.IRoot",
			"csharp:implements Types.cs::App.Value -> Types.cs::App.IRoot",
			"csharp:implements Types.cs::App.ValueRecord -> Types.cs::App.IRoot",
		];

		foreach (var resolution in new[]
		{
			extractor.ResolveWorkspace(contributions, fileView),
			await ResolveAllPagesAsync(extractor, contributions, fileView),
		})
		{
			var typeEdges = DescribeEdges(contributions, resolution.Facts.Edges)
				.Where(static line =>
					line.StartsWith("csharp:extends", StringComparison.Ordinal) ||
					line.StartsWith("csharp:implements", StringComparison.Ordinal) ||
					line.StartsWith("csharp:base_type", StringComparison.Ordinal));
			var got = ShortenPaths(typeEdges, "app/", "lib/", "other/");
			await Assert.That(got).IsEquivalentTo(expected);
		}
	}

	private static async ValueTask<ResolutionResult> ResolveAllPagesAsync(
		CSharpExtractor extractor,
		List<Contribution> all,
		ResolverFileView? fileView)
	{
		var index = new ContributionResolverIndex(all);
		var nodes = new List<Node>();
		var edges = new List<Edge>();
		var diagnostics = new List<Diagnostic>();

		foreach (var group in all.GroupBy(static c => c.ProjectId, StringComparer.Ordinal).OrderBy(static g => g.Key, StringComparer.Ordinal))
		{
			var page = await extractor.ResolvePageAsync(group.ToList(), group.Key, index, fileView, CancellationToken.None);
			nodes.AddRange(page.Facts.Nodes);
			edges.AddRange(page.Facts.Edges);
			diagnostics.AddRange(page.Diagnostics);
		}

		return new ResolutionResult(new Facts(nodes, edges), diagnostics);
	}

	private static Dictionary<string, string[]> CollectImportLinks(List<Contribution> contributions, IReadOnlyList<Edge> edges)
	{
		var nodesById = new Dictionary<string, Node>(StringComparer.Ordinal);
		foreach (var contribution in contributions)
		{
			foreach (var node in contribution.Facts.Nodes)
			{
				nodesById[node.Id] = node;
			}
		}

		var links = new Dictionary<string, List<string>>(StringComparer.Ordinal);
		foreach (var edge in edges)
		{
			if (edge.Relation != CSharpKinds.ImportsFromRelation)
			{
				continue;
			}
			var source = nodesById[edge.SourceId];
			if (source.Kind == "file")
			{
				continue;
			}
			var key = string.Create(CultureInfo.InvariantCulture, $"{source.Evidence.Span.Path}:{source.Evidence.Span.StartLine}");
			if (!links.TryGetValue(key, out var list))
			{
				list = [];
				links[key] = list;
			}
			list.Add(nodesById[edge.TargetId].QualifiedName);
		}

		var sorted = new Dictionary<string, string[]>(links.Count, StringComparer.Ordinal);
		foreach (var (key, list) in links)
		{
			list.Sort(StringComparer.Ordinal);
			sorted[key] = list.ToArray();
		}
		return sorted;
	}

	private sealed class ContributionResolverIndex(IReadOnlyList<Contribution> contributions) : IResolverIndex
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
			if (!request.Recursive)
			{
				throw new InvalidOperationException("C# resolution must read the whole project recursively.");
			}

			var targets = new List<ResolverTarget>();
			for (var i = 0; i < contributions.Count; i++)
			{
				var c = contributions[i];
				var inPackage = request.PackagePath == "." || c.SourcePath.StartsWith(request.PackagePath + "/", StringComparison.Ordinal);
				if (c.ProjectId == request.ProjectId &&
					inPackage &&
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

		private static ResolverTarget ToTarget(Contribution contribution) =>
			new(
				contribution.ProjectId,
				contribution.SourcePath,
				contribution.Metadata,
				contribution.Facts.Nodes,
				contribution.UnresolvedReferences,
				contribution.SymbolReferences,
				contribution.ExportedSurfaces,
				contribution.Diagnostics);
	}
}
