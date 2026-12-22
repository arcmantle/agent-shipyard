using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Extraction.TypeScript;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.TypeScript;

public sealed class TypeScriptExtractorTests
{
	private static SourceInput Source(string path, string contents, bool omitCatalogUnits = false) =>
		new("project:fixture", path, Encoding.UTF8.GetBytes(contents), omitCatalogUnits);

	[Test]
	public async Task NativeAbiSizes_MatchManagedStructLayouts()
	{
		TreeSitterNative.GetAbiSizes(out var nativeNodeSize, out var nativeCursorSize);
		await Assert.That((int)nativeNodeSize).IsEqualTo(Unsafe.SizeOf<TSNode>());
		await Assert.That((int)nativeCursorSize).IsEqualTo(Unsafe.SizeOf<TSTreeCursor>());
	}

	[Test]
	public async Task MetadataAndVocabulary_MatchTypeScriptContract()
	{
		var extractor = new TypeScriptExtractor();

		await Assert.That(extractor.Metadata.Name).IsEqualTo("typescript");
		await Assert.That(extractor.Metadata.Version).IsEqualTo("v0");
		await Assert.That(extractor.Metadata.Extensions.Count).IsEqualTo(4);
		await Assert.That(extractor.Metadata.Extensions).Contains(".ts");
		await Assert.That(extractor.Metadata.Extensions).Contains(".tsx");
		await Assert.That(extractor.Metadata.Extensions).Contains(".mts");
		await Assert.That(extractor.Metadata.Extensions).Contains(".cts");

		var evidence = new FactEvidence(
			new Span("src/contracts.ts", 1, 1, 1, 1),
			"sha256:fixture",
			"typescript@v0",
			"static",
			Confidence.Extracted);

		var validFacts = new Facts(
			[
				new Node("file:contracts", "file", "src/contracts.ts", "src/contracts.ts", evidence),
				new Node("ts:iface", TypeScriptKinds.InterfaceNodeKind, "Service", "src/contracts.ts::Service", evidence),
				new Node("ts:alias", TypeScriptKinds.TypeAliasNodeKind, "Id", "src/contracts.ts::Id", evidence),
				new Node("ts:var", TypeScriptKinds.VariableNodeKind, "count", "src/contracts.ts::count", evidence),
			],
			[
				new Edge("file:contracts", "ts:iface", "defines", evidence),
				new Edge("ts:iface", "ts:alias", "references", evidence),
				new Edge("ts:alias", "ts:var", "defines", evidence),
			]);
		extractor.Vocabulary.Validate(validFacts);

		var invalidFacts = new Facts(
			[new Node("js:cls", "javascript:class", "Foo", "src/contracts.ts::Foo", evidence)],
			[]);
		var error = Assert.Throws<GraphValidationException>(() => extractor.Vocabulary.Validate(invalidFacts));
		await Assert.That(error!.Code).IsEqualTo(ValidationCode.UnknownNodeKind);
	}

	[Test]
	public async Task Extract_FunctionFacts_MatchGoEvidenceAndSha256Exactly()
	{
		var contribution = TypeScriptExtractor.Extract(
			Source("src/greet.ts", "function greet(name: string) { return name; }"));

		var facts = contribution.Facts;
		await Assert.That(facts.Nodes.Count).IsEqualTo(3);
		await Assert.That(facts.Edges.Count).IsEqualTo(2);

		var expectedSpan = new Span("src/greet.ts", 1, 1, 1, 46);
		var expectedFileId = NodeId.Create("file", expectedSpan);
		var expectedFnId = NodeId.Create(TypeScriptKinds.FunctionNodeKind, expectedSpan);
		var expectedEvidence = new FactEvidence(
			expectedSpan,
			"sha256:d8e716f2e2e3f20e7b273f9cd02f8fe514958562ae436530fa75778eeaf01a2a",
			"typescript@v0",
			"static",
			Confidence.Extracted);

		await Assert.That(facts.Nodes[0]).IsEqualTo(new Node("project:fixture", "project", "project:fixture", "project:fixture", expectedEvidence));
		await Assert.That(facts.Nodes[1]).IsEqualTo(new Node(expectedFileId, "file", "src/greet.ts", "src/greet.ts", expectedEvidence));
		await Assert.That(facts.Nodes[2]).IsEqualTo(new Node(expectedFnId, TypeScriptKinds.FunctionNodeKind, "greet", "src/greet.ts::greet", expectedEvidence));

		await Assert.That(facts.Edges[0]).IsEqualTo(new Edge("project:fixture", expectedFileId, "contains", expectedEvidence));
		await Assert.That(facts.Edges[1]).IsEqualTo(new Edge(expectedFileId, expectedFnId, "defines", expectedEvidence));
	}

