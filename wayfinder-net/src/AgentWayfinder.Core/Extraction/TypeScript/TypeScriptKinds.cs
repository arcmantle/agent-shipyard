using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.TypeScript;

public static class TypeScriptKinds
{
	public const string ExtractorName = "typescript";
	public const string Version = "v0";
	public const string ExtractorEvidenceName = "typescript@v0";
	public const string Provenance = "static";

	public const string ClassNodeKind = "typescript:class";
	public const string FunctionNodeKind = "typescript:function";
	public const string MethodNodeKind = "typescript:method";
	public const string InterfaceNodeKind = "typescript:interface";
	public const string TypeAliasNodeKind = "typescript:type_alias";
	public const string VariableNodeKind = "typescript:variable";

	public const string ImportsFromRelation = "typescript:imports_from";
	public const string ReExportsRelation = "typescript:re_exports";
	public const string ExtendsRelation = "typescript:extends";
	public const string ImplementsRelation = "typescript:implements";
	public const string CallsRelation = "typescript:calls";

	public static ExtractorMetadata Metadata { get; } = new(
		ExtractorName,
		Version,
		[".ts", ".tsx", ".mts", ".cts"]);

	public static IReadOnlyList<string> DeclarationKinds { get; } =
	[
		ClassNodeKind,
		FunctionNodeKind,
		MethodNodeKind,
		InterfaceNodeKind,
		TypeAliasNodeKind,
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
		string.Equals(kind, InterfaceNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, TypeAliasNodeKind, StringComparison.Ordinal) ||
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
					[
						new EndpointRule(ClassNodeKind, ClassNodeKind),
						new EndpointRule(ClassNodeKind, InterfaceNodeKind),
						new EndpointRule(ClassNodeKind, VariableNodeKind),
						new EndpointRule(InterfaceNodeKind, InterfaceNodeKind),
						new EndpointRule(InterfaceNodeKind, TypeAliasNodeKind),
					]),
				new RelationDefinition(
					ImplementsRelation,
					[new EndpointRule(ClassNodeKind, InterfaceNodeKind)]),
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
