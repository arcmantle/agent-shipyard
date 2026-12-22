using System.Text;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Extraction.CSharp;

public sealed class CSharpExtractorTests
{
	private static SourceInput Source(string path, string contents, bool omitCatalogUnits = false) =>
		new("project:.", path, Encoding.UTF8.GetBytes(contents), omitCatalogUnits);

	[Test]
	public async Task MetadataAndVocabulary_MatchCSharpContract()
	{
		var extractor = new CSharpExtractor();

		await Assert.That(extractor.Metadata.Name).IsEqualTo("csharp");
		await Assert.That(extractor.Metadata.Version).IsEqualTo("v0");
		await Assert.That(extractor.Metadata.Extensions.Count).IsEqualTo(1);
		await Assert.That(extractor.Metadata.Extensions[0]).IsEqualTo(".cs");

		var evidence = new FactEvidence(
			new Span("src/Widget.cs", 1, 1, 1, 1),
			"sha256:fixture",
			"csharp@v0",
			"static",
			Confidence.Extracted);

		var validFacts = new Facts(
			[
				new Node("file:widget", "file", "src/Widget.cs", "src/Widget.cs", evidence),
				new Node("cs:ns", CSharpKinds.NamespaceNodeKind, "App", "src/Widget.cs::App", evidence),
				new Node("cs:cls", CSharpKinds.ClassNodeKind, "Widget", "src/Widget.cs::App.Widget", evidence),
				new Node("cs:m", CSharpKinds.MethodNodeKind, "Run", "src/Widget.cs::App.Widget.Run", evidence),
			],
			[
				new Edge("file:widget", "cs:ns", "defines", evidence),
				new Edge("cs:ns", "cs:cls", "defines", evidence),
				new Edge("cs:cls", "cs:m", "defines", evidence),
			]);
		extractor.Vocabulary.Validate(validFacts);

		var invalidFacts = new Facts(
			[new Node("ts:cls", "typescript:class", "Widget", "src/Widget.cs::Widget", evidence)],
			[]);
		var error = Assert.Throws<GraphValidationException>(() => extractor.Vocabulary.Validate(invalidFacts));
		await Assert.That(error!.Code).IsEqualTo(ValidationCode.UnknownNodeKind);
	}

	[Test]
	public async Task Extract_ReturnsClassWithSourceEvidenceAndCatalogUnits()
	{
		const string contents = "namespace Fixture;\n\npublic class Widget\n{\n    public void Run() {}\n}\n";
		var contribution = CSharpExtractor.Extract(Source("src/Widget.cs", contents));

		var classes = contribution.Facts.Nodes.Where(static n => n.Kind == CSharpKinds.ClassNodeKind).ToList();
		await Assert.That(classes.Count).IsEqualTo(1);

		var cls = classes[0];
		await Assert.That(cls.Label).IsEqualTo("Widget");
		await Assert.That(cls.QualifiedName).IsEqualTo("src/Widget.cs::Fixture.Widget");
		await Assert.That(cls.Evidence.Span.Path).IsEqualTo("src/Widget.cs");
		await Assert.That(cls.Evidence.Span.StartLine).IsEqualTo(3);
		await Assert.That(cls.Evidence.Span.EndLine).IsEqualTo(6);
		await Assert.That(cls.Evidence.Extractor).IsEqualTo("csharp@v0");

		await Assert.That(contribution.CatalogUnits.Count).IsEqualTo(2);
		await Assert.That(contribution.CatalogUnits[0].Name).IsEqualTo("Widget");
		await Assert.That(contribution.CatalogUnits[1].Name).IsEqualTo("Run");
	}

	[Test]
	public async Task Extract_ClassInBlockNamespace()
	{
		var contribution = CSharpExtractor.Extract(Source("A.cs", "namespace N { class A {} }"));
		await Assert.That(contribution.Facts.Nodes.Count).IsEqualTo(4);
		await Assert.That(contribution.Facts.Nodes[3].Label).IsEqualTo("A");
		await Assert.That(contribution.Facts.Nodes[3].QualifiedName).IsEqualTo("A.cs::N.A");
	}

	[Test]
	public async Task Extract_RejectsInvalidSourceWithLocation()
	{
		var error = Assert.Throws<InvalidOperationException>(() =>
			CSharpExtractor.Extract(Source("Bad.cs", "class {")));
		await Assert.That(error!.Message).Contains("parse C# source \"Bad.cs\" at 1:");
	}

