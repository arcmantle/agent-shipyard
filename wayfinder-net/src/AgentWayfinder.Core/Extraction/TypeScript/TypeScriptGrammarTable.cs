using AgentWayfinder.Core.Extraction.Native;

namespace AgentWayfinder.Core.Extraction.TypeScript;

internal enum TsNodeKind : byte
{
	Other = 0,
	ClassDeclaration,
	FunctionDeclaration,
	MethodDefinition,
	MethodSignature,
	InterfaceDeclaration,
	TypeAliasDeclaration,
	VariableDeclarator,
	ImportStatement,
	ExportStatement,
	CallExpression,
	ImportClause,
	NamedImports,
	NamespaceImport,
	ExportClause,
	NamespaceExport,
	ClassHeritage,
	ExtendsClause,
	ImplementsClause,
	ExtendsTypeClause,
	TypeArguments,
	Identifier,
	TypeIdentifier,
	String,
	ParenthesizedExpression,
	TernaryExpression,
	BinaryExpression,
}

internal sealed class TypeScriptGrammarTable
{
	private static readonly Lazy<TypeScriptGrammarTable> s_typeScript =
		new(() => Build(TreeSitterLanguage.TypeScript()));

	private static readonly Lazy<TypeScriptGrammarTable> s_tsx =
		new(() => Build(TreeSitterLanguage.Tsx()));

	private readonly TsNodeKind[] _symbolKinds;

	private TypeScriptGrammarTable(
		TsNodeKind[] symbolKinds,
		ushort fieldName,
		ushort fieldSource,
		ushort fieldDeclaration,
		ushort fieldAlias,
		ushort fieldFunction,
		ushort fieldArguments,
		ushort fieldConsequence,
		ushort fieldAlternative,
		ushort fieldLeft,
		ushort fieldRight)
	{
		_symbolKinds = symbolKinds;
		FieldName = fieldName;
		FieldSource = fieldSource;
		FieldDeclaration = fieldDeclaration;
		FieldAlias = fieldAlias;
		FieldFunction = fieldFunction;
		FieldArguments = fieldArguments;
		FieldConsequence = fieldConsequence;
		FieldAlternative = fieldAlternative;
		FieldLeft = fieldLeft;
		FieldRight = fieldRight;
	}

	internal static TypeScriptGrammarTable TypeScript => s_typeScript.Value;

	internal static TypeScriptGrammarTable Tsx => s_tsx.Value;

	internal ushort FieldName { get; }

	internal ushort FieldSource { get; }

	internal ushort FieldDeclaration { get; }

	internal ushort FieldAlias { get; }

	internal ushort FieldFunction { get; }

	internal ushort FieldArguments { get; }

	internal ushort FieldConsequence { get; }

	internal ushort FieldAlternative { get; }

	internal ushort FieldLeft { get; }

	internal ushort FieldRight { get; }

	internal TsNodeKind GetKind(in TSNode node)
	{
		var symbol = TreeSitterNative.NodeSymbol(in node);
		return symbol < _symbolKinds.Length ? _symbolKinds[symbol] : TsNodeKind.Other;
	}

	internal static string? TryGetDeclarationKind(TsNodeKind kind) => kind switch
	{
		TsNodeKind.ClassDeclaration => TypeScriptKinds.ClassNodeKind,
		TsNodeKind.FunctionDeclaration => TypeScriptKinds.FunctionNodeKind,
		TsNodeKind.MethodDefinition or TsNodeKind.MethodSignature => TypeScriptKinds.MethodNodeKind,
		TsNodeKind.InterfaceDeclaration => TypeScriptKinds.InterfaceNodeKind,
		TsNodeKind.TypeAliasDeclaration => TypeScriptKinds.TypeAliasNodeKind,
		TsNodeKind.VariableDeclarator => TypeScriptKinds.VariableNodeKind,
		_ => null,
	};

	internal static bool IsDeclaration(TsNodeKind kind) =>
		kind is TsNodeKind.ClassDeclaration
			or TsNodeKind.FunctionDeclaration
			or TsNodeKind.MethodDefinition
			or TsNodeKind.MethodSignature
			or TsNodeKind.InterfaceDeclaration
			or TsNodeKind.TypeAliasDeclaration
			or TsNodeKind.VariableDeclarator;

	private static TypeScriptGrammarTable Build(TreeSitterLanguage language)
	{
		var symbolCount = language.SymbolCount;
		var kinds = new TsNodeKind[symbolCount];
		for (uint i = 0; i < symbolCount; i++)
		{
			var name = language.GetSymbolName((ushort)i);
			kinds[i] = MapKind(name);
		}

		return new TypeScriptGrammarTable(
			kinds,
			fieldName: language.GetFieldId("name"u8),
			fieldSource: language.GetFieldId("source"u8),
			fieldDeclaration: language.GetFieldId("declaration"u8),
			fieldAlias: language.GetFieldId("alias"u8),
			fieldFunction: language.GetFieldId("function"u8),
			fieldArguments: language.GetFieldId("arguments"u8),
			fieldConsequence: language.GetFieldId("consequence"u8),
			fieldAlternative: language.GetFieldId("alternative"u8),
			fieldLeft: language.GetFieldId("left"u8),
			fieldRight: language.GetFieldId("right"u8));
	}

	private static TsNodeKind MapKind(string name) => name switch
	{
		"class_declaration" => TsNodeKind.ClassDeclaration,
		"function_declaration" => TsNodeKind.FunctionDeclaration,
		"method_definition" => TsNodeKind.MethodDefinition,
		"method_signature" => TsNodeKind.MethodSignature,
		"interface_declaration" => TsNodeKind.InterfaceDeclaration,
		"type_alias_declaration" => TsNodeKind.TypeAliasDeclaration,
		"variable_declarator" => TsNodeKind.VariableDeclarator,
		"import_statement" => TsNodeKind.ImportStatement,
		"export_statement" => TsNodeKind.ExportStatement,
		"call_expression" => TsNodeKind.CallExpression,
		"import_clause" => TsNodeKind.ImportClause,
		"named_imports" => TsNodeKind.NamedImports,
		"namespace_import" => TsNodeKind.NamespaceImport,
		"export_clause" => TsNodeKind.ExportClause,
		"namespace_export" => TsNodeKind.NamespaceExport,
		"class_heritage" => TsNodeKind.ClassHeritage,
		"extends_clause" => TsNodeKind.ExtendsClause,
		"implements_clause" => TsNodeKind.ImplementsClause,
		"extends_type_clause" => TsNodeKind.ExtendsTypeClause,
		"type_arguments" => TsNodeKind.TypeArguments,
		"identifier" => TsNodeKind.Identifier,
		"type_identifier" => TsNodeKind.TypeIdentifier,
		"string" => TsNodeKind.String,
		"parenthesized_expression" => TsNodeKind.ParenthesizedExpression,
		"ternary_expression" => TsNodeKind.TernaryExpression,
		"binary_expression" => TsNodeKind.BinaryExpression,
		_ => TsNodeKind.Other,
	};
}
