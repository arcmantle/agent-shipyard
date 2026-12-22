using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.CSharp;

public static class CSharpResolver
{
	private const int ResolverPageLimit = 128;

	public static ResolutionResult Resolve(
		IReadOnlyList<Contribution> contributions,
		IReadOnlyList<Contribution>? referenced = null)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		var referencedList = referenced ?? [];
		CheckContributions(contributions, referencedList);

		var visible = new VisibleSymbols();
		AddContributionNodes(visible.Own, contributions);
		AddContributionNodes(visible.Referenced, referencedList);
		return ResolveWith(contributions, visible);
	}

	public static ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		if (contributions.Count == 0)
		{
			return ResolutionResult.Empty;
		}

		var byProject = new Dictionary<string, List<Contribution>>(StringComparer.Ordinal);
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!string.Equals(contribution.Metadata.Name, CSharpKinds.ExtractorName, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C#: contribution \"{contribution.SourcePath}\" belongs to extractor \"{contribution.Metadata.Name}\"",
					nameof(contributions));
			}

			if (!byProject.TryGetValue(contribution.ProjectId, out var list))
			{
				list = new List<Contribution>();
				byProject[contribution.ProjectId] = list;
			}
			list.Add(contribution);
		}

		if (byProject.Count == 1)
		{
			return Resolve(contributions, referenced: null);
		}

		var projectIds = new List<string>(byProject.Keys);
		projectIds.Sort(StringComparer.Ordinal);

		var mergedNodes = new List<Node>();
		var mergedEdges = new List<Edge>();
		var mergedDiagnostics = new List<Diagnostic>();

		for (var i = 0; i < projectIds.Count; i++)
		{
			var projectId = projectIds[i];
			var own = byProject[projectId];
			var referencedIds = CSharpReferences.GetReferencedProjects(fileView, projectId);
			List<Contribution>? referenced = null;
			for (var r = 0; r < referencedIds.Count; r++)
			{
				var referencedId = referencedIds[r];
				if (string.Equals(referencedId, projectId, StringComparison.Ordinal))
				{
					continue;
				}
				if (byProject.TryGetValue(referencedId, out var refContribs))
				{
					referenced ??= new List<Contribution>();
					referenced.AddRange(refContribs);
				}
			}

			var projectResolution = Resolve(own, referenced);
			mergedNodes.AddRange(projectResolution.Facts.Nodes);
			mergedEdges.AddRange(projectResolution.Facts.Edges);
			mergedDiagnostics.AddRange(projectResolution.Diagnostics);
		}

		return new ResolutionResult(
			new Facts(UniqueNodes(mergedNodes), StableSortEdges(mergedEdges)),
			mergedDiagnostics);
	}

	public static ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken = default)
	{
		var referencedProjectIds = CSharpReferences.GetReferencedProjects(fileView, projectId);
		return ResolvePageAsync(contributions, projectId, referencedProjectIds, index, cancellationToken);
	}

	public static async ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IReadOnlyList<string>? referencedProjectIds,
		IResolverIndex index,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		if (string.IsNullOrEmpty(projectId) || index is null)
		{
			throw new ArgumentException("resolve C# page: project and resolver index are required.");
		}

		cancellationToken.ThrowIfCancellationRequested();
		CheckContributions(contributions, []);

		var resolvable = false;
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!string.Equals(contribution.ProjectId, projectId, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C# page: contribution \"{contribution.SourcePath}\" belongs to project \"{contribution.ProjectId}\", not \"{projectId}\"",
					nameof(contributions));
			}
			if (contribution.SymbolReferences.Count > 0 || contribution.UnresolvedReferences.Count > 0)
			{
				resolvable = true;
			}
		}

		if (!resolvable)
		{
			return ResolutionResult.Empty;
		}

		var cachedIndex = new PageResolverIndex(index);
		var visible = new VisibleSymbols();
		AddContributionNodes(visible.Own, contributions);

		await ReadProjectAsync(cachedIndex, projectId, visible.Own, cancellationToken).ConfigureAwait(false);

		if (referencedProjectIds is not null)
		{
			var uniqueReferenced = UniqueProjectIds(referencedProjectIds, projectId);
			for (var i = 0; i < uniqueReferenced.Count; i++)
			{
				await ReadProjectAsync(cachedIndex, uniqueReferenced[i], visible.Referenced, cancellationToken).ConfigureAwait(false);
			}
		}

		return ResolveWith(contributions, visible);
	}

	private static List<string> UniqueProjectIds(IReadOnlyList<string> projectIds, string self)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal) { self };
		var unique = new List<string>(projectIds.Count);
		for (var i = 0; i < projectIds.Count; i++)
		{
			var projectId = projectIds[i];
			if (!string.IsNullOrEmpty(projectId) && seen.Add(projectId))
			{
				unique.Add(projectId);
			}
		}
		return unique;
	}

	private static async ValueTask ReadProjectAsync(
		PageResolverIndex index,
		string projectId,
		ProjectSymbols symbols,
		CancellationToken cancellationToken)
	{
		var after = string.Empty;
		while (true)
		{
			var targets = await index.GetResolverPackagePageAsync(
				new ResolverPackagePageRequest(
					projectId,
					CSharpKinds.ExtractorName,
					".",
					Recursive: true,
					AfterSourcePath: after,
					Limit: ResolverPageLimit),
				cancellationToken).ConfigureAwait(false);

			if (targets.Count == 0)
			{
				return;
			}

			for (var i = 0; i < targets.Count; i++)
			{
				var target = targets[i];
				symbols.AddNodes(target.Nodes);
				after = target.SourcePath;
			}
		}
	}

	private static void CheckContributions(IReadOnlyList<Contribution> contributions, IReadOnlyList<Contribution> referenced)
	{
		var projectId = string.Empty;
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!string.Equals(contribution.Metadata.Name, CSharpKinds.ExtractorName, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C#: contribution \"{contribution.SourcePath}\" belongs to extractor \"{contribution.Metadata.Name}\"",
					nameof(contributions));
			}

			if (i == 0)
			{
				projectId = contribution.ProjectId;
			}
			else if (!string.Equals(contribution.ProjectId, projectId, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C#: contribution \"{contribution.SourcePath}\" belongs to project \"{contribution.ProjectId}\", not \"{projectId}\"",
					nameof(contributions));
			}
		}

		for (var i = 0; i < referenced.Count; i++)
		{
			var contribution = referenced[i];
			if (!string.Equals(contribution.Metadata.Name, CSharpKinds.ExtractorName, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C#: contribution \"{contribution.SourcePath}\" belongs to extractor \"{contribution.Metadata.Name}\"",
					nameof(referenced));
			}

			if (contributions.Count > 0 && string.Equals(contribution.ProjectId, projectId, StringComparison.Ordinal))
			{
				throw new ArgumentException(
					$"resolve C#: referenced contribution \"{contribution.SourcePath}\" belongs to the resolved project \"{projectId}\"",
					nameof(referenced));
			}
		}
	}

	private static void AddContributionNodes(ProjectSymbols symbols, IReadOnlyList<Contribution> contributions)
	{
		for (var i = 0; i < contributions.Count; i++)
		{
			symbols.AddNodes(contributions[i].Facts.Nodes);
		}
	}

	private static ResolutionResult ResolveWith(IReadOnlyList<Contribution> contributions, VisibleSymbols visible)
	{
		var resolutionNodes = new List<Node>();
		var resolutionEdges = new List<Edge>();
		var resolutionDiagnostics = new List<Diagnostic>();

		var importNodes = new List<Node>();
		var importEdges = new List<Edge>();
		var importDiagnostics = new List<Diagnostic>();

		var typeNodes = new List<Node>();
		var typeEdges = new List<Edge>();

		var fileLinks = new Dictionary<(string SourceFileId, string TargetFileId), FactEvidence>();

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			ResolveSymbols(contribution, visible, resolutionNodes, resolutionEdges, resolutionDiagnostics, typeNodes, typeEdges);
			ResolveImports(contribution, visible, importNodes, importEdges, importDiagnostics, fileLinks);
		}

		foreach (var pair in fileLinks)
		{
			importEdges.Add(new Edge(pair.Key.SourceFileId, pair.Key.TargetFileId, CSharpKinds.ImportsFromRelation, pair.Value));
		}

		var uniqueImportNodes = UniqueNodes(importNodes);
		var uniqueTypeNodes = UniqueNodes(typeNodes);
		var importFacts = new Facts(uniqueImportNodes, importEdges);
		var typeFacts = new Facts(uniqueTypeNodes, typeEdges);

		try
		{
			CSharpKinds.ResolverVocabulary.Validate(importFacts);
			CSharpKinds.ResolverVocabulary.Validate(typeFacts);
		}
		catch (GraphValidationException ex)
		{
			throw new InvalidOperationException($"validate C# resolution: {ex.Message}", ex);
		}

		var allNodes = new List<Node>(resolutionNodes.Count + uniqueImportNodes.Count + uniqueTypeNodes.Count);
		allNodes.AddRange(resolutionNodes);
		allNodes.AddRange(uniqueImportNodes);
		allNodes.AddRange(uniqueTypeNodes);

		var allEdges = new List<Edge>(resolutionEdges.Count + importEdges.Count + typeEdges.Count);
		allEdges.AddRange(resolutionEdges);
		allEdges.AddRange(importEdges);
		allEdges.AddRange(typeEdges);

		var allDiagnostics = new List<Diagnostic>(resolutionDiagnostics.Count + importDiagnostics.Count);
		allDiagnostics.AddRange(resolutionDiagnostics);
		allDiagnostics.AddRange(importDiagnostics);

		return new ResolutionResult(
			new Facts(UniqueNodes(allNodes), StableSortEdges(allEdges)),
			allDiagnostics);
	}

	private static void ResolveImports(
		Contribution contribution,
		VisibleSymbols visible,
		List<Node> importNodes,
		List<Edge> importEdges,
		List<Diagnostic> diagnostics,
		Dictionary<(string SourceFileId, string TargetFileId), FactEvidence> fileLinks)
	{
		var unresolvedReferences = contribution.UnresolvedReferences;
		if (unresolvedReferences.Count == 0)
		{
			return;
		}

		var facts = contribution.Facts;
		Node sourceFile = default;
		var haveFile = false;
		var nodesById = new Dictionary<string, Node>(facts.Nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			var node = facts.Nodes[i];
			nodesById[node.Id] = node;
			if (string.Equals(node.Kind, "file", StringComparison.Ordinal))
			{
				sourceFile = node;
				haveFile = true;
			}
		}

		var owners = new Dictionary<string, string>(facts.Edges.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			var edge = facts.Edges[i];
			if (string.Equals(edge.Relation, "defines", StringComparison.Ordinal))
			{
				owners[edge.TargetId] = edge.SourceId;
			}
		}

		for (var i = 0; i < unresolvedReferences.Count; i++)
		{
			var reference = unresolvedReferences[i];
			if (!string.Equals(reference.Kind, ModuleReferenceKind.Import, StringComparison.Ordinal))
			{
				continue;
			}
			if (!nodesById.TryGetValue(reference.SourceId, out var source))
			{
				continue;
			}

			Node ownerNode = default;
			if (owners.TryGetValue(source.Id, out var ownerId))
			{
				nodesById.TryGetValue(ownerId, out ownerNode);
			}

			var scopes = EnclosingNamespaces(ownerNode);
			var (targets, ambiguous) = ResolveImportTargets(reference, scopes, visible);
			if (ambiguous)
			{
				diagnostics.Add(new Diagnostic(
					DiagnosticSeverity.Warning,
					$"C# import \"{reference.Target}\" from \"{contribution.SourcePath}\" is ambiguous"));
			}

			for (var t = 0; t < targets.Count; t++)
			{
				var target = targets[t];
				importEdges.Add(new Edge(source.Id, target.Id, CSharpKinds.ImportsFromRelation, source.Evidence));
				importNodes.Add(source);
				importNodes.Add(target);
				if (haveFile &&
					visible.TryGetFile(target.Evidence.Span.Path, out var targetFile) &&
					!string.Equals(targetFile.Id, sourceFile.Id, StringComparison.Ordinal))
				{
					fileLinks[(sourceFile.Id, targetFile.Id)] = sourceFile.Evidence;
					importNodes.Add(sourceFile);
					importNodes.Add(targetFile);
				}
			}
		}
	}

	private static List<string> EnclosingNamespaces(Node owner)
	{
		var scopes = new List<string>();
		if (string.Equals(owner.Kind, CSharpKinds.NamespaceNodeKind, StringComparison.Ordinal))
		{
			var name = FullName(owner);
			while (name.Length > 0)
			{
				scopes.Add(name);
				var cut = name.LastIndexOf('.');
				if (cut < 0)
				{
					break;
				}
				name = name[..cut];
			}
		}
		scopes.Add(string.Empty);
		return scopes;
	}

	private static (List<Node> Targets, bool Ambiguous) ResolveImportTargets(
		UnresolvedReference reference,
		List<string> scopes,
		VisibleSymbols visible)
	{
		var isStatic = reference.Bindings.Count == 1 &&
			string.Equals(reference.Bindings[0].ExportedName, CSharpKinds.StaticBinding, StringComparison.Ordinal);
		var isAlias = reference.Bindings.Count == 1 &&
			!string.IsNullOrEmpty(reference.Bindings[0].LocalName);

		for (var i = 0; i < scopes.Count; i++)
		{
			var name = Scoped(scopes[i], reference.Target);
			if (isStatic || isAlias)
			{
				var types = visible.GetTypes(name, out _);
				if (types.Count > 1)
				{
					return ([], true);
				}
				if (types.Count == 1 &&
					(isAlias || (isStatic && !string.Equals(types[0].Kind, CSharpKinds.DelegateNodeKind, StringComparison.Ordinal))))
				{
					return ([types[0]], false);
				}
			}

			if (isStatic)
			{
				continue;
			}

			var namespaces = visible.GetAllNamespaces(name);
			if (namespaces.Count > 0)
			{
				return (namespaces, false);
			}
		}

		return ([], false);
	}

	private static void ResolveSymbols(
		Contribution contribution,
		VisibleSymbols visible,
		List<Node> resolutionNodes,
		List<Edge> resolutionEdges,
		List<Diagnostic> diagnostics,
		List<Node> typeNodes,
		List<Edge> typeEdges)
	{
		var references = contribution.SymbolReferences;
		if (references.Count == 0)
		{
			return;
		}

		var facts = contribution.Facts;
		var sources = new Dictionary<string, Node>(facts.Nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			var node = facts.Nodes[i];
			sources[node.Id] = node;
		}

		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			if (!sources.TryGetValue(reference.SourceId, out var source))
			{
				continue;
			}

			var scopes = LookupScopes(FullName(source));
			List<Node> matches;

			switch (reference.Relation)
			{
				case CSharpKinds.BaseTypeRelation:
				case CSharpKinds.ExtendsRelation:
				case CSharpKinds.ImplementsRelation:
					// A base list is read outside the declaring type's own members.
					matches = LookupType(visible, scopes, startIndex: 1, reference.Target, out _, out _);
					if (matches.Count == 1)
					{
						if (TryGetTypeRelation(source.Kind, matches[0].Kind, reference.Relation, out var resolvedRelation))
						{
							typeNodes.Add(source);
							typeNodes.Add(matches[0]);
							typeEdges.Add(new Edge(source.Id, matches[0].Id, resolvedRelation, reference.Evidence));
						}
						continue;
					}
					break;
				case CSharpKinds.ReferencesRelation:
					matches = LookupType(visible, scopes, startIndex: 0, reference.Target, out _, out _);
					break;
				case CSharpKinds.CallsRelation:
					matches = LookupMethod(visible, scopes, reference.Target);
					break;
				default:
					continue;
			}

			if (matches.Count > 1)
			{
				diagnostics.Add(new Diagnostic(
					DiagnosticSeverity.Warning,
					$"C# {RelationLabel(reference.Relation)} \"{reference.Target}\" from \"{contribution.SourcePath}\" is ambiguous"));
				continue;
			}

			if (matches.Count == 1)
			{
				resolutionNodes.Add(source);
				resolutionNodes.Add(matches[0]);
				resolutionEdges.Add(new Edge(reference.SourceId, matches[0].Id, reference.Relation, reference.Evidence));
			}
		}
	}

	private static string RelationLabel(string relation) => relation switch
	{
		CSharpKinds.CallsRelation => "call",
		CSharpKinds.BaseTypeRelation or CSharpKinds.ExtendsRelation or CSharpKinds.ImplementsRelation => "base type",
		_ => "reference",
	};

	private static bool TryGetTypeRelation(string sourceKind, string targetKind, string extractedRelation, out string relation)
	{
		if (string.Equals(targetKind, CSharpKinds.InterfaceNodeKind, StringComparison.Ordinal))
		{
			if (string.Equals(sourceKind, CSharpKinds.InterfaceNodeKind, StringComparison.Ordinal))
			{
				relation = CSharpKinds.ExtendsRelation;
				return true;
			}

			if (string.Equals(sourceKind, CSharpKinds.ClassNodeKind, StringComparison.Ordinal) ||
				string.Equals(sourceKind, CSharpKinds.StructNodeKind, StringComparison.Ordinal) ||
				string.Equals(sourceKind, CSharpKinds.RecordNodeKind, StringComparison.Ordinal))
			{
				relation = CSharpKinds.ImplementsRelation;
				return true;
			}

			relation = string.Empty;
			return false;
		}

		if (string.Equals(extractedRelation, CSharpKinds.BaseTypeRelation, StringComparison.Ordinal) &&
			string.Equals(sourceKind, targetKind, StringComparison.Ordinal) &&
			(string.Equals(sourceKind, CSharpKinds.ClassNodeKind, StringComparison.Ordinal) ||
			string.Equals(sourceKind, CSharpKinds.RecordNodeKind, StringComparison.Ordinal)))
		{
			relation = CSharpKinds.ExtendsRelation;
			return true;
		}

		relation = string.Empty;
		return false;
	}

	private static List<string> LookupScopes(string name)
	{
		var scopes = new List<string> { name };
		var current = name;
		while (true)
		{
			var position = current.LastIndexOf('.');
			if (position < 0)
			{
				scopes.Add(string.Empty);
				return scopes;
			}
			current = current[..position];
			scopes.Add(current);
		}
	}

	private static string Scoped(string scope, string name) =>
		scope.Length == 0 ? name : string.Concat(scope, ".", name);

	private static readonly List<Node> EmptyNodes = [];

	private static List<Node> LookupType(
		VisibleSymbols visible,
		List<string> scopes,
		int startIndex,
		string name,
		out ProjectSymbols? foundTier,
		out string foundFullName)
	{
		for (var i = startIndex; i < scopes.Count; i++)
		{
			var full = Scoped(scopes[i], name);
			var matches = visible.GetTypes(full, out var tier);
			if (matches.Count > 0)
			{
				foundTier = tier;
				foundFullName = full;
				return matches;
			}
		}

		foundTier = null;
		foundFullName = string.Empty;
		return EmptyNodes;
	}

	private static List<Node> LookupMethod(VisibleSymbols visible, List<string> scopes, string target)
	{
		var position = target.LastIndexOf('.');
		if (position >= 0)
		{
			var matches = LookupType(visible, scopes, startIndex: 0, target[..position], out var tier, out var full);
			if (matches.Count != 1 || tier is null)
			{
				return matches;
			}
			return tier.GetMethods(string.Concat(full, ".", target[(position + 1)..]));
		}

		for (var i = 0; i < scopes.Count; i++)
		{
			var scope = scopes[i];
			if (visible.Own.HasType(scope))
			{
				return visible.Own.GetMethods(string.Concat(scope, ".", target));
			}
			if (visible.Referenced.HasType(scope))
			{
				return visible.Referenced.GetMethods(string.Concat(scope, ".", target));
			}
		}

		return EmptyNodes;
	}

	private static string FullName(Node node)
	{
		var prefix = node.Evidence.Span.Path + "::";
		return node.QualifiedName.StartsWith(prefix, StringComparison.Ordinal)
			? node.QualifiedName[prefix.Length..]
			: node.QualifiedName;
	}

	private static List<Node> UniqueNodes(List<Node> nodes)
	{
		var seen = new HashSet<string>(nodes.Count, StringComparer.Ordinal);
		var unique = new List<Node>(nodes.Count);
		for (var i = 0; i < nodes.Count; i++)
		{
			var node = nodes[i];
			if (seen.Add(node.Id))
			{
				unique.Add(node);
			}
		}
		unique.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));
		return unique;
	}

	private static List<Edge> StableSortEdges(List<Edge> edges)
	{
		if (edges.Count <= 1)
		{
			return edges;
		}

		var indexed = new (Edge Edge, int Index)[edges.Count];
		for (var i = 0; i < edges.Count; i++)
		{
			indexed[i] = (edges[i], i);
		}

		Array.Sort(indexed, static (left, right) =>
		{
			var cmp = StringComparer.Ordinal.Compare(left.Edge.SourceId, right.Edge.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = StringComparer.Ordinal.Compare(left.Edge.TargetId, right.Edge.TargetId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = StringComparer.Ordinal.Compare(left.Edge.Relation, right.Edge.Relation);
			return cmp != 0 ? cmp : left.Index.CompareTo(right.Index);
		});

		var sorted = new List<Edge>(edges.Count);
		for (var i = 0; i < indexed.Length; i++)
		{
			sorted.Add(indexed[i].Edge);
		}
		return sorted;
	}

	private sealed class ProjectSymbols
	{
		private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
		private readonly Dictionary<string, List<Node>> _namespaces = new(StringComparer.Ordinal);
		private readonly Dictionary<string, List<Node>> _types = new(StringComparer.Ordinal);
		private readonly Dictionary<string, List<Node>> _methods = new(StringComparer.Ordinal);
		private readonly Dictionary<string, Node> _files = new(StringComparer.Ordinal);

		public void AddNodes(IReadOnlyList<Node> nodes)
		{
			for (var i = 0; i < nodes.Count; i++)
			{
				var node = nodes[i];
				if (_seen.Contains(node.Id))
				{
					continue;
				}

				if (string.Equals(node.Kind, "file", StringComparison.Ordinal))
				{
					_files[node.QualifiedName] = node;
				}
				else if (string.Equals(node.Kind, CSharpKinds.NamespaceNodeKind, StringComparison.Ordinal))
				{
					AddToBucket(_namespaces, FullName(node), node);
				}
				else if (CSharpKinds.IsTypeNodeKind(node.Kind))
				{
					AddToBucket(_types, FullName(node), node);
				}
				else if (string.Equals(node.Kind, CSharpKinds.MethodNodeKind, StringComparison.Ordinal))
				{
					AddToBucket(_methods, FullName(node), node);
				}
				else
				{
					continue;
				}

				_seen.Add(node.Id);
			}
		}

		private static readonly List<Node> EmptyNodes = [];

		public bool TryGetFile(string path, out Node file) => _files.TryGetValue(path, out file);

		public bool HasType(string fullName) => _types.TryGetValue(fullName, out var list) && list.Count > 0;

		public List<Node> GetTypes(string fullName) =>
			_types.TryGetValue(fullName, out var list) ? list : EmptyNodes;

		public List<Node> GetMethods(string fullName) =>
			_methods.TryGetValue(fullName, out var list) ? list : EmptyNodes;

		public void AppendNamespaces(string fullName, List<Node> destination)
		{
			if (_namespaces.TryGetValue(fullName, out var list))
			{
				destination.AddRange(list);
			}
		}

		private static void AddToBucket(Dictionary<string, List<Node>> bucket, string key, Node node)
		{
			if (!bucket.TryGetValue(key, out var list))
			{
				list = new List<Node>();
				bucket[key] = list;
			}
			list.Add(node);
		}
	}

	private sealed class VisibleSymbols
	{
		public ProjectSymbols Own { get; } = new();

		public ProjectSymbols Referenced { get; } = new();

		public bool TryGetFile(string path, out Node file) =>
			Own.TryGetFile(path, out file) || Referenced.TryGetFile(path, out file);

		public List<Node> GetTypes(string fullName, out ProjectSymbols? tier)
		{
			var ownMatches = Own.GetTypes(fullName);
			if (ownMatches.Count > 0)
			{
				tier = Own;
				return ownMatches;
			}

			var referencedMatches = Referenced.GetTypes(fullName);
			if (referencedMatches.Count > 0)
			{
				tier = Referenced;
				return referencedMatches;
			}

			tier = null;
			return EmptyNodes;
		}

		public List<Node> GetAllNamespaces(string fullName)
		{
			var result = new List<Node>();
			Own.AppendNamespaces(fullName, result);
			Referenced.AppendNamespaces(fullName, result);
			return result;
		}
	}
}
