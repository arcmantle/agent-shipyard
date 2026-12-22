using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.JavaScript;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.JavaScript;

public sealed class JavaScriptExtractorTests
{
	private static SourceInput Source(string path, string contents, bool omitCatalogUnits = false) =>
		new("project:fixture", path, Encoding.UTF8.GetBytes(contents), omitCatalogUnits);

	[Test]
	public async Task MetadataAndVocabulary_MatchJavaScriptContract()
	{
		var extractor = new JavaScriptExtractor();

		await Assert.That(extractor.Metadata.Name).IsEqualTo("javascript");
		await Assert.That(extractor.Metadata.Version).IsEqualTo("v0");
		await Assert.That(extractor.Metadata.Extensions.Count).IsEqualTo(4);
		await Assert.That(extractor.Metadata.Extensions).Contains(".js");
		await Assert.That(extractor.Metadata.Extensions).Contains(".jsx");
		await Assert.That(extractor.Metadata.Extensions).Contains(".mjs");
		await Assert.That(extractor.Metadata.Extensions).Contains(".cjs");

		var evidence = new FactEvidence(
			new Span("src/service.js", 1, 1, 1, 1),
			"sha256:fixture",
			"javascript@v0",
			"static",
			Confidence.Extracted);

		var validFacts = new Facts(
			[
				new Node("file:service", "file", "src/service.js", "src/service.js", evidence),
				new Node("js:cls", JavaScriptKinds.ClassNodeKind, "Service", "src/service.js::Service", evidence),
				new Node("js:fn", JavaScriptKinds.FunctionNodeKind, "helper", "src/service.js::helper", evidence),
				new Node("js:method", JavaScriptKinds.MethodNodeKind, "run", "src/service.js::Service.run", evidence),
				new Node("js:var", JavaScriptKinds.VariableNodeKind, "count", "src/service.js::count", evidence),
			],
			[
				new Edge("file:service", "js:cls", "defines", evidence),
				new Edge("js:cls", "js:method", "defines", evidence),
				new Edge("js:method", "js:fn", "references", evidence),
				new Edge("js:fn", "js:var", "references", evidence),
			]);
		extractor.Vocabulary.Validate(validFacts);

		var invalidFacts = new Facts(
			[new Node("ts:iface", "typescript:interface", "Service", "src/service.js::Service", evidence)],
			[]);
		var error = Assert.Throws<GraphValidationException>(() => extractor.Vocabulary.Validate(invalidFacts));
		await Assert.That(error!.Code).IsEqualTo(ValidationCode.UnknownNodeKind);
	}

	[Test]
	public async Task Extract_FunctionFacts_MatchGoEvidenceAndSha256Exactly()
	{
		var contribution = JavaScriptExtractor.Extract(
			Source("src/greet.js", "function greet(name) { return name; }"));

		var facts = contribution.Facts;
		await Assert.That(facts.Nodes.Count).IsEqualTo(3);
		await Assert.That(facts.Edges.Count).IsEqualTo(2);

		var expectedSpan = new Span("src/greet.js", 1, 1, 1, 38);
		var expectedFileId = NodeId.Create("file", expectedSpan);
		var expectedFnId = NodeId.Create(JavaScriptKinds.FunctionNodeKind, expectedSpan);
		var expectedEvidence = new FactEvidence(
			expectedSpan,
			"sha256:1d9565353f219b24174214dfd3ebaaffd7fdf6dfcfc0424423451540e76acf85",
			"javascript@v0",
			"static",
			Confidence.Extracted);

		await Assert.That(facts.Nodes[0]).IsEqualTo(new Node("project:fixture", "project", "project:fixture", "project:fixture", expectedEvidence));
		await Assert.That(facts.Nodes[1]).IsEqualTo(new Node(expectedFileId, "file", "src/greet.js", "src/greet.js", expectedEvidence));
		await Assert.That(facts.Nodes[2]).IsEqualTo(new Node(expectedFnId, JavaScriptKinds.FunctionNodeKind, "greet", "src/greet.js::greet", expectedEvidence));

		await Assert.That(facts.Edges[0]).IsEqualTo(new Edge("project:fixture", expectedFileId, "contains", expectedEvidence));
		await Assert.That(facts.Edges[1]).IsEqualTo(new Edge(expectedFileId, expectedFnId, "defines", expectedEvidence));
	}

