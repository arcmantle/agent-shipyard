using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Extraction.CSharp;

public static class CSharpInvalidation
{
	private const int ResolverPageSize = 128;

	public static bool IsProjectFileChanged(IReadOnlyList<string> changedPaths)
	{
		ArgumentNullException.ThrowIfNull(changedPaths);
		for (var i = 0; i < changedPaths.Count; i++)
		{
			var path = changedPaths[i];
			if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
				path.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	public static IReadOnlyList<string> GetAllCSharpPaths(IReadOnlyList<DiscoveredSource> discovered)
	{
		ArgumentNullException.ThrowIfNull(discovered);
		var paths = new List<string>();
		for (var i = 0; i < discovered.Count; i++)
		{
			var path = discovered[i].Path;
			if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
			{
				paths.Add(path);
			}
		}
		return paths;
	}

	public static async ValueTask<IReadOnlyList<string>> FindAdditionalAffectedPathsAsync(
		string workspaceRoot,
		IGraphStore store,
		Snapshot snapshot,
		IReadOnlyList<DiscoveredSource> discovered,
		IReadOnlyList<string> changedPaths,
		IReadOnlyList<Contribution> changedContributions,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(discovered);
		ArgumentNullException.ThrowIfNull(changedPaths);
		ArgumentNullException.ThrowIfNull(changedContributions);

		var combined = new HashSet<string>(StringComparer.Ordinal);
		if (IsProjectFileChanged(changedPaths))
		{
			var allCSharp = GetAllCSharpPaths(discovered);
			for (var i = 0; i < allCSharp.Count; i++)
			{
				combined.Add(allCSharp[i]);
			}
		}

		if (changedContributions.Count > 0)
		{
			var declarationAffected = await FindDeclarationAffectedPathsAsync(
				workspaceRoot,
				store,
				snapshot,
				discovered,
				changedContributions,
				cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < declarationAffected.Count; i++)
			{
				combined.Add(declarationAffected[i]);
			}
		}

		var sorted = new List<string>(combined);
		sorted.Sort(StringComparer.Ordinal);
		return sorted;
	}

	public static ValueTask<IReadOnlyList<string>> FindDeclarationAffectedPathsAsync(
		string workspaceRoot,
		IGraphStore store,
		Snapshot snapshot,
		IReadOnlyList<DiscoveredSource> discovered,
		IReadOnlyList<Contribution> changedContributions,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		return FindDeclarationAffectedPathsAsync(
			workspaceRoot,
			new StoreSnapshotResolverIndex(store, snapshot),
			discovered,
			changedContributions,
			cancellationToken);
	}

	public static async ValueTask<IReadOnlyList<string>> FindDeclarationAffectedPathsAsync(
		string workspaceRoot,
		IResolverIndex index,
		IReadOnlyList<DiscoveredSource> discovered,
		IReadOnlyList<Contribution> changedContributions,
		CancellationToken cancellationToken = default)
	{
		ArgumentException.ThrowIfNullOrEmpty(workspaceRoot);
		ArgumentNullException.ThrowIfNull(index);
		ArgumentNullException.ThrowIfNull(discovered);
		ArgumentNullException.ThrowIfNull(changedContributions);

		var changedPaths = new HashSet<string>(changedContributions.Count, StringComparer.Ordinal);
		var addedOrRemovedNames = new HashSet<string>(StringComparer.Ordinal);
		var changedProjects = new HashSet<string>(StringComparer.Ordinal);

		var knownProjects = new List<string>();
		var seenProjects = new HashSet<string>(StringComparer.Ordinal);
		for (var i = 0; i < discovered.Count; i++)
		{
			var source = discovered[i];
			if (source.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) &&
				seenProjects.Add(source.ProjectId))
			{
				knownProjects.Add(source.ProjectId);
			}
		}

		for (var i = 0; i < changedContributions.Count; i++)
		{
			var contribution = changedContributions[i];
			var sourcePath = contribution.SourcePath;
			changedPaths.Add(sourcePath);

			if (!string.Equals(contribution.Metadata.Name, CSharpKinds.ExtractorName, StringComparison.Ordinal))
			{
				continue;
			}

			// A deleted source has no project in discovery any more; the store knows which project held it.
			List<string> candidates = string.IsNullOrEmpty(contribution.ProjectId)
				? knownProjects
				: [contribution.ProjectId];

			var previousNames = new HashSet<string>(StringComparer.Ordinal);
			var projectId = contribution.ProjectId;
			for (var c = 0; c < candidates.Count; c++)
			{
				var candidate = candidates[c];
				var (previous, found) = await index.TryGetResolverTargetAsync(
					new ResolverTargetRequest(candidate, CSharpKinds.ExtractorName, sourcePath),
					cancellationToken).ConfigureAwait(false);
				if (!found || previous is null)
				{
					continue;
				}

				projectId = candidate;
				for (var n = 0; n < previous.Nodes.Count; n++)
				{
					var node = previous.Nodes[n];
					if (TryGetDeclaredName(node.Kind, node.QualifiedName, node.Evidence.Span.Path, out var name))
					{
						previousNames.Add(name);
					}
				}
				break;
			}

			var currentNames = new HashSet<string>(StringComparer.Ordinal);
			var currentNodes = contribution.Facts.Nodes;
			for (var n = 0; n < currentNodes.Count; n++)
			{
				var node = currentNodes[n];
				if (TryGetDeclaredName(node.Kind, node.QualifiedName, node.Evidence.Span.Path, out var name))
				{
					currentNames.Add(name);
				}
			}

			// A new name can resolve or shadow a reference. A removed name can end ambiguity.
			foreach (var name in currentNames)
			{
				if (!previousNames.Contains(name))
				{
					addedOrRemovedNames.Add(LastNameSegment(name));
					if (!string.IsNullOrEmpty(projectId))
					{
						changedProjects.Add(projectId);
					}
				}
			}

			foreach (var name in previousNames)
			{
				if (!currentNames.Contains(name))
				{
					addedOrRemovedNames.Add(LastNameSegment(name));
					if (!string.IsNullOrEmpty(projectId))
					{
						changedProjects.Add(projectId);
					}
				}
			}
		}

		if (addedOrRemovedNames.Count == 0)
		{
			return [];
		}

		var projects = new HashSet<string>(StringComparer.Ordinal);
		var checkedProjects = new HashSet<string>(StringComparer.Ordinal);
		for (var i = 0; i < discovered.Count; i++)
		{
			var source = discovered[i];
			if (!source.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			if (changedProjects.Contains(source.ProjectId))
			{
				projects.Add(source.ProjectId);
				continue;
			}

			if (!checkedProjects.Add(source.ProjectId))
			{
				continue;
			}

			var referenced = CSharpReferences.GetReferencedProjects(workspaceRoot, source.ProjectId);
			for (var r = 0; r < referenced.Count; r++)
			{
				if (changedProjects.Contains(referenced[r]))
				{
					projects.Add(source.ProjectId);
					break;
				}
			}
		}

		var projectIds = new List<string>(projects);
		projectIds.Sort(StringComparer.Ordinal);

		var affected = new HashSet<string>(StringComparer.Ordinal);
		for (var i = 0; i < projectIds.Count; i++)
		{
			var projectId = projectIds[i];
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
						Limit: ResolverPageSize),
					cancellationToken).ConfigureAwait(false);
				if (targets.Count == 0)
				{
					break;
				}

				for (var t = 0; t < targets.Count; t++)
				{
					var target = targets[t];
					after = target.SourcePath;
					if (!changedPaths.Contains(target.SourcePath) && ReferencesAny(target, addedOrRemovedNames))
					{
						affected.Add(target.SourcePath);
					}
				}
			}
		}

