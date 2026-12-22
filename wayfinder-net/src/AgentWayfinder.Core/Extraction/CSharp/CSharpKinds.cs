using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.CSharp;

public static class CSharpKinds
{
	public const string ExtractorName = "csharp";
	public const string Version = "v0";
	public const string ExtractorEvidenceName = "csharp@v0";
	public const string Provenance = "static";

	// StaticBinding marks the import binding of a `using static` directive.
	public const string StaticBinding = "static";

	public const string NamespaceNodeKind = "csharp:namespace";
	public const string ClassNodeKind = "csharp:class";
	public const string StructNodeKind = "csharp:struct";
	public const string InterfaceNodeKind = "csharp:interface";
	public const string RecordNodeKind = "csharp:record";
	public const string EnumNodeKind = "csharp:enum";
	public const string DelegateNodeKind = "csharp:delegate";
	public const string TypeAliasNodeKind = "csharp:type_alias";
	public const string MethodNodeKind = "csharp:method";
	public const string ConstructorNodeKind = "csharp:constructor";
	public const string ImportNodeKind = "csharp:import";
	public const string VariableNodeKind = "csharp:variable";

	public const string ImportsFromRelation = "csharp:imports_from";
	public const string ReferencesRelation = "references";
	public const string CallsRelation = "csharp:calls";
	public const string ExtendsRelation = "csharp:extends";
	public const string ImplementsRelation = "csharp:implements";
	public const string BaseTypeRelation = "csharp:base_type";

	public static ExtractorMetadata Metadata { get; } = new(
		ExtractorName,
		Version,
		[".cs"]);

	public static IReadOnlyList<string> DeclarationKinds { get; } =
	[
		NamespaceNodeKind,
		ClassNodeKind,
		StructNodeKind,
		InterfaceNodeKind,
		RecordNodeKind,
		EnumNodeKind,
		DelegateNodeKind,
		TypeAliasNodeKind,
		MethodNodeKind,
		ConstructorNodeKind,
		ImportNodeKind,
		VariableNodeKind,
	];

	public static Vocabulary ExtractorVocabulary { get; } =
		Vocabulary.CreateLanguageVocabulary(ExtractorName, DeclarationKinds);

	public static Vocabulary ResolverVocabulary { get; } = CreateResolverVocabulary();

	internal static bool IsTypeNodeKind(string kind) =>
		string.Equals(kind, ClassNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, StructNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, InterfaceNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, RecordNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, EnumNodeKind, StringComparison.Ordinal) ||
		string.Equals(kind, DelegateNodeKind, StringComparison.Ordinal);

	internal static bool IsImportableSurfaceKind(string kind) =>
		string.Equals(kind, NamespaceNodeKind, StringComparison.Ordinal) ||
		IsTypeNodeKind(kind) ||
		string.Equals(kind, MethodNodeKind, StringComparison.Ordinal);

	private static Vocabulary CreateResolverVocabulary()
	{
		string[] sources = [ImportNodeKind, TypeAliasNodeKind];
		string[] targets =
		[
			NamespaceNodeKind,
			ClassNodeKind,
			StructNodeKind,
			InterfaceNodeKind,
			RecordNodeKind,
			EnumNodeKind,
			DelegateNodeKind,
		];

		var endpoints = new List<EndpointRule>((sources.Length * targets.Length) + 1);
		for (var i = 0; i < sources.Length; i++)
		{
			for (var j = 0; j < targets.Length; j++)
			{
				endpoints.Add(new EndpointRule(sources[i], targets[j]));
			}
		}
		endpoints.Add(new EndpointRule("file", "file"));

		var nodeKinds = new List<string>(1 + sources.Length + targets.Length) { "file" };
		nodeKinds.AddRange(sources);
		nodeKinds.AddRange(targets);

		return Vocabulary.Create(new VocabularyDefinition(
			nodeKinds,
			[
				new RelationDefinition(ImportsFromRelation, endpoints),
				new RelationDefinition(
					ExtendsRelation,
					[
						new EndpointRule(ClassNodeKind, ClassNodeKind),
						new EndpointRule(RecordNodeKind, RecordNodeKind),
						new EndpointRule(InterfaceNodeKind, InterfaceNodeKind),
					]),
				new RelationDefinition(
					ImplementsRelation,
					[
						new EndpointRule(ClassNodeKind, InterfaceNodeKind),
						new EndpointRule(StructNodeKind, InterfaceNodeKind),
						new EndpointRule(RecordNodeKind, InterfaceNodeKind),
					]),
			]));
	}
}
