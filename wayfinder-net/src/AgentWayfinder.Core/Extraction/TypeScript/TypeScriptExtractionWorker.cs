using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.TypeScript;

public sealed partial class TypeScriptExtractionWorker : IExtractionWorker
{
	private const int MaxDynamicSpecifierCandidates = 100;

	private TreeSitterParser? _typeScriptParser;
	private TreeSitterParser? _tsxParser;
	private bool _disposed;

	public TypeScriptExtractionWorker()
	{
		var tsParser = new TreeSitterParser();
		try
		{
			tsParser.SetLanguage(TreeSitterLanguage.TypeScript());
			var tsxParser = new TreeSitterParser();
			try
			{
				tsxParser.SetLanguage(TreeSitterLanguage.Tsx());
				_typeScriptParser = tsParser;
				_tsxParser = tsxParser;
			}
			catch
			{
				tsxParser.Dispose();
				throw;
			}
		}
		catch
		{
			tsParser.Dispose();
			throw;
		}
	}

	public Contribution Extract(SourceInput source)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (string.IsNullOrEmpty(source.ProjectId))
		{
			throw new ArgumentException("TypeScript source project ID is empty.", nameof(source));
		}
		if (string.IsNullOrEmpty(source.SourcePath))
		{
			throw new ArgumentException("TypeScript source path is empty.", nameof(source));
		}

		var isTsx = string.Equals(ExtractorMetadata.GetExtension(source.SourcePath), ".tsx", StringComparison.Ordinal);
		var parser = isTsx ? _tsxParser : _typeScriptParser;
		ObjectDisposedException.ThrowIf(parser is null, this);

		var grammar = isTsx ? TypeScriptGrammarTable.Tsx : TypeScriptGrammarTable.TypeScript;
		var contents = source.Contents.Span;

		using var tree = ParseWithRecovery(parser, contents);
		var root = tree.RootNode;
		if (TreeSitterNative.NodeHasError(in root) != 0)
		{
			throw CreateParseException(source.SourcePath, in root);
		}

		var fileHash = ComputeFileHash(contents);
		var fileEvidence = EvidenceFor(source.SourcePath, fileHash, in root);
		var fileId = NodeId.Create("file", fileEvidence.Span);

		var nodes = new List<Node>(16)
		{
			new(source.ProjectId, "project", source.ProjectId, source.ProjectId, fileEvidence),
			new(fileId, "file", source.SourcePath, source.SourcePath, fileEvidence),
		};
		var edges = new List<Edge>(16)
		{
			new(source.ProjectId, fileId, "contains", fileEvidence),
		};

		var declarations = new List<Declaration>();
		var moduleReferences = new List<UnresolvedReference>();
		var diagnostics = new List<Diagnostic>();
		var exports = new List<TSNode>();

		AnalyzeTree(
			grammar,
			contents,
			source.SourcePath,
			fileHash,
			fileId,
			in root,
			nodes,
			edges,
			declarations,
			moduleReferences,
			diagnostics,
			exports);

		AppendLocalReferences(grammar, contents, source.SourcePath, fileHash, declarations, edges);

		var symbolReferences = new List<SymbolReference>();
		CollectSymbolReferences(grammar, contents, source.SourcePath, fileHash, declarations, symbolReferences);
		CollectCallReferences(grammar, contents, source.SourcePath, fileHash, declarations, symbolReferences);

		var exportedSurfaces = CollectExportedSurfaces(grammar, contents, exports, declarations);
		var facts = new Facts(nodes, edges);
		var catalogUnits = TypeScriptCatalogUnits.Build(source, facts);

