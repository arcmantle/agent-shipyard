using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AgentWayfinder.Core.Extraction.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct TSNode
{
	public uint Context0;
	public uint Context1;
	public uint Context2;
	public uint Context3;
	public nint Id;
	public nint Tree;
}

[StructLayout(LayoutKind.Sequential)]
internal struct TSTreeCursor
{
	public nint Tree;
	public nint Id;
	public uint Context0;
	public uint Context1;
	public uint Context2;
}

internal static unsafe partial class TreeSitterNative
{
	private const string LibraryName = "wayfinder_treesitter";

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_abi_sizes")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial void GetAbiSizes(out uint nodeSize, out uint cursorSize);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_typescript")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial nint LanguageTypeScript();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_tsx")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial nint LanguageTsx();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_javascript")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial nint LanguageJavaScript();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_go")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial nint LanguageGo();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_c_sharp")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial nint LanguageCSharp();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_symbol_count")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial uint LanguageSymbolCount(nint language);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_symbol_name")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial byte* LanguageSymbolName(nint language, ushort symbol);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_language_field_id_for_name")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial ushort LanguageFieldIdForName(nint language, byte* name, uint nameLength);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_parser_new")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial nint ParserNew();

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_parser_delete")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial void ParserDelete(nint parser);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_parser_set_language")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial int ParserSetLanguage(nint parser, nint language);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_parser_parse_utf8")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial nint ParserParseUtf8(nint parser, byte* source, uint length);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_delete")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial void TreeDelete(nint tree);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_root_node")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial void TreeRootNode(nint tree, out TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_is_null")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeIsNull(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_has_error")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeHasError(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_is_error")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeIsError(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_is_missing")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeIsMissing(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_is_named")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeIsNamed(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_symbol")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial ushort NodeSymbol(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_type")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial byte* NodeType(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_start_byte")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial uint NodeStartByte(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_end_byte")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial uint NodeEndByte(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_span")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial void NodeSpan(
		in TSNode node,
		out uint startRow,
		out uint startCol,
		out uint endRow,
		out uint endCol,
		out uint startByte,
		out uint endByte);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_child_count")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial uint NodeChildCount(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_named_child_count")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial uint NodeNamedChildCount(in TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_child")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeChild(in TSNode node, uint index, out TSNode child);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_named_child")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeNamedChild(in TSNode node, uint index, out TSNode child);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_child_by_field_id")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeChildByFieldId(in TSNode node, ushort fieldId, out TSNode child);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_node_child_by_field_name")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int NodeChildByFieldName(in TSNode node, byte* name, uint nameLength, out TSNode child);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_new")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial void TreeCursorNew(in TSNode node, out TSTreeCursor cursor);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_delete")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial void TreeCursorDelete(ref TSTreeCursor cursor);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_current_node")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial void TreeCursorCurrentNode(in TSTreeCursor cursor, out TSNode node);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_goto_first_child")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial int TreeCursorGotoFirstChild(ref TSTreeCursor cursor);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_goto_next_sibling")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	internal static partial int TreeCursorGotoNextSibling(ref TSTreeCursor cursor);

	[LibraryImport(LibraryName, EntryPoint = "wf_ts_tree_cursor_goto_parent")]
	[DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories)]
	[UnmanagedCallConv(CallConvs = [typeof(CallConvSuppressGCTransition)])]
	internal static partial int TreeCursorGotoParent(ref TSTreeCursor cursor);
}