	[Test]
	public async Task Extract_ClassMethodVariableInterfaceTypeAliasAndLocalReferences()
	{
		var service = TypeScriptExtractor.Extract(Source(
			"src/service.ts",
			"class Service {\n  run() { return helper(); }\n}\nfunction helper() { return value; }\nconst value = 1;\n"));

		await Assert.That(service.Facts.Nodes.Count).IsEqualTo(6);
		var byLabel = service.Facts.Nodes.ToDictionary(static n => n.Label, StringComparer.Ordinal);
		await Assert.That(byLabel["Service"].Kind).IsEqualTo(TypeScriptKinds.ClassNodeKind);
		await Assert.That(byLabel["Service"].QualifiedName).IsEqualTo("src/service.ts::Service");
		await Assert.That(byLabel["run"].Kind).IsEqualTo(TypeScriptKinds.MethodNodeKind);
		await Assert.That(byLabel["run"].QualifiedName).IsEqualTo("src/service.ts::Service.run");
		await Assert.That(byLabel["helper"].Kind).IsEqualTo(TypeScriptKinds.FunctionNodeKind);
		await Assert.That(byLabel["value"].Kind).IsEqualTo(TypeScriptKinds.VariableNodeKind);

		await Assert.That(service.Facts.Edges.Any(e => e.SourceId == byLabel["Service"].Id && e.TargetId == byLabel["run"].Id && e.Relation == "defines")).IsTrue();
		await Assert.That(service.Facts.Edges.Any(e => e.SourceId == byLabel["run"].Id && e.TargetId == byLabel["helper"].Id && e.Relation == "references")).IsTrue();
		await Assert.That(service.Facts.Edges.Any(e => e.SourceId == byLabel["helper"].Id && e.TargetId == byLabel["value"].Id && e.Relation == "references")).IsTrue();
		await Assert.That(service.SymbolReferences.Any(r => r.SourceId == byLabel["run"].Id && r.Target == "helper" && r.Relation == TypeScriptKinds.CallsRelation)).IsTrue();

		var contracts = TypeScriptExtractor.Extract(Source(
			"src/contracts.ts",
			"interface Service {}\ntype ServiceAlias = Service;\n"));
		await Assert.That(contracts.Facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(contracts.Facts.Edges.Count).IsEqualTo(4);
		await Assert.That(contracts.Facts.Nodes[2].Kind).IsEqualTo(TypeScriptKinds.InterfaceNodeKind);
		await Assert.That(contracts.Facts.Nodes[3].Kind).IsEqualTo(TypeScriptKinds.TypeAliasNodeKind);
		await Assert.That(contracts.Facts.Edges[3].SourceId).IsEqualTo(contracts.Facts.Nodes[3].Id);
		await Assert.That(contracts.Facts.Edges[3].TargetId).IsEqualTo(contracts.Facts.Nodes[2].Id);
		await Assert.That(contracts.Facts.Edges[3].Relation).IsEqualTo("references");
	}

	[Test]
	public async Task Extract_NestedFunction_DefinesUnderOuterFunction()
	{
		var contribution = TypeScriptExtractor.Extract(Source(
			"src/nested.ts",
			"function outer() {\n  function inner() { return 1; }\n}\n"));

		await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(contribution.Facts.Edges.Count).IsEqualTo(3);

		var outer = contribution.Facts.Nodes[2];
		var inner = contribution.Facts.Nodes[3];
		await Assert.That(inner.QualifiedName).IsEqualTo("src/nested.ts::outer.inner");
		await Assert.That(contribution.Facts.Edges[2].SourceId).IsEqualTo(outer.Id);
		await Assert.That(contribution.Facts.Edges[2].TargetId).IsEqualTo(inner.Id);
		await Assert.That(contribution.Facts.Edges[2].Relation).IsEqualTo("defines");
	}

	[Test]
	public async Task Extract_UsesTsxGrammarAndWorkerReuseAcrossFiles()
	{
		var extractor = new TypeScriptExtractor();
		using var worker = extractor.CreateWorker();

		var sources = new[]
		{
			Source("src/service.ts", "export function service() { return 1; }"),
			Source("src/component.tsx", "export const component = <section />;"),
			Source("src/second.ts", "export function second() { return 2; }"),
		};

		foreach (var source in sources)
		{
			var baseline = TypeScriptExtractor.Extract(source);
			var actual = worker.Extract(source);

			await Assert.That(actual.Facts.Nodes.Count).IsEqualTo(baseline.Facts.Nodes.Count);
			await Assert.That(actual.Facts.Edges.Count).IsEqualTo(baseline.Facts.Edges.Count);
			await Assert.That(actual.Facts.Nodes[2].Id).IsEqualTo(baseline.Facts.Nodes[2].Id);
			await Assert.That(actual.Facts.Nodes[2].Kind).IsEqualTo(baseline.Facts.Nodes[2].Kind);
		}
	}

	[Test]
	public async Task Extract_ModuleReferences_HandlesImportsReExportsRequireAndDynamicImports()
	{
		var contribution = TypeScriptExtractor.Extract(Source(
			"src/main.ts",
			"""
			import { a, b as localB } from './named';
			import def from './default';
			import * as ns from './namespace';
			import './side-effect';
			import { escaped } from './escaped\x2ets';
			export { x, y as renamedY } from './reexport';
			export * from './star';
			const dyn = import(flag ? './first' : './second');
			const cjs = require('./cjs');
			const unbounded = import(dynamicName);
			export let baseUrl = (import.meta.env.BASE_URL || '').replace(/\/+$/, '');
			"""));

		var refs = contribution.UnresolvedReferences;
		await Assert.That(refs.Count).IsEqualTo(10);

		var named = refs.Single(r => r.Target == "./named");
		await Assert.That(named.Kind).IsEqualTo(ModuleReferenceKind.Import);
		await Assert.That(named.Bindings.Count).IsEqualTo(2);
		await Assert.That(named.Bindings[0]).IsEqualTo(new ModuleBinding("a", string.Empty, string.Empty));
		await Assert.That(named.Bindings[1]).IsEqualTo(new ModuleBinding("b", string.Empty, "localB"));

		var defRef = refs.Single(r => r.Target == "./default");
		await Assert.That(defRef.Bindings.Single()).IsEqualTo(new ModuleBinding("default", string.Empty, "def"));

		var nsRef = refs.Single(r => r.Target == "./namespace");
		await Assert.That(nsRef.Bindings.Single()).IsEqualTo(new ModuleBinding("*", string.Empty, string.Empty));

		var sideEffect = refs.Single(r => r.Target == "./side-effect");
		await Assert.That(sideEffect.Kind).IsEqualTo(ModuleReferenceKind.Import);
		await Assert.That(sideEffect.Bindings.Count).IsEqualTo(0);

		await Assert.That(refs.Any(r => r.Target == "./escaped.ts")).IsTrue();

		var reexport = refs.Single(r => r.Target == "./reexport");
		await Assert.That(reexport.Kind).IsEqualTo(ModuleReferenceKind.ReExport);
		await Assert.That(reexport.Bindings[0]).IsEqualTo(new ModuleBinding("x", "x", string.Empty));
		await Assert.That(reexport.Bindings[1]).IsEqualTo(new ModuleBinding("y", "renamedY", string.Empty));

		var star = refs.Single(r => r.Target == "./star");
		await Assert.That(star.Kind).IsEqualTo(ModuleReferenceKind.ReExport);
		await Assert.That(star.Bindings.Single()).IsEqualTo(new ModuleBinding("*", "*", string.Empty));

		await Assert.That(refs.Single(r => r.Target == "./first").Ambiguous).IsTrue();
		await Assert.That(refs.Single(r => r.Target == "./second").Ambiguous).IsTrue();

		var cjs = refs.Single(r => r.Target == "./cjs");
		await Assert.That(cjs.Kind).IsEqualTo(ModuleReferenceKind.Require);

		await Assert.That(contribution.Diagnostics.Count).IsEqualTo(1);
		await Assert.That(contribution.Diagnostics[0].Message).Contains("is unbounded");
	}

	[Test]
	public async Task Extract_SyntaxRecoveryAndParseErrors()
	{
		var typeQuery = TypeScriptExtractor.Extract(Source(
			"src/spec.ts",
			"const actual = await importOriginal<typeof import('./convert-url.ts')>();"));
		await Assert.That(typeQuery.Facts.Nodes.Count).IsEqualTo(3);

		var typeOnlyStar = TypeScriptExtractor.Extract(Source(
			"src/reexport.ts",
			"export type * from './support.ts';"));
		await Assert.That(typeOnlyStar.UnresolvedReferences.Count).IsEqualTo(1);
		await Assert.That(typeOnlyStar.UnresolvedReferences[0].Target).IsEqualTo("./support.ts");

		var error = Assert.Throws<InvalidOperationException>(() =>
			TypeScriptExtractor.Extract(Source("src/broken.ts", "const value = ;")));
		await Assert.That(error!.Message).Contains("parse TypeScript source \"src/broken.ts\" at 1:13-1:14: ERROR");
	}

	[Test]
	public async Task Extract_ExportedSurfacesAndCatalogUnits()
	{
		var code = """
			export function firstName() { return 1; }
			export default function second() { return 2; }
			// Greets a user.
			function third() { return 3; }
			export { third as renamed };
			export class Container {
			  /* Runs a task. */
			  runTask() { return 4; }
			}
			""";

		var withCatalog = TypeScriptExtractor.Extract(Source("src/support.ts", code, omitCatalogUnits: false));
		var byLabel = withCatalog.Facts.Nodes.ToDictionary(static n => n.Label, StringComparer.Ordinal);
		var surfaces = withCatalog.ExportedSurfaces.ToDictionary(static s => s.Name, static s => s.NodeId, StringComparer.Ordinal);

		await Assert.That(surfaces.Count).IsEqualTo(5);
		await Assert.That(surfaces["firstName"]).IsEqualTo(byLabel["firstName"].Id);
		await Assert.That(surfaces["default"]).IsEqualTo(byLabel["second"].Id);
		await Assert.That(surfaces["renamed"]).IsEqualTo(byLabel["third"].Id);
		await Assert.That(surfaces["Container"]).IsEqualTo(byLabel["Container"].Id);
		await Assert.That(surfaces["runTask"]).IsEqualTo(byLabel["runTask"].Id);

		await Assert.That(withCatalog.CatalogUnitsOmitted).IsFalse();
		await Assert.That(withCatalog.CatalogUnits.Count).IsEqualTo(5);

		var firstUnit = withCatalog.CatalogUnits.Single(u => u.Name == "firstName");
		await Assert.That(firstUnit.IdentifierTokens).Contains("first");
		await Assert.That(firstUnit.IdentifierTokens).Contains("name");

		var thirdUnit = withCatalog.CatalogUnits.Single(u => u.Name == "third");
		await Assert.That(thirdUnit.Comments).Contains("Greets a user.");

		var methodUnit = withCatalog.CatalogUnits.Single(u => u.Name == "runTask");
		await Assert.That(methodUnit.Owner).IsEqualTo("Container");
		await Assert.That(methodUnit.Comments).Contains("Runs a task.");

		var withoutCatalog = TypeScriptExtractor.Extract(Source("src/support.ts", code, omitCatalogUnits: true));
		await Assert.That(withoutCatalog.CatalogUnitsOmitted).IsTrue();
		await Assert.That(withoutCatalog.CatalogUnits.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Extract_RepeatedParseAndDisposeCycles_CompleteCleanlyWithoutLeaks()
	{
		const int iterations = 500;
		using var worker = new TypeScriptExtractionWorker();
		var sourceBytes = Encoding.UTF8.GetBytes("export function ping(x: number): number { return x + 1; }\n");

		for (var i = 0; i < iterations; i++)
		{
			var path = string.Create(CultureInfo.InvariantCulture, $"src/iter-{i}.ts");
			var contribution = worker.Extract(new SourceInput("project:stress", path, sourceBytes, OmitCatalogUnits: true));
			await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(3);
		}

		// Also exercise repeated parser creation and disposal.
		for (var i = 0; i < 64; i++)
		{
			using var ephemeral = new TypeScriptExtractionWorker();
			var contribution = ephemeral.Extract(new SourceInput("project:stress", "src/ephemeral.ts", sourceBytes, OmitCatalogUnits: true));
			await Assert.That(contribution.Facts.Edges.Count).IsEqualTo(2);
		}
	}
}
