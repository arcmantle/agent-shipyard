using System.Globalization;
using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.Go;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.Go;

public sealed class GoExtractorTests
{
	private static SourceInput Source(string path, string contents, bool omitCatalogUnits = false) =>
		new("project:fixture", path, Encoding.UTF8.GetBytes(contents), omitCatalogUnits);

	private static string FindNodeId(Facts facts, string kind, string label) =>
		facts.Nodes.Single(n => n.Kind == kind && n.Label == label).Id;

	private static string FindNodeIdBySpan(Facts facts, string kind, string label, Span span) =>
		facts.Nodes.Single(n => n.Kind == kind && n.Label == label && n.Evidence.Span == span).Id;

	private static bool HasEdge(Facts facts, string sourceId, string targetId, string relation) =>
		facts.Edges.Any(e => e.SourceId == sourceId && e.TargetId == targetId && e.Relation == relation);

	[Test]
	public async Task Language_ParsesValidGoSource()
	{
		int hasError;
		using (var parser = new TreeSitterParser())
		{
			parser.SetLanguage(TreeSitterLanguage.Go());
			using var tree = parser.ParseUtf8("package fixture\n\nfunc main() {}\n"u8);
			var root = tree.RootNode;
			hasError = TreeSitterNative.NodeHasError(in root);
		}

		await Assert.That(hasError).IsEqualTo(0);
	}

	[Test]
	public async Task MetadataAndVocabulary_MatchGoContract()
	{
		var extractor = new GoExtractor();

		await Assert.That(extractor.Metadata.Name).IsEqualTo("go");
		await Assert.That(extractor.Metadata.Version).IsEqualTo("v0");
		await Assert.That(extractor.Metadata.Extensions.Count).IsEqualTo(1);
		await Assert.That(extractor.Metadata.Extensions[0]).IsEqualTo(".go");

		var evidence = new FactEvidence(
			new Span("src/main.go", 1, 1, 1, 1),
			"sha256:fixture",
			"go@v0",
			"static",
			Confidence.Extracted);

		var validFacts = new Facts(
			[
				new Node("file:main", "file", "src/main.go", "src/main.go", evidence),
				new Node("go:pkg", GoKinds.PackageNodeKind, "main", "src/main.go::main", evidence),
				new Node("go:struct", GoKinds.StructNodeKind, "Worker", "src/main.go::main.Worker", evidence),
				new Node("go:iface", GoKinds.InterfaceNodeKind, "Runner", "src/main.go::main.Runner", evidence),
				new Node("go:alias", GoKinds.TypeAliasNodeKind, "Label", "src/main.go::main.Label", evidence),
				new Node("go:type", GoKinds.TypeNodeKind, "Id", "src/main.go::main.Id", evidence),
				new Node("go:const", GoKinds.ConstantNodeKind, "Limit", "src/main.go::main.Limit", evidence),
				new Node("go:fn", GoKinds.FunctionNodeKind, "Run", "src/main.go::main.Run", evidence),
				new Node("go:method", GoKinds.MethodNodeKind, "Execute", "src/main.go::main.Worker.Execute", evidence),
				new Node("go:var", GoKinds.VariableNodeKind, "state", "src/main.go::main.state", evidence),
			],
			[
				new Edge("file:main", "go:pkg", "defines", evidence),
				new Edge("go:pkg", "go:fn", "defines", evidence),
				new Edge("go:fn", "go:method", GoKinds.CallsRelation, evidence),
			]);
		extractor.Vocabulary.Validate(validFacts);

		var invalidFacts = new Facts(
			[new Node("ts:cls", "typescript:class", "Foo", "src/main.go::Foo", evidence)],
			[]);
		var error = Assert.Throws<GraphValidationException>(() => extractor.Vocabulary.Validate(invalidFacts));
		await Assert.That(error!.Code).IsEqualTo(ValidationCode.UnknownNodeKind);
	}