	[Test]
	public async Task Extract_ReturnsEveryDeclarationKindWithOwnership()
	{
		const string contents = """
			using Text = System.Text.StringBuilder;
			using System;
			namespace Outer.Inner
			{
			    public class Widget
			    {
			        public Widget(int seed) {}
			        public int Size { get; set; }
			        public void Run(int count) {}
			        class Nested {}
			    }
			    struct Point {}
			    interface IShape { void Draw(); }
			    record Person(string Name);
			    enum Color { Red }
			    delegate void Handler(int value);
			}

			""";
		var contribution = CSharpExtractor.Extract(Source("All.cs", contents));
		var facts = contribution.Facts;
		var byName = facts.Nodes.ToDictionary(static n => n.QualifiedName, StringComparer.Ordinal);

		var expectedKinds = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["All.cs::Text"] = CSharpKinds.TypeAliasNodeKind,
			["All.cs::Outer.Inner"] = CSharpKinds.NamespaceNodeKind,
			["All.cs::Outer.Inner.Widget"] = CSharpKinds.ClassNodeKind,
			["All.cs::Outer.Inner.Widget.Widget"] = CSharpKinds.ConstructorNodeKind,
			["All.cs::Outer.Inner.Widget.Run"] = CSharpKinds.MethodNodeKind,
			["All.cs::Outer.Inner.Widget.Nested"] = CSharpKinds.ClassNodeKind,
			["All.cs::Outer.Inner.Point"] = CSharpKinds.StructNodeKind,
			["All.cs::Outer.Inner.IShape"] = CSharpKinds.InterfaceNodeKind,
			["All.cs::Outer.Inner.IShape.Draw"] = CSharpKinds.MethodNodeKind,
			["All.cs::Outer.Inner.Person"] = CSharpKinds.RecordNodeKind,
			["All.cs::Outer.Inner.Color"] = CSharpKinds.EnumNodeKind,
			["All.cs::Outer.Inner.Handler"] = CSharpKinds.DelegateNodeKind,
		};

		foreach (var (name, kind) in expectedKinds)
		{
			await Assert.That(byName.TryGetValue(name, out var node)).IsTrue();
			await Assert.That(node.Kind).IsEqualTo(kind);
		}

		// Declarations + 1 import node (`using System;`) + project + file.
		await Assert.That(facts.Nodes.Count).IsEqualTo(expectedKinds.Count + 3);