		var sortedAffected = new List<string>(affected);
		sortedAffected.Sort(StringComparer.Ordinal);
		return sortedAffected;
	}

	private static bool ReferencesAny(ResolverTarget target, HashSet<string> names)
	{
		for (var i = 0; i < target.SymbolReferences.Count; i++)
		{
			if (names.Contains(LastNameSegment(target.SymbolReferences[i].Target)))
			{
				return true;
			}
		}
		for (var i = 0; i < target.UnresolvedReferences.Count; i++)
		{
			if (names.Contains(LastNameSegment(target.UnresolvedReferences[i].Target)))
			{
				return true;
			}
		}
		return false;
	}

	private static bool TryGetDeclaredName(string kind, string qualifiedName, string sourcePath, out string name)
	{
		if (CSharpKinds.IsImportableSurfaceKind(kind))
		{
			var prefix = sourcePath + "::";
			name = qualifiedName.StartsWith(prefix, StringComparison.Ordinal)
				? qualifiedName[prefix.Length..]
				: qualifiedName;
			return true;
		}
		name = string.Empty;
		return false;
	}

	private static string LastNameSegment(string name)
	{
		var index = name.LastIndexOf('.');
		return index >= 0 ? name[(index + 1)..] : name;
	}

	private sealed class StoreSnapshotResolverIndex(IGraphStore store, Snapshot snapshot) : IResolverIndex
	{
		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken) =>
			store.TryGetResolverTargetAsync(snapshot, request, cancellationToken);

		public ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken) =>
			store.GetResolverPackagePageAsync(snapshot, request, cancellationToken);
	}
}
