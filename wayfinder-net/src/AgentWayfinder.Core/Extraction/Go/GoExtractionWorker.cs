using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.Go;

public sealed class GoExtractionWorker : IExtractionWorker
{
	private TreeSitterParser? _parser;
	private bool _disposed;

	public GoExtractionWorker()
	{
		var parser = new TreeSitterParser();
		try
		{
			parser.SetLanguage(TreeSitterLanguage.Go());
			_parser = parser;
		}
		catch
		{
			parser.Dispose();
			throw;
		}
	}

	public Contribution Extract(SourceInput source)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);

		if (string.IsNullOrEmpty(source.ProjectId))
		{
			throw new ArgumentException("Go source project ID is empty.", nameof(source));
		}
		if (string.IsNullOrEmpty(source.SourcePath))
		{
			throw new ArgumentException("Go source path is empty.", nameof(source));
		}

		var parser = _parser;
		ObjectDisposedException.ThrowIf(parser is null, this);

		var grammar = GoGrammarTable.Instance;
		var contents = source.Contents.Span;

		using var tree = parser.ParseUtf8(contents);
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

		if (!TryFindPackageClause(grammar, in root, out var packageClause))
		{
			throw new InvalidOperationException($"Go source \"{source.SourcePath}\" has no package clause");
		}
		if (TreeSitterNative.NodeNamedChildCount(in packageClause) != 1 ||
			TreeSitterNative.NodeNamedChild(in packageClause, 0, out var packageNameNode) == 0)
		{
			throw new InvalidOperationException($"Go source \"{source.SourcePath}\" has no package name");
		}

		var packageNameText = ReadNodeText(contents, in packageNameNode);
		var packageEvidence = EvidenceFor(source.SourcePath, fileHash, in packageClause);
		var packageId = NodeId.Create(GoKinds.PackageNodeKind, packageEvidence.Span);
		var packageQualifiedName = string.Concat(source.SourcePath, "::", packageNameText);

		nodes.Add(new Node(packageId, GoKinds.PackageNodeKind, packageNameText, packageQualifiedName, packageEvidence));
		edges.Add(new Edge(fileId, packageId, "defines", packageEvidence));

		var declarations = new List<Declaration>();
		var owners = new List<Declaration>();
		var symbolReferences = new List<SymbolReference>();
		var moduleReferences = CollectModuleReferences(grammar, contents, in root, fileId);

		var rootNamedChildCount = TreeSitterNative.NodeNamedChildCount(in root);
		for (uint childIndex = 0; childIndex < rootNamedChildCount; childIndex++)
		{
			if (TreeSitterNative.NodeNamedChild(in root, childIndex, out var child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			switch (childKind)
			{
				case GoNodeKind.TypeDeclaration:
					ExtractTypeDeclaration(
						grammar,
						contents,
						source.SourcePath,
						fileHash,
						packageId,
						packageQualifiedName,
						in child,
						nodes,
						edges,
						declarations,
						symbolReferences);
					break;

				case GoNodeKind.VarDeclaration:
					AppendVariables(
						grammar,
						contents,
						source.SourcePath,
						fileHash,
						packageId,
						packageQualifiedName,
						in child,
						nodes,
						edges,
						declarations);
					break;

				case GoNodeKind.ConstDeclaration:
					AppendConstants(
						grammar,
						contents,
						source.SourcePath,
						fileHash,
						packageId,
						packageQualifiedName,
						in child,
						nodes,
						edges,
						declarations);
					break;

				case GoNodeKind.FunctionDeclaration:
				case GoNodeKind.MethodDeclaration:
					if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldName, out var nameNode) == 0)
					{
						break;
					}

					var qualifiedName = packageQualifiedName;
					var nodeKind = GoKinds.FunctionNodeKind;
					if (childKind == GoNodeKind.MethodDeclaration)
					{
						if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldReceiver, out var receiverNode) == 0 ||
							!TryGetReceiverTypeName(grammar, contents, in receiverNode, out var receiverType))
						{
							break;
						}
						qualifiedName = string.Concat(qualifiedName, ".", receiverType);
						nodeKind = GoKinds.MethodNodeKind;
					}

					var declaration = AppendDeclaration(
						source.SourcePath,
						fileHash,
						nodes,
						edges,
						packageId,
						qualifiedName,
						nodeKind,
						ReadNodeText(contents, in nameNode),
						in child,
						childKind,
						in nameNode);
					declarations.Add(declaration);
					owners.Add(declaration);
					break;
			}
		}

		var localDeclarations = new Dictionary<string, List<Declaration>>(owners.Count, StringComparer.Ordinal);
		for (var i = 0; i < owners.Count; i++)
		{
			var owner = owners[i];
			var locals = AppendLocalVariables(grammar, contents, source.SourcePath, fileHash, in owner, nodes, edges);
			for (var j = 0; j < locals.Count; j++)
			{
				locals[j] = locals[j] with { Local = true };
			}
			localDeclarations[owner.Id] = locals;
			declarations.AddRange(locals);
		}

		AppendLocalReferences(grammar, contents, source.SourcePath, fileHash, owners, declarations, localDeclarations, edges);

		for (var i = 0; i < owners.Count; i++)
		{
			var owner = owners[i];
			var receiverTypes = CollectReceiverTypesForOwner(grammar, contents, in owner);
			AppendPackageCallReferences(grammar, contents, source.SourcePath, fileHash, in owner, receiverTypes, symbolReferences);
		}

		var facts = new Facts(nodes, edges);
		var catalogUnits = GoCatalogUnits.Build(source, facts);

		return Contribution.Create(
			GoKinds.ExtractorVocabulary,
			new ContributionInput
			{
				ProjectId = source.ProjectId,
				SourcePath = source.SourcePath,
				Metadata = GoKinds.Metadata,
				Facts = facts,
				CatalogUnits = catalogUnits,
				CatalogUnitsOmitted = source.OmitCatalogUnits,
				UnresolvedReferences = moduleReferences,
				SymbolReferences = symbolReferences,
				ExportedSurfaces = CollectExportedSurfaces(declarations),
			});
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_parser?.Dispose();
		_parser = null;
	}

	private static bool TryFindPackageClause(GoGrammarTable grammar, in TSNode root, out TSNode packageClause)
	{
		var count = TreeSitterNative.NodeNamedChildCount(in root);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in root, i, out var child) != 0 &&
				grammar.GetKind(in child) == GoNodeKind.PackageClause)
			{
				packageClause = child;
				return true;
			}
		}

		packageClause = default;
		return false;
	}

	private static void ExtractTypeDeclaration(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string packageId,
		string packageQualifiedName,
		in TSNode typeDecl,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations,
		List<SymbolReference> symbolReferences)
	{
		var specCount = TreeSitterNative.NodeNamedChildCount(in typeDecl);
		for (uint specIndex = 0; specIndex < specCount; specIndex++)
		{
			if (TreeSitterNative.NodeNamedChild(in typeDecl, specIndex, out var specification) == 0)
			{
				continue;
			}
			if (TreeSitterNative.NodeChildByFieldId(in specification, grammar.FieldName, out var nameNode) == 0)
			{
				continue;
			}

			var specKind = grammar.GetKind(in specification);
			var kind = GoKinds.TypeNodeKind;
			var hasTypeNode = false;
			TSNode typeNode = default;

			if (specKind == GoNodeKind.TypeAlias)
			{
				kind = GoKinds.TypeAliasNodeKind;
			}
			else if (specKind != GoNodeKind.TypeSpec)
			{
				continue;
			}
			else if (TreeSitterNative.NodeChildByFieldId(in specification, grammar.FieldType, out typeNode) != 0)
			{
				hasTypeNode = true;
				var typeKind = grammar.GetKind(in typeNode);
				if (typeKind == GoNodeKind.StructType)
				{
					kind = GoKinds.StructNodeKind;
				}
				else if (typeKind == GoNodeKind.InterfaceType)
				{
					kind = GoKinds.InterfaceNodeKind;
				}
			}

			var declaration = AppendDeclaration(
				sourcePath,
				fileHash,
				nodes,
				edges,
				packageId,
				packageQualifiedName,
				kind,
				ReadNodeText(contents, in nameNode),
				in specification,
				specKind,
				in nameNode);
			declarations.Add(declaration);

			if (string.Equals(kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal) && hasTypeNode)
			{
				var elemCount = TreeSitterNative.NodeNamedChildCount(in typeNode);
				for (uint elemIndex = 0; elemIndex < elemCount; elemIndex++)
				{
					if (TreeSitterNative.NodeNamedChild(in typeNode, elemIndex, out var elem) == 0)
					{
						continue;
					}
					var elemKind = grammar.GetKind(in elem);
					if (elemKind == GoNodeKind.MethodElem &&
						TreeSitterNative.NodeChildByFieldId(in elem, grammar.FieldName, out var methodName) != 0)
					{
						var methodNameText = ReadNodeText(contents, in methodName);
						declarations.Add(AppendDeclaration(
							sourcePath,
							fileHash,
							nodes,
							edges,
							declaration.Id,
							declaration.QualifiedName,
							GoKinds.MethodNodeKind,
							methodNameText,
							in elem,
							elemKind,
							in methodName));
					}
				}

				AppendInterfaceMethodReferences(grammar, contents, sourcePath, fileHash, declaration.Id, in typeNode, symbolReferences);
			}
		}
	}

	private static void AppendInterfaceMethodReferences(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string interfaceId,
		in TSNode interfaceType,
		List<SymbolReference> references)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in interfaceType);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in interfaceType, i, out var elem) == 0)
			{
				continue;
			}

			switch (grammar.GetKind(in elem))
			{
				case GoNodeKind.MethodElem:
					if (TreeSitterNative.NodeChildByFieldId(in elem, grammar.FieldName, out var nameNode) != 0)
					{
						references.Add(new SymbolReference(
							interfaceId,
							ReadNodeText(contents, in nameNode),
							string.Empty,
							GoKinds.ImplementsRelation,
							EvidenceFor(sourcePath, fileHash, in nameNode)));
					}
					break;

				case GoNodeKind.TypeElem:
					if (TryFindEmbeddedTypeName(grammar, in elem, out var embeddedName))
					{
						references.Add(new SymbolReference(
							interfaceId,
							ReadNodeText(contents, in embeddedName),
							string.Empty,
							GoKinds.EmbedsRelation,
							EvidenceFor(sourcePath, fileHash, in embeddedName)));
					}
					break;
			}
		}
	}

	private static bool TryFindEmbeddedTypeName(GoGrammarTable grammar, in TSNode node, out TSNode typeName)
	{
		if (grammar.GetKind(in node) == GoNodeKind.TypeIdentifier)
		{
			typeName = node;
			return true;
		}

		var count = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0 &&
				TryFindEmbeddedTypeName(grammar, in child, out typeName))
			{
				return true;
			}
		}

		typeName = default;
		return false;
	}

	private static void AppendVariables(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string parentId,
		string parentQualifiedName,
		in TSNode varDecl,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in varDecl);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in varDecl, i, out var child) != 0 &&
				grammar.GetKind(in child) == GoNodeKind.VarSpec)
			{
				AppendVariablesFromNames(
					grammar,
					contents,
					sourcePath,
					fileHash,
					parentId,
					parentQualifiedName,
					in child,
					nodes,
					edges,
					declarations);
			}
		}
	}

	private static void AppendConstants(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string parentId,
		string parentQualifiedName,
		in TSNode constDecl,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in constDecl);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in constDecl, i, out var spec) == 0 ||
				grammar.GetKind(in spec) != GoNodeKind.ConstSpec)
			{
				continue;
			}

			var nameLimit = uint.MaxValue;
			if (TreeSitterNative.NodeChildByFieldId(in spec, grammar.FieldType, out var typeNode) != 0)
			{
				nameLimit = Math.Min(nameLimit, TreeSitterNative.NodeStartByte(in typeNode));
			}
			if (TreeSitterNative.NodeChildByFieldId(in spec, grammar.FieldValue, out var valueNode) != 0)
			{
				nameLimit = Math.Min(nameLimit, TreeSitterNative.NodeStartByte(in valueNode));
			}

			var specChildCount = TreeSitterNative.NodeNamedChildCount(in spec);
			for (uint j = 0; j < specChildCount; j++)
			{
				if (TreeSitterNative.NodeNamedChild(in spec, j, out var identifier) == 0 ||
					grammar.GetKind(in identifier) != GoNodeKind.Identifier ||
					TreeSitterNative.NodeStartByte(in identifier) >= nameLimit)
				{
					continue;
				}

				var name = ReadNodeText(contents, in identifier);
				if (string.Equals(name, "_", StringComparison.Ordinal))
				{
					continue;
				}

				declarations.Add(AppendDeclaration(
					sourcePath,
					fileHash,
					nodes,
					edges,
					parentId,
					parentQualifiedName,
					GoKinds.ConstantNodeKind,
					name,
					in identifier,
					GoNodeKind.Identifier,
					in identifier));
			}
		}
	}

	private static List<Declaration> AppendLocalVariables(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in Declaration owner,
		List<Node> nodes,
		List<Edge> edges)
	{
		var locals = new List<Declaration>();
		var ownerNode = owner.Node;
		var ownerStart = TreeSitterNative.NodeStartByte(in ownerNode);
		var ownerEnd = TreeSitterNative.NodeEndByte(in ownerNode);
		var cursor = new TreeSitterCursor(in ownerNode);
		try
		{
			VisitLocalVariables(
				ref cursor,
				grammar,
				contents,
				sourcePath,
				fileHash,
				owner.Id,
				owner.QualifiedName,
				ownerStart,
				ownerEnd,
				nodes,
				edges,
				locals);
		}
		finally
		{
			cursor.Dispose();
		}
		return locals;
	}

	private static void VisitLocalVariables(
		ref TreeSitterCursor cursor,
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string ownerId,
		string ownerQualifiedName,
		uint ownerStart,
		uint ownerEnd,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> locals)
	{
		var node = cursor.CurrentNode;
		var kind = grammar.GetKind(in node);
		if ((kind == GoNodeKind.FunctionDeclaration || kind == GoNodeKind.MethodDeclaration) &&
			(TreeSitterNative.NodeStartByte(in node) != ownerStart || TreeSitterNative.NodeEndByte(in node) != ownerEnd))
		{
			return;
		}

		if (kind is GoNodeKind.ShortVarDeclaration or GoNodeKind.VarSpec)
		{
			AppendVariablesFromNames(
				grammar,
				contents,
				sourcePath,
				fileHash,
				ownerId,
				ownerQualifiedName,
				in node,
				nodes,
				edges,
				locals);
		}

		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) != 0)
			{
				VisitLocalVariables(
					ref cursor,
					grammar,
					contents,
					sourcePath,
					fileHash,
					ownerId,
					ownerQualifiedName,
					ownerStart,
					ownerEnd,
					nodes,
					edges,
					locals);
			}
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static void AppendVariablesFromNames(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string parentId,
		string parentQualifiedName,
		in TSNode node,
		List<Node> nodes,
		List<Edge> edges,
		List<Declaration> declarations)
	{
		if (TreeSitterNative.NodeNamedChildCount(in node) == 0 ||
			TreeSitterNative.NodeNamedChild(in node, 0, out var firstNamed) == 0)
		{
			return;
		}

		var identifiers = new List<TSNode>();
		CollectIdentifiersIn(grammar, in firstNamed, identifiers);

		for (var i = 0; i < identifiers.Count; i++)
		{
			var identifier = identifiers[i];
			var name = ReadNodeText(contents, in identifier);
			if (string.Equals(name, "_", StringComparison.Ordinal))
			{
				continue;
			}

			var declaration = AppendDeclaration(
				sourcePath,
				fileHash,
				nodes,
				edges,
				parentId,
				parentQualifiedName,
				GoKinds.VariableNodeKind,
				name,
				in identifier,
				GoNodeKind.Identifier,
				in identifier);
			declaration = declaration with { Callable = IsFunctionValuedVariable(grammar, in node, (uint)i) };
			declarations.Add(declaration);
		}
	}

	private static bool IsFunctionValuedVariable(GoGrammarTable grammar, in TSNode node, uint index)
	{
		if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var varType) != 0 &&
			grammar.GetKind(in varType) == GoNodeKind.FunctionType)
		{
			return true;
		}

		var hasValues = TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldValue, out var values) != 0;
		if (!hasValues)
		{
			hasValues = TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldRight, out values) != 0;
		}

		return hasValues &&
			index < TreeSitterNative.NodeNamedChildCount(in values) &&
			TreeSitterNative.NodeNamedChild(in values, index, out var valueNode) != 0 &&
			grammar.GetKind(in valueNode) == GoNodeKind.FuncLiteral;
	}

	private static void CollectIdentifiersIn(GoGrammarTable grammar, in TSNode node, List<TSNode> identifiers)
	{
		if (grammar.GetKind(in node) == GoNodeKind.Identifier)
		{
			identifiers.Add(node);
			return;
		}

		var count = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0)
			{
				CollectIdentifiersIn(grammar, in child, identifiers);
			}
		}
	}

	private static void AppendLocalReferences(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		List<Declaration> owners,
		List<Declaration> declarations,
		Dictionary<string, List<Declaration>> localDeclarations,
		List<Edge> edges)
	{
		if (owners.Count == 0 || declarations.Count == 0)
		{
			return;
		}

		var packageDeclarations = new List<Declaration>(declarations.Count);
		var declarationNames = new Dictionary<uint, uint>(declarations.Count);
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			declarationNames[decl.NameStart] = decl.NameEnd;
			if (!decl.Local)
			{
				packageDeclarations.Add(decl);
			}
		}

		for (var i = 0; i < owners.Count; i++)
		{
			var owner = owners[i];
			var locals = localDeclarations.TryGetValue(owner.Id, out var list) ? list : null;
			var byName = new Dictionary<string, Declaration>(
				packageDeclarations.Count + (locals?.Count ?? 0),
				StringComparer.Ordinal);
			for (var j = 0; j < packageDeclarations.Count; j++)
			{
				byName[packageDeclarations[j].Name] = packageDeclarations[j];
			}
			if (locals is not null)
			{
				for (var j = 0; j < locals.Count; j++)
				{
					byName[locals[j].Name] = locals[j];
				}
			}

			var lookup = byName.GetAlternateLookup<ReadOnlySpan<char>>();
			var ownerNode = owner.Node;
			var cursor = new TreeSitterCursor(in ownerNode);
			try
			{
				AppendReferencesFromCursor(
					ref cursor,
					grammar,
					contents,
					sourcePath,
					fileHash,
					owner.Id,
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
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string sourceId,
		Dictionary<string, Declaration>.AlternateLookup<ReadOnlySpan<char>> byName,
		Dictionary<uint, uint> declarationNames,
		List<Edge> edges)
	{
		var parent = cursor.CurrentNode;
		var parentKind = grammar.GetKind(in parent);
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
			if (childKind is GoNodeKind.FunctionDeclaration or GoNodeKind.MethodDeclaration)
			{
				continue;
			}

			if (childKind is GoNodeKind.Identifier or GoNodeKind.TypeIdentifier)
			{
				var startByte = TreeSitterNative.NodeStartByte(in child);
				var endByte = TreeSitterNative.NodeEndByte(in child);
				if (!(declarationNames.TryGetValue(startByte, out var declEnd) && declEnd == endByte))
				{
					var utf8 = contents.Slice((int)startByte, (int)(endByte - startByte));
					if (TryLookupDeclaration(byName, utf8, nameBuffer, out var target))
					{
						var evidence = EvidenceFor(sourcePath, fileHash, in child);
						edges.Add(new Edge(sourceId, target.Id, "references", evidence));
						if (IsLocalCallTarget(grammar, in parent, parentKind, startByte, endByte, in target))
						{
							edges.Add(new Edge(sourceId, target.Id, GoKinds.CallsRelation, evidence));
						}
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

	private static bool TryLookupDeclaration(
		Dictionary<string, Declaration>.AlternateLookup<ReadOnlySpan<char>> byName,
		ReadOnlySpan<byte> utf8,
		System.Span<char> stackBuffer,
		out Declaration target)
	{
		if (utf8.Length <= stackBuffer.Length)
		{
			var charCount = Encoding.UTF8.GetChars(utf8, stackBuffer);
			return byName.TryGetValue(stackBuffer[..charCount], out target);
		}

		var text = Encoding.UTF8.GetString(utf8);
		return byName.TryGetValue(text.AsSpan(), out target);
	}

	private static bool IsLocalCallTarget(
		GoGrammarTable grammar,
		in TSNode parent,
		GoNodeKind parentKind,
		uint childStartByte,
		uint childEndByte,
		in Declaration target)
	{
		if (parentKind != GoNodeKind.CallExpression ||
			(!target.Callable && target.NodeKind is not (GoNodeKind.FunctionDeclaration or GoNodeKind.MethodDeclaration)))
		{
			return false;
		}

		return TreeSitterNative.NodeChildByFieldId(in parent, grammar.FieldFunction, out var functionNode) != 0 &&
			grammar.GetKind(in functionNode) == GoNodeKind.Identifier &&
			TreeSitterNative.NodeStartByte(in functionNode) == childStartByte &&
			TreeSitterNative.NodeEndByte(in functionNode) == childEndByte;
	}

	private static Dictionary<string, string> CollectReceiverTypesForOwner(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in Declaration owner)
	{
		var receiverTypes = new Dictionary<string, string>(StringComparer.Ordinal);
		var ownerNode = owner.Node;
		var ownerStart = TreeSitterNative.NodeStartByte(in ownerNode);
		var ownerEnd = TreeSitterNative.NodeEndByte(in ownerNode);
		var cursor = new TreeSitterCursor(in ownerNode);
		try
		{
			VisitReceiverTypes(ref cursor, grammar, contents, ownerStart, ownerEnd, receiverTypes);
		}
		finally
		{
			cursor.Dispose();
		}
		return receiverTypes;
	}

	private static void VisitReceiverTypes(
		ref TreeSitterCursor cursor,
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		uint ownerStart,
		uint ownerEnd,
		Dictionary<string, string> receiverTypes)
	{
		var node = cursor.CurrentNode;
		var kind = grammar.GetKind(in node);
		if ((kind == GoNodeKind.FunctionDeclaration || kind == GoNodeKind.MethodDeclaration) &&
			(TreeSitterNative.NodeStartByte(in node) != ownerStart || TreeSitterNative.NodeEndByte(in node) != ownerEnd))
		{
			return;
		}

		if (kind == GoNodeKind.ParameterDeclaration)
		{
			if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var typeNode) != 0 &&
				TryGetReceiverTypeName(grammar, contents, in typeNode, out var typeName))
			{
				var typeStart = TreeSitterNative.NodeStartByte(in typeNode);
				var paramChildCount = TreeSitterNative.NodeNamedChildCount(in node);
				for (uint i = 0; i < paramChildCount; i++)
				{
					if (TreeSitterNative.NodeNamedChild(in node, i, out var paramName) != 0 &&
						grammar.GetKind(in paramName) == GoNodeKind.Identifier &&
						TreeSitterNative.NodeStartByte(in paramName) < typeStart)
					{
						receiverTypes[ReadNodeText(contents, in paramName)] = typeName;
					}
				}
			}
		}
		else if (kind is GoNodeKind.ShortVarDeclaration or GoNodeKind.VarSpec)
		{
			if (TreeSitterNative.NodeNamedChildCount(in node) > 0 &&
				TreeSitterNative.NodeNamedChild(in node, 0, out var lhs) != 0)
			{
				var identifiers = new List<TSNode>();
				CollectIdentifiersIn(grammar, in lhs, identifiers);
				for (var i = 0; i < identifiers.Count; i++)
				{
					if (TryGetVariableTypeName(grammar, contents, in node, (uint)i, out var typeName))
					{
						var identifier = identifiers[i];
						receiverTypes[ReadNodeText(contents, in identifier)] = typeName;
					}
				}
			}
		}

		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) != 0)
			{
				VisitReceiverTypes(ref cursor, grammar, contents, ownerStart, ownerEnd, receiverTypes);
			}
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static bool TryGetVariableTypeName(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		uint index,
		out string typeName)
	{
		if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var typeNode) != 0 &&
			TryGetReceiverTypeName(grammar, contents, in typeNode, out typeName))
		{
			return true;
		}

		var hasValues = TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldValue, out var values) != 0;
		if (!hasValues)
		{
			hasValues = TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldRight, out values) != 0;
		}

		if (!hasValues ||
			index >= TreeSitterNative.NodeNamedChildCount(in values) ||
			TreeSitterNative.NodeNamedChild(in values, index, out var valueChild) == 0)
		{
			typeName = string.Empty;
			return false;
		}

		return TryGetCompositeLiteralTypeName(grammar, contents, in valueChild, out typeName);
	}

	private static bool TryGetCompositeLiteralTypeName(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		out string typeName)
	{
		var kind = grammar.GetKind(in node);
		if (kind == GoNodeKind.CompositeLiteral)
		{
			if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var typeNode) != 0)
			{
				return TryGetReceiverTypeName(grammar, contents, in typeNode, out typeName);
			}
			typeName = string.Empty;
			return false;
		}

		if (kind == GoNodeKind.UnaryExpression)
		{
			var count = TreeSitterNative.NodeNamedChildCount(in node);
			for (uint i = 0; i < count; i++)
			{
				if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0 &&
					TryGetCompositeLiteralTypeName(grammar, contents, in child, out typeName))
				{
					return true;
				}
			}
		}

		typeName = string.Empty;
		return false;
	}

	private static void AppendPackageCallReferences(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in Declaration owner,
		Dictionary<string, string> receiverTypes,
		List<SymbolReference> references)
	{
		var ownerNode = owner.Node;
		var ownerStart = TreeSitterNative.NodeStartByte(in ownerNode);
		var ownerEnd = TreeSitterNative.NodeEndByte(in ownerNode);
		var cursor = new TreeSitterCursor(in ownerNode);
		try
		{
			VisitPackageCallReferences(
				ref cursor,
				grammar,
				contents,
				sourcePath,
				fileHash,
				owner.Id,
				ownerStart,
				ownerEnd,
				receiverTypes,
				references);
		}
		finally
		{
			cursor.Dispose();
		}
	}

	private static void VisitPackageCallReferences(
		ref TreeSitterCursor cursor,
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		string ownerId,
		uint ownerStart,
		uint ownerEnd,
		Dictionary<string, string> receiverTypes,
		List<SymbolReference> references)
	{
		var node = cursor.CurrentNode;
		var kind = grammar.GetKind(in node);
		if ((kind == GoNodeKind.FunctionDeclaration || kind == GoNodeKind.MethodDeclaration) &&
			(TreeSitterNative.NodeStartByte(in node) != ownerStart || TreeSitterNative.NodeEndByte(in node) != ownerEnd))
		{
			return;
		}

		if (kind == GoNodeKind.CallExpression &&
			TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldFunction, out var functionNode) != 0 &&
			grammar.GetKind(in functionNode) == GoNodeKind.SelectorExpression &&
			TreeSitterNative.NodeChildByFieldId(in functionNode, grammar.FieldOperand, out var operandNode) != 0 &&
			grammar.GetKind(in operandNode) == GoNodeKind.Identifier &&
			TreeSitterNative.NodeChildByFieldId(in functionNode, grammar.FieldField, out var fieldNode) != 0 &&
			grammar.GetKind(in fieldNode) == GoNodeKind.FieldIdentifier)
		{
			var operandText = ReadNodeText(contents, in operandNode);
			var fieldText = ReadNodeText(contents, in fieldNode);
			var receiverType = receiverTypes.TryGetValue(operandText, out var resolvedType) ? resolvedType : string.Empty;
			references.Add(new SymbolReference(
				ownerId,
				string.Concat(operandText, ".", fieldText),
				receiverType,
				GoKinds.CallsRelation,
				EvidenceFor(sourcePath, fileHash, in fieldNode)));
		}

		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) != 0)
			{
				VisitPackageCallReferences(
					ref cursor,
					grammar,
					contents,
					sourcePath,
					fileHash,
					ownerId,
					ownerStart,
					ownerEnd,
					receiverTypes,
					references);
			}
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static List<UnresolvedReference> CollectModuleReferences(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode root,
		string fileId)
	{
		var references = new List<UnresolvedReference>();
		var cursor = new TreeSitterCursor(in root);
		try
		{
			VisitModuleReferences(ref cursor, grammar, contents, fileId, references);
		}
		finally
		{
			cursor.Dispose();
		}
		return references;
	}

	private static void VisitModuleReferences(
		ref TreeSitterCursor cursor,
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string fileId,
		List<UnresolvedReference> references)
	{
		var node = cursor.CurrentNode;
		if (grammar.GetKind(in node) == GoNodeKind.ImportSpec &&
			TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldPath, out var pathNode) != 0 &&
			TryUnquoteGoString(SliceNodeBytes(contents, in pathNode), out var importPath))
		{
			IReadOnlyList<ModuleBinding> bindings = [];
			if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldName, out var nameNode) != 0)
			{
				var localName = ReadNodeText(contents, in nameNode);
				if (!string.Equals(localName, ".", StringComparison.Ordinal) &&
					!string.Equals(localName, "_", StringComparison.Ordinal))
				{
					bindings = [new ModuleBinding("*", string.Empty, localName)];
				}
			}

			references.Add(new UnresolvedReference(
				fileId,
				importPath,
				ModuleReferenceKind.Import,
				Ambiguous: false,
				bindings));
		}

		if (!cursor.GotoFirstChild())
		{
			return;
		}

		do
		{
			var child = cursor.CurrentNode;
			if (TreeSitterNative.NodeIsNamed(in child) != 0)
			{
				VisitModuleReferences(ref cursor, grammar, contents, fileId, references);
			}
		}
		while (cursor.GotoNextSibling());

		cursor.GotoParent();
	}

	private static List<ExportedSurface> CollectExportedSurfaces(List<Declaration> declarations)
	{
		var surfaces = new List<ExportedSurface>();
		for (var i = 0; i < declarations.Count; i++)
		{
			var decl = declarations[i];
			if (decl.Name.Length == 0 || decl.Name[0] < 'A' || decl.Name[0] > 'Z')
			{
				continue;
			}
			surfaces.Add(new ExportedSurface(decl.Id, decl.Name));
		}
		return surfaces;
	}

	private static Declaration AppendDeclaration(
		string sourcePath,
		string fileHash,
		List<Node> nodes,
		List<Edge> edges,
		string parentId,
		string parentQualifiedName,
		string kind,
		string name,
		in TSNode node,
		GoNodeKind nodeKind,
		in TSNode nameNode)
	{
		var evidence = EvidenceFor(sourcePath, fileHash, in node);
		var id = NodeId.Create(kind, evidence.Span);
		var qualifiedName = string.Concat(parentQualifiedName, ".", name);

		nodes.Add(new Node(id, kind, name, qualifiedName, evidence));
		edges.Add(new Edge(parentId, id, "defines", evidence));

		return new Declaration(
			id,
			name,
			qualifiedName,
			node,
			nodeKind,
			TreeSitterNative.NodeStartByte(in nameNode),
			TreeSitterNative.NodeEndByte(in nameNode),
			Callable: false,
			Local: false);
	}

	private static bool TryGetReceiverTypeName(
		GoGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		out string typeName)
	{
		if (grammar.GetKind(in node) == GoNodeKind.TypeIdentifier)
		{
			typeName = ReadNodeText(contents, in node);
			return true;
		}

		var count = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0 &&
				TryGetReceiverTypeName(grammar, contents, in child, out typeName))
			{
				return true;
			}
		}

		typeName = string.Empty;
		return false;
	}

	private static bool TryUnquoteGoString(ReadOnlySpan<byte> raw, out string value)
	{
		if (raw.Length < 2)
		{
			value = string.Empty;
			return false;
		}

		var quote = raw[0];
		if (quote == (byte)'`' && raw[^1] == (byte)'`')
		{
			var inner = raw[1..^1];
			if (inner.IndexOf((byte)'\r') < 0)
			{
				value = Encoding.UTF8.GetString(inner);
				return true;
			}

			var text = Encoding.UTF8.GetString(inner);
			value = text.Replace("\r", string.Empty, StringComparison.Ordinal);
			return true;
		}

		if (quote != (byte)'"' || raw[^1] != (byte)'"')
		{
			value = string.Empty;
			return false;
		}

		var quotedInner = raw[1..^1];
		if (quotedInner.IndexOf((byte)'\\') < 0)
		{
			value = Encoding.UTF8.GetString(quotedInner);
			return true;
		}

		var decoded = Encoding.UTF8.GetString(quotedInner);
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
				case 'a':
					builder.Append('\a');
					break;
				case 'b':
					builder.Append('\b');
					break;
				case 'f':
					builder.Append('\f');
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
				case 'v':
					builder.Append('\v');
					break;
				case '\\':
				case '"':
					builder.Append(esc);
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
					if (i + 4 >= decoded.Length ||
						!int.TryParse(decoded.AsSpan(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var u16) ||
						!Rune.TryCreate(u16, out var rune16))
					{
						value = string.Empty;
						return false;
					}
					builder.Append(rune16);
					i += 4;
					break;
				case 'U':
					if (i + 8 >= decoded.Length ||
						!int.TryParse(decoded.AsSpan(i + 1, 8), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var u32) ||
						!Rune.TryCreate(u32, out var rune32))
					{
						value = string.Empty;
						return false;
					}
					builder.Append(rune32);
					i += 8;
					break;
				case >= '0' and <= '7':
					if (i + 2 >= decoded.Length)
					{
						value = string.Empty;
						return false;
					}
					var d1 = esc - '0';
					var d2 = decoded[i + 1] - '0';
					var d3 = decoded[i + 2] - '0';
					if (d2 is < 0 or > 7 || d3 is < 0 or > 7)
					{
						value = string.Empty;
						return false;
					}
					var octal = (d1 * 64) + (d2 * 8) + d3;
					if (octal > 255)
					{
						value = string.Empty;
						return false;
					}
					builder.Append((char)octal);
					i += 2;
					break;
				default:
					value = string.Empty;
					return false;
			}
		}

		value = builder.ToString();
		return true;
	}

	private static unsafe InvalidOperationException CreateParseException(string sourcePath, in TSNode root)
	{
		if (!TryFindFirstParseErrorNode(in root, out var errorNode))
		{
			return new InvalidOperationException($"parse Go source \"{sourcePath}\": parser reported an unspecified error");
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
			$"parse Go source \"{sourcePath}\" at {startRow + 1}:{startCol + 1}-{endRow + 1}:{endCol + 1}: {reason}"));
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
		return Encoding.UTF8.GetString(contents.Slice((int)start, (int)(end - start)));
	}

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
			GoKinds.ExtractorEvidenceName,
			GoKinds.Provenance,
			Confidence.Extracted);
	}

	private readonly record struct Declaration(
		string Id,
		string Name,
		string QualifiedName,
		TSNode Node,
		GoNodeKind NodeKind,
		uint NameStart,
		uint NameEnd,
		bool Callable,
		bool Local);
}