		return Contribution.Create(
			TypeScriptKinds.ExtractorVocabulary,
			new ContributionInput
			{
				ProjectId = source.ProjectId,
				SourcePath = source.SourcePath,
				Metadata = TypeScriptKinds.Metadata,
				Facts = facts,
				CatalogUnits = catalogUnits,
				CatalogUnitsOmitted = source.OmitCatalogUnits,
				UnresolvedReferences = moduleReferences,
				SymbolReferences = symbolReferences,
				ExportedSurfaces = exportedSurfaces,
				Diagnostics = diagnostics,
			});
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_typeScriptParser?.Dispose();
		_typeScriptParser = null;
		_tsxParser?.Dispose();
		_tsxParser = null;
	}

	private static TreeSitterTree ParseWithRecovery(TreeSitterParser parser, ReadOnlySpan<byte> contents)
	{
		var tree = parser.ParseUtf8(contents);
		var root = tree.RootNode;
		if (TreeSitterNative.NodeHasError(in root) == 0)
		{
			return tree;
		}

		var rented = ArrayPool<byte>.Shared.Rent(Math.Max(contents.Length, 1));
		try
		{
			var recoveredSpan = rented.AsSpan(0, contents.Length);
			contents.CopyTo(recoveredSpan);

			var text = Encoding.UTF8.GetString(contents);
			if (Encoding.UTF8.GetByteCount(text) != contents.Length)
			{
				return tree;
			}

			var recovered = RecoverTypeQueryCallArguments(text, contents, recoveredSpan);
			recovered |= RecoverTypeOnlyStarReExports(text, contents, recoveredSpan);
			if (!recovered)
			{
				return tree;
			}

			var recoveredTree = parser.ParseUtf8(recoveredSpan);
			var recoveredRoot = recoveredTree.RootNode;
			if (TreeSitterNative.NodeHasError(in recoveredRoot) != 0)
			{
				recoveredTree.Dispose();
				return tree;
			}

			tree.Dispose();
			return recoveredTree;
		}
		catch
		{
			tree.Dispose();
			throw;
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(rented);
		}
	}

	private static bool RecoverTypeQueryCallArguments(string text, ReadOnlySpan<byte> originalBytes, System.Span<byte> target)
	{
		if (!text.Contains("typeof", StringComparison.Ordinal))
		{
			return false;
		}

		var found = false;
		foreach (ValueMatch match in TypeQueryCallRegex().EnumerateMatches(text))
		{
			var byteStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, match.Index));
			var byteLen = Encoding.UTF8.GetByteCount(text.AsSpan(match.Index, match.Length));
			var byteEnd = byteStart + byteLen;
			if (byteEnd > target.Length || byteLen < "unknown"u8.Length || !TypeQueryCallIsTypeArgument(originalBytes, byteStart, byteEnd))
			{
				continue;
			}

			for (var i = byteStart; i < byteEnd; i++)
			{
				if (target[i] != (byte)'\n' && target[i] != (byte)'\r')
				{
					target[i] = (byte)' ';
				}
			}

			"unknown"u8.CopyTo(target[byteStart..]);
			found = true;
		}

		return found;
	}

	private static bool RecoverTypeOnlyStarReExports(string text, ReadOnlySpan<byte> originalBytes, System.Span<byte> target)
	{
		if (!text.Contains("export", StringComparison.Ordinal))
		{
			return false;
		}

		var found = false;
		foreach (Match match in TypeOnlyStarReExportRegex().Matches(text))
		{
			var typeGroup = match.Groups["typeKeyword"];
			if (!typeGroup.Success)
			{
				continue;
			}

			var byteStart = Encoding.UTF8.GetByteCount(text.AsSpan(0, typeGroup.Index));
			var byteLen = Encoding.UTF8.GetByteCount(text.AsSpan(typeGroup.Index, typeGroup.Length));
			for (var i = byteStart; i < byteStart + byteLen && i < originalBytes.Length; i++)
			{
				target[i] = (byte)' ';
			}

			found = true;
		}

		return found;
	}

	private static bool TypeQueryCallIsTypeArgument(ReadOnlySpan<byte> contents, int start, int end)
	{
		var before = start - 1;
		while (before >= 0 && IsAsciiWhitespace(contents[before]))
		{
			before--;
		}
		var after = end;
		while (after < contents.Length && IsAsciiWhitespace(contents[after]))
		{
			after++;
		}
		return before >= 0 && contents[before] == (byte)'<' && after < contents.Length && contents[after] == (byte)'>';
	}

	private static bool IsAsciiWhitespace(byte value) =>
		value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r';

	private static unsafe InvalidOperationException CreateParseException(string sourcePath, in TSNode root)
	{
		if (!TryFindFirstParseErrorNode(in root, out var errorNode))
		{
			return new InvalidOperationException($"parse TypeScript source \"{sourcePath}\": parser reported an unspecified error");
		}

		TreeSitterNative.NodeSpan(
			in errorNode,
			out var startRow,
			out var startCol,
			out var endRow,
			out var endCol,
			out _,
			out _);
		var typePtr = TreeSitterNative.NodeType(in errorNode);
		var reason = typePtr is null ? "ERROR" : (Marshal.PtrToStringUTF8((nint)typePtr) ?? "ERROR");
		if (TreeSitterNative.NodeIsMissing(in errorNode) != 0)
		{
			reason = "missing " + reason;
		}

		return new InvalidOperationException(string.Create(
			CultureInfo.InvariantCulture,
			$"parse TypeScript source \"{sourcePath}\" at {startRow + 1}:{startCol + 1}-{endRow + 1}:{endCol + 1}: {reason}"));
	}

	private static bool TryFindFirstParseErrorNode(in TSNode node, out TSNode errorNode)
	{
		if (TreeSitterNative.NodeIsError(in node) != 0 || TreeSitterNative.NodeIsMissing(in node) != 0)
		{
			errorNode = node;
			return true;
		}

		using var cursor = new TreeSitterCursor(in node);
		if (cursor.GotoFirstChild())
		{
			do
			{
				var child = cursor.CurrentNode;
				if (TryFindFirstParseErrorNode(in child, out errorNode))
				{
					return true;
				}
			}
			while (cursor.GotoNextSibling());
		}

		errorNode = default;
		return false;
	}

	private static void AnalyzeTree(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string fileId,
		in TSNode root,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations,
		List<UnresolvedReference> moduleReferences,
		List<Diagnostic> diagnostics,
		List<TSNode> exports)
	{
		var cursor = new TreeSitterCursor(in root);
		try
		{
			VisitAnalyze(
				ref cursor,
				grammar,
				contents,
				sourcePath,
				fileHash,
				fileId,
				fileId,
				sourcePath,
				nodes,
				edges,
				declarations,
				moduleReferences,
				diagnostics,
				exports);
		}
		finally
		{
			cursor.Dispose();
		}
	}

	private static void VisitAnalyze(
		ref TreeSitterCursor cursor,
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string fileId,
		string parentId,
		string parentName,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations,
		List<UnresolvedReference> moduleReferences,
		List<Diagnostic> diagnostics,
		List<TSNode> exports)
	{
		var node = cursor.CurrentNode;
		var nodeKind = grammar.GetKind(in node);

		if (TryGetModuleReferenceKind(grammar, contents, in node, nodeKind, out var refKind))
		{
			var specifiers = ExtractModuleSpecifiers(grammar, contents, in node, nodeKind, out var diagnostic);
			if (diagnostic is not null)
			{
				diagnostics.Add(new Diagnostic(
					DiagnosticSeverity.Warning,
					$"TypeScript dynamic module specifier in \"{sourcePath}\" {diagnostic}"));
			}
			if (specifiers is not null)
			{
				var bindings = ExtractModuleBindings(grammar, contents, in node, nodeKind);
				for (var i = 0; i < specifiers.Count; i++)
				{
					var spec = specifiers[i];
					moduleReferences.Add(new UnresolvedReference(fileId, spec.Target, refKind, spec.Ambiguous, bindings));
				}
			}
		}

		if (nodeKind == TsNodeKind.ExportStatement)
		{
			exports.Add(node);
		}

		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			var declNodeKind = TypeScriptGrammarTable.TryGetDeclarationKind(childKind);
			if (declNodeKind is null || TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldName, out var nameNode) == 0)
			{
				VisitAnalyze(
					ref cursor,
					grammar,
					contents,
					sourcePath,
					fileHash,
					fileId,
					parentId,
					parentName,
					nodes,
					edges,
					declarations,
					moduleReferences,
					diagnostics,
					exports);
				continue;
			}

			TreeSitterNative.NodeSpan(
				in child,
				out var startRow,
				out var startCol,
				out var endRow,
				out var endCol,
				out var childStartByte,
				out var childEndByte);
			var evidence = new FactEvidence(
				new Span(sourcePath, (int)startRow + 1, (int)startCol + 1, (int)endRow + 1, (int)endCol + 1),
				fileHash,
				TypeScriptKinds.ExtractorEvidenceName,
				TypeScriptKinds.Provenance,
				Confidence.Extracted);

			var declarationId = NodeId.Create(declNodeKind, evidence.Span);
			var nameStart = TreeSitterNative.NodeStartByte(in nameNode);
			var nameEnd = TreeSitterNative.NodeEndByte(in nameNode);
			var declarationName = ReadUtf8Text(contents, nameStart, nameEnd);
			var qualifiedName = QualifyName(sourcePath, parentName, declarationName);

			nodes.Add(new Node(declarationId, declNodeKind, declarationName, qualifiedName, evidence));
			edges.Add(new Edge(parentId, declarationId, "defines", evidence));
			declarations.Add(new Declaration(
				declarationId,
				declarationName,
				child,
				childKind,
				childStartByte,
				childEndByte,
				nameStart,
				nameEnd));

			VisitAnalyze(
				ref cursor,
				grammar,
				contents,
				sourcePath,
				fileHash,
				fileId,
				declarationId,
				qualifiedName,
				nodes,
				edges,
				declarations,
				moduleReferences,
				diagnostics,
				exports);
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static string QualifyName(string sourcePath, string parentQualifiedName, string name) =>
		string.Equals(parentQualifiedName, sourcePath, StringComparison.Ordinal)
			? string.Concat(sourcePath, "::", name)
			: string.Concat(parentQualifiedName, ".", name);

	private static void AppendLocalReferences(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		List<Declaration> declarations,
		List<Edge> edges)
	{
		if (declarations.Count == 0)
		{
			return;
		}

		var byName = new Dictionary<string, string>(declarations.Count, StringComparer.Ordinal);
		var declarationNames = new Dictionary<uint, uint>(declarations.Count);
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			byName[decl.Name] = decl.Id;
			declarationNames[decl.NameStart] = decl.NameEnd;
		}

		var lookup = byName.GetAlternateLookup<ReadOnlySpan<char>>();
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			var declNode = decl.Node;
			var cursor = new TreeSitterCursor(in declNode);
			try
			{
				AppendReferencesFromCursor(
					ref cursor,
					grammar,
					contents,
					sourcePath,
					fileHash,
					decl.Id,
					lookup,
					declarationNames,
					edges);
			}
			finally
			{
				cursor.Dispose();
			}
		}
	}

	private static void AppendReferencesFromCursor(
		ref TreeSitterCursor cursor,
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string sourceId,
		Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> byName,
		Dictionary<uint, uint> declarationNames,
		List<Edge> edges)
	{
		if (!cursor.GotoFirstChild())
		{
			return;
		}

		System.Span<char> nameBuffer = stackalloc char[128];

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			if (TypeScriptGrammarTable.IsDeclaration(childKind))
			{
				continue;
			}

			if (childKind is TsNodeKind.Identifier or TsNodeKind.TypeIdentifier)
			{
				var startByte = TreeSitterNative.NodeStartByte(in child);
				var endByte = TreeSitterNative.NodeEndByte(in child);
				if (!(declarationNames.TryGetValue(startByte, out var declEnd) && declEnd == endByte))
				{
					var utf8 = contents.Slice((int)startByte, (int)(endByte - startByte));
					if (TryLookupIdentifier(byName, utf8, nameBuffer, out var targetId))
					{
						edges.Add(new Edge(sourceId, targetId, "references", EvidenceFor(sourcePath, fileHash, in child)));
					}
				}
			}

			AppendReferencesFromCursor(
				ref cursor,
				grammar,
				contents,
				sourcePath,
				fileHash,
				sourceId,
				byName,
				declarationNames,
				edges);
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static bool TryLookupIdentifier(
		Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> byName,
		ReadOnlySpan<byte> utf8,
		System.Span<char> stackBuffer,
		out string targetId)
	{
		if (utf8.Length <= stackBuffer.Length)
		{
			var charCount = Encoding.UTF8.GetChars(utf8, stackBuffer);
			return byName.TryGetValue(stackBuffer[..charCount], out targetId!);
		}

		var text = Encoding.UTF8.GetString(utf8);
		return byName.TryGetValue(text.AsSpan(), out targetId!);
	}

	private static void CollectSymbolReferences(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		List<Declaration> declarations,
		List<SymbolReference> references)
	{
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			if (decl.Kind == TsNodeKind.ClassDeclaration)
			{
				AppendClassHeritageReferences(grammar, contents, sourcePath, fileHash, in decl, references);
			}
			else if (decl.Kind == TsNodeKind.InterfaceDeclaration)
			{
				AppendInterfaceHeritageReferences(grammar, contents, sourcePath, fileHash, in decl, references);
			}
		}
	}

	private static void AppendClassHeritageReferences(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in Declaration decl,
		List<SymbolReference> references)
	{
		var declNode = decl.Node;
		var cursor = new TreeSitterCursor(in declNode);
		try
		{
			if (!cursor.GotoFirstChild())
			{
				return;
			}

			do
			{
				var heritage = cursor.CurrentNode;
				if (TreeSitterNative.NodeIsNamed(in heritage) == 0 || grammar.GetKind(in heritage) != TsNodeKind.ClassHeritage)
				{
					continue;
				}

				if (!cursor.GotoFirstChild())
				{
					continue;
				}

				do
				{
					var clause = cursor.CurrentNode;
					if (TreeSitterNative.NodeIsNamed(in clause) == 0)
					{
						continue;
					}

					var relation = grammar.GetKind(in clause) switch
					{
						TsNodeKind.ExtendsClause => TypeScriptKinds.ExtendsRelation,
						TsNodeKind.ImplementsClause => TypeScriptKinds.ImplementsRelation,
						_ => null,
					};

					if (relation is not null)
					{
						AppendHeritageSymbolReferences(ref cursor, grammar, contents, sourcePath, fileHash, decl.Id, relation, references);
					}
				}
				while (cursor.GotoNextSibling());

				cursor.GotoParent();
			}
			while (cursor.GotoNextSibling());
		}
		finally
		{
			cursor.Dispose();
		}
	}

	private static void AppendInterfaceHeritageReferences(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in Declaration decl,
		List<SymbolReference> references)
	{
		var declNode = decl.Node;
		var cursor = new TreeSitterCursor(in declNode);
		try
		{
			if (!cursor.GotoFirstChild())
			{
				return;
			}

			do
			{
				var clause = cursor.CurrentNode;
				if (TreeSitterNative.NodeIsNamed(in clause) != 0 && grammar.GetKind(in clause) == TsNodeKind.ExtendsTypeClause)
				{
					AppendHeritageSymbolReferences(
						ref cursor,
						grammar,
						contents,
						sourcePath,
						fileHash,
						decl.Id,
						TypeScriptKinds.ExtendsRelation,
						references);
				}
			}
			while (cursor.GotoNextSibling());
		}
		finally
		{
			cursor.Dispose();
		}
	}

	private static void AppendHeritageSymbolReferences(
		ref TreeSitterCursor cursor,
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string sourceId,
		string relation,
		List<SymbolReference> references)
	{
		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			if (childKind == TsNodeKind.TypeArguments)
			{
				continue;
			}

			if (childKind is TsNodeKind.TypeIdentifier or TsNodeKind.Identifier)
			{
				references.Add(new SymbolReference(
					sourceId,
					ReadNodeText(contents, in child),
					string.Empty,
					relation,
					EvidenceFor(sourcePath, fileHash, in child)));
				continue;
			}

			AppendHeritageSymbolReferences(ref cursor, grammar, contents, sourcePath, fileHash, sourceId, relation, references);
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static void CollectCallReferences(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		List<Declaration> declarations,
		List<SymbolReference> references)
	{
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			if (decl.Kind is not (TsNodeKind.FunctionDeclaration or TsNodeKind.MethodDefinition))
			{
				continue;
			}

			var declNode = decl.Node;
			var cursor = new TreeSitterCursor(in declNode);
			try
			{
				AppendCallReferences(ref cursor, grammar, contents, sourcePath, fileHash, decl.Id, references);
			}
			finally
			{
				cursor.Dispose();
			}
		}
	}

	private static void AppendCallReferences(
		ref TreeSitterCursor cursor,
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string sourceId,
		List<SymbolReference> references)
	{
		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			if (TypeScriptGrammarTable.IsDeclaration(childKind))
			{
				continue;
			}

			if (childKind == TsNodeKind.CallExpression &&
				TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldFunction, out var functionNode) != 0 &&
				grammar.GetKind(in functionNode) == TsNodeKind.Identifier)
			{
				references.Add(new SymbolReference(
					sourceId,
					ReadNodeText(contents, in functionNode),
					string.Empty,
					TypeScriptKinds.CallsRelation,
					EvidenceFor(sourcePath, fileHash, in functionNode)));
			}

			AppendCallReferences(ref cursor, grammar, contents, sourcePath, fileHash, sourceId, references);
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static bool TryGetModuleReferenceKind(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		TsNodeKind nodeKind,
		out string kind)
	{
		switch (nodeKind)
		{
			case TsNodeKind.ImportStatement:
				kind = ModuleReferenceKind.Import;
				return true;

			case TsNodeKind.ExportStatement:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldSource, out _) == 0)
				{
					kind = string.Empty;
					return false;
				}
				kind = ModuleReferenceKind.ReExport;
				return true;

			case TsNodeKind.CallExpression:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldFunction, out var fnNode) == 0 ||
					TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldArguments, out var argsNode) == 0 ||
					TreeSitterNative.NodeNamedChildCount(in argsNode) != 1)
				{
					kind = string.Empty;
					return false;
				}

				var fnSpan = SliceNodeBytes(contents, in fnNode);
				if (fnSpan.SequenceEqual("import"u8))
				{
					kind = ModuleReferenceKind.Import;
					return true;
				}
				if (fnSpan.SequenceEqual("require"u8))
				{
					kind = ModuleReferenceKind.Require;
					return true;
				}

				kind = string.Empty;
				return false;

			default:
				kind = string.Empty;
				return false;
		}
	}

	private static List<ModuleSpecifier>? ExtractModuleSpecifiers(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		TsNodeKind nodeKind,
		out string? diagnostic)
	{
		diagnostic = null;
		if (nodeKind != TsNodeKind.CallExpression)
		{
			if (!TryExtractStaticModuleSpecifier(grammar, contents, in node, nodeKind, out var target))
			{
				return null;
			}
			return [new ModuleSpecifier(target, false)];
		}

		if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldArguments, out var argsNode) == 0 ||
			TreeSitterNative.NodeNamedChild(in argsNode, 0, out var firstArg) == 0)
		{
			diagnostic = "is unbounded";
			return null;
		}

		var targets = ExtractStringSpecifierCandidates(grammar, contents, in firstArg, out var dynamic, out var status);
		if (status is not null)
		{
			diagnostic = status;
			return null;
		}

		if (targets.Count > MaxDynamicSpecifierCandidates)
		{
			diagnostic = string.Create(
				CultureInfo.InvariantCulture,
				$"exceeds the limit of {MaxDynamicSpecifierCandidates} candidates");
			return null;
		}

		var result = new List<ModuleSpecifier>(targets.Count);
		for (var i = 0; i < targets.Count; i++)
		{
			result.Add(new ModuleSpecifier(targets[i], dynamic));
		}
		return result;
	}

	private static bool TryExtractStaticModuleSpecifier(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		TsNodeKind nodeKind,
		out string target)
	{
		TSNode specifier;
		if (nodeKind == TsNodeKind.String)
		{
			specifier = node;
		}
		else if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldSource, out specifier) == 0 ||
			grammar.GetKind(in specifier) != TsNodeKind.String)
		{
			target = string.Empty;
			return false;
		}

		return TryUnquoteJsString(SliceNodeBytes(contents, in specifier), out target);
	}

	private static List<string> ExtractStringSpecifierCandidates(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		out bool dynamic,
		out string? status)
	{
		var kind = grammar.GetKind(in node);
		if (kind == TsNodeKind.String)
		{
			if (!TryUnquoteJsString(SliceNodeBytes(contents, in node), out var target))
			{
				dynamic = false;
				status = "is unsupported";
				return [];
			}
			dynamic = false;
			status = null;
			return [target];
		}

		switch (kind)
		{
			case TsNodeKind.ParenthesizedExpression:
				if (TreeSitterNative.NodeNamedChildCount(in node) != 1 ||
					TreeSitterNative.NodeNamedChild(in node, 0, out var inner) == 0)
				{
					dynamic = false;
					status = "is unsupported";
					return [];
				}
				return ExtractStringSpecifierCandidates(grammar, contents, in inner, out dynamic, out status);

			case TsNodeKind.TernaryExpression:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldConsequence, out var consequence) == 0 ||
					TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldAlternative, out var alternative) == 0)
				{
					dynamic = false;
					status = "is unsupported";
					return [];
				}

				var left = ExtractStringSpecifierCandidates(grammar, contents, in consequence, out _, out status);
				if (status is not null)
				{
					dynamic = false;
					return [];
				}

				var right = ExtractStringSpecifierCandidates(grammar, contents, in alternative, out _, out status);
				if (status is not null)
				{
					dynamic = false;
					return [];
				}

				left.AddRange(right);
				dynamic = true;
				status = null;
				return DeduplicateSpecifiers(left);

			case TsNodeKind.BinaryExpression:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldLeft, out var leftNode) == 0 ||
					TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldRight, out var rightNode) == 0)
				{
					dynamic = false;
					status = "is unbounded";
					return [];
				}

				var leftEnd = (int)TreeSitterNative.NodeEndByte(in leftNode);
				var rightStart = (int)TreeSitterNative.NodeStartByte(in rightNode);
				if (rightStart < leftEnd || !IsPlusOperator(contents.Slice(leftEnd, rightStart - leftEnd)))
				{
					dynamic = false;
					status = "is unbounded";
					return [];
				}

				var leftTargets = ExtractStringSpecifierCandidates(grammar, contents, in leftNode, out _, out status);
				if (status is not null)
				{
					dynamic = false;
					return [];
				}

				var rightTargets = ExtractStringSpecifierCandidates(grammar, contents, in rightNode, out _, out status);
				if (status is not null)
				{
					dynamic = false;
					return [];
				}

				var combined = new List<string>(leftTargets.Count * rightTargets.Count);
				for (var i = 0; i < leftTargets.Count; i++)
				{
					for (var j = 0; j < rightTargets.Count; j++)
					{
						combined.Add(leftTargets[i] + rightTargets[j]);
					}
				}

				var unique = DeduplicateSpecifiers(combined);
				dynamic = combined.Count > 1;
				status = null;
				return unique;

			default:
				dynamic = false;
				status = "is unbounded";
				return [];
		}
	}

	private static bool IsPlusOperator(ReadOnlySpan<byte> opBytes)
	{
		var start = 0;
		var end = opBytes.Length;
		while (start < end && IsAsciiWhitespace(opBytes[start]))
		{
			start++;
		}
		while (end > start && IsAsciiWhitespace(opBytes[end - 1]))
		{
			end--;
		}
		return end - start == 1 && opBytes[start] == (byte)'+';
	}

	private static List<string> DeduplicateSpecifiers(List<string> specifiers)
	{
		var seen = new HashSet<string>(specifiers.Count, StringComparer.Ordinal);
		var unique = new List<string>(specifiers.Count);
		for (var i = 0; i < specifiers.Count; i++)
		{
			if (seen.Add(specifiers[i]))
			{
				unique.Add(specifiers[i]);
			}
		}
		return unique;
	}

	private static List<ModuleBinding> ExtractModuleBindings(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		TsNodeKind nodeKind)
	{
		if (nodeKind == TsNodeKind.ImportStatement)
		{
			List<ModuleBinding>? bindings = null;
			using var cursor = new TreeSitterCursor(in node);
			if (cursor.GotoFirstChild())
			{
				do
				{
					var clause = cursor.CurrentNode;
					if (TreeSitterNative.NodeIsNamed(in clause) == 0 || grammar.GetKind(in clause) != TsNodeKind.ImportClause)
					{
						continue;
					}

					if (!cursor.GotoFirstChild())
					{
						continue;
					}

					do
					{
						var binding = cursor.CurrentNode;
						if (TreeSitterNative.NodeIsNamed(in binding) == 0)
						{
							continue;
						}

						switch (grammar.GetKind(in binding))
						{
							case TsNodeKind.Identifier:
								bindings ??= new List<ModuleBinding>();
								bindings.Add(new ModuleBinding("default", string.Empty, ReadNodeText(contents, in binding)));
								break;

							case TsNodeKind.NamedImports:
								if (cursor.GotoFirstChild())
								{
									do
									{
										var specifier = cursor.CurrentNode;
										if (TreeSitterNative.NodeIsNamed(in specifier) == 0)
										{
											continue;
										}
										if (TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldName, out var nameNode) != 0)
										{
											var localName = TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldAlias, out var aliasNode) != 0
												? ReadNodeText(contents, in aliasNode)
												: string.Empty;
											bindings ??= new List<ModuleBinding>();
											bindings.Add(new ModuleBinding(ReadNodeText(contents, in nameNode), string.Empty, localName));
										}
									}
									while (cursor.GotoNextSibling());
									cursor.GotoParent();
								}
								break;

							case TsNodeKind.NamespaceImport:
								bindings ??= new List<ModuleBinding>();
								bindings.Add(new ModuleBinding("*", string.Empty, string.Empty));
								break;
						}
					}
					while (cursor.GotoNextSibling());
					cursor.GotoParent();
				}
				while (cursor.GotoNextSibling());
			}

			return bindings is null ? [] : bindings;
		}

		if (nodeKind == TsNodeKind.ExportStatement)
		{
			List<ModuleBinding>? bindings = null;
			using var cursor = new TreeSitterCursor(in node);
			if (cursor.GotoFirstChild())
			{
				do
				{
					var clause = cursor.CurrentNode;
					if (TreeSitterNative.NodeIsNamed(in clause) == 0)
					{
						continue;
					}

					var clauseKind = grammar.GetKind(in clause);
					if (clauseKind == TsNodeKind.ExportClause)
					{
						if (cursor.GotoFirstChild())
						{
							do
							{
								var specifier = cursor.CurrentNode;
								if (TreeSitterNative.NodeIsNamed(in specifier) == 0)
								{
									continue;
								}
								if (TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldName, out var nameNode) != 0)
								{
									var importedName = ReadNodeText(contents, in nameNode);
									var exportedName = TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldAlias, out var aliasNode) != 0
										? ReadNodeText(contents, in aliasNode)
										: importedName;
									bindings ??= new List<ModuleBinding>();
									bindings.Add(new ModuleBinding(importedName, exportedName, string.Empty));
								}
							}
							while (cursor.GotoNextSibling());
							cursor.GotoParent();
						}
					}
					else if (clauseKind == TsNodeKind.NamespaceExport)
					{
						var exportedName = TreeSitterNative.NodeNamedChild(in clause, 0, out var firstNamed) != 0
							? ReadNodeText(contents, in firstNamed)
							: "*";
						bindings ??= new List<ModuleBinding>();
						bindings.Add(new ModuleBinding("*", exportedName, string.Empty));
					}
				}
				while (cursor.GotoNextSibling());
			}

			if (bindings is null && StartsWithTrimmed(SliceNodeBytes(contents, in node), "export *"u8))
			{
				return [new ModuleBinding("*", "*", string.Empty)];
			}

			return bindings is null ? [] : bindings;
		}

		return [];
	}

	private static List<ExportedSurface> CollectExportedSurfaces(
		TypeScriptGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		List<TSNode> exports,
		List<Declaration> declarations)
	{
		if (exports.Count == 0 || declarations.Count == 0)
		{
			return [];
		}

		// Ensure declarations are sorted by StartByte (preserving DFS order on ties).
		var sortedDeclarations = declarations;
		var isSorted = true;
		for (var i = 1; i < sortedDeclarations.Count; i++)
		{
			if (sortedDeclarations[i].StartByte < sortedDeclarations[i - 1].StartByte)
			{
				isSorted = false;
				break;
			}
		}
		if (!isSorted)
		{
			sortedDeclarations = [.. declarations.OrderBy(static d => d.StartByte)];
		}

		Dictionary<string, Declaration>? byName = null;
		var surfaces = new List<ExportedSurface>(exports.Count);
		var seen = new HashSet<(string Name, string NodeId)>();

		for (var i = 0; i < exports.Count; i++)
		{
			var exportNode = exports[i];
			if (TreeSitterNative.NodeChildByFieldId(in exportNode, grammar.FieldDeclaration, out var exportedDecl) != 0)
			{
				var defaultExport = StartsWithTrimmed(SliceNodeBytes(contents, in exportNode), "export default"u8);
				var exportedStart = TreeSitterNative.NodeStartByte(in exportedDecl);
				var exportedEnd = TreeSitterNative.NodeEndByte(in exportedDecl);

				var firstIndex = LowerBoundByStartByte(sortedDeclarations, exportedStart);
				for (var j = firstIndex; j < sortedDeclarations.Count; j++)
				{
					var decl = sortedDeclarations[j];
					if (decl.StartByte > exportedEnd)
					{
						break;
					}
					if (decl.EndByte <= exportedEnd)
					{
						var name = defaultExport ? "default" : decl.Name;
						if (seen.Add((name, decl.Id)))
						{
							surfaces.Add(new ExportedSurface(decl.Id, name));
						}
					}
				}
			}
			else if (TreeSitterNative.NodeChildByFieldId(in exportNode, grammar.FieldSource, out _) == 0)
			{
				byName ??= BuildDeclarationNameMap(sortedDeclarations);
				using var cursor = new TreeSitterCursor(in exportNode);
				if (cursor.GotoFirstChild())
				{
					do
					{
						var clause = cursor.CurrentNode;
						if (TreeSitterNative.NodeIsNamed(in clause) == 0 || grammar.GetKind(in clause) != TsNodeKind.ExportClause)
						{
							continue;
						}

						if (!cursor.GotoFirstChild())
						{
							continue;
						}

						do
						{
							var specifier = cursor.CurrentNode;
							if (TreeSitterNative.NodeIsNamed(in specifier) == 0 ||
								TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldName, out var nameNode) == 0)
							{
								continue;
							}

							var rawName = ReadNodeText(contents, in nameNode);
							if (byName.TryGetValue(rawName, out var decl))
							{
								var exportedName = TreeSitterNative.NodeChildByFieldId(in specifier, grammar.FieldAlias, out var aliasNode) != 0
									? ReadNodeText(contents, in aliasNode)
									: rawName;
								if (seen.Add((exportedName, decl.Id)))
								{
									surfaces.Add(new ExportedSurface(decl.Id, exportedName));
								}
							}
						}
						while (cursor.GotoNextSibling());
						cursor.GotoParent();
					}
					while (cursor.GotoNextSibling());
				}
			}
		}

		return surfaces;
	}

	private static Dictionary<string, Declaration> BuildDeclarationNameMap(List<Declaration> declarations)
	{
		var byName = new Dictionary<string, Declaration>(declarations.Count, StringComparer.Ordinal);
		for (var i = 0; i < declarations.Count; i++)
		{
			byName[declarations[i].Name] = declarations[i];
		}
		return byName;
	}

	private static int LowerBoundByStartByte(List<Declaration> declarations, uint startByte)
	{
		var lo = 0;
		var hi = declarations.Count;
		while (lo < hi)
		{
			var mid = lo + ((hi - lo) / 2);
			if (declarations[mid].StartByte < startByte)
			{
				lo = mid + 1;
			}
			else
			{
				hi = mid;
			}
		}
		return lo;
	}

	private static bool StartsWithTrimmed(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> prefix)
	{
		var i = 0;
		while (i < bytes.Length && IsAsciiWhitespace(bytes[i]))
		{
			i++;
		}
		return bytes[i..].StartsWith(prefix);
	}

	private static bool TryUnquoteJsString(ReadOnlySpan<byte> raw, out string value)
	{
		if (raw.Length < 2)
		{
			value = string.Empty;
			return false;
		}

		var quote = raw[0];
		if ((quote != (byte)'\'' && quote != (byte)'"') || raw[^1] != quote)
		{
			value = string.Empty;
			return false;
		}

		var inner = raw[1..^1];
		if (inner.IndexOf((byte)'\\') < 0)
		{
			value = Encoding.UTF8.GetString(inner);
			return true;
		}

		var decoded = Encoding.UTF8.GetString(inner);
		var builder = new StringBuilder(decoded.Length);
		for (var i = 0; i < decoded.Length; i++)
		{
			var ch = decoded[i];
			if (ch != '\\')
			{
				builder.Append(ch);
				continue;
			}

			if (i + 1 >= decoded.Length)
			{
				value = string.Empty;
				return false;
			}

			var esc = decoded[++i];
			switch (esc)
			{
				case '\\':
				case '\'':
				case '"':
					builder.Append(esc);
					break;
				case 'n':
					builder.Append('\n');
					break;
				case 'r':
					builder.Append('\r');
					break;
				case 't':
					builder.Append('\t');
					break;
				case 'b':
					builder.Append('\b');
					break;
				case 'f':
					builder.Append('\f');
					break;
				case 'v':
					builder.Append('\v');
					break;
				case '0':
					builder.Append('\0');
					break;
				case 'x':
					if (i + 2 >= decoded.Length ||
						!int.TryParse(decoded.AsSpan(i + 1, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var hexByte))
					{
						value = string.Empty;
						return false;
					}
					builder.Append((char)hexByte);
					i += 2;
					break;
				case 'u':
					if (i + 1 < decoded.Length && decoded[i + 1] == '{')
					{
						var closeBrace = decoded.IndexOf('}', i + 2);
						if (closeBrace < 0 ||
							!int.TryParse(decoded.AsSpan(i + 2, closeBrace - i - 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var codePoint) ||
							!Rune.TryCreate(codePoint, out var rune))
						{
							value = string.Empty;
							return false;
						}
						builder.Append(rune);
						i = closeBrace;
					}
					else
					{
						if (i + 4 >= decoded.Length ||
							!int.TryParse(decoded.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var u16))
						{
							value = string.Empty;
							return false;
						}
						builder.Append((char)u16);
						i += 4;
					}
					break;
				default:
					builder.Append(esc);
					break;
			}
		}

		value = builder.ToString();
		return true;
	}

	private static ReadOnlySpan<byte> SliceNodeBytes(ReadOnlySpan<byte> contents, in TSNode node)
	{
		var start = (int)TreeSitterNative.NodeStartByte(in node);
		var end = (int)TreeSitterNative.NodeEndByte(in node);
		return contents.Slice(start, end - start);
	}

	private static string ReadNodeText(ReadOnlySpan<byte> contents, in TSNode node)
	{
		var start = TreeSitterNative.NodeStartByte(in node);
		var end = TreeSitterNative.NodeEndByte(in node);
		return ReadUtf8Text(contents, start, end);
	}

	private static string ReadUtf8Text(ReadOnlySpan<byte> contents, uint startByte, uint endByte) =>
		Encoding.UTF8.GetString(contents.Slice((int)startByte, (int)(endByte - startByte)));

	private static string ComputeFileHash(ReadOnlySpan<byte> contents)
	{
		System.Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
		SHA256.HashData(contents, hash);
		return "sha256:" + Convert.ToHexStringLower(hash);
	}

	private static FactEvidence EvidenceFor(string sourcePath, string fileHash, in TSNode node)
	{
		TreeSitterNative.NodeSpan(
			in node,
			out var startRow,
			out var startCol,
			out var endRow,
			out var endCol,
			out _,
			out _);
		return new FactEvidence(
			new Span(sourcePath, (int)startRow + 1, (int)startCol + 1, (int)endRow + 1, (int)endCol + 1),
			fileHash,
			TypeScriptKinds.ExtractorEvidenceName,
			TypeScriptKinds.Provenance,
			Confidence.Extracted);
	}

	[GeneratedRegex(@"typeof[\s]+import[\s]*\([\s]*(?:'(?:[^'\\]|\\.)*'|""(?:[^""\\]|\\.)*"")[\s]*\)", RegexOptions.CultureInvariant)]
	private static partial Regex TypeQueryCallRegex();

	[GeneratedRegex(@"\bexport[\s]+(?<typeKeyword>type)[\s]+\*[\s]+from\b", RegexOptions.CultureInvariant)]
	private static partial Regex TypeOnlyStarReExportRegex();

	private readonly record struct Declaration(
		string Id,
		string Name,
		TSNode Node,
		TsNodeKind Kind,
		uint StartByte,
		uint EndByte,
		uint NameStart,
		uint NameEnd);

	private readonly record struct ModuleSpecifier(string Target, bool Ambiguous);
}
