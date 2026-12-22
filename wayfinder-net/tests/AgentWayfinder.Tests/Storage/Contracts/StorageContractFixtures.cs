using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Tests.Storage.Contracts;

public static class StorageContractFixtures
{
	public static Vocabulary TestVocabulary { get; } = Vocabulary.CreateLanguageVocabulary(
		"typescript",
		["typescript:function"]);

	public static FactEvidence CreateEvidence(string path, string? hashSuffix = null)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);
		var hash = string.IsNullOrEmpty(hashSuffix) ? $"hash-{path}" : $"hash-{path}-{hashSuffix}";
		return new FactEvidence(
			new Span(path, 1, 1, 5, 1),
			hash,
			"typescript",
			"tree-sitter",
			Confidence.Extracted);
	}

	public static (Contribution Contribution, Node FunctionNode, Node FileNode) CreateContribution(
		string path,
		string functionName,
		string projectId = "project:.",
		string? unresolvedTarget = null,
		IReadOnlyList<string>? dependencyTargets = null,
		string? comment = null,
		bool omitCatalogUnits = false)
	{
		ArgumentException.ThrowIfNullOrEmpty(path);
		ArgumentException.ThrowIfNullOrEmpty(functionName);
		ArgumentException.ThrowIfNullOrEmpty(projectId);

		var effectiveComment = comment ?? $"Implements {functionName}";
		var evidence = CreateEvidence(path, $"{functionName}-{effectiveComment.Length}");
		var projectNode = new Node(projectId, "project", projectId, projectId, evidence);
		var fileNode = new Node(NodeId.Create("file", evidence.Span), "file", path, path, evidence);
		var fnSpan = new Span(path, 2, 1, 4, 1);
		var fnEvidence = evidence with { Span = fnSpan };
		var fnNode = new Node(
			NodeId.Create("typescript:function", fnSpan),
			"typescript:function",
			functionName,
			$"{path}::{functionName}",
			fnEvidence);

		var edges = new List<Edge>(2)
		{
			new(projectNode.Id, fileNode.Id, "contains", evidence),
			new(fileNode.Id, fnNode.Id, "defines", fnEvidence),
		};

		IReadOnlyList<UnresolvedReference> unresolved = unresolvedTarget is null
			? []
			:
			[
				new UnresolvedReference(
					fileNode.Id,
					unresolvedTarget,
					ModuleReferenceKind.Import,
					Ambiguous: false,
					[new ModuleBinding("helperFn", "helperFn", "helperFn")]),
			];

		var dependencies = new List<Dependency>();
		if (dependencyTargets is not null)
		{
			for (var i = 0; i < dependencyTargets.Count; i++)
			{
				dependencies.Add(new Dependency(path, dependencyTargets[i]));
			}
		}

		var unit = new CatalogUnit(
			NodeId: fnNode.Id,
			Name: functionName,
			Kind: fnNode.Kind,
			Owner: string.Empty,
			Signature: $"export function {functionName}()",
			DeclarationSource: $"export function {functionName}() {{ /* {effectiveComment} */ }}",
			Comments: [effectiveComment],
			IdentifierTokens: CatalogSynopsisGenerator.SplitIdentifierTokens(functionName));

		var contribution = Contribution.Create(
			TestVocabulary,
			new ContributionInput
			{
				ProjectId = projectId,
				SourcePath = path,
				Metadata = new ExtractorMetadata("typescript", "v1", [".ts"]),
				Facts = new Facts([projectNode, fileNode, fnNode], edges),
				CatalogUnits = omitCatalogUnits ? [] : [unit],
				CatalogUnitsOmitted = omitCatalogUnits,
				UnresolvedReferences = unresolved,
				ExportedSurfaces = [new ExportedSurface(fnNode.Id, functionName)],
				Dependencies = dependencies,
				Diagnostics = [new Diagnostic(DiagnosticSeverity.Info, $"indexed {path}")],
			});

		return (contribution, fnNode, fileNode);
	}

	public static Contribution CreateDeletedContribution(string path, string projectId = "project:.")
	{
		ArgumentException.ThrowIfNullOrEmpty(path);
		ArgumentException.ThrowIfNullOrEmpty(projectId);

		return Contribution.Create(
			TestVocabulary,
			new ContributionInput
			{
				ProjectId = projectId,
				SourcePath = path,
				Metadata = new ExtractorMetadata("typescript", "v1", [".ts"]),
				Facts = Facts.Empty,
			});
	}

	public sealed class CollectingExportSink : IExportSink
	{
		public List<Node> Nodes { get; } = [];

		public List<Edge> Edges { get; } = [];

		public void WriteNode(Node node) => Nodes.Add(node);

		public void WriteEdge(Edge edge) => Edges.Add(edge);
	}
}