	[Test]
	public async Task Extract_LocalReferences_ProduceIdentifierEvidence()
	{
		var contribution = JavaScriptExtractor.Extract(Source(
			"src/greet.js",
			"function greet(name) { return helper(name); }\nfunction helper(name) { return name; }\n"));

		var facts = contribution.Facts;
		await Assert.That(facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(facts.Edges.Count).IsEqualTo(4);

		var file = facts.Nodes[1];
		var greet = facts.Nodes[2];
		var helper = facts.Nodes[3];

		await Assert.That(file.Evidence.Span).IsNotEqualTo(greet.Evidence.Span);
		await Assert.That(greet.Evidence.Span.StartLine).IsEqualTo(1);
		await Assert.That(helper.Evidence.Span.StartLine).IsEqualTo(2);

		var reference = facts.Edges[3];
		await Assert.That(reference.SourceId).IsEqualTo(greet.Id);
		await Assert.That(reference.TargetId).IsEqualTo(helper.Id);
		await Assert.That(reference.Relation).IsEqualTo("references");
		await Assert.That(reference.Evidence.Span).IsEqualTo(new Span("src/greet.js", 1, 31, 1, 37));
	}

	[Test]
	public async Task Extract_FocusedLocalFactFixture_MatchesExactSpansAndEdges()
	{
		const string fixture = "class Service {\n  run() {\n    return helper;\n  }\n}\nconst helper = 1;";
		var contribution = JavaScriptExtractor.Extract(Source("src/service.js", fixture));

		var fileSpan = new Span("src/service.js", 1, 1, 6, 18);
		var classSpan = new Span("src/service.js", 1, 1, 5, 2);
		var methodSpan = new Span("src/service.js", 2, 3, 4, 4);
		var variableSpan = new Span("src/service.js", 6, 7, 6, 17);
		var referenceSpan = new Span("src/service.js", 3, 12, 3, 18);

		var facts = contribution.Facts;
		await Assert.That(facts.Nodes.Count).IsEqualTo(5);
		await Assert.That(facts.Edges.Count).IsEqualTo(5);
		await Assert.That(contribution.Diagnostics.Count).IsEqualTo(0);

		var fileId = NodeId.Create("file", fileSpan);
		var classId = NodeId.Create(JavaScriptKinds.ClassNodeKind, classSpan);
		var methodId = NodeId.Create(JavaScriptKinds.MethodNodeKind, methodSpan);
		var variableId = NodeId.Create(JavaScriptKinds.VariableNodeKind, variableSpan);

		await Assert.That(facts.Nodes[1].Id).IsEqualTo(fileId);
		await Assert.That(facts.Nodes[2].Id).IsEqualTo(classId);
		await Assert.That(facts.Nodes[2].QualifiedName).IsEqualTo("src/service.js::Service");
		await Assert.That(facts.Nodes[3].Id).IsEqualTo(methodId);
		await Assert.That(facts.Nodes[3].QualifiedName).IsEqualTo("src/service.js::Service.run");
		await Assert.That(facts.Nodes[4].Id).IsEqualTo(variableId);
		await Assert.That(facts.Nodes[4].QualifiedName).IsEqualTo("src/service.js::helper");

		await Assert.That(facts.Edges[0].SourceId).IsEqualTo("project:fixture");
		await Assert.That(facts.Edges[0].TargetId).IsEqualTo(fileId);
		await Assert.That(facts.Edges[0].Relation).IsEqualTo("contains");
		await Assert.That(facts.Edges[1].SourceId).IsEqualTo(fileId);
		await Assert.That(facts.Edges[1].TargetId).IsEqualTo(classId);
		await Assert.That(facts.Edges[1].Relation).IsEqualTo("defines");
		await Assert.That(facts.Edges[2].SourceId).IsEqualTo(classId);
		await Assert.That(facts.Edges[2].TargetId).IsEqualTo(methodId);
		await Assert.That(facts.Edges[2].Relation).IsEqualTo("defines");
		await Assert.That(facts.Edges[3].SourceId).IsEqualTo(fileId);
		await Assert.That(facts.Edges[3].TargetId).IsEqualTo(variableId);
		await Assert.That(facts.Edges[3].Relation).IsEqualTo("defines");
		await Assert.That(facts.Edges[4].SourceId).IsEqualTo(methodId);
		await Assert.That(facts.Edges[4].TargetId).IsEqualTo(variableId);
		await Assert.That(facts.Edges[4].Relation).IsEqualTo("references");
		await Assert.That(facts.Edges[4].Evidence.Span).IsEqualTo(referenceSpan);
	}

	[Test]
	public async Task Extract_NestedFunctionAndArrowFunction_ProducesExpectedDeclarations()
	{
		var contribution = JavaScriptExtractor.Extract(Source(
			"src/nested.js",
			"function outer() {\n  function inner() { return 1; }\n  const arrow = () => inner();\n}\n"));

		await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(5);
		var byLabel = contribution.Facts.Nodes.ToDictionary(static n => n.Label, StringComparer.Ordinal);
		await Assert.That(byLabel["outer"].Kind).IsEqualTo(JavaScriptKinds.FunctionNodeKind);
		await Assert.That(byLabel["inner"].Kind).IsEqualTo(JavaScriptKinds.FunctionNodeKind);
		await Assert.That(byLabel["inner"].QualifiedName).IsEqualTo("src/nested.js::outer.inner");
		await Assert.That(byLabel["arrow"].Kind).IsEqualTo(JavaScriptKinds.VariableNodeKind);
		await Assert.That(byLabel["arrow"].QualifiedName).IsEqualTo("src/nested.js::outer.arrow");
		await Assert.That(contribution.Facts.Edges.Any(e => e.SourceId == byLabel["arrow"].Id && e.TargetId == byLabel["inner"].Id && e.Relation == "references")).IsTrue();
	}

	[Test]
	public async Task Extract_JsxWithKeywordAttributes_RecoversAndPreservesFacts()
	{
		using var worker = new JavaScriptExtractionWorker();
		var cases = new[]
		{
			("src/page.jsx", "export function Page() { return <VIEW break default class=\"page\" />; }"),
			("src/page.js", "export function Page() { return 1; }"),
			("src/page.JSX", "export function Page() { return <VIEW break default class=\"page\" />; }"),
		};

		foreach (var (path, contents) in cases)
		{
			var contribution = worker.Extract(Source(path, contents));
			await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(3);
			await Assert.That(contribution.Facts.Nodes[2].Kind).IsEqualTo(JavaScriptKinds.FunctionNodeKind);
			await Assert.That(contribution.Facts.Nodes[2].Label).IsEqualTo("Page");
		}

		const string baseCode = "import { helper } from './helper';\nexport class Page { render() { return helper(); } }\nexport const page = <Page />;\n";
		var jsContrib = worker.Extract(Source("src/page.js", baseCode));
		var jsxContrib = worker.Extract(Source("src/page.jsx", baseCode.Replace("<Page />", "<Page break />", StringComparison.Ordinal)));

		await Assert.That(jsxContrib.Facts.Nodes.Count).IsEqualTo(jsContrib.Facts.Nodes.Count);
		await Assert.That(jsxContrib.Facts.Edges.Count).IsEqualTo(jsContrib.Facts.Edges.Count);
		for (var i = 0; i < jsContrib.Facts.Nodes.Count; i++)
		{
			await Assert.That(jsxContrib.Facts.Nodes[i].Kind).IsEqualTo(jsContrib.Facts.Nodes[i].Kind);
			if (jsContrib.Facts.Nodes[i].Kind != "file")
			{
				await Assert.That(jsxContrib.Facts.Nodes[i].Label).IsEqualTo(jsContrib.Facts.Nodes[i].Label);
			}
		}
		await Assert.That(jsxContrib.UnresolvedReferences.Count).IsEqualTo(1);
		await Assert.That(jsxContrib.SymbolReferences.Count).IsEqualTo(1);
		await Assert.That(jsxContrib.ExportedSurfaces.Count).IsEqualTo(3);
	}

	[Test]
	public async Task Extract_RejectsInvalidJsxSnapshotAndTypeScriptOnlySyntax()
	{
		var snapshotError = Assert.Throws<InvalidOperationException>(() =>
			JavaScriptExtractor.Extract(Source(
				"src/__snapshots__/example.jsx",
				"<DOCUMENT>\n  <VIEW break />\n  <Table transformer={[object Object]} />\n</DOCUMENT>\n")));
		await Assert.That(snapshotError!.Message).Contains("parse JavaScript source \"src/__snapshots__/example.jsx\" at 3:");

		var tsSnippets = new[]
		{
			"const value: string = 'text';",
			"const value = text as string;",
			"const page = <Page<string> />;",
			"interface Page { name: string; }",
			"abstract class Page {}",
		};

		foreach (var snippet in tsSnippets)
		{
			Assert.Throws<InvalidOperationException>(() =>
				JavaScriptExtractor.Extract(Source("src/page.jsx", snippet + "\nconst pageWithBreak = <Page break />;")));
		}
	}

	[Test]
	public async Task Extract_ModuleReferences_HandlesImportsReExportsRequireDynamicAndDiagnostics()
	{
		var contribution = JavaScriptExtractor.Extract(Source(
			"src/main.mjs",
			"""
			import { a, b as localB } from './named';
			import def from './default';
			import * as ns from './namespace';
			import './side-effect';
			import { escaped } from './escaped\x2ejs';
			export { x, y as renamedY } from './reexport';
			export * from './star';
			export * as starNs from './star-ns';
			const dynStatic = import('./support');
			const dynTernary = require(enabled ? './first' : './second');
			const dynConcat = require('./prefix-' + (flag ? 'a' : 'b'));
			const cjs = require('example-package');
			const unbounded = require(moduleName);
			"""));

		var refs = contribution.UnresolvedReferences;
		await Assert.That(refs.Count).IsEqualTo(14);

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

		await Assert.That(refs.Any(r => r.Target == "./escaped.js")).IsTrue();

		var reexport = refs.Single(r => r.Target == "./reexport");
		await Assert.That(reexport.Kind).IsEqualTo(ModuleReferenceKind.ReExport);
		await Assert.That(reexport.Bindings[0]).IsEqualTo(new ModuleBinding("x", "x", string.Empty));
		await Assert.That(reexport.Bindings[1]).IsEqualTo(new ModuleBinding("y", "renamedY", string.Empty));

		var star = refs.Single(r => r.Target == "./star");
		await Assert.That(star.Kind).IsEqualTo(ModuleReferenceKind.ReExport);
		await Assert.That(star.Bindings.Single()).IsEqualTo(new ModuleBinding("*", "*", string.Empty));

		var starNs = refs.Single(r => r.Target == "./star-ns");
		await Assert.That(starNs.Kind).IsEqualTo(ModuleReferenceKind.ReExport);
		await Assert.That(starNs.Bindings.Single()).IsEqualTo(new ModuleBinding("*", "starNs", string.Empty));

		var dynStatic = refs.Single(r => r.Target == "./support");
		await Assert.That(dynStatic.Kind).IsEqualTo(ModuleReferenceKind.Import);
		await Assert.That(dynStatic.Ambiguous).IsFalse();

		await Assert.That(refs.Single(r => r.Target == "./first").Ambiguous).IsTrue();
		await Assert.That(refs.Single(r => r.Target == "./second").Ambiguous).IsTrue();
		await Assert.That(refs.Single(r => r.Target == "./prefix-a").Ambiguous).IsTrue();
		await Assert.That(refs.Single(r => r.Target == "./prefix-b").Ambiguous).IsTrue();

		var cjs = refs.Single(r => r.Target == "example-package");
		await Assert.That(cjs.Kind).IsEqualTo(ModuleReferenceKind.Require);
		await Assert.That(cjs.Ambiguous).IsFalse();

		await Assert.That(contribution.Diagnostics.Count).IsEqualTo(1);
		await Assert.That(contribution.Diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Warning);
		await Assert.That(contribution.Diagnostics[0].Message).Contains("is unbounded");
	}

	[Test]
	public async Task Extract_ReportsCandidateLimitParseErrorsCommonJsAndInvalidSourceInputs()
	{
		var tooMany = JavaScriptExtractor.Extract(Source(
			"src/many.cjs",
			"const m = require((a?'a':'b')+(b?'c':'d')+(c?'e':'f')+(d?'g':'h')+(e?'i':'j')+(f?'k':'l')+(g?'m':'n'));"));
		await Assert.That(tooMany.UnresolvedReferences.Count).IsEqualTo(0);
		await Assert.That(tooMany.Diagnostics.Count).IsEqualTo(1);
		await Assert.That(tooMany.Diagnostics[0].Message).Contains("exceeds the limit of 100 candidates");

		var cjs = JavaScriptExtractor.Extract(Source(
			"src/cjs.cjs",
			"function run() { return 1; }\nexports.run = run;\nmodule.exports.other = () => 2;\n"));
		await Assert.That(cjs.Facts.Nodes.Count).IsEqualTo(3);
		await Assert.That(cjs.Diagnostics.Count).IsEqualTo(0);

		var parseError = Assert.Throws<InvalidOperationException>(() =>
			JavaScriptExtractor.Extract(Source("src/broken.js", "const value = ;")));
		await Assert.That(parseError!.Message).Contains("parse JavaScript source \"src/broken.js\" at 1:13-1:14: ERROR");

		Assert.Throws<ArgumentException>(() =>
			JavaScriptExtractor.Extract(new SourceInput(string.Empty, "src/a.js", Encoding.UTF8.GetBytes("const x = 1;"))));
		Assert.Throws<ArgumentException>(() =>
			JavaScriptExtractor.Extract(new SourceInput("project:fixture", string.Empty, Encoding.UTF8.GetBytes("const x = 1;"))));
	}

	[Test]
	public async Task Extract_DoesNotTreatStringsInExportedDeclarationAsModuleReferences()
	{
		var snippets = new[]
		{
			"""export class Component { render() { return ["content"].join(""); } }""",
			"""export function render() { return "content"; }""",
			"""export const content = "content";""",
			"""export default class Component { render() { return "content"; } }""",
		};

		foreach (var snippet in snippets)
		{
			var contribution = JavaScriptExtractor.Extract(Source("src/component.js", snippet));
			await Assert.That(contribution.UnresolvedReferences.Count).IsEqualTo(0);
		}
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

		var withCatalog = JavaScriptExtractor.Extract(Source("src/support.js", code, omitCatalogUnits: false));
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

		var withoutCatalog = JavaScriptExtractor.Extract(Source("src/support.js", code, omitCatalogUnits: true));
		await Assert.That(withoutCatalog.CatalogUnitsOmitted).IsTrue();
		await Assert.That(withoutCatalog.CatalogUnits.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Worker_DisposeIsolationConcurrencyAndRepeatedCycles()
	{
		var closedWorker = new JavaScriptExtractionWorker();
		using var activeWorker = new JavaScriptExtractionWorker();
		closedWorker.Dispose();

		var source = Source("src/greet.js", "export function greet(name) { return name; }");
		Assert.Throws<ObjectDisposedException>(() => closedWorker.Extract(source));
		var activeResult = activeWorker.Extract(source);
		await Assert.That(activeResult.Facts.Nodes.Count).IsEqualTo(3);

		// Concurrent extraction across independent workers
		using var workerA = new JavaScriptExtractionWorker();
		using var workerB = new JavaScriptExtractionWorker();
		var taskA = Task.Run(() => workerA.Extract(Source("src/greet-a.js", "export function greet(name) { return name; }")));
		var taskB = Task.Run(() => workerB.Extract(Source("src/greet-b.js", "export function greet(name) { return name; }")));
		var results = await Task.WhenAll(taskA, taskB);
		await Assert.That(results[0].Facts.Nodes.Count).IsEqualTo(3);
		await Assert.That(results[1].Facts.Nodes.Count).IsEqualTo(3);

		// Repeated parse/dispose stress loop
		var sourceBytes = Encoding.UTF8.GetBytes("export function ping(x) { return x + 1; }\n");
		for (var i = 0; i < 200; i++)
		{
			var path = string.Create(CultureInfo.InvariantCulture, $"src/iter-{i}.js");
			var contrib = activeWorker.Extract(new SourceInput("project:stress", path, sourceBytes, OmitCatalogUnits: true));
			await Assert.That(contrib.Facts.Nodes.Count).IsEqualTo(3);
		}
	}
}
