using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using AgentWayfinder.Core.Extraction.Native;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.CSharp;

public sealed class CSharpExtractionWorker : IExtractionWorker
{
	private const string ConflictingVariableType = "\0";

	private TreeSitterParser? _parser;
	private bool _disposed;

	public CSharpExtractionWorker()
	{
		var parser = new TreeSitterParser();
		try
		{
			parser.SetLanguage(TreeSitterLanguage.CSharp());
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
			throw new ArgumentException("C# source project ID is empty.", nameof(source));
		}
		if (string.IsNullOrEmpty(source.SourcePath))
		{
			throw new ArgumentException("C# source path is empty.", nameof(source));
		}

		var parser = _parser;
		ObjectDisposedException.ThrowIf(parser is null, this);

		var grammar = CSharpGrammarTable.Instance;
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
		var references = new List<UnresolvedReference>();
		var symbols = new List<SymbolReference>();

		TSNode emptyEnclosing = default;
		CollectDeclarations(
			grammar,
			contents,
			source.SourcePath,
			fileHash,
			in root,
			fileId,
			source.SourcePath,
			in emptyEnclosing,
			hasEnclosingType: false,
			nodes,
			edges,
			references,
			symbols);

		var facts = new Facts(nodes, edges);
		var catalogUnits = CSharpCatalogUnits.Build(source, facts);
		var exportedSurfaces = CollectImportableSurfaces(nodes);

		return Contribution.Create(
			CSharpKinds.ExtractorVocabulary,
			new ContributionInput
			{
				ProjectId = source.ProjectId,
				SourcePath = source.SourcePath,
				Metadata = CSharpKinds.Metadata,
				Facts = facts,
				SymbolReferences = symbols,
				CatalogUnits = catalogUnits,
				CatalogUnitsOmitted = source.OmitCatalogUnits,
				UnresolvedReferences = references,
				ExportedSurfaces = exportedSurfaces,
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

	private static void CollectDeclarations(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode node,
		string ownerId,
		string ownerName,
		in TSNode enclosingType,
		bool hasEnclosingType,
		List<Node> nodes,
		List<Edge> edges,
		List<UnresolvedReference> references,
		List<SymbolReference> symbols)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			var declKind = grammar.TryGetDeclarationKind(in child, childKind);
			if (declKind is null && childKind == CsNodeKind.UsingDirective)
			{
				AppendImport(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges, references);
				continue;
			}

			if (declKind is null)
			{
				switch (childKind)
				{
					case CsNodeKind.DeclarationList:
						CollectDeclarations(
							grammar,
							contents,
							sourcePath,
							fileHash,
							in child,
							ownerId,
							ownerName,
							in enclosingType,
							hasEnclosingType,
							nodes,
							edges,
							references,
							symbols);
						break;
					case CsNodeKind.FieldDeclaration:
						CollectVariableDeclarators(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges);
						break;
					case CsNodeKind.GlobalStatement:
					case CsNodeKind.PropertyDeclaration:
					case CsNodeKind.IndexerDeclaration:
					case CsNodeKind.DestructorDeclaration:
					case CsNodeKind.OperatorDeclaration:
					case CsNodeKind.ConversionOperatorDeclaration:
						CollectLocalVariables(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges);
						break;
				}
				continue;
			}

			if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldName, out var nameNode) == 0)
			{
				continue;
			}

			var evidence = EvidenceFor(sourcePath, fileHash, in child);
			var id = NodeId.Create(declKind, evidence.Span);
			var label = ReadUtf8Text(contents, in nameNode);
			var qualifiedName = QualifyName(sourcePath, ownerName, label);

			nodes.Add(new Node(id, declKind, label, qualifiedName, evidence));
			edges.Add(new Edge(ownerId, id, "defines", evidence));

			if (childKind == CsNodeKind.UsingDirective)
			{
				if (TryCreateImportReference(grammar, contents, in child, id, out var aliasReference))
				{
					references.Add(aliasReference);
				}
				continue;
			}

			if (childKind == CsNodeKind.FileScopedNamespaceDeclaration)
			{
				// A file-scoped namespace owns every later sibling declaration.
				ownerId = id;
				ownerName = qualifiedName;
				continue;
			}

			CollectReferences(
				grammar,
				contents,
				sourcePath,
				fileHash,
				in child,
				childKind,
				id,
				in enclosingType,
				hasEnclosingType,
				symbols);

			var childIsTypeDeclaration = childKind is not (CsNodeKind.NamespaceDeclaration or CsNodeKind.FileScopedNamespaceDeclaration);
			if (childIsTypeDeclaration)
			{
				CollectDeclarations(
					grammar,
					contents,
					sourcePath,
					fileHash,
					in child,
					id,
					qualifiedName,
					in child,
					hasEnclosingType: true,
					nodes,
					edges,
					references,
					symbols);
			}
			else
			{
				CollectDeclarations(
					grammar,
					contents,
					sourcePath,
					fileHash,
					in child,
					id,
					qualifiedName,
					in enclosingType,
					hasEnclosingType,
					nodes,
					edges,
					references,
					symbols);
			}

			if (string.Equals(declKind, CSharpKinds.MethodNodeKind, StringComparison.Ordinal) ||
				string.Equals(declKind, CSharpKinds.ConstructorNodeKind, StringComparison.Ordinal))
			{
				CollectLocalVariables(grammar, contents, sourcePath, fileHash, in child, id, qualifiedName, nodes, edges);
			}
		}
	}

	private static void AppendImport(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode directive,
		string ownerId,
		string ownerName,
		List<Node> nodes,
		List<Edge> edges,
		List<UnresolvedReference> references)
	{
		var evidence = EvidenceFor(sourcePath, fileHash, in directive);
		var id = NodeId.Create(CSharpKinds.ImportNodeKind, evidence.Span);
		if (!TryCreateImportReference(grammar, contents, in directive, id, out var reference))
		{
			return;
		}

		var isGlobal = grammar.HasAnonymousToken(in directive, CsNodeKind.TokenGlobal);
		var isStatic = grammar.HasAnonymousToken(in directive, CsNodeKind.TokenStatic);
		var qualifier = (isGlobal, isStatic) switch
		{
			(true, true) => "global using static ",
			(true, false) => "global using ",
			(false, true) => "using static ",
			(false, false) => "using ",
		};

		var qualifiedName = QualifyName(sourcePath, ownerName, qualifier + reference.Target);
		nodes.Add(new Node(id, CSharpKinds.ImportNodeKind, reference.Target, qualifiedName, evidence));
		edges.Add(new Edge(ownerId, id, "defines", evidence));
		references.Add(reference);
	}

	private static bool TryCreateImportReference(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode directive,
		string sourceId,
		out UnresolvedReference reference)
	{
		var hasAlias = TreeSitterNative.NodeChildByFieldId(in directive, grammar.FieldName, out var aliasNode) != 0;
		var hasTarget = false;
		TSNode targetNode = default;

		var childCount = TreeSitterNative.NodeNamedChildCount(in directive);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in directive, i, out var child) == 0)
			{
				continue;
			}
			if (!hasAlias || child.Id != aliasNode.Id)
			{
				targetNode = child;
				hasTarget = true;
			}
		}

		if (!hasTarget)
		{
			reference = null!;
			return false;
		}

		var name = StripWhitespace(ReadUtf8Text(contents, in targetNode));
		if (name.StartsWith("global::", StringComparison.Ordinal))
		{
			name = name["global::".Length..];
		}

		IReadOnlyList<ModuleBinding> bindings;
		if (hasAlias)
		{
			bindings = [new ModuleBinding(name, string.Empty, ReadUtf8Text(contents, in aliasNode))];
		}
		else if (grammar.HasAnonymousToken(in directive, CsNodeKind.TokenStatic))
		{
			bindings = [new ModuleBinding(name, CSharpKinds.StaticBinding, string.Empty)];
		}
		else
		{
			bindings = [];
		}

		reference = new UnresolvedReference(sourceId, name, ModuleReferenceKind.Import, Ambiguous: false, bindings);
		return true;
	}

	private static void CollectLocalVariables(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode node,
		string ownerId,
		string ownerName,
		List<Node> nodes,
		List<Edge> edges)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			switch (childKind)
			{
				case CsNodeKind.VariableDeclaration:
					CollectVariableDeclarators(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges);
					break;
				case CsNodeKind.DeclarationExpression:
				case CsNodeKind.DeclarationPattern:
				case CsNodeKind.CatchDeclaration:
					if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldName, out var patternName) != 0)
					{
						AppendVariable(contents, sourcePath, fileHash, in child, in patternName, ownerId, ownerName, nodes, edges);
					}
					break;
				case CsNodeKind.ForeachStatement:
					if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldLeft, out var left) != 0 &&
						grammar.GetKind(in left) == CsNodeKind.Identifier)
					{
						AppendVariable(contents, sourcePath, fileHash, in left, in left, ownerId, ownerName, nodes, edges);
					}
					break;
			}

			CollectLocalVariables(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges);
		}
	}

	private static void CollectVariableDeclarators(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode node,
		string ownerId,
		string ownerName,
		List<Node> nodes,
		List<Edge> edges)
	{
		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) == 0)
			{
				continue;
			}

			var childKind = grammar.GetKind(in child);
			if (childKind == CsNodeKind.VariableDeclaration)
			{
				CollectVariableDeclarators(grammar, contents, sourcePath, fileHash, in child, ownerId, ownerName, nodes, edges);
			}
			else if (childKind == CsNodeKind.VariableDeclarator)
			{
				if (TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldName, out var nameNode) != 0)
				{
					AppendVariable(contents, sourcePath, fileHash, in child, in nameNode, ownerId, ownerName, nodes, edges);
				}
				else if (TreeSitterNative.NodeNamedChild(in child, 0, out var first) != 0 &&
					grammar.GetKind(in first) == CsNodeKind.Identifier)
				{
					AppendVariable(contents, sourcePath, fileHash, in child, in first, ownerId, ownerName, nodes, edges);
				}
			}
		}
	}

	private static void AppendVariable(
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode declaration,
		in TSNode nameNode,
		string ownerId,
		string ownerName,
		List<Node> nodes,
		List<Edge> edges)
	{
		var evidence = EvidenceFor(sourcePath, fileHash, in declaration);
		var id = NodeId.Create(CSharpKinds.VariableNodeKind, evidence.Span);
		var label = ReadUtf8Text(contents, in nameNode);
		var qualifiedName = QualifyName(sourcePath, ownerName, label);

		nodes.Add(new Node(id, CSharpKinds.VariableNodeKind, label, qualifiedName, evidence));
		edges.Add(new Edge(ownerId, id, "defines", evidence));
	}

	private static void CollectReferences(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode declaration,
		CsNodeKind declarationKind,
		string ownerId,
		in TSNode enclosingType,
		bool hasEnclosingType,
		List<SymbolReference> references)
	{
		switch (declarationKind)
		{
			case CsNodeKind.ClassDeclaration:
			case CsNodeKind.StructDeclaration:
			case CsNodeKind.InterfaceDeclaration:
			case CsNodeKind.RecordDeclaration:
			case CsNodeKind.RecordStructDeclaration:
			case CsNodeKind.DelegateDeclaration:
			case CsNodeKind.MethodDeclaration:
			case CsNodeKind.ConstructorDeclaration:
				break;
			default:
				return;
		}

		CollectBaseTypes(grammar, contents, sourcePath, fileHash, in declaration, declarationKind, ownerId, references);
		var variables = CollectVariableTypes(grammar, contents, in declaration, in enclosingType, hasEnclosingType);
		var localFunctions = CollectLocalFunctionNames(grammar, contents, in declaration);

		VisitReferences(
			grammar,
			contents,
			sourcePath,
			fileHash,
			in declaration,
			isRoot: true,
			ownerId,
			variables,
			localFunctions,
			references);
	}

	private static void VisitReferences(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode node,
		bool isRoot,
		string ownerId,
		Dictionary<string, string> variables,
		HashSet<string> localFunctions,
		List<SymbolReference> references)
	{
		var nodeKind = grammar.GetKind(in node);
		if (!isRoot && (grammar.TryGetDeclarationKind(in node, nodeKind) is not null || nodeKind == CsNodeKind.BaseList))
		{
			return;
		}

		switch (nodeKind)
		{
			case CsNodeKind.InvocationExpression:
				if (TryCreateCallReference(grammar, contents, sourcePath, fileHash, in node, ownerId, variables, localFunctions, out var callRef))
				{
					references.Add(callRef);
				}
				break;
			case CsNodeKind.ObjectCreationExpression:
			case CsNodeKind.VariableDeclaration:
			case CsNodeKind.Parameter:
			case CsNodeKind.PropertyDeclaration:
			case CsNodeKind.MethodDeclaration:
			case CsNodeKind.DelegateDeclaration:
			case CsNodeKind.CastExpression:
			case CsNodeKind.TypeofExpression:
				if (TryGetTypeNode(grammar, in node, nodeKind, out var typeNode) &&
					TryGetTypeName(grammar, contents, in typeNode, out var typeTarget))
				{
					references.Add(new SymbolReference(
						ownerId,
						typeTarget,
						string.Empty,
						CSharpKinds.ReferencesRelation,
						EvidenceFor(sourcePath, fileHash, in typeNode)));
				}
				break;
			case CsNodeKind.TypeArgumentList:
				var argCount = TreeSitterNative.NodeNamedChildCount(in node);
				for (uint i = 0; i < argCount; i++)
				{
					if (TreeSitterNative.NodeNamedChild(in node, i, out var argument) != 0 &&
						TryGetTypeName(grammar, contents, in argument, out var argTarget))
					{
						references.Add(new SymbolReference(
							ownerId,
							argTarget,
							string.Empty,
							CSharpKinds.ReferencesRelation,
							EvidenceFor(sourcePath, fileHash, in argument)));
					}
				}
				break;
		}

		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0)
			{
				VisitReferences(
					grammar,
					contents,
					sourcePath,
					fileHash,
					in child,
					isRoot: false,
					ownerId,
					variables,
					localFunctions,
					references);
			}
		}
	}

	private static bool TryGetTypeNode(CSharpGrammarTable grammar, in TSNode node, CsNodeKind kind, out TSNode typeNode)
	{
		var fieldId = kind is CsNodeKind.MethodDeclaration or CsNodeKind.DelegateDeclaration
			? grammar.FieldReturns
			: grammar.FieldType;
		return TreeSitterNative.NodeChildByFieldId(in node, fieldId, out typeNode) != 0;
	}

	private static bool TryGetTypeName(CSharpGrammarTable grammar, ReadOnlySpan<byte> contents, in TSNode node, out string name)
	{
		switch (grammar.GetKind(in node))
		{
			case CsNodeKind.Identifier:
				name = ReadUtf8Text(contents, in node);
				return true;
			case CsNodeKind.GenericName:
				if (TreeSitterNative.NodeNamedChild(in node, 0, out var first) != 0 &&
					grammar.GetKind(in first) == CsNodeKind.Identifier)
				{
					name = ReadUtf8Text(contents, in first);
					return true;
				}
				break;
			case CsNodeKind.QualifiedName:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldQualifier, out var qualifierNode) != 0 &&
					TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldName, out var nameNode) != 0 &&
					TryGetTypeName(grammar, contents, in qualifierNode, out var qualifier) &&
					TryGetTypeName(grammar, contents, in nameNode, out var simpleName))
				{
					name = string.Concat(qualifier, ".", simpleName);
					return true;
				}
				break;
			case CsNodeKind.NullableType:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var inner) != 0)
				{
					return TryGetTypeName(grammar, contents, in inner, out name);
				}
				break;
		}

		name = string.Empty;
		return false;
	}

	private static Dictionary<string, string> CollectVariableTypes(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode declaration,
		in TSNode enclosingType,
		bool hasEnclosingType)
	{
		var types = new Dictionary<string, string>(StringComparer.Ordinal);

		if (hasEnclosingType &&
			TreeSitterNative.NodeChildByFieldId(in enclosingType, grammar.FieldBody, out var body) != 0)
		{
			var memberCount = TreeSitterNative.NodeNamedChildCount(in body);
			for (uint i = 0; i < memberCount; i++)
			{
				if (TreeSitterNative.NodeNamedChild(in body, i, out var member) == 0)
				{
					continue;
				}

				var memberKind = grammar.GetKind(in member);
				if (memberKind == CsNodeKind.PropertyDeclaration)
				{
					RecordVariableType(grammar, contents, in member, memberKind, types);
				}
				else if (memberKind == CsNodeKind.FieldDeclaration)
				{
					var fieldChildCount = TreeSitterNative.NodeNamedChildCount(in member);
					for (uint j = 0; j < fieldChildCount; j++)
					{
						if (TreeSitterNative.NodeNamedChild(in member, j, out var fieldChild) != 0 &&
							grammar.GetKind(in fieldChild) == CsNodeKind.VariableDeclaration)
						{
							RecordVariableType(grammar, contents, in fieldChild, CsNodeKind.VariableDeclaration, types);
						}
					}
				}
			}
		}

		VisitVariableTypes(grammar, contents, in declaration, isRoot: true, types);

		if (types.Count > 0)
		{
			List<string>? conflicting = null;
			foreach (var pair in types)
			{
				if (string.Equals(pair.Value, ConflictingVariableType, StringComparison.Ordinal))
				{
					conflicting ??= new List<string>();
					conflicting.Add(pair.Key);
				}
			}
			if (conflicting is not null)
			{
				for (var i = 0; i < conflicting.Count; i++)
				{
					types[conflicting[i]] = string.Empty;
				}
			}
		}

		return types;
	}

	private static void VisitVariableTypes(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		bool isRoot,
		Dictionary<string, string> types)
	{
		var nodeKind = grammar.GetKind(in node);
		if (!isRoot && grammar.TryGetDeclarationKind(in node, nodeKind) is not null)
		{
			return;
		}

		RecordVariableType(grammar, contents, in node, nodeKind, types);

		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0)
			{
				VisitVariableTypes(grammar, contents, in child, isRoot: false, types);
			}
		}
	}

	private static void RecordVariableType(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		CsNodeKind nodeKind,
		Dictionary<string, string> types)
	{
		switch (nodeKind)
		{
			case CsNodeKind.PropertyDeclaration:
			case CsNodeKind.Parameter:
				if (TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var propType) != 0 &&
					TryGetTypeName(grammar, contents, in propType, out var propTarget) &&
					TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldName, out var propName) != 0)
				{
					SetVariableType(types, ReadUtf8Text(contents, in propName), propTarget);
				}
				break;
			case CsNodeKind.VariableDeclaration:
				var hasTypeNode = TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldType, out var varTypeNode) != 0;
				var explicitTarget = string.Empty;
				var foundExplicit = hasTypeNode && TryGetTypeName(grammar, contents, in varTypeNode, out explicitTarget);
				var isImplicit = hasTypeNode && !foundExplicit && grammar.GetKind(in varTypeNode) == CsNodeKind.ImplicitType;

				var count = TreeSitterNative.NodeNamedChildCount(in node);
				for (uint i = 0; i < count; i++)
				{
					if (TreeSitterNative.NodeNamedChild(in node, i, out var declarator) == 0 ||
						grammar.GetKind(in declarator) != CsNodeKind.VariableDeclarator)
					{
						continue;
					}
					if (TreeSitterNative.NodeChildByFieldId(in declarator, grammar.FieldName, out var declName) == 0)
					{
						continue;
					}

					if (foundExplicit)
					{
						SetVariableType(types, ReadUtf8Text(contents, in declName), explicitTarget);
					}
					else if (isImplicit && TryGetCreatedType(grammar, contents, in declarator, out var createdTarget))
					{
						SetVariableType(types, ReadUtf8Text(contents, in declName), createdTarget);
					}
				}
				break;
		}
	}

	private static void SetVariableType(Dictionary<string, string> types, string name, string target)
	{
		if (types.TryGetValue(name, out var previous) && !string.Equals(previous, target, StringComparison.Ordinal))
		{
			types[name] = ConflictingVariableType;
		}
		else
		{
			types[name] = target;
		}
	}

	private static bool TryGetCreatedType(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode declarator,
		out string target)
	{
		var count = TreeSitterNative.NodeNamedChildCount(in declarator);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in declarator, i, out var child) != 0 &&
				grammar.GetKind(in child) == CsNodeKind.ObjectCreationExpression &&
				TreeSitterNative.NodeChildByFieldId(in child, grammar.FieldType, out var typeNode) != 0)
			{
				return TryGetTypeName(grammar, contents, in typeNode, out target);
			}
		}

		target = string.Empty;
		return false;
	}

	private static bool TryCreateCallReference(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode call,
		string ownerId,
		Dictionary<string, string> variables,
		HashSet<string> localFunctions,
		out SymbolReference reference)
	{
		reference = default;
		if (TreeSitterNative.NodeChildByFieldId(in call, grammar.FieldFunction, out var function) == 0)
		{
			return false;
		}

		var functionKind = grammar.GetKind(in function);
		TSNode nameNode;
		TSNode receiverNode = default;
		var hasReceiver = false;

		switch (functionKind)
		{
			case CsNodeKind.Identifier:
			case CsNodeKind.GenericName:
				nameNode = function;
				break;
			case CsNodeKind.MemberAccessExpression:
				if (TreeSitterNative.NodeChildByFieldId(in function, grammar.FieldName, out nameNode) == 0 ||
					TreeSitterNative.NodeChildByFieldId(in function, grammar.FieldExpression, out receiverNode) == 0)
				{
					return false;
				}
				hasReceiver = grammar.GetKind(in receiverNode) != CsNodeKind.This;
				break;
			case CsNodeKind.ConditionalAccessExpression:
				var namedCount = TreeSitterNative.NodeNamedChildCount(in function);
				if (namedCount == 0 ||
					TreeSitterNative.NodeNamedChild(in function, namedCount - 1, out var binding) == 0 ||
					grammar.GetKind(in binding) != CsNodeKind.MemberBindingExpression ||
					TreeSitterNative.NodeChildByFieldId(in binding, grammar.FieldName, out nameNode) == 0 ||
					TreeSitterNative.NodeChildByFieldId(in function, grammar.FieldCondition, out receiverNode) == 0)
				{
					return false;
				}
				hasReceiver = true;
				break;
			default:
				return false;
		}

		if (!TryGetTypeName(grammar, contents, in nameNode, out var method))
		{
			return false;
		}

		if (functionKind is not (CsNodeKind.MemberAccessExpression or CsNodeKind.ConditionalAccessExpression) &&
			localFunctions.Contains(method))
		{
			return false;
		}

		var target = method;
		if (hasReceiver)
		{
			if (!TryGetDottedName(grammar, contents, in receiverNode, out var receiverName))
			{
				return false;
			}
			if (variables.TryGetValue(receiverName, out var declared))
			{
				if (string.IsNullOrEmpty(declared))
				{
					return false;
				}
				receiverName = declared;
			}
			target = string.Concat(receiverName, ".", method);
		}

		reference = new SymbolReference(
			ownerId,
			target,
			string.Empty,
			CSharpKinds.CallsRelation,
			EvidenceFor(sourcePath, fileHash, in nameNode));
		return true;
	}

	private static bool TryGetDottedName(CSharpGrammarTable grammar, ReadOnlySpan<byte> contents, in TSNode node, out string name)
	{
		var kind = grammar.GetKind(in node);
		if (kind == CsNodeKind.Identifier)
		{
			name = ReadUtf8Text(contents, in node);
			return true;
		}

		if (kind == CsNodeKind.MemberAccessExpression &&
			TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldExpression, out var expression) != 0 &&
			TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldName, out var memberName) != 0 &&
			grammar.GetKind(in memberName) == CsNodeKind.Identifier &&
			TryGetDottedName(grammar, contents, in expression, out var qualifier))
		{
			name = string.Concat(qualifier, ".", ReadUtf8Text(contents, in memberName));
			return true;
		}

		name = string.Empty;
		return false;
	}

	private static HashSet<string> CollectLocalFunctionNames(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode declaration)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);
		VisitLocalFunctionNames(grammar, contents, in declaration, isRoot: true, names);
		return names;
	}

	private static void VisitLocalFunctionNames(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		in TSNode node,
		bool isRoot,
		HashSet<string> names)
	{
		var nodeKind = grammar.GetKind(in node);
		if (!isRoot && grammar.TryGetDeclarationKind(in node, nodeKind) is not null)
		{
			return;
		}

		if (nodeKind == CsNodeKind.LocalFunctionStatement &&
			TreeSitterNative.NodeChildByFieldId(in node, grammar.FieldName, out var nameNode) != 0)
		{
			names.Add(ReadUtf8Text(contents, in nameNode));
		}

		var childCount = TreeSitterNative.NodeNamedChildCount(in node);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in node, i, out var child) != 0)
			{
				VisitLocalFunctionNames(grammar, contents, in child, isRoot: false, names);
			}
		}
	}

	private static void CollectBaseTypes(
		CSharpGrammarTable grammar,
		ReadOnlySpan<byte> contents,
		string sourcePath,
		string fileHash,
		in TSNode declaration,
		CsNodeKind declarationKind,
		string ownerId,
		List<SymbolReference> references)
	{
		string relation;
		switch (declarationKind)
		{
			case CsNodeKind.ClassDeclaration:
			case CsNodeKind.RecordDeclaration:
				// A `record struct` has no base class/record.
				relation = grammar.HasAnonymousToken(in declaration, CsNodeKind.TokenStruct)
					? CSharpKinds.ImplementsRelation
					: CSharpKinds.BaseTypeRelation;
				break;
			case CsNodeKind.StructDeclaration:
			case CsNodeKind.RecordStructDeclaration:
				relation = CSharpKinds.ImplementsRelation;
				break;
			case CsNodeKind.InterfaceDeclaration:
				relation = CSharpKinds.ExtendsRelation;
				break;
			default:
				return;
		}

		var childCount = TreeSitterNative.NodeNamedChildCount(in declaration);
		for (uint i = 0; i < childCount; i++)
		{
			if (TreeSitterNative.NodeNamedChild(in declaration, i, out var list) == 0 ||
				grammar.GetKind(in list) != CsNodeKind.BaseList)
			{
				continue;
			}

			var entryCount = TreeSitterNative.NodeNamedChildCount(in list);
			for (uint j = 0; j < entryCount; j++)
			{
				if (TreeSitterNative.NodeNamedChild(in list, j, out var entry) == 0)
				{
					continue;
				}
				if (grammar.GetKind(in entry) == CsNodeKind.PrimaryConstructorBaseType)
				{
					if (TreeSitterNative.NodeNamedChild(in entry, 0, out var inner) == 0)
					{
						continue;
					}
					entry = inner;
				}
				if (TryGetTypeName(grammar, contents, in entry, out var target))
				{
					references.Add(new SymbolReference(
						ownerId,
						target,
						string.Empty,
						relation,
						EvidenceFor(sourcePath, fileHash, in entry)));
				}
			}
		}
	}

	private static List<ExportedSurface> CollectImportableSurfaces(List<Node> nodes)
	{
		var surfaces = new List<ExportedSurface>();
		for (var i = 0; i < nodes.Count; i++)
		{
			var node = nodes[i];
			if (CSharpKinds.IsImportableSurfaceKind(node.Kind))
			{
				surfaces.Add(new ExportedSurface(node.Id, node.Label));
			}
		}
		return surfaces;
	}

	private static string QualifyName(string sourcePath, string ownerName, string name) =>
		string.Equals(ownerName, sourcePath, StringComparison.Ordinal)
			? string.Concat(sourcePath, "::", name)
			: string.Concat(ownerName, ".", name);

	private static string ReadUtf8Text(ReadOnlySpan<byte> contents, in TSNode node)
	{
		var start = (int)TreeSitterNative.NodeStartByte(in node);
		var end = (int)TreeSitterNative.NodeEndByte(in node);
		if (start < 0 || end < start || end > contents.Length)
		{
			return string.Empty;
		}
		return Encoding.UTF8.GetString(contents.Slice(start, end - start));
	}

	private static string StripWhitespace(string value)
	{
		if (value.Length == 0)
		{
			return string.Empty;
		}
		var builder = new StringBuilder(value.Length);
		for (var i = 0; i < value.Length; i++)
		{
			if (!char.IsWhiteSpace(value[i]))
			{
				builder.Append(value[i]);
			}
		}
		return builder.ToString();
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
			CSharpKinds.ExtractorEvidenceName,
			CSharpKinds.Provenance,
			Confidence.Extracted);
	}

	private static unsafe InvalidOperationException CreateParseException(string sourcePath, in TSNode root)
	{
		if (!TryFindFirstParseErrorNode(in root, out var errorNode))
		{
			return new InvalidOperationException($"parse C# source \"{sourcePath}\": parser reported an unspecified error");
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
			$"parse C# source \"{sourcePath}\" at {startRow + 1}:{startCol + 1}-{endRow + 1}:{endCol + 1}: {reason}"));
	}

	private static bool TryFindFirstParseErrorNode(in TSNode node, out TSNode errorNode)
	{
		var count = TreeSitterNative.NodeChildCount(in node);
		for (uint i = 0; i < count; i++)
		{
			if (TreeSitterNative.NodeChild(in node, i, out var child) == 0)
			{
				continue;
			}
			if ((TreeSitterNative.NodeHasError(in child) != 0 || TreeSitterNative.NodeIsMissing(in child) != 0) &&
				TryFindFirstParseErrorNode(in child, out errorNode))
			{
				return true;
			}
		}

		if (TreeSitterNative.NodeIsError(in node) != 0 || TreeSitterNative.NodeIsMissing(in node) != 0)
		{
			errorNode = node;
			return true;
		}

		errorNode = default;
		return false;
	}
}
