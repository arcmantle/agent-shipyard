using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Tests.Graph;

public sealed class GraphContractsTests
{
	[Test]
	public async Task NodeId_Create_MatchesGoSha256Encoding()
	{
		var span = new Span("src/module-0.ts", 1, 1, 10, 2);
		var id1 = NodeId.Create("file", span);
		var id2 = NodeId.Create("file", span);

		await Assert.That(id1).IsEqualTo(id2);
		await Assert.That(id1).StartsWith("file:");
		await Assert.That(id1.Length).IsEqualTo("file:".Length + 64);
	}

	[Test]
	public async Task Vocabulary_CreateLanguageVocabulary_ValidatesValidFacts()
	{
		var vocabulary = Vocabulary.CreateLanguageVocabulary("typescript", ["typescript:function"]);
		var evidence = new FactEvidence(
			new Span("src/a.ts", 1, 1, 1, 10),
			"abc123",
			"typescript",
			"tree-sitter",
			Confidence.Extracted);

		var project = new Node("project:.", "project", "project:.", "project:.", evidence);
		var file = new Node(NodeId.Create("file", evidence.Span), "file", "src/a.ts", "src/a.ts", evidence);
		var fn = new Node(NodeId.Create("typescript:function", evidence.Span), "typescript:function", "foo", "src/a.ts::foo", evidence);

		var facts = new Facts(
			[project, file, fn],
			[
				new Edge(project.Id, file.Id, "contains", evidence),
				new Edge(file.Id, fn.Id, "defines", evidence),
			]);

		vocabulary.Validate(facts);
		await Assert.That(facts.Nodes.Count).IsEqualTo(3);
	}

	[Test]
	public async Task Vocabulary_Validate_RejectsUnknownRelationEndpoint()
	{
		var vocabulary = Vocabulary.CreateLanguageVocabulary("typescript", ["typescript:function"]);
		var evidence = new FactEvidence(
			new Span("src/a.ts", 1, 1, 1, 10),
			"abc123",
			"typescript",
			"tree-sitter",
			Confidence.Extracted);

		var project = new Node("project:.", "project", "project:.", "project:.", evidence);
		var fn = new Node(NodeId.Create("typescript:function", evidence.Span), "typescript:function", "foo", "src/a.ts::foo", evidence);

		var facts = new Facts(
			[project, fn],
			[new Edge(project.Id, fn.Id, "contains", evidence)]);

		var error = Assert.Throws<GraphValidationException>(() => vocabulary.Validate(facts));
		await Assert.That(error!.Code).IsEqualTo(ValidationCode.InvalidRelationEndpoint);
	}

	[Test]
	public async Task Contribution_Create_RejectsNonLocalUnresolvedReferenceSource()
	{
		var vocabulary = Vocabulary.CreateLanguageVocabulary("typescript", ["typescript:function"]);
		var evidence = new FactEvidence(
			new Span("src/a.ts", 1, 1, 1, 10),
			"abc123",
			"typescript",
			"tree-sitter",
			Confidence.Extracted);

		var file = new Node(NodeId.Create("file", evidence.Span), "file", "src/a.ts", "src/a.ts", evidence);
		var input = new ContributionInput
		{
			ProjectId = "project:.",
			SourcePath = "src/a.ts",
			Metadata = new ExtractorMetadata("typescript", "v0", [".ts"]),
			Facts = new Facts([file], []),
			UnresolvedReferences =
			[
				new UnresolvedReference("missing-node", "./b", ModuleReferenceKind.Import, false, []),
			],
		};

		var error = Assert.Throws<ArgumentException>(() => Contribution.Create(vocabulary, input));
		await Assert.That(error).IsNotNull();
	}
}