	[Test]
	public async Task Extract_ReportsPositionedParseError()
	{
		var errorNodeEx = Assert.Throws<InvalidOperationException>(() =>
			GoExtractor.Extract(Source("src/broken.go", "package fixture\n\nfunc broken( {\n")));
		await Assert.That(errorNodeEx!.Message).Contains("parse Go source \"src/broken.go\" at 3:1-3:15: ERROR");

		var missingNodeEx = Assert.Throws<InvalidOperationException>(() =>
			GoExtractor.Extract(Source("src/broken.go", "package fixture\n\nfunc broken(\n")));
		await Assert.That(missingNodeEx!.Message).Contains("parse Go source \"src/broken.go\" at 3:13-3:13: missing )");
	}

	[Test]
	public async Task Worker_ExtractsSequentialSourcesWithoutChangingContribution()
	{
		var extractor = new GoExtractor();
		using var worker = extractor.CreateWorker();

		var sources = new[]
		{
			Source("src/first.go", "package fixture\n\nfunc First() {}\n"),
			Source("src/second.go", "package fixture\n\nfunc Second() {}\n"),
		};

		foreach (var source in sources)
		{
			var expected = GoExtractor.Extract(source);
			var actual = worker.Extract(source);

			await Assert.That(actual.ProjectId).IsEqualTo(expected.ProjectId);
			await Assert.That(actual.SourcePath).IsEqualTo(expected.SourcePath);
			await Assert.That(actual.Facts.Nodes.SequenceEqual(expected.Facts.Nodes)).IsTrue();
			await Assert.That(actual.Facts.Edges.SequenceEqual(expected.Facts.Edges)).IsTrue();
			await Assert.That(actual.ExportedSurfaces.SequenceEqual(expected.ExportedSurfaces)).IsTrue();
		}
	}

	[Test]
	public async Task Workers_ExtractConcurrentlyWithoutSharingParsers()
	{
		const int workerCount = 4;
		var tasks = new Task[workerCount];
		for (var i = 0; i < workerCount; i++)
		{
			var index = i;
			tasks[i] = Task.Run(() =>
			{
				using var worker = new GoExtractionWorker();
				var contribution = worker.Extract(Source(
					string.Create(CultureInfo.InvariantCulture, $"src/worker-{index}.go"),
					"package fixture\n\nfunc Worker() {}\n"));
				if (contribution.Facts.Nodes.Count != 4)
				{
					throw new InvalidOperationException($"unexpected node count {contribution.Facts.Nodes.Count}");
				}
			});
		}

		await Task.WhenAll(tasks);
	}

	[Test]
	public async Task DisposedWorker_ThrowsObjectDisposedException()
	{
		var worker = new GoExtractionWorker();
		worker.Dispose();

		var error = Assert.Throws<ObjectDisposedException>(() =>
			worker.Extract(Source("src/closed.go", "package fixture\n")));
		await Assert.That(error).IsNotNull();
	}

