using AgentWayfinder.Core.Extraction.Native;

namespace AgentWayfinder.Core.Extraction.JavaScript;

internal enum JsNodeKind : byte
{
	Other = 0,
	ClassDeclaration,
	FunctionDeclaration,
	MethodDefinition,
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
	Identifier,
	PropertyIdentifier,
	JsxAttribute,
	String,
	ParenthesizedExpression,
	TernaryExpression,
	BinaryExpression,
}

internal sealed class JavaScriptGrammarTable
{
	private static readonly Lazy<JavaScriptGrammarTable> s_javaScript =
		new(() => Build(TreeSitterLanguage.JavaScript()));

	private static readonly Lazy<JavaScriptGrammarTable> s_tsx =
		new(() => Build(TreeSitterLanguage.Tsx()));

	private readonly JsNodeKind[] _symbolKinds;

	private JavaScriptGrammarTable(
		JsNodeKind[] symbolKinds,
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

	internal static JavaScriptGrammarTable JavaScript => s_javaScript.Value;

	internal static JavaScriptGrammarTable Tsx => s_tsx.Value;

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

	internal JsNodeKind GetKind(in TSNode node)
	{
		var symbol = TreeSitterNative.NodeSymbol(in node);
		return symbol < _symbolKinds.Length ? _symbolKinds[symbol] : JsNodeKind.Other;
	}

	internal static string? TryGetDeclarationKind(JsNodeKind kind) => kind switch
	{
		JsNodeKind.ClassDeclaration => JavaScriptKinds.ClassNodeKind,
		JsNodeKind.FunctionDeclaration => JavaScriptKinds.FunctionNodeKind,
		JsNodeKind.MethodDefinition => JavaScriptKinds.MethodNodeKind,
		JsNodeKind.VariableDeclarator => JavaScriptKinds.VariableNodeKind,
		_ => null,
	};

	internal static bool IsDeclaration(JsNodeKind kind) =>
		kind is JsNodeKind.ClassDeclaration
			or JsNodeKind.FunctionDeclaration
			or JsNodeKind.MethodDefinition
			or JsNodeKind.VariableDeclarator;

	private static JavaScriptGrammarTable Build(TreeSitterLanguage language)
	{
		var symbolCount = language.SymbolCount;
		var kinds = new JsNodeKind[symbolCount];
		for (uint i = 0; i < symbolCount; i++)
		{
			var name = language.GetSymbolName((ushort)i);
			kinds[i] = MapKind(name);
		}

		return new JavaScriptGrammarTable(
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

	private static JsNodeKind MapKind(string name) => name switch
	{
		"class_declaration" => JsNodeKind.ClassDeclaration,
		"function_declaration" => JsNodeKind.FunctionDeclaration,
		"method_definition" => JsNodeKind.MethodDefinition,
		"variable_declarator" => JsNodeKind.VariableDeclarator,
		"import_statement" => JsNodeKind.ImportStatement,
		"export_statement" => JsNodeKind.ExportStatement,
		"call_expression" => JsNodeKind.CallExpression,
		"import_clause" => JsNodeKind.ImportClause,
		"named_imports" => JsNodeKind.NamedImports,
		"namespace_import" => JsNodeKind.NamespaceImport,
		"export_clause" => JsNodeKind.ExportClause,
		"namespace_export" => JsNodeKind.NamespaceExport,
		"class_heritage" => JsNodeKind.ClassHeritage,
		"identifier" => JsNodeKind.Identifier,
		"property_identifier" => JsNodeKind.PropertyIdentifier,
		"jsx_attribute" => JsNodeKind.JsxAttribute,
		"string" => JsNodeKind.String,
		"parenthesized_expression" => JsNodeKind.ParenthesizedExpression,
		"ternary_expression" => JsNodeKind.TernaryExpression,
		"binary_expression" => JsNodeKind.BinaryExpression,
		_ => JsNodeKind.Other,
	};
}
