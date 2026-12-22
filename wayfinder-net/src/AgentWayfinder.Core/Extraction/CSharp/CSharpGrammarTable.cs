using AgentWayfinder.Core.Extraction.Native;

namespace AgentWayfinder.Core.Extraction.CSharp;

internal enum CsNodeKind : byte
{
	Other = 0,
	NamespaceDeclaration,
	FileScopedNamespaceDeclaration,
	ClassDeclaration,
	StructDeclaration,
	InterfaceDeclaration,
	RecordDeclaration,
	RecordStructDeclaration,
	EnumDeclaration,
	DelegateDeclaration,
	MethodDeclaration,
	ConstructorDeclaration,
	UsingDirective,
	DeclarationList,
	FieldDeclaration,
	GlobalStatement,
	PropertyDeclaration,
	IndexerDeclaration,
	DestructorDeclaration,
	OperatorDeclaration,
	ConversionOperatorDeclaration,
	VariableDeclaration,
	VariableDeclarator,
	DeclarationExpression,
	DeclarationPattern,
	CatchDeclaration,
	ForeachStatement,
	Identifier,
	BaseList,
	PrimaryConstructorBaseType,
	InvocationExpression,
	ObjectCreationExpression,
	Parameter,
	CastExpression,
	TypeofExpression,
	TypeArgumentList,
	GenericName,
	QualifiedName,
	NullableType,
	ImplicitType,
	MemberAccessExpression,
	ConditionalAccessExpression,
	MemberBindingExpression,
	LocalFunctionStatement,
	This,
	TokenGlobal,
	TokenStatic,
	TokenStruct,
}

internal sealed class CSharpGrammarTable
{
	private static readonly Lazy<CSharpGrammarTable> s_instance =
		new(() => Build(TreeSitterLanguage.CSharp()));

	private readonly CsNodeKind[] _symbolKinds;

	private CSharpGrammarTable(
		CsNodeKind[] symbolKinds,
		ushort fieldName,
		ushort fieldLeft,
		ushort fieldReturns,
		ushort fieldType,
		ushort fieldQualifier,
		ushort fieldBody,
		ushort fieldFunction,
		ushort fieldExpression,
		ushort fieldCondition)
	{
		_symbolKinds = symbolKinds;
		FieldName = fieldName;
		FieldLeft = fieldLeft;
		FieldReturns = fieldReturns;
		FieldType = fieldType;
		FieldQualifier = fieldQualifier;
		FieldBody = fieldBody;
		FieldFunction = fieldFunction;
		FieldExpression = fieldExpression;
		FieldCondition = fieldCondition;
	}

	internal static CSharpGrammarTable Instance => s_instance.Value;

	internal ushort FieldName { get; }

	internal ushort FieldLeft { get; }

	internal ushort FieldReturns { get; }

	internal ushort FieldType { get; }

	internal ushort FieldQualifier { get; }

	internal ushort FieldBody { get; }

	internal ushort FieldFunction { get; }

	internal ushort FieldExpression { get; }

	internal ushort FieldCondition { get; }

	internal CsNodeKind GetKind(in TSNode node)
	{
		var symbol = TreeSitterNative.NodeSymbol(in node);
		return symbol < _symbolKinds.Length ? _symbolKinds[symbol] : CsNodeKind.Other;
	}

	internal string? TryGetDeclarationKind(in TSNode node, CsNodeKind kind) => kind switch
	{
		CsNodeKind.NamespaceDeclaration or CsNodeKind.FileScopedNamespaceDeclaration => CSharpKinds.NamespaceNodeKind,
		CsNodeKind.ClassDeclaration => CSharpKinds.ClassNodeKind,
		CsNodeKind.StructDeclaration => CSharpKinds.StructNodeKind,
		CsNodeKind.InterfaceDeclaration => CSharpKinds.InterfaceNodeKind,
		CsNodeKind.RecordDeclaration or CsNodeKind.RecordStructDeclaration => CSharpKinds.RecordNodeKind,
		CsNodeKind.EnumDeclaration => CSharpKinds.EnumNodeKind,
		CsNodeKind.DelegateDeclaration => CSharpKinds.DelegateNodeKind,
		CsNodeKind.MethodDeclaration => CSharpKinds.MethodNodeKind,
		CsNodeKind.ConstructorDeclaration => CSharpKinds.ConstructorNodeKind,
		CsNodeKind.UsingDirective => TreeSitterNative.NodeChildByFieldId(in node, FieldName, out _) != 0
			? CSharpKinds.TypeAliasNodeKind
			: null,
		_ => null,
	};

