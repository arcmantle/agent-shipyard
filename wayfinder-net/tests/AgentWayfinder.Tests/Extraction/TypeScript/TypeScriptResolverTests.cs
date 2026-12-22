using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.TypeScript;

public sealed class TypeScriptResolverTests
{
	private static Contribution Extract(string path, string contents, string projectId = "project:fixture") =>
		TypeScriptExtractor.Extract(new SourceInput(projectId, path, Encoding.UTF8.GetBytes(contents), OmitCatalogUnits: true));

	private static bool HasEdge(IReadOnlyList<Edge> edges, string sourceId, string targetId, string relation) =>
		edges.Any(e => e.SourceId == sourceId && e.TargetId == targetId && e.Relation == relation);

	[Test]
	public async Task ResolveWorkspace_ResolvesImportsReExportsInheritanceAndCalls()
	{
		var baseContrib = Extract("src/base.ts", "export class Base<T> {}\nexport interface Writer {}\nexport type Arg = { id: string };");
		var helperContrib = Extract("src/helper.ts", "export function helper() { return 1; }\nexport const callable = () => 2;\nexport default function fallback() { return 3; }");
		var barrelContrib = Extract("src/barrel.ts", "export { helper as renamedHelper } from './helper';\nexport * from './helper';");
		var mainContrib = Extract(
			"src/main.ts",
			"""
			import { Base, Writer, Arg } from './base';
			import { renamedHelper, callable } from './barrel';
			import primary from './helper';
			import './side';
			const cjs = require('./helper');
			export class Impl extends Base<Arg> implements Writer {
			  run() { return callable(); }
			}
			export function entry() { return renamedHelper() + primary(); }
			""");
		var sideContrib = Extract("src/side.ts", "export const loaded = true;");

		var extractor = new TypeScriptExtractor();
		var resolution = extractor.ResolveWorkspace([mainContrib, barrelContrib, helperContrib, baseContrib, sideContrib]);
		var edges = resolution.Facts.Edges;

		var mainFileId = mainContrib.Facts.Nodes[1].Id;
		var sideFileId = sideContrib.Facts.Nodes[1].Id;
		var barrelFileId = barrelContrib.Facts.Nodes[1].Id;
		var helperFileId = helperContrib.Facts.Nodes[1].Id;

		var baseClassId = baseContrib.Facts.Nodes.Single(n => n.Label == "Base").Id;
		var writerId = baseContrib.Facts.Nodes.Single(n => n.Label == "Writer").Id;
		var argId = baseContrib.Facts.Nodes.Single(n => n.Label == "Arg").Id;
		var helperFnId = helperContrib.Facts.Nodes.Single(n => n.Label == "helper").Id;
		var callableId = helperContrib.Facts.Nodes.Single(n => n.Label == "callable").Id;
		var fallbackId = helperContrib.Facts.Nodes.Single(n => n.Label == "fallback").Id;
		var implId = mainContrib.Facts.Nodes.Single(n => n.Label == "Impl").Id;
		var runMethodId = mainContrib.Facts.Nodes.Single(n => n.Label == "run").Id;
		var entryFnId = mainContrib.Facts.Nodes.Single(n => n.Label == "entry").Id;

		await Assert.That(HasEdge(edges, mainFileId, sideFileId, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, barrelFileId, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, helperFnId, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, fallbackId, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(edges, mainFileId, helperFileId, TypeScriptKinds.ImportsFromRelation)).IsTrue();

		// export * excludes default export, includes named exports
		await Assert.That(HasEdge(edges, barrelFileId, helperFnId, TypeScriptKinds.ReExportsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, barrelFileId, fallbackId, TypeScriptKinds.ReExportsRelation)).IsFalse();

		// extends / implements (and ignores generic type argument Arg)
		await Assert.That(HasEdge(edges, implId, baseClassId, TypeScriptKinds.ExtendsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, implId, argId, TypeScriptKinds.ExtendsRelation)).IsFalse();
		await Assert.That(HasEdge(edges, implId, writerId, TypeScriptKinds.ImplementsRelation)).IsTrue();

		// cross-file calls (re-exported named, default, and callable variable)
		await Assert.That(HasEdge(edges, entryFnId, helperFnId, TypeScriptKinds.CallsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, entryFnId, fallbackId, TypeScriptKinds.CallsRelation)).IsTrue();
		await Assert.That(HasEdge(edges, runMethodId, callableId, TypeScriptKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task ResolveWorkspace_WithFileView_ResolvesTsConfigAliasesAndPackageExports()
	{
		var support = Extract("src/lib/support.ts", "export const helper = 1;");
		var pkgEsm = Extract("node_modules/example-pkg/esm.ts", "export const pkgVal = 2;");
		var main = Extract(
			"src/main.ts",
			"import { helper } from '@app/lib/support';\nimport { pkgVal } from 'example-pkg';\n");

		var view = ResolverFileView.Create(".", new Dictionary<string, byte[]>(StringComparer.Ordinal)
		{
			["tsconfig.json"] = Encoding.UTF8.GetBytes("""{"compilerOptions":{"baseUrl":".","moduleResolution":"classic","paths":{"@app/*":["src/*"]}}}"""),
			["node_modules/example-pkg/package.json"] = Encoding.UTF8.GetBytes("""{"exports":{"import":"./esm.ts","default":"./fallback.ts"}}"""),
		});

		var resolution = TypeScriptResolver.ResolveWorkspace([main, support, pkgEsm], view);
		var mainFileId = main.Facts.Nodes[1].Id;

		await Assert.That(HasEdge(resolution.Facts.Edges, mainFileId, support.Facts.Nodes[1].Id, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts.Edges, mainFileId, pkgEsm.Facts.Nodes[1].Id, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(resolution.Diagnostics.Any(d => d.Message == "TypeScript moduleResolution \"classic\" in \"tsconfig.json\" is unsupported")).IsTrue();
	}

	[Test]
	public async Task ResolvePageAsync_CachesLookupsAndResolvesCrossPageCallsAndWorkspacePackages()
	{
		var helper = Extract("src/helper.ts", "export function helper() { return 1; }");
		var main = Extract("src/main.ts", "import { helper } from './helper';\nexport function main() { helper(); helper(); }");

		var index = new InMemoryResolverIndex();
		index.Add(helper);

		var resolution = await TypeScriptResolver.ResolvePageAsync([main], "project:fixture", index, null, CancellationToken.None);

		await Assert.That(index.TargetReads).IsEqualTo(2);
		await Assert.That(HasEdge(resolution.Facts.Edges, main.Facts.Nodes[1].Id, helper.Facts.Nodes[1].Id, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts.Edges, main.Facts.Nodes[1].Id, helper.Facts.Nodes[2].Id, TypeScriptKinds.ImportsFromRelation)).IsTrue();
		await Assert.That(HasEdge(resolution.Facts.Edges, main.Facts.Nodes[2].Id, helper.Facts.Nodes[2].Id, TypeScriptKinds.CallsRelation)).IsTrue();

		// Workspace package re-export chain across projects
		var contract = Extract("packages/core/src/features/driver.ts", "export interface StorageDriver {}", "project:packages/core");
		var entry = Extract("packages/core/src/index.ts", "export * from './features/driver.js';", "project:packages/core");
		var impl = Extract("packages/api-pg/src/pg-store.ts", "import { StorageDriver } from '@agent-issues/core';\nexport class PgStore implements StorageDriver {}", "project:packages/api-pg");

		var monoIndex = new InMemoryResolverIndex();
		monoIndex.Add(contract);
		monoIndex.Add(entry);
		monoIndex.AddPackageTarget("packages/core/src", entry);

		var monoRes = await TypeScriptResolver.ResolvePageAsync([impl], "project:packages/api-pg", monoIndex, null, CancellationToken.None);
		await Assert.That(HasEdge(
			monoRes.Facts.Edges,
			impl.ExportedSurfaces[0].NodeId,
			contract.ExportedSurfaces[0].NodeId,
			TypeScriptKinds.ImplementsRelation)).IsTrue();
	}

	[Test]
	public async Task ExactScaleCorpus_N10_MatchesGoNodeAndEdgeCountsExactly()
	{
		const int sourceFiles = 10;
		const int functionsPerFile = 98;
		const int additionalFunctions = sourceFiles - 1;
		const int uncalledFunctions = sourceFiles - 4;
		var width = (sourceFiles - 1).ToString(CultureInfo.InvariantCulture).Length;

		var contributions = new List<Contribution>(sourceFiles);
		using var worker = new TypeScriptExtractionWorker();

		for (var sourceIndex = 0; sourceIndex < sourceFiles; sourceIndex++)
		{
			var path = string.Create(CultureInfo.InvariantCulture, $"src/module-{sourceIndex.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0')}.ts");
			var contents = BuildExactScaleModule(sourceIndex, sourceFiles, functionsPerFile, additionalFunctions, uncalledFunctions, width);
			contributions.Add(worker.Extract(new SourceInput("project:.", path, Encoding.UTF8.GetBytes(contents), OmitCatalogUnits: true)));
		}

		// 1. Verify ResolveWorkspace
		var workspaceResolution = TypeScriptResolver.ResolveWorkspace(contributions);
		var (workspaceNodeCount, workspaceEdgeCount, workspaceCountsByRelation) = MergeFacts(contributions, [workspaceResolution]);

		await Assert.That(workspaceNodeCount).IsEqualTo(sourceFiles * 100);
		await Assert.That(workspaceEdgeCount).IsEqualTo(sourceFiles * 200);
		await Assert.That(workspaceCountsByRelation["contains"]).IsEqualTo(10);
		await Assert.That(workspaceCountsByRelation["defines"]).IsEqualTo(989);
		await Assert.That(workspaceCountsByRelation["references"]).IsEqualTo(973);
		await Assert.That(workspaceCountsByRelation[TypeScriptKinds.ImportsFromRelation]).IsEqualTo(19);
		await Assert.That(workspaceCountsByRelation[TypeScriptKinds.CallsRelation]).IsEqualTo(9);

		// 2. Verify ResolvePageAsync across multiple pages (page size = 4)
		var index = new InMemoryResolverIndex();
		for (var i = 0; i < contributions.Count; i++)
		{
			index.Add(contributions[i]);
		}

		var pageResolutions = new List<ResolutionResult>();
		for (var offset = 0; offset < contributions.Count; offset += 4)
		{
			var page = contributions.GetRange(offset, Math.Min(4, contributions.Count - offset));
			pageResolutions.Add(await TypeScriptResolver.ResolvePageAsync(page, "project:.", index, null, CancellationToken.None));
		}

		var (pagedNodeCount, pagedEdgeCount, pagedCountsByRelation) = MergeFacts(contributions, pageResolutions);
		await Assert.That(pagedNodeCount).IsEqualTo(sourceFiles * 100);
		await Assert.That(pagedEdgeCount).IsEqualTo(sourceFiles * 200);
		await Assert.That(pagedCountsByRelation["contains"]).IsEqualTo(10);
		await Assert.That(pagedCountsByRelation["defines"]).IsEqualTo(989);
		await Assert.That(pagedCountsByRelation["references"]).IsEqualTo(973);
		await Assert.That(pagedCountsByRelation[TypeScriptKinds.ImportsFromRelation]).IsEqualTo(19);
		await Assert.That(pagedCountsByRelation[TypeScriptKinds.CallsRelation]).IsEqualTo(9);
	}

	private static string BuildExactScaleModule(
		int sourceIndex,
		int sourceFiles,
		int functionsPerFile,
		int additionalFunctions,
		int uncalledFunctions,
		int width)
	{
		static string ModuleName(int idx, int w) =>
			"module-" + idx.ToString(CultureInfo.InvariantCulture).PadLeft(w, '0');

		static string FunctionName(int sIdx, int fIdx, int w) =>
			string.Create(
				CultureInfo.InvariantCulture,
				$"function_{sIdx.ToString(CultureInfo.InvariantCulture).PadLeft(w, '0')}_{fIdx:D3}");

		static int DistributedCount(int total, int buckets, int bucket) =>
			(total / buckets) + (bucket < (total % buckets) ? 1 : 0);

		var builder = new StringBuilder();
		if (sourceIndex + 1 < sourceFiles)
		{
			builder.Append("import { ")
				.Append(FunctionName(sourceIndex + 1, 0, width))
				.Append(" } from './")
				.Append(ModuleName(sourceIndex + 1, width))
				.Append("';\n");
		}
		if (sourceIndex == 0 && sourceFiles >= 3)
		{
			builder.Append("import './")
				.Append(ModuleName(2, width))
				.Append("';\n");
		}

		var fnCount = functionsPerFile + DistributedCount(additionalFunctions, sourceFiles, sourceIndex);
		var uncalled = DistributedCount(uncalledFunctions, sourceFiles, sourceIndex);
		for (var fnIndex = 0; fnIndex < fnCount; fnIndex++)
		{
			var name = FunctionName(sourceIndex, fnIndex, width);
			var call = "0";
			if (fnIndex >= fnCount - uncalled)
			{
				call = "0";
			}
			else if (fnIndex > 0)
			{
				call = FunctionName(sourceIndex, fnIndex - 1, width) + "()";
			}
			else if (sourceIndex + 1 < sourceFiles)
			{
				call = FunctionName(sourceIndex + 1, 0, width) + "()";
			}

			builder.Append("export function ")
				.Append(name)
				.Append("(): number { return ")
				.Append(call)
				.Append("; }\n");
		}

		return builder.ToString();
	}

	private static (int NodeCount, int EdgeCount, Dictionary<string, int> EdgesByRelation) MergeFacts(
		IReadOnlyList<Contribution> contributions,
		IReadOnlyList<ResolutionResult> resolutions)
	{
		var uniqueNodes = new HashSet<string>(StringComparer.Ordinal);
		var totalEdges = 0;
		var byRelation = new Dictionary<string, int>(StringComparer.Ordinal);

		foreach (var contribution in contributions)
		{
			foreach (var node in contribution.Facts.Nodes)
			{
				uniqueNodes.Add(node.Id);
			}
			foreach (var edge in contribution.Facts.Edges)
			{
				totalEdges++;
				byRelation[edge.Relation] = byRelation.GetValueOrDefault(edge.Relation) + 1;
			}
		}

		foreach (var resolution in resolutions)
		{
			foreach (var node in resolution.Facts.Nodes)
			{
				uniqueNodes.Add(node.Id);
			}
			foreach (var edge in resolution.Facts.Edges)
			{
				totalEdges++;
				byRelation[edge.Relation] = byRelation.GetValueOrDefault(edge.Relation) + 1;
			}
		}

		return (uniqueNodes.Count, totalEdges, byRelation);
	}

	private sealed class InMemoryResolverIndex : IResolverIndex
	{
		private readonly Dictionary<(string ProjectId, string SourcePath), ResolverTarget> _targets = [];
		private readonly Dictionary<(string ProjectId, string PackagePath), List<ResolverTarget>> _packages = [];

		public int TargetReads { get; private set; }

		public void Add(Contribution contribution)
		{
			var target = ToTarget(contribution);
			_targets[(contribution.ProjectId, contribution.SourcePath)] = target;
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