		var namesById = facts.Nodes.ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);
		var owners = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var edge in facts.Edges)
		{
			if (edge.Relation == "defines")
			{
				owners[namesById[edge.TargetId]] = namesById[edge.SourceId];
			}
		}

		await Assert.That(owners["All.cs::Text"]).IsEqualTo("All.cs");
		await Assert.That(owners["All.cs::Outer.Inner"]).IsEqualTo("All.cs");
		await Assert.That(owners["All.cs::Outer.Inner.Widget"]).IsEqualTo("All.cs::Outer.Inner");
		await Assert.That(owners["All.cs::Outer.Inner.Widget.Run"]).IsEqualTo("All.cs::Outer.Inner.Widget");
		await Assert.That(owners["All.cs::Outer.Inner.Widget.Nested"]).IsEqualTo("All.cs::Outer.Inner.Widget");
		await Assert.That(owners["All.cs::Outer.Inner.IShape.Draw"]).IsEqualTo("All.cs::Outer.Inner.IShape");
	}

	[Test]
	public async Task Extract_FileScopedNamespaceOwnsLaterDeclarations()
	{
		var contribution = CSharpExtractor.Extract(Source(
			"F.cs",
			"namespace A.B;\nclass C { void M() {} }\nrecord struct P(int X);\n"));

		var names = contribution.Facts.Nodes.Skip(2).Select(static n => n.QualifiedName).ToArray();
		string[] expected = ["F.cs::A.B", "F.cs::A.B.C", "F.cs::A.B.C.M", "F.cs::A.B.P"];
		await Assert.That(names).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Extract_RecordsEveryUsingFormAsImportWithEvidence()
	{
		const string contents =
			"global using System;\n" +
			"global using static System.Math;\n" +
			"extern alias Legacy;\n" +
			"using Text = global::System.Text.StringBuilder;\n" +
			"using static Fixture.Util<int>;\n" +
			"namespace Outer { using Inner.Deep; }\n";
		var contribution = CSharpExtractor.Extract(Source("U.cs", contents));
		var nodesById = contribution.Facts.Nodes.ToDictionary(static n => n.Id, StringComparer.Ordinal);

		var byTarget = new Dictionary<string, (string Kind, int Line, IReadOnlyList<ModuleBinding> Bindings)>(StringComparer.Ordinal);
		foreach (var reference in contribution.UnresolvedReferences)
		{
			await Assert.That(reference.Kind).IsEqualTo(ModuleReferenceKind.Import);
			var node = nodesById[reference.SourceId];
			byTarget[reference.Target] = (node.Kind, node.Evidence.Span.StartLine, reference.Bindings);
		}

		await Assert.That(byTarget.Count).IsEqualTo(5);
		await Assert.That(byTarget["System"].Kind).IsEqualTo(CSharpKinds.ImportNodeKind);
		await Assert.That(byTarget["System"].Line).IsEqualTo(1);
		await Assert.That(byTarget["System"].Bindings.Count).IsEqualTo(0);

		await Assert.That(byTarget["System.Math"].Kind).IsEqualTo(CSharpKinds.ImportNodeKind);
		await Assert.That(byTarget["System.Math"].Line).IsEqualTo(2);
		await Assert.That(byTarget["System.Math"].Bindings.ToArray())
			.IsEquivalentTo([new ModuleBinding("System.Math", CSharpKinds.StaticBinding, string.Empty)]);

		await Assert.That(byTarget["System.Text.StringBuilder"].Kind).IsEqualTo(CSharpKinds.TypeAliasNodeKind);
		await Assert.That(byTarget["System.Text.StringBuilder"].Line).IsEqualTo(4);
		await Assert.That(byTarget["System.Text.StringBuilder"].Bindings.ToArray())
			.IsEquivalentTo([new ModuleBinding("System.Text.StringBuilder", string.Empty, "Text")]);

		await Assert.That(byTarget["Fixture.Util<int>"].Kind).IsEqualTo(CSharpKinds.ImportNodeKind);
		await Assert.That(byTarget["Fixture.Util<int>"].Line).IsEqualTo(5);
		await Assert.That(byTarget["Fixture.Util<int>"].Bindings.ToArray())
			.IsEquivalentTo([new ModuleBinding("Fixture.Util<int>", CSharpKinds.StaticBinding, string.Empty)]);

		await Assert.That(byTarget["Inner.Deep"].Kind).IsEqualTo(CSharpKinds.ImportNodeKind);
		await Assert.That(byTarget["Inner.Deep"].Line).IsEqualTo(6);
		await Assert.That(byTarget["Inner.Deep"].Bindings.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Extract_ReturnsVariableFactsWithOwnership()
	{
		const string contents = """
			class Widget
			{
			    private int size, count = 2;
			    public const string Name = "w";
			    public int Prop { get; set; }
			    void Run(int parameter)
			    {
			        var local = 1;
			        const int Limit = 3;
			        foreach (var item in new int[0]) {}
			        for (int i = 0; i < 2; i++) {}
			    }
			}

			""";
		var contribution = CSharpExtractor.Extract(Source("V.cs", contents));
		var facts = contribution.Facts;
		var namesById = facts.Nodes.ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);
		var owners = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var edge in facts.Edges)
		{
			if (edge.Relation == "defines")
			{
				owners[namesById[edge.TargetId]] = namesById[edge.SourceId];
			}
		}

		var expected = new Dictionary<string, (int StartLine, int EndLine)>(StringComparer.Ordinal)
		{
			["V.cs::Widget.size"] = (3, 3),
			["V.cs::Widget.count"] = (3, 3),
			["V.cs::Widget.Name"] = (4, 4),
			["V.cs::Widget.Run.local"] = (8, 8),
			["V.cs::Widget.Run.Limit"] = (9, 9),
			["V.cs::Widget.Run.item"] = (10, 10),
			["V.cs::Widget.Run.i"] = (11, 11),
		};

		var variableNodes = facts.Nodes.Where(static n => n.Kind == CSharpKinds.VariableNodeKind).ToList();
		await Assert.That(variableNodes.Count).IsEqualTo(expected.Count);
		foreach (var node in variableNodes)
		{
			await Assert.That(expected.TryGetValue(node.QualifiedName, out var lines)).IsTrue();
			await Assert.That(node.Evidence.Span.StartLine).IsEqualTo(lines.StartLine);
			await Assert.That(node.Evidence.Span.EndLine).IsEqualTo(lines.EndLine);
		}

		await Assert.That(facts.Nodes.Any(static n => n.Label is "Prop" or "parameter")).IsFalse();
		await Assert.That(owners["V.cs::Widget.size"]).IsEqualTo("V.cs::Widget");
		await Assert.That(owners["V.cs::Widget.Name"]).IsEqualTo("V.cs::Widget");
		await Assert.That(owners["V.cs::Widget.Run.local"]).IsEqualTo("V.cs::Widget.Run");
		await Assert.That(owners["V.cs::Widget.Run.i"]).IsEqualTo("V.cs::Widget.Run");
	}

	[Test]
	public async Task Extract_ReturnsLocalsInAccessorsAndPatterns()
	{
		const string contents =
			"class C\n{\n" +
			"    int P { get { var viaAccessor = 1; return viaAccessor; } }\n" +
			"    void M(object o)\n    {\n" +
			"        int.TryParse(\"1\", out var parsed);\n" +
			"        if (o is string text) {}\n" +
			"        try {} catch (System.Exception caught) {}\n" +
			"    }\n}\n";
		var contribution = CSharpExtractor.Extract(Source("P.cs", contents));
		var variables = contribution.Facts.Nodes
			.Where(static n => n.Kind == CSharpKinds.VariableNodeKind)
			.Select(static n => n.QualifiedName)
			.ToHashSet(StringComparer.Ordinal);

		await Assert.That(variables.Contains("P.cs::C.viaAccessor")).IsTrue();
		await Assert.That(variables.Contains("P.cs::C.M.parsed")).IsTrue();
		await Assert.That(variables.Contains("P.cs::C.M.text")).IsTrue();
		await Assert.That(variables.Contains("P.cs::C.M.caught")).IsTrue();
	}

	[Test]
	public async Task Extract_CatalogUnitsCoverDeclarationKindsAndRespectOmitFlag()
	{
		const string contents =
			"using Text = System.Text.StringBuilder;\n" +
			"namespace N;\n" +
			"// Holds a widget.\n" +
			"public class Widget { public Widget() {} public int Size { get; set; } public void Run(int count) { var local = 1; } }\n" +
			"struct Point {}\n" +
			"interface IShape {}\n" +
			"record Person(string Name);\n" +
			"enum Color { Red }\n" +
			"delegate void Handler(int value);\n";
		var contribution = CSharpExtractor.Extract(Source("A.cs", contents));
		var units = contribution.CatalogUnits.ToDictionary(static u => u.Name + "/" + u.Kind, StringComparer.Ordinal);

		string[] expectedKeys =
		[
			"Widget/csharp:class",
			"Widget/csharp:constructor",
			"Run/csharp:method",
			"Point/csharp:struct",
			"IShape/csharp:interface",
			"Person/csharp:record",
			"Color/csharp:enum",
			"Handler/csharp:delegate",
		];

		await Assert.That(units.Count).IsEqualTo(expectedKeys.Length);
		foreach (var key in expectedKeys)
		{
			await Assert.That(units.TryGetValue(key, out var unit)).IsTrue();
			await Assert.That(unit!.Signature.Length).IsGreaterThan(0);
			await Assert.That(unit.DeclarationSource.Length).IsGreaterThan(0);
		}

		await Assert.That(units["Color/csharp:enum"].Signature).IsEqualTo("enum Color");
		await Assert.That(units["Person/csharp:record"].Signature).IsEqualTo("record Person(string Name);");
		await Assert.That(units["Handler/csharp:delegate"].Signature).IsEqualTo("delegate void Handler(int value);");
		await Assert.That(units["Point/csharp:struct"].Signature).IsEqualTo("struct Point");
		await Assert.That(units["Run/csharp:method"].Owner).IsEqualTo("Widget");
		await Assert.That(units["Widget/csharp:constructor"].Owner).IsEqualTo("Widget");
		await Assert.That(units["Widget/csharp:class"].Comments.ToArray()).IsEquivalentTo(["Holds a widget."]);

		var omitted = CSharpExtractor.Extract(Source("A.cs", contents, omitCatalogUnits: true));
		await Assert.That(omitted.CatalogUnitsOmitted).IsTrue();
		await Assert.That(omitted.CatalogUnits.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Extract_ReturnsSymbolReferencesAndCallsWithSourceLocations()
	{
		const string fixture = """
			namespace Fixture;
			class Caller
			{
			    private Helper helper;
			    void Run(Widget widget)
			    {
			        var made = new Gadget();
			        Local();
			        this.Local();
			        Util.Stat();
			        widget.Spin();
			        made.Spin();
			        helper?.Assist();
			        Fixture.Util.Stat();
			        Make().Hidden();
			    }
			    void Local() {}
			}

			""";
		var contribution = CSharpExtractor.Extract(Source("Caller.cs", fixture));
		var namesById = contribution.Facts.Nodes.ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);

		var got = contribution.SymbolReferences
			.Select(r => (namesById[r.SourceId], r.Relation, r.Target, r.Evidence.Span.StartLine, r.Evidence.Span.StartColumn))
			.ToArray();

		(string Source, string Relation, string Target, int Line, int Column)[] expected =
		[
			("Caller.cs::Fixture.Caller", "references", "Helper", 4, 13),
			("Caller.cs::Fixture.Caller.Run", "references", "Widget", 5, 14),
			("Caller.cs::Fixture.Caller.Run", "references", "Gadget", 7, 24),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Local", 8, 9),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Local", 9, 14),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Util.Stat", 10, 14),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Widget.Spin", 11, 16),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Gadget.Spin", 12, 14),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Helper.Assist", 13, 17),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Fixture.Util.Stat", 14, 22),
			("Caller.cs::Fixture.Caller.Run", "csharp:calls", "Make", 15, 9),
		];

		await Assert.That(got).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Extract_SkipsAmbiguousReceiversAndLocalFunctionCalls()
	{
		const string contents = """
			class C
			{
			    Settings Config { get; }
			    void A()
			    {
			        { Foo x; x.Go(); }
			        { Bar x; x.Go(); }
			        Config.Get();
			        Inner();
			        void Inner() {}
			    }
			}

			""";
		var contribution = CSharpExtractor.Extract(Source("C.cs", contents));
		var calls = contribution.SymbolReferences
			.Where(static r => r.Relation == CSharpKinds.CallsRelation)
			.Select(static r => r.Target)
			.ToArray();

		await Assert.That(calls).IsEquivalentTo(["Settings.Get"]);
	}

	[Test]
	public async Task Extract_ReturnsBaseListEntriesWithSourceLocations()
	{
		const string contents = """
			namespace N;
			class A : B, N.I<int>, global::X.Y {}
			record R(int X) : Base(X), I {}
			record struct RS : I {}
			struct S : I {}
			interface J : K, L<T> {}
			enum E : byte { One }

			""";
		var contribution = CSharpExtractor.Extract(Source("T.cs", contents));
		var namesById = contribution.Facts.Nodes.ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);

		var got = contribution.SymbolReferences
			.Select(r => (namesById[r.SourceId], r.Relation, r.Target, r.Evidence.Span.StartLine, r.Evidence.Span.StartColumn))
			.ToArray();

		(string Source, string Relation, string Target, int Line, int Column)[] expected =
		[
			("T.cs::N.A", "csharp:base_type", "B", 2, 11),
			("T.cs::N.A", "csharp:base_type", "N.I", 2, 14),
			("T.cs::N.R", "csharp:base_type", "Base", 3, 19),
			("T.cs::N.R", "csharp:base_type", "I", 3, 28),
			("T.cs::N.RS", "csharp:implements", "I", 4, 20),
			("T.cs::N.S", "csharp:implements", "I", 5, 12),
			("T.cs::N.J", "csharp:extends", "K", 6, 15),
			("T.cs::N.J", "csharp:extends", "L", 6, 18),
		];

		await Assert.That(got).IsEquivalentTo(expected);
	}

	[Test]
	public async Task Extract_EventFieldRecordsTypeReference()
	{
		const string contents = "namespace App;\npublic delegate void ChangedHandler();\npublic class Publisher { public event ChangedHandler? Changed; }\n";
		var contribution = CSharpExtractor.Extract(Source("Publisher.cs", contents));
		var namesById = contribution.Facts.Nodes.ToDictionary(static n => n.Id, static n => n.QualifiedName, StringComparer.Ordinal);

		var refs = contribution.SymbolReferences
			.Select(r => (namesById[r.SourceId], r.Relation, r.Target))
			.ToArray();

		await Assert.That(refs).IsEquivalentTo([("Publisher.cs::App.Publisher", CSharpKinds.ReferencesRelation, "ChangedHandler")]);
	}

	[Test]
	public async Task Worker_RejectsUseAfterDispose()
	{
		var worker = new CSharpExtractionWorker();
		var first = worker.Extract(Source("A.cs", "class A {}"));
		await Assert.That(first.ExportedSurfaces.Count).IsEqualTo(1);
		worker.Dispose();
		worker.Dispose();

		Assert.Throws<ObjectDisposedException>(() => worker.Extract(Source("B.cs", "class B {}")));
	}
}