	[Test]
	public async Task Extract_ProducesPackageAndFunctionFacts()
	{
		var contribution = GoExtractor.Extract(Source("src/greet.go", "package fixture\n\nfunc Greet() {}\n"));

		var facts = contribution.Facts;
		await Assert.That(facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(facts.Edges.Count).IsEqualTo(3);

		var fileSpan = new Span("src/greet.go", 1, 1, 4, 1);
		var packageSpan = new Span("src/greet.go", 1, 1, 1, 16);
		var functionSpan = new Span("src/greet.go", 3, 1, 3, 16);
		var wantFileId = NodeId.Create("file", fileSpan);
		var wantPackageId = NodeId.Create(GoKinds.PackageNodeKind, packageSpan);
		var wantFunctionId = NodeId.Create(GoKinds.FunctionNodeKind, functionSpan);

		await Assert.That(facts.Nodes[0].Id).IsEqualTo("project:fixture");
		await Assert.That(facts.Nodes[0].Kind).IsEqualTo("project");
		await Assert.That(facts.Nodes[0].Label).IsEqualTo("project:fixture");
		await Assert.That(facts.Nodes[0].QualifiedName).IsEqualTo("project:fixture");

		await Assert.That(facts.Nodes[1].Id).IsEqualTo(wantFileId);
		await Assert.That(facts.Nodes[1].Kind).IsEqualTo("file");
		await Assert.That(facts.Nodes[1].Label).IsEqualTo("src/greet.go");
		await Assert.That(facts.Nodes[1].QualifiedName).IsEqualTo("src/greet.go");

		await Assert.That(facts.Nodes[2].Id).IsEqualTo(wantPackageId);
		await Assert.That(facts.Nodes[2].Kind).IsEqualTo(GoKinds.PackageNodeKind);
		await Assert.That(facts.Nodes[2].Label).IsEqualTo("fixture");
		await Assert.That(facts.Nodes[2].QualifiedName).IsEqualTo("src/greet.go::fixture");

		await Assert.That(facts.Nodes[3].Id).IsEqualTo(wantFunctionId);
		await Assert.That(facts.Nodes[3].Kind).IsEqualTo(GoKinds.FunctionNodeKind);
		await Assert.That(facts.Nodes[3].Label).IsEqualTo("Greet");
		await Assert.That(facts.Nodes[3].QualifiedName).IsEqualTo("src/greet.go::fixture.Greet");

		await Assert.That(facts.Edges[0].SourceId).IsEqualTo("project:fixture");
		await Assert.That(facts.Edges[0].TargetId).IsEqualTo(wantFileId);
		await Assert.That(facts.Edges[0].Relation).IsEqualTo("contains");

		await Assert.That(facts.Edges[1].SourceId).IsEqualTo(wantFileId);
		await Assert.That(facts.Edges[1].TargetId).IsEqualTo(wantPackageId);
		await Assert.That(facts.Edges[1].Relation).IsEqualTo("defines");

		await Assert.That(facts.Edges[2].SourceId).IsEqualTo(wantPackageId);
		await Assert.That(facts.Edges[2].TargetId).IsEqualTo(wantFunctionId);
		await Assert.That(facts.Edges[2].Relation).IsEqualTo("defines");
	}

	[Test]
	public async Task Extract_ProducesTypeAndMethodFacts()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/service.go",
			"package fixture\n\ntype Service struct{}\n\nfunc (Service) Run() {}\n"));

		var facts = contribution.Facts;
		var packageId = FindNodeId(facts, GoKinds.PackageNodeKind, "fixture");
		var typeId = FindNodeId(facts, GoKinds.StructNodeKind, "Service");
		var methodId = FindNodeId(facts, GoKinds.MethodNodeKind, "Run");

		await Assert.That(HasEdge(facts, packageId, typeId, "defines")).IsTrue();
		await Assert.That(HasEdge(facts, packageId, methodId, "defines")).IsTrue();

		var typeNode = facts.Nodes.Single(n => n.Id == typeId);
		var methodNode = facts.Nodes.Single(n => n.Id == methodId);
		await Assert.That(typeNode.QualifiedName).IsEqualTo("src/service.go::fixture.Service");
		await Assert.That(methodNode.QualifiedName).IsEqualTo("src/service.go::fixture.Service.Run");
	}

	[Test]
	public async Task Extract_DifferentiatesGoDeclarationKinds()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/declarations.go",
			"package fixture\n\ntype Record struct{}\n\ntype Runner interface {\n\tRun()\n}\n\ntype Label = string\n\ntype Identifier string\n\nconst DefaultLabel Label = \"default\"\n\nconst First, Second = 1, 2\n\nvar Global Label\n"));

		var facts = contribution.Facts;
		var expected = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["Record"] = GoKinds.StructNodeKind,
			["Runner"] = GoKinds.InterfaceNodeKind,
			["Run"] = GoKinds.MethodNodeKind,
			["Label"] = GoKinds.TypeAliasNodeKind,
			["Identifier"] = GoKinds.TypeNodeKind,
			["DefaultLabel"] = GoKinds.ConstantNodeKind,
			["First"] = GoKinds.ConstantNodeKind,
			["Second"] = GoKinds.ConstantNodeKind,
			["Global"] = GoKinds.VariableNodeKind,
		};

		foreach (var pair in expected)
		{
			var nodeId = FindNodeId(facts, pair.Value, pair.Key);
			await Assert.That(string.IsNullOrEmpty(nodeId)).IsFalse();
		}

		var catalogNames = contribution.CatalogUnits.Select(static u => u.Name).ToHashSet(StringComparer.Ordinal);
		await Assert.That(catalogNames.Contains("Record")).IsTrue();
		await Assert.That(catalogNames.Contains("Runner")).IsTrue();
	}

	[Test]
	public async Task Extract_ProvidesCatalogUnitSourceData()
	{
		var code = "package fixture\n\n// ValidateToken checks a signed access token.\nfunc ValidateToken(token string) error { return nil }\n";
		var contribution = GoExtractor.Extract(Source("src/validator.go", code));

		await Assert.That(contribution.CatalogUnitsOmitted).IsFalse();
		await Assert.That(contribution.CatalogUnits.Count).IsEqualTo(1);

		var unit = contribution.CatalogUnits[0];
		await Assert.That(unit.Name).IsEqualTo("ValidateToken");
		await Assert.That(unit.Kind).IsEqualTo(GoKinds.FunctionNodeKind);
		await Assert.That(unit.Signature).IsEqualTo("func ValidateToken(token string) error");
		await Assert.That(unit.Comments.Count).IsEqualTo(1);
		await Assert.That(unit.Comments[0]).IsEqualTo("ValidateToken checks a signed access token.");
		await Assert.That(unit.IdentifierTokens.Count).IsEqualTo(2);
		await Assert.That(unit.IdentifierTokens[0]).IsEqualTo("validate");
		await Assert.That(unit.IdentifierTokens[1]).IsEqualTo("token");

		var omitted = GoExtractor.Extract(Source("src/validator.go", code, omitCatalogUnits: true));
		await Assert.That(omitted.CatalogUnitsOmitted).IsTrue();
		await Assert.That(omitted.CatalogUnits.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Extract_ProducesVariableAndLocalReferenceFacts()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/main.go",
			"package fixture\n\nfunc helper() int { return 1 }\n\nfunc main() int {\n\tvalue := helper()\n\treturn value\n}\n"));

		var facts = contribution.Facts;
		var helperId = FindNodeId(facts, GoKinds.FunctionNodeKind, "helper");
		var mainId = FindNodeId(facts, GoKinds.FunctionNodeKind, "main");
		var variableId = FindNodeId(facts, GoKinds.VariableNodeKind, "value");

		await Assert.That(HasEdge(facts, mainId, variableId, "defines")).IsTrue();
		await Assert.That(HasEdge(facts, mainId, helperId, "references")).IsTrue();
		await Assert.That(HasEdge(facts, mainId, helperId, GoKinds.CallsRelation)).IsTrue();

		var expectedSpan = new Span("src/main.go", 6, 11, 6, 17);
		await Assert.That(facts.Edges.Any(e =>
			e.SourceId == mainId &&
			e.TargetId == helperId &&
			e.Relation == "references" &&
			e.Evidence.Span == expectedSpan)).IsTrue();
	}

	[Test]
	public async Task Extract_AddsCallFactForPackageFunctionValue()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/main.go",
			"package fixture\n\nvar callback = func() {}\n\nfunc main() { callback() }\n"));

		var facts = contribution.Facts;
		var mainId = FindNodeId(facts, GoKinds.FunctionNodeKind, "main");
		var callbackId = FindNodeId(facts, GoKinds.VariableNodeKind, "callback");
		await Assert.That(HasEdge(facts, mainId, callbackId, GoKinds.CallsRelation)).IsTrue();
	}

	[Test]
	public async Task Extract_ProvidesAliasImportBindingForResolution()
	{
		var contribution = GoExtractor.Extract(Source(
			"cmd/main.go",
			"package main\n\nimport helper \"example.com/fixture/internal/support\"\n\nfunc Main() { helper.Run() }\n"));

		var refs = contribution.UnresolvedReferences;
		await Assert.That(refs.Count).IsEqualTo(1);
		await Assert.That(refs[0].Target).IsEqualTo("example.com/fixture/internal/support");
		await Assert.That(refs[0].Bindings.Count).IsEqualTo(1);
		await Assert.That(refs[0].Bindings[0]).IsEqualTo(new ModuleBinding("*", string.Empty, "helper"));
	}

	[Test]
	public async Task Extract_ExcludesNonCallableImportBindings()
	{
		var cases = new[]
		{
			("package main\n\nimport \"example.com/fixture/internal/package_name_differs\"\n", "example.com/fixture/internal/package_name_differs"),
			("package main\n\nimport . \"example.com/fixture/internal/support\"\n", "example.com/fixture/internal/support"),
			("package main\n\nimport _ \"example.com/fixture/internal/register\"\n", "example.com/fixture/internal/register"),
		};

		foreach (var (contents, target) in cases)
		{
			var contribution = GoExtractor.Extract(Source("cmd/main.go", contents));
			var refs = contribution.UnresolvedReferences;
			await Assert.That(refs.Count).IsEqualTo(1);
			await Assert.That(refs[0].Target).IsEqualTo(target);
			await Assert.That(refs[0].Bindings.Count).IsEqualTo(0);
		}
	}

	[Test]
	public async Task Extract_ScopesLocalVariableReferencesToTheirFunction()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/values.go",
			"package fixture\n\nfunc first() int {\n\tvalue := 1\n\treturn value\n}\n\nfunc second() int {\n\tvalue := 2\n\treturn value\n}\n"));

		var facts = contribution.Facts;
		var firstId = FindNodeId(facts, GoKinds.FunctionNodeKind, "first");
		var secondId = FindNodeId(facts, GoKinds.FunctionNodeKind, "second");
		var firstValueId = FindNodeIdBySpan(facts, GoKinds.VariableNodeKind, "value", new Span("src/values.go", 4, 2, 4, 7));
		var secondValueId = FindNodeIdBySpan(facts, GoKinds.VariableNodeKind, "value", new Span("src/values.go", 9, 2, 9, 7));

		await Assert.That(HasEdge(facts, firstId, firstValueId, "references")).IsTrue();
		await Assert.That(HasEdge(facts, secondId, secondValueId, "references")).IsTrue();
		await Assert.That(HasEdge(facts, firstId, secondValueId, "references")).IsFalse();
		await Assert.That(HasEdge(facts, secondId, firstValueId, "references")).IsFalse();
	}

	[Test]
	public async Task Extract_SkipsBlankIdentifierVariables()
	{
		var contribution = GoExtractor.Extract(Source(
			"src/blank.go",
			"package fixture\n\nfunc value() int {\n\t_, result := 1, 2\n\treturn result\n}\n"));

		await Assert.That(contribution.Facts.Nodes.Any(n => n.Kind == GoKinds.VariableNodeKind && n.Label == "_")).IsFalse();
		var resultId = FindNodeId(contribution.Facts, GoKinds.VariableNodeKind, "result");
		await Assert.That(string.IsNullOrEmpty(resultId)).IsFalse();
	}

	[Test]
	public async Task Extract_RepeatedParseAndDisposeCycles_CompleteCleanlyWithoutLeaks()
	{
		using var worker = new GoExtractionWorker();
		var sourceBytes = Encoding.UTF8.GetBytes("package fixture\n\nfunc Ping(x int) int { return x + 1 }\n");

		for (var i = 0; i < 200; i++)
		{
			var path = string.Create(CultureInfo.InvariantCulture, $"src/iter-{i}.go");
			var contribution = worker.Extract(new SourceInput("project:stress", path, sourceBytes, OmitCatalogUnits: true));
			await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(4);
		}

		for (var i = 0; i < 32; i++)
		{
			using var ephemeral = new GoExtractionWorker();
			var contribution = ephemeral.Extract(new SourceInput("project:stress", "src/ephemeral.go", sourceBytes, OmitCatalogUnits: true));
			await Assert.That(contribution.Facts.Edges.Count).IsEqualTo(3);
		}
	}
}