	internal bool HasAnonymousToken(in TSNode node, CsNodeKind tokenKind)
	{
		var count = TreeSitterNative.NodeChildCount(in node);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeChild(in node, i, out var child) != 0 &&
				TreeSitterNative.NodeIsNamed(in child) == 0 &&
				GetKind(in child) == tokenKind)
			{
				return true;
			}
		}
		return false;
	}

	private static CSharpGrammarTable Build(TreeSitterLanguage language)
	{
		var symbolCount = language.SymbolCount;
		var kinds = new CsNodeKind[symbolCount];
		for (uint i = 0; i < symbolCount; i++)
		{
			var name = language.GetSymbolName((ushort)i);
			kinds[i] = MapKind(name);
		}

		return new CSharpGrammarTable(
			kinds,
			fieldName: language.GetFieldId("name"u8),
			fieldLeft: language.GetFieldId("left"u8),
			fieldReturns: language.GetFieldId("returns"u8),
			fieldType: language.GetFieldId("type"u8),
			fieldQualifier: language.GetFieldId("qualifier"u8),
			fieldBody: language.GetFieldId("body"u8),
			fieldFunction: language.GetFieldId("function"u8),
			fieldExpression: language.GetFieldId("expression"u8),
			fieldCondition: language.GetFieldId("condition"u8));
	}

	private static CsNodeKind MapKind(string name) => name switch
	{
		"namespace_declaration" => CsNodeKind.NamespaceDeclaration,
		"file_scoped_namespace_declaration" => CsNodeKind.FileScopedNamespaceDeclaration,
		"class_declaration" => CsNodeKind.ClassDeclaration,
		"struct_declaration" => CsNodeKind.StructDeclaration,
		"interface_declaration" => CsNodeKind.InterfaceDeclaration,
		"record_declaration" => CsNodeKind.RecordDeclaration,
		"record_struct_declaration" => CsNodeKind.RecordStructDeclaration,
		"enum_declaration" => CsNodeKind.EnumDeclaration,
		"delegate_declaration" => CsNodeKind.DelegateDeclaration,
		"method_declaration" => CsNodeKind.MethodDeclaration,
		"constructor_declaration" => CsNodeKind.ConstructorDeclaration,
		"using_directive" => CsNodeKind.UsingDirective,
		"declaration_list" => CsNodeKind.DeclarationList,
		"field_declaration" => CsNodeKind.FieldDeclaration,
		"global_statement" => CsNodeKind.GlobalStatement,
		"property_declaration" => CsNodeKind.PropertyDeclaration,
		"indexer_declaration" => CsNodeKind.IndexerDeclaration,
		"destructor_declaration" => CsNodeKind.DestructorDeclaration,
		"operator_declaration" => CsNodeKind.OperatorDeclaration,
		"conversion_operator_declaration" => CsNodeKind.ConversionOperatorDeclaration,
		"variable_declaration" => CsNodeKind.VariableDeclaration,
		"variable_declarator" => CsNodeKind.VariableDeclarator,
		"declaration_expression" => CsNodeKind.DeclarationExpression,
		"declaration_pattern" => CsNodeKind.DeclarationPattern,
		"catch_declaration" => CsNodeKind.CatchDeclaration,
		"foreach_statement" => CsNodeKind.ForeachStatement,
		"identifier" => CsNodeKind.Identifier,
		"base_list" => CsNodeKind.BaseList,
		"primary_constructor_base_type" => CsNodeKind.PrimaryConstructorBaseType,
		"invocation_expression" => CsNodeKind.InvocationExpression,
		"object_creation_expression" => CsNodeKind.ObjectCreationExpression,
		"parameter" => CsNodeKind.Parameter,
		"cast_expression" => CsNodeKind.CastExpression,
		"typeof_expression" => CsNodeKind.TypeofExpression,
		"type_argument_list" => CsNodeKind.TypeArgumentList,
		"generic_name" => CsNodeKind.GenericName,
		"qualified_name" => CsNodeKind.QualifiedName,
		"nullable_type" => CsNodeKind.NullableType,
		"implicit_type" => CsNodeKind.ImplicitType,
		"member_access_expression" => CsNodeKind.MemberAccessExpression,
		"conditional_access_expression" => CsNodeKind.ConditionalAccessExpression,
		"member_binding_expression" => CsNodeKind.MemberBindingExpression,
		"local_function_statement" => CsNodeKind.LocalFunctionStatement,
		"this" => CsNodeKind.This,
		"global" => CsNodeKind.TokenGlobal,
		"static" => CsNodeKind.TokenStatic,
		"struct" => CsNodeKind.TokenStruct,
		_ => CsNodeKind.Other,
	};
}
