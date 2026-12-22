using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.JavaScript;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.JavaScript;

public sealed class JavaScriptResolverTests
{
	private static Contribution Extract(string path, string contents, string projectId = "project:fixture") =>
		JavaScriptExtractor.Extract(new SourceInput(projectId, path, Encoding.UTF8.GetBytes(contents), OmitCatalogUnits: true));

	private static bool HasEdge(IReadOnlyList<Edge> edges, string sourceId, string targetId, string relation) =>
		edges.Any(e => e.SourceId == sourceId && e.TargetId == targetId && e.Relation == relation);

	private static bool HasEdgeWithConfidence(
		IReadOnlyList<Edge> edges,
		string sourceId,
		string targetId,
		string relation,
		string confidence) =>
		edges.Any(e =>
			e.SourceId == sourceId &&
			e.TargetId == targetId &&
			e.Relation == relation &&
			e.Evidence.Confidence == confidence);

	private static string SurfaceId(Contribution contribution, string name) =>
		contribution.ExportedSurfaces.Single(s => s.Name == name).NodeId;

	[Test]
	public async Task ResolveWorkspace_ResolvesImportsReExportsBindingsAndDiagnostics()
	{
		var support = Extract(
			"src/support.js",
			"export const named = 1;\nconst internal = 2;\nexport { internal as renamed };\nexport default function fallback() {}");
		var barrel = Extract(
			"src/index.js",
			"export { named as aliasedNamed } from './support';\nexport * from './support';");
		var main = Extract(
			"src/main.js",
			"""
			import { aliasedNamed, renamed as localRenamed, missing } from './index';
			import fallback from './support';
			import * as supportNs from './support';
			import './missing-module';
			""");

		var extractor = new JavaScriptExtractor();
		var resolution = extractor.ResolveWorkspace([main, barrel, support]);
		var edges = resolution.Facts.Edges;

		var mainFileId = main.Facts.Nodes[1].Id;
		var barrelFileId = barrel.Facts.Nodes[1].Id;
		var supportFileId = support.Facts.Nodes[1].Id;
		var namedId = SurfaceId(support, "named");
		var renamedId = SurfaceId(support, "renamed");
		var defaultId = SurfaceId(support, "default");

		await Assert.That(HasEdge(edges, mainFileId, barrelFileId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, supportFileId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, namedId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, renamedId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, defaultId, JavaScriptKinds.ImportsFromRelation)).IsTrue();

		// export * excludes default export, includes named exports
		await Assert.That(HasEdge(edges, barrelFileId, supportFileId, JavaScriptKinds.ReExportsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, barrelFileId, namedId, JavaScriptKinds.ReExportsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, barrelFileId, renamedId, JavaScriptKinds.ReExportsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, barrelFileId, defaultId, JavaScriptKinds.ReExportsRelation)).IsFalse();

		await Assert.That(resolution.Diagnostics.Any(d => d.Message == "JavaScript export \"missing\" from \"./index\" is not indexed")).IsTrue();
		await Assert.That(resolution.Diagnostics.Any(d => d.Message == "JavaScript module \"./missing-module\" from \"src/main.js\" is not indexed")).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_ResolvesCrossFileExtendsAndCalls()
	{
		var baseContrib = Extract("src/base.js", "export class Base {}");
		var helperContrib = Extract(
			"src/helper.js",
			"export function helper() {}\nexport const callable = () => {};\nexport default function primary() {}");
		var consumerContrib = Extract(
			"src/consumer.js",
			"""
			import { Base } from './base';
			import primary, { helper, callable } from './helper';
			export class Child extends Base {
			  run() { callable(); }
			}
			export function entry() { helper(); primary(); callable(); }
			""");

		var resolution = JavaScriptResolver.ResolveWorkspace([consumerContrib, baseContrib, helperContrib]);
		var edges = resolution.Facts.Edges;

		var baseId = baseContrib.Facts.Nodes.Single(n => n.Label == "Base").Id;
		var childId = consumerContrib.Facts.Nodes.Single(n => n.Label == "Child").Id;
		var runMethodId = consumerContrib.Facts.Nodes.Single(n => n.Label == "run").Id;
		var entryFnId = consumerContrib.Facts.Nodes.Single(n => n.Label == "entry").Id;
		var helperFnId = helperContrib.Facts.Nodes.Single(n => n.Label == "helper").Id;
		var callableId = helperContrib.Facts.Nodes.Single(n => n.Label == "callable").Id;
		var primaryId = helperContrib.Facts.Nodes.Single(n => n.Label == "primary").Id;

		await Assert.That(HasEdge(edges, childId, baseId, JavaScriptKinds.ExtendsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, runMethodId, callableId, JavaScriptKinds.CallsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, entryFnId, helperFnId, JavaScriptKinds.CallsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, entryFnId, primaryId, JavaScriptKinds.CallsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, entryFnId, callableId, JavaScriptKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_MarksBoundedDynamicRequireCandidatesAmbiguous()
	{
		var first = Extract("src/first.js", "export const first = 1;");
		var second = Extract("src/second.js", "export const second = 2;");
		var main = Extract("src/main.cjs", "const support = require(enabled ? './first' : './second');");

		var resolution = JavaScriptResolver.ResolveWorkspace([main, first, second]);
		var mainFileId = main.Facts.Nodes[1].Id;

		await Assert.That(HasEdgeWithConfidence(resolution.Facts.Edges, mainFileId, first.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation, Confidence.Ambiguous)).IsTrue();
		await Assert.That(HasEdgeWithConfidence(resolution.Facts.Edges, mainFileId, second.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation, Confidence.Ambiguous)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_WithFileView_UsesPackageExportsAndSubpaths()
	{
		var cjsEntry = Extract("node_modules/example-package/cjs.js", "module.exports = { helper: 1 };");
		var esmEntry = Extract("node_modules/example-package/esm.js", "export const helper = 1;");
		var subEntry = Extract("node_modules/legacy-package/sub.js", "export const sub = 2;");
		var mainCjs = Extract("src/main.cjs", "const support = require('example-package');");
		var mainMjs = Extract("src/main.mjs", "import { helper } from 'example-package';\nimport { sub } from 'legacy-package/sub';");

		var view = ResolverFileView.Create(".", new Dictionary<string, byte[]>(StringComparer.Ordinal)
		{
			["node_modules/example-package/package.json"] = Encoding.UTF8.GetBytes("""{"exports":{"require":"./cjs.js","import":"./esm.js","default":"./fallback.js"}}"""),
			["node_modules/legacy-package/package.json"] = Encoding.UTF8.GetBytes("""{"main":"./main.js"}"""),
		});

		var resolution = JavaScriptResolver.ResolveWorkspace([mainCjs, mainMjs, cjsEntry, esmEntry, subEntry], view);
		var edges = resolution.Facts.Edges;

		await Assert.That(HasEdge(edges, mainCjs.Facts.Nodes[1].Id, cjsEntry.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainMjs.Facts.Nodes[1].Id, esmEntry.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainMjs.Facts.Nodes[1].Id, subEntry.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_ResolvesCrossPageImportCallReExportsCommonJsAndWorkspacePackages()
	{
		// 1. Cross-page import + call with caching check (TargetReads == 2)
		var helper = Extract("src/helper.js", "export function helper() {}");
		var caller = Extract("src/caller.js", "import { helper } from './helper'; export function main() { helper(); }");

		var callIndex = new InMemoryResolverIndex();
		callIndex.Add(helper);

		var callRes = await JavaScriptResolver.ResolvePageAsync([caller], "project:fixture", callIndex, null, CancellationToken.None);
		await Assert.That(callIndex.TargetReads).IsEqualTo(2);
		await Assert.That(HasEdge(callRes.Facts.Edges, caller.Facts.Nodes[1].Id, helper.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(callRes.Facts.Edges, caller.Facts.Nodes[2].Id, helper.Facts.Nodes[2].Id, JavaScriptKinds.CallsRelation)).IsTrue();

		// 2. Re-export chain import & call + CommonJS require + missing export diagnostic
		var support = Extract("src/support.js", "export function left() {} export function right() {}");
		var barrel = Extract("src/index.js", "export { left as first } from './support'; export { right as second } from './support';");
		var cjsSupport = Extract("src/cjs-support.js", "module.exports = { helper: 1 };");
		var main = Extract(
			"src/main.js",
			"""
			import { first, second, missing } from './index';
			const cjs = require('./cjs-support');
			export function main() { first(); second(); }
			""");

		var reexportIndex = new InMemoryResolverIndex();
		reexportIndex.Add(support);
		reexportIndex.Add(barrel);
		reexportIndex.Add(cjsSupport);

		var extractor = new JavaScriptExtractor();
		var reexportRes = await extractor.ResolvePageAsync([main], "project:fixture", reexportIndex, null, CancellationToken.None);
		var mainFileId = main.Facts.Nodes[1].Id;
		var mainFnId = main.Facts.Nodes.Single(n => n.Label == "main").Id;

		foreach (var surface in support.ExportedSurfaces)
		{
			await Assert.That(HasEdge(reexportRes.Facts.Edges, mainFileId, surface.NodeId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
			await Assert.That(HasEdge(reexportRes.Facts.Edges, mainFnId, surface.NodeId, JavaScriptKinds.CallsRelation)).IsTrue();
		}
		await Assert.That(HasEdge(reexportRes.Facts.Edges, mainFileId, cjsSupport.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(reexportRes.Diagnostics.Any(d => d.Message == "JavaScript export \"missing\" from \"./index\" is not indexed")).IsTrue();

		// 3. Workspace package import (@scope/core -> packages/core/src/index.js)
		var pkgEntry = Extract("packages/core/src/index.js", "export const helper = 1;", "project:packages/core");
		var pkgConsumer = Extract("src/pkg-main.js", "import { helper } from '@scope/core';");

		var pkgIndex = new InMemoryResolverIndex();
		pkgIndex.AddPackageTarget("packages/core/src", pkgEntry);

		var pkgRes = await JavaScriptResolver.ResolvePageAsync([pkgConsumer], "project:fixture", pkgIndex, null, CancellationToken.None);
		await Assert.That(HasEdge(pkgRes.Facts.Edges, pkgConsumer.Facts.Nodes[1].Id, pkgEntry.Facts.Nodes[1].Id, JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(pkgRes.Facts.Edges, pkgConsumer.Facts.Nodes[1].Id, pkgEntry.ExportedSurfaces[0].NodeId, JavaScriptKinds.ImportsFromRelation)).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_RejectsMissingProjectOrIndex_AndHandlesCyclicReExports()
	{
		var index = new InMemoryResolverIndex();
		await Assert.ThrowsAsync<ArgumentException>(async () =>
			await JavaScriptResolver.ResolvePageAsync([], string.Empty, index, null, CancellationToken.None));
		await Assert.ThrowsAsync<ArgumentException>(async () =>
			await JavaScriptResolver.ResolvePageAsync([], "project:fixture", null!, null, CancellationToken.None));

		var a = Extract("src/a.js", "export const aVal = 1;\nexport * from './b';");
		var b = Extract("src/b.js", "export const bVal = 2;\nexport * from './a';");
		var main = Extract("src/main.js", "import { aVal, bVal } from './a';");

		var cycleIndex = new InMemoryResolverIndex();
		cycleIndex.Add(a);
		cycleIndex.Add(b);

		var pageRes = await JavaScriptResolver.ResolvePageAsync([main], "project:fixture", cycleIndex, null, CancellationToken.None);
		var mainFileId = main.Facts.Nodes[1].Id;
		await Assert.That(HasEdge(pageRes.Facts.Edges, mainFileId, SurfaceId(a, "aVal"), JavaScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(pageRes.Facts.Edges, mainFileId, SurfaceId(b, "bVal"), JavaScriptKinds.ImportsFromRelation)).IsTrue();
	}

	private sealed class InMemoryResolverIndex : IResolverIndex
	{
		private readonly Dictionary<(string ProjectId, string SourcePath), ResolverTarget> _targets = [];
		private readonly Dictionary<(string ProjectId, string PackagePath), List<ResolverTarget>> _packages = [];

		public int TargetReads { get; private set; }

		public void Add(Contribution contribution)
		{
			_targets[(contribution.ProjectId, contribution.SourcePath)] = ToTarget(contribution);
		}

		public void AddPackageTarget(string packagePath, Contribution contribution)
		{
			var key = (contribution.ProjectId, packagePath);
			if (!_packages.TryGetValue(key, out var list))
			{
				list = new List<ResolverTarget>();
				_packages[key] = list;
			}
			list.Add(ToTarget(contribution));
		}

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken)
		{
			TargetReads++;
			if (_targets.TryGetValue((request.ProjectId, request.SourcePath), out var target))
			{
				return ValueTask.FromResult<(ResolverTarget?, bool)>((target, true));
			}
			return ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));
		}

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken)
		{
			if (_packages.TryGetValue((request.ProjectId, request.PackagePath), out var list))
			{
				return ValueTask.FromResult<IReadOnlyList<ResolverTarget>>(list);
			}
			return ValueTask.FromResult<IReadOnlyList<ResolverTarget>>([]);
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
