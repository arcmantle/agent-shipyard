using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.Go;

public static class GoKinds
{
	public const string ExtractorName = "go";
	public const string Version = "v0";
	public const string ExtractorEvidenceName = "go@v0";
	public const string Provenance = "static";

	public const string PackageNodeKind = "go:package";
	public const string TypeNodeKind = "go:type";
	public const string StructNodeKind = "go:struct";
	public const string InterfaceNodeKind = "go:interface";
	public const string TypeAliasNodeKind = "go:type_alias";
	public const string ConstantNodeKind = "go:constant";
	public const string FunctionNodeKind = "go:function";
	public const string MethodNodeKind = "go:method";
	public const string VariableNodeKind = "go:variable";

	public const string ImportsFromRelation = "go:imports_from";
	public const string ImplementsRelation = "go:implements";
	public const string EmbedsRelation = "go:embeds";
	public const string CallsRelation = "go:calls";

	public static ExtractorMetadata Metadata { get; } = new(
		ExtractorName,
		Version,
		[".go"]);

	public static IReadOnlyList<string> DeclarationKinds { get; } =
	[
		PackageNodeKind,
		TypeNodeKind,
		StructNodeKind,
		InterfaceNodeKind,
		TypeAliasNodeKind,
		ConstantNodeKind,
		FunctionNodeKind,
		MethodNodeKind,
		VariableNodeKind,
	];

	public static Vocabulary ExtractorVocabulary { get; } =
		Vocabulary.CreateLanguageVocabulary(ExtractorName, DeclarationKinds);

	public static Vocabulary ResolverVocabulary { get; } = CreateResolverVocabulary();

	internal static bool IsResolverNodeKind(string kind) =>
		string.Equals(kind, "file", StringComparison.Ordinal) ||
		string.Equals(kind, TypeNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, StructNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, InterfaceNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, TypeAliasNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, ConstantNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, FunctionNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, MethodNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, VariableNodeKind, StringComparison.Ordinal);

	internal static bool IsImplementationNodeKind(string kind) =>
		string.Equals(kind, TypeNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, StructNodeKind, StringComparison.Ordinal);

	private static Vocabulary CreateResolverVocabulary()
	{
		string[] resolverNodeKinds =
		[
			TypeNodeKind,
			StructNodeKind,
			InterfaceNodeKind,
			TypeAliasNodeKind,
			ConstantNodeKind,
			FunctionNodeKind,
			MethodNodeKind,
			VariableNodeKind,
		];

		var nodeKinds = new List<string>(1 + resolverNodeKinds.Length) { "file" };
		nodeKinds.AddRange(resolverNodeKinds);

		var importEndpoints = new List<EndpointRule>(1 + resolverNodeKinds.Length)
		{
			new("file", "file"),
		};
		for (var i = 0; i < resolverNodeKinds.Length; i++)
		{
			importEndpoints.Add(new EndpointRule("file", resolverNodeKinds[i]));
		}

		return Vocabulary.Create(new VocabularyDefinition(
			nodeKinds,
			[
				new RelationDefinition(ImportsFromRelation, importEndpoints),
				new RelationDefinition(
					ImplementsRelation,
					[
						new EndpointRule(TypeNodeKind, InterfaceNodeKind),
						new EndpointRule(StructNodeKind, InterfaceNodeKind),
					]),
				new RelationDefinition(
					EmbedsRelation,
					[new EndpointRule(InterfaceNodeKind, InterfaceNodeKind)]),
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
