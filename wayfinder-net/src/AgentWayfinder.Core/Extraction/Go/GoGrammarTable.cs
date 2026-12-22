using AgentWayfinder.Core.Extraction.Native;

namespace AgentWayfinder.Core.Extraction.Go;

internal enum GoNodeKind : byte
{
	Other = 0,
	PackageClause,
	TypeDeclaration,
	TypeAlias,
	TypeSpec,
	StructType,
	InterfaceType,
	MethodElem,
	TypeElem,
	VarDeclaration,
	VarSpec,
	ConstDeclaration,
	ConstSpec,
	FunctionDeclaration,
	MethodDeclaration,
	ShortVarDeclaration,
	ParameterDeclaration,
	CallExpression,
	SelectorExpression,
	CompositeLiteral,
	UnaryExpression,
	ImportSpec,
	FunctionType,
	FuncLiteral,
	Identifier,
	TypeIdentifier,
	FieldIdentifier,
}

internal sealed class GoGrammarTable
{
	private static readonly Lazy<GoGrammarTable> s_instance =
		new(() => Build(TreeSitterLanguage.Go()));

	private readonly GoNodeKind[] _symbolKinds;

	private GoGrammarTable(
		GoNodeKind[] symbolKinds,
		ushort fieldName,
		ushort fieldType,
		ushort fieldReceiver,
		ushort fieldFunction,
		ushort fieldOperand,
		ushort fieldField,
		ushort fieldValue,
		ushort fieldRight,
		ushort fieldPath)
	{
		_symbolKinds = symbolKinds;
		FieldName = fieldName;
		FieldType = fieldType;
		FieldReceiver = fieldReceiver;
		FieldFunction = fieldFunction;
		FieldOperand = fieldOperand;
		FieldField = fieldField;
		FieldValue = fieldValue;
		FieldRight = fieldRight;
		FieldPath = fieldPath;
	}

	internal static GoGrammarTable Instance => s_instance.Value;

	internal ushort FieldName { get; }

	internal ushort FieldType { get; }

	internal ushort FieldReceiver { get; }

	internal ushort FieldFunction { get; }

	internal ushort FieldOperand { get; }

	internal ushort FieldField { get; }

	internal ushort FieldValue { get; }

	internal ushort FieldRight { get; }

	internal ushort FieldPath { get; }

	internal GoNodeKind GetKind(in TSNode node)
	{
		var symbol = TreeSitterNative.NodeSymbol(in node);
		return symbol < _symbolKinds.Length ? _symbolKinds[symbol] : GoNodeKind.Other;
	}

	private static GoGrammarTable Build(TreeSitterLanguage language)
	{
		var symbolCount = language.SymbolCount;
		var kinds = new GoNodeKind[symbolCount];
		for (uint i = 0; i < symbolCount; i++)
		{
			var name = language.GetSymbolName((ushort)i);
			kinds[i] = MapKind(name);
		}

		return new GoGrammarTable(
			kinds,
			fieldName: language.GetFieldId("name"u8),
			fieldType: language.GetFieldId("type"u8),
			fieldReceiver: language.GetFieldId("receiver"u8),
			fieldFunction: language.GetFieldId("function"u8),
			fieldOperand: language.GetFieldId("operand"u8),
			fieldField: language.GetFieldId("field"u8),
			fieldValue: language.GetFieldId("value"u8),
			fieldRight: language.GetFieldId("right"u8),
			fieldPath: language.GetFieldId("path"u8));
	}

	private static GoNodeKind MapKind(string name) => name switch
	{
		"package_clause" => GoNodeKind.PackageClause,
		"type_declaration" => GoNodeKind.TypeDeclaration,
		"type_alias" => GoNodeKind.TypeAlias,
		"type_spec" => GoNodeKind.TypeSpec,
		"struct_type" => GoNodeKind.StructType,
		"interface_type" => GoNodeKind.InterfaceType,
		"method_elem" => GoNodeKind.MethodElem,
		"type_elem" => GoNodeKind.TypeElem,
		"var_declaration" => GoNodeKind.VarDeclaration,
		"var_spec" => GoNodeKind.VarSpec,
		"const_declaration" => GoNodeKind.ConstDeclaration,
		"const_spec" => GoNodeKind.ConstSpec,
		"function_declaration" => GoNodeKind.FunctionDeclaration,
		"method_declaration" => GoNodeKind.MethodDeclaration,
		"short_var_declaration" => GoNodeKind.ShortVarDeclaration,
		"parameter_declaration" => GoNodeKind.ParameterDeclaration,
		"call_expression" => GoNodeKind.CallExpression,
		"selector_expression" => GoNodeKind.SelectorExpression,
		"composite_literal" => GoNodeKind.CompositeLiteral,
		"unary_expression" => GoNodeKind.UnaryExpression,
		"import_spec" => GoNodeKind.ImportSpec,
		"function_type" => GoNodeKind.FunctionType,
		"func_literal" => GoNodeKind.FuncLiteral,
		"identifier" => GoNodeKind.Identifier,
		"type_identifier" => GoNodeKind.TypeIdentifier,
		"field_identifier" => GoNodeKind.FieldIdentifier,
		_ => GoNodeKind.Other,
	};
}
