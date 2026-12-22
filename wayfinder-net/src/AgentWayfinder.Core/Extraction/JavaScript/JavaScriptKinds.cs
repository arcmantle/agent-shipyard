using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.JavaScript;

public static class JavaScriptKinds
{
	public const string ExtractorName = "javascript";
	public const string Version = "v0";
	public const string ExtractorEvidenceName = "javascript@v0";
	public const string Provenance = "static";

	public const string ClassNodeKind = "javascript:class";
	public const string FunctionNodeKind = "javascript:function";
	public const string MethodNodeKind = "javascript:method";
	public const string VariableNodeKind = "javascript:variable";

	public const string ImportsFromRelation = "javascript:imports_from";
	public const string ReExportsRelation = "javascript:re_exports";
	public const string ExtendsRelation = "javascript:extends";
	public const string CallsRelation = "javascript:calls";

	public static ExtractorMetadata Metadata { get; } = new(
		ExtractorName,
		Version,
		[".js", ".jsx", ".mjs", ".cjs"]);

	public static IReadOnlyList<string> DeclarationKinds { get; } =
	[
		ClassNodeKind,
		FunctionNodeKind,
		MethodNodeKind,
		VariableNodeKind,
	];

	public static Vocabulary ExtractorVocabulary { get; } =
		Vocabulary.CreateLanguageVocabulary(ExtractorName, DeclarationKinds);

	public static Vocabulary ResolverVocabulary { get; } = CreateResolverVocabulary();

	internal static bool IsResolverNodeKind(string kind) =>
		string.Equals(kind, "file", StringComparison.Ordinal) ||
		string.Equals(kind, ClassNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, FunctionNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, MethodNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, VariableNodeKind, StringComparison.Ordinal);

	private static Vocabulary CreateResolverVocabulary()
	{
		var nodeKinds = new List<string>(1 + DeclarationKinds.Count) { "file" };
		nodeKinds.AddRange(DeclarationKinds);

		var fileEndpoints = new List<EndpointRule>(1 + DeclarationKinds.Count)
		{
			new("file", "file"),
		};
		for (var i = 0; i < DeclarationKinds.Count; i++)
		{
			fileEndpoints.Add(new EndpointRule("file", DeclarationKinds[i]));
		}

		return Vocabulary.Create(new VocabularyDefinition(
			nodeKinds,
			[
				new RelationDefinition(ImportsFromRelation, fileEndpoints),
				new RelationDefinition(ReExportsRelation, fileEndpoints),
				new RelationDefinition(
					ExtendsRelation,
					[new EndpointRule(ClassNodeKind, ClassNodeKind)]),
				new RelationDefinition(
					CallsRelation,
					[
						new EndpointRule(FunctionNodeKind, FunctionNodeKind),
						new EndpointRule(FunctionNodeKind, MethodNodeKind),
						new EndpointRule(FunctionNodeKind, VariableNodeKind),
						new EndpointRule(MethodNodeKind, FunctionNodeKind),
						new EndpointRule(MethodNodeKind, MethodNodeKind),
						new EndpointRule(MethodNodeKind, VariableNodeKind),
					]),
			]));
	}
}
