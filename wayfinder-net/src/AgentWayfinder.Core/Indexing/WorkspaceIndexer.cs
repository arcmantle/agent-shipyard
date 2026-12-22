using System.Diagnostics;
using AgentWayfinder.Core.Discovery;
using AgentWayfinder.Core.Extraction;
using AgentWayfinder.Core.Extraction.CSharp;
using AgentWayfinder.Core.Graph;
using AgentWayfinder.Core.Storage;

namespace AgentWayfinder.Core.Indexing;

public sealed class WorkspaceIndexer
{
	private const string CSharpLanguage = "csharp";
	private const string GoLanguage = "go";

	private readonly IExtractorRegistry _registry;
	private readonly IWorkspaceDiscoverer _discoverer;

	public WorkspaceIndexer(IExtractorRegistry registry, IWorkspaceDiscoverer? discoverer = null)
	{
		ArgumentNullException.ThrowIfNull(registry);
		_registry = registry;
		_discoverer = discoverer ?? new WorkspaceDiscoverer();
	}

	public async ValueTask<IndexResult> IndexAsync(
		IGraphStore store,
		IndexRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrEmpty(request.Root);

		var root = Path.GetFullPath(request.Root);
		var allowEmpty = false;
		try
		{
			_ = await store.OpenSnapshotAsync(new OpenSnapshotRequest(root), cancellationToken).ConfigureAwait(false);
			allowEmpty = true;
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.WorkspaceNotFound)
		{
			allowEmpty = false;
		}

		var pipeline = new InitialIndexPipeline(store, _registry, _discoverer, request, root, allowEmpty);
		return await pipeline.RunAsync(cancellationToken).ConfigureAwait(false);
	}

	public async ValueTask<Snapshot> PublishBatchAsync(
		IGraphStore store,
		IndexBatchRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrEmpty(request.Root);

		var root = Path.GetFullPath(request.Root);
		var discovery = _discoverer.Discover(root, new DiscoverOptions(request.ConfiguredRoots));

		Snapshot snapshot;
		try
		{
			snapshot = await store.OpenSnapshotAsync(new OpenSnapshotRequest(root), cancellationToken).ConfigureAwait(false);
		}
		catch (StorageException ex) when (ex.ErrorCode == StorageErrorCode.WorkspaceNotFound)
		{
			var fullResult = await IndexAsync(
				store,
				new IndexRequest
				{
					Root = root,
					ConfiguredRoots = request.ConfiguredRoots,
					RetainCatalogUnits = request.RetainCatalogUnits,
				},
				cancellationToken).ConfigureAwait(false);
			return fullResult.Snapshot;
		}

		var sourcesByPath = new Dictionary<string, DiscoveredSource>(discovery.Sources.Count, StringComparer.Ordinal);
		for (var i = 0; i < discovery.Sources.Count; i++)
		{
			sourcesByPath[discovery.Sources[i].Path] = discovery.Sources[i];
		}

		var changedPaths = new List<string>(request.ChangedPaths.Count);
		var changedSet = new HashSet<string>(request.ChangedPaths.Count, StringComparer.Ordinal);
		for (var i = 0; i < request.ChangedPaths.Count; i++)
		{
			var normalizedPath = NormalizeChangedPath(root, request.ChangedPaths[i]);
			if (changedSet.Add(normalizedPath))
			{
				changedPaths.Add(normalizedPath);
			}
		}
		changedPaths.Sort(StringComparer.Ordinal);

		var (changed, deletedPaths) = ExtractChangedSources(root, changedPaths, sourcesByPath, request.RetainCatalogUnits);
		var projectFilesChanged = CSharpInvalidation.IsProjectFileChanged(changedPaths);
		if (changed.Count == 0 && !projectFilesChanged)
		{
			return snapshot;
		}

		var affectedSelectionStarted = Stopwatch.GetTimestamp();
		var affectedPaths = new List<string>();
		if (changed.Count > 0)
		{
			var changedContributions = ContributionsFromSources(changed);
			var changedUpdate = GraphUpdate.Create(changedContributions);
			var foundAffected = await store.FindAffectedSourcesAsync(
				snapshot,
				new AffectedSourcesRequest(changedUpdate),
				cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < foundAffected.Count; i++)
			{
				affectedPaths.Add(foundAffected[i]);
			}

			var declarationAffected = await CSharpInvalidation.FindDeclarationAffectedPathsAsync(
				root,
				store,
				snapshot,
				discovery.Sources,
				changedContributions,
				cancellationToken).ConfigureAwait(false);
			for (var i = 0; i < declarationAffected.Count; i++)
			{
				affectedPaths.Add(declarationAffected[i]);
			}
		}

		if (projectFilesChanged)
		{
			var allCSharp = CSharpInvalidation.GetAllCSharpPaths(discovery.Sources);
			for (var i = 0; i < allCSharp.Count; i++)
			{
				affectedPaths.Add(allCSharp[i]);
			}
		}

		InitialIndexPipeline.ReportMeasurement(
			request.Measurement,
			IndexMeasurementNames.AffectedSourceSelection,
			Stopwatch.GetElapsedTime(affectedSelectionStarted));

		var affectedSources = new List<DiscoveredSource>(affectedPaths.Count);
		var seenAffected = new HashSet<string>(affectedPaths.Count, StringComparer.Ordinal);
		for (var i = 0; i < affectedPaths.Count; i++)
		{
			var sourcePath = affectedPaths[i];
			if (changedSet.Contains(sourcePath) || !seenAffected.Add(sourcePath))
			{
				continue;
			}
			if (sourcesByPath.TryGetValue(sourcePath, out var source))
			{
				affectedSources.Add(source);
			}
		}

		var affected = ExtractDiscoveredSources(root, affectedSources, request.RetainCatalogUnits);
		var updateSources = new List<InitialIndexPipeline.ExtractedSource>(changed.Count + affected.Count);
		updateSources.AddRange(changed);
		updateSources.AddRange(affected);

		var restorationStarted = Stopwatch.GetTimestamp();
		InitialIndexPipeline.ReportMeasurement(
			request.Measurement,
			IndexMeasurementNames.ContributionRestoration,
			Stopwatch.GetElapsedTime(restorationStarted));

		var resolutionStarted = Stopwatch.GetTimestamp();
		var (workspaceFacts, dependencyFacts) = await ResolveIncrementalWorkspaceFactsAsync(
			root,
			store,
			snapshot,
			discovery.Sources,
			updateSources,
			deletedPaths,
			cancellationToken).ConfigureAwait(false);
		InitialIndexPipeline.ReportMeasurement(
			request.Measurement,
			IndexMeasurementNames.WorkspaceResolution,
			Stopwatch.GetElapsedTime(resolutionStarted));

		var contributions = AttachResolvedDependencies(ContributionsFromSources(updateSources), dependencyFacts);
		var update = GraphUpdate.Create(contributions);

		return await store.PublishAsync(
			new PublishRequest
			{
				Workspace = root,
				Update = update,
				WorkspaceFacts = workspaceFacts,
				ReplacedWorkspaceFactOwners = SortedSourcePaths(updateSources),
				Measurement = measurement =>
					InitialIndexPipeline.ReportMeasurement(request.Measurement, measurement.Name, measurement.Duration),
			},
			cancellationToken).ConfigureAwait(false);
	}

	private (List<InitialIndexPipeline.ExtractedSource> Extracted, HashSet<string> Deleted) ExtractChangedSources(
		string root,
		List<string> paths,
		Dictionary<string, DiscoveredSource> sourcesByPath,
		bool retainCatalogUnits)
	{
		var discovered = new List<DiscoveredSource>(paths.Count);
		var deleted = new HashSet<string>(StringComparer.Ordinal);
		var deletions = new List<InitialIndexPipeline.ExtractedSource>();

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			if (sourcesByPath.TryGetValue(sourcePath, out var source))
			{
				discovered.Add(source);
				continue;
			}

			if (!_registry.TryGetForPath(sourcePath, out var extractor))
			{
				continue;
			}

			var contribution = Contribution.Create(
				extractor.Vocabulary,
				new ContributionInput
				{
					SourcePath = sourcePath,
					Metadata = extractor.Metadata,
				});
			deletions.Add(new InitialIndexPipeline.ExtractedSource(string.Empty, extractor.Metadata.Name, contribution));
			deleted.Add(sourcePath);
		}

		var extracted = ExtractDiscoveredSources(root, discovered, retainCatalogUnits);
		extracted.AddRange(deletions);
		return (extracted, deleted);
	}

	private List<InitialIndexPipeline.ExtractedSource> ExtractDiscoveredSources(
		string root,
		List<DiscoveredSource> sources,
		bool retainCatalogUnits)
	{
		var results = new List<InitialIndexPipeline.ExtractedSource>(sources.Count);
		if (sources.Count == 0)
		{
			return results;
		}

		using var pool = new InitialIndexPipeline.ExtractionWorkerPool(_registry, retainCatalogUnits);
		for (var i = 0; i < sources.Count; i++)
		{
			results.Add(InitialIndexPipeline.ExtractDiscoveredSource(root, sources[i], _registry, pool));
		}
		return results;
	}

	private async ValueTask<(Facts WorkspaceFacts, Facts DependencyFacts)> ResolveIncrementalWorkspaceFactsAsync(
		string root,
		IGraphStore store,
		Snapshot snapshot,
		IReadOnlyList<DiscoveredSource> discovered,
		List<InitialIndexPipeline.ExtractedSource> updateSources,
		HashSet<string> deletedPaths,
		CancellationToken cancellationToken)
	{
		var groupSet = new HashSet<(string ProjectId, string Language)>();
		for (var i = 0; i < discovered.Count; i++)
		{
			if (_registry.TryGetForPath(discovered[i].Path, out var extractor))
			{
				groupSet.Add((discovered[i].ProjectId, extractor.Metadata.Name));
			}
		}

		var overrides = new Dictionary<string, InitialIndexPipeline.ExtractedSource>(updateSources.Count, StringComparer.Ordinal);
		for (var i = 0; i < updateSources.Count; i++)
		{
			overrides[updateSources[i].Contribution.SourcePath] = updateSources[i];
		}

		var sortedGroups = new List<(string ProjectId, string Language)>(groupSet);
		sortedGroups.Sort(static (left, right) =>
		{
			var cmp = string.CompareOrdinal(left.ProjectId, right.ProjectId);
			return cmp != 0 ? cmp : string.CompareOrdinal(left.Language, right.Language);
		});

		var resolverIndex = new SnapshotOverrideResolverIndex(store, snapshot, overrides, deletedPaths);
		var workspaceNodes = new List<Node>();
		var workspaceEdges = new List<Edge>();
		var dependencyNodes = new List<Node>();

		for (var g = 0; g < sortedGroups.Count; g++)
		{
			var (projectId, language) = sortedGroups[g];
			if (!_registry.TryGetByLanguage(language, out var extractor))
			{
				throw new InvalidOperationException($"unsupported resolver \"{language}\"");
			}

			var contributions = SelectIncrementalContributions(projectId, language, overrides, deletedPaths);
			if (contributions.Count == 0)
			{
				continue;
			}

			var fileView = CreateResolverFileView(root, projectId, language);
			var offset = 0;
			while (offset < contributions.Count)
			{
				var pageSize = Math.Min(contributions.Count - offset, InitialIndexPipeline.ResolverProjectionPageSize);
				var page = contributions.GetRange(offset, pageSize);
				offset += pageSize;

				var resolution = await extractor.ResolvePageAsync(
					page,
					projectId,
					resolverIndex,
					fileView,
					cancellationToken).ConfigureAwait(false);

				if (string.Equals(language, CSharpLanguage, StringComparison.Ordinal))
				{
					workspaceNodes.AddRange(resolution.Facts.Nodes);
				}
				dependencyNodes.AddRange(resolution.Facts.Nodes);
				workspaceEdges.AddRange(resolution.Facts.Edges);
			}
		}

		return (
			new Facts(workspaceNodes, workspaceEdges),
			new Facts(dependencyNodes, workspaceEdges));
	}

	private static List<Contribution> SelectIncrementalContributions(
		string projectId,
		string language,
		Dictionary<string, InitialIndexPipeline.ExtractedSource> overrides,
		HashSet<string> deletedPaths)
	{
		var paths = new List<string>();
		foreach (var pair in overrides)
		{
			var source = pair.Value;
			if (!string.Equals(source.ProjectId, projectId, StringComparison.Ordinal) ||
				!string.Equals(source.Language, language, StringComparison.Ordinal))
			{
				continue;
			}
			if (deletedPaths.Contains(pair.Key))
			{
				continue;
			}
			paths.Add(pair.Key);
		}

		paths.Sort(StringComparer.Ordinal);
		var contributions = new List<Contribution>(paths.Count);
		for (var i = 0; i < paths.Count; i++)
		{
			contributions.Add(overrides[paths[i]].Contribution);
		}
		return contributions;
	}

	internal static IReadOnlyList<Contribution> AttachResolvedDependencies(
		IReadOnlyList<Contribution> contributions,
		Facts facts)
	{
		var pathsByFileId = new Dictionary<string, string>(contributions.Count, StringComparer.Ordinal);
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var isCSharp = string.Equals(contribution.Metadata.Name, CSharpLanguage, StringComparison.Ordinal);
			var nodes = contribution.Facts.Nodes;
			for (var j = 0; j < nodes.Count; j++)
			{
				var node = nodes[j];
				if (isCSharp || string.Equals(node.Kind, "file", StringComparison.Ordinal))
				{
					pathsByFileId[node.Id] = contribution.SourcePath;
				}
			}
		}

		for (var i = 0; i < facts.Nodes.Count; i++)
		{
			var node = facts.Nodes[i];
			if (string.IsNullOrEmpty(node.Evidence.Span.Path))
			{
				continue;
			}
			if (string.Equals(node.Kind, "file", StringComparison.Ordinal) ||
				node.Evidence.Extractor.StartsWith(CSharpLanguage + "@", StringComparison.Ordinal))
			{
				pathsByFileId[node.Id] = node.Evidence.Span.Path;
			}
		}

		var targetsBySourcePath = new Dictionary<string, HashSet<string>>(contributions.Count, StringComparer.Ordinal);
		for (var i = 0; i < facts.Edges.Count; i++)
		{
			var edge = facts.Edges[i];
			if (!pathsByFileId.TryGetValue(edge.SourceId, out var sourcePath) ||
				!pathsByFileId.TryGetValue(edge.TargetId, out var targetPath) ||
				string.Equals(sourcePath, targetPath, StringComparison.Ordinal))
			{
				continue;
			}

			if (!targetsBySourcePath.TryGetValue(sourcePath, out var targets))
			{
				targets = new HashSet<string>(StringComparer.Ordinal);
				targetsBySourcePath[sourcePath] = targets;
			}
			targets.Add(targetPath);
		}

		var updated = new Contribution[contributions.Count];
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!targetsBySourcePath.TryGetValue(contribution.SourcePath, out var targets) || targets.Count == 0)
			{
				updated[i] = contribution.WithDependencies([]);
				continue;
			}

			var sortedTargets = new List<string>(targets);
			sortedTargets.Sort(StringComparer.Ordinal);
			var dependencies = new Dependency[sortedTargets.Count];
			for (var j = 0; j < sortedTargets.Count; j++)
			{
				dependencies[j] = new Dependency(contribution.SourcePath, sortedTargets[j]);
			}
			updated[i] = contribution.WithDependencies(dependencies);
		}

		return updated;
	}

	internal static Contribution CreateProjectionContribution(ResolverProjection projection, Vocabulary vocabulary) =>
		Contribution.Create(
			vocabulary,
			new ContributionInput
			{
				ProjectId = projection.ProjectId,
				SourcePath = projection.SourcePath,
				Metadata = projection.Metadata,
				Facts = new Facts(projection.Nodes, projection.Edges),
				UnresolvedReferences = projection.UnresolvedReferences,
				SymbolReferences = projection.SymbolReferences,
				ExportedSurfaces = projection.ExportedSurfaces,
				Dependencies = projection.Dependencies,
				Diagnostics = projection.Diagnostics,
			});

	internal static ResolverFileView? CreateResolverFileView(string root, string projectId, string language)
	{
		if (string.Equals(language, CSharpLanguage, StringComparison.Ordinal))
		{
			return CSharpReferences.CreateResolverFileView(root, projectId);
		}

		if (!string.Equals(language, GoLanguage, StringComparison.Ordinal))
		{
			return null;
		}

		var projectRoot = projectId.StartsWith("project:", StringComparison.Ordinal)
			? projectId["project:".Length..]
			: projectId;
		if (string.IsNullOrEmpty(projectRoot))
		{
			projectRoot = ".";
		}

		var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
		var goModPath = string.Equals(projectRoot, ".", StringComparison.Ordinal)
			? Path.Combine(root, "go.mod")
			: Path.Combine(root, projectRoot.Replace('/', Path.DirectorySeparatorChar), "go.mod");
		if (File.Exists(goModPath))
		{
			files["go.mod"] = File.ReadAllBytes(goModPath);
		}

		var goWorkPath = Path.Combine(root, "go.work");
		if (File.Exists(goWorkPath))
		{
			files["go.work"] = File.ReadAllBytes(goWorkPath);
		}

		return ResolverFileView.Create(projectRoot, files);
	}

	private static Contribution[] ContributionsFromSources(List<InitialIndexPipeline.ExtractedSource> sources)
	{
		var contributions = new Contribution[sources.Count];
		for (var i = 0; i < sources.Count; i++)
		{
			contributions[i] = sources[i].Contribution;
		}
		return contributions;
	}

	private static string[] SortedSourcePaths(List<InitialIndexPipeline.ExtractedSource> sources)
	{
		var paths = new string[sources.Count];
		for (var i = 0; i < sources.Count; i++)
		{
			paths[i] = sources[i].Contribution.SourcePath;
		}
		Array.Sort(paths, StringComparer.Ordinal);
		return paths;
	}

	private static string NormalizeChangedPath(string root, string changedPath)
	{
		if (string.IsNullOrEmpty(changedPath))
		{
			throw new ArgumentException("changed path is required", nameof(changedPath));
		}

		var candidate = Path.IsPathRooted(changedPath)
			? changedPath
			: Path.Combine(root, changedPath);
		var fullCandidate = Path.GetFullPath(candidate);
		var relative = Path.GetRelativePath(root, fullCandidate);

		if (string.Equals(relative, ".", StringComparison.Ordinal) ||
			string.Equals(relative, "..", StringComparison.Ordinal) ||
			Path.IsPathRooted(relative) ||
			relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
			relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
		{
			throw new ArgumentException($"changed path \"{changedPath}\" is outside workspace", nameof(changedPath));
		}

		return relative.Replace('\\', '/');
	}

	private sealed class SnapshotOverrideResolverIndex : IResolverIndex
	{
		private readonly IGraphStore _store;
		private readonly Snapshot _snapshot;
		private readonly Dictionary<string, InitialIndexPipeline.ExtractedSource> _overrides;
		private readonly HashSet<string> _deleted;

		public SnapshotOverrideResolverIndex(
			IGraphStore store,
			Snapshot snapshot,
			Dictionary<string, InitialIndexPipeline.ExtractedSource> overrides,
			HashSet<string> deleted)
		{
			_store = store;
			_snapshot = snapshot;
			_overrides = overrides;
			_deleted = deleted;
		}

		public ValueTask<(ResolverTarget? Target, bool Found)> TryGetResolverTargetAsync(
			ResolverTargetRequest request,
			CancellationToken cancellationToken)
		{
			if (_deleted.Contains(request.SourcePath))
			{
				return ValueTask.FromResult<(ResolverTarget?, bool)>((null, false));
			}

			if (_overrides.TryGetValue(request.SourcePath, out var overridden) &&
				string.Equals(overridden.ProjectId, request.ProjectId, StringComparison.Ordinal) &&
				string.Equals(overridden.Language, request.Language, StringComparison.Ordinal))
			{
				return ValueTask.FromResult<(ResolverTarget?, bool)>((ToResolverTarget(overridden), true));
			}

			return _store.TryGetResolverTargetAsync(_snapshot, request, cancellationToken);
		}

		public async ValueTask<IReadOnlyList<ResolverTarget>> GetResolverPackagePageAsync(
			ResolverPackagePageRequest request,
			CancellationToken cancellationToken)
		{
			var stored = await _store.GetResolverPackagePageAsync(_snapshot, request, cancellationToken).ConfigureAwait(false);
			var targets = new List<ResolverTarget>(stored.Count);
			var seen = new HashSet<string>(stored.Count, StringComparer.Ordinal);

			for (var i = 0; i < stored.Count; i++)
			{
				var target = stored[i];
				if (_deleted.Contains(target.SourcePath))
				{
					continue;
				}
				seen.Add(target.SourcePath);
				if (_overrides.TryGetValue(target.SourcePath, out var overridden) &&
					string.Equals(overridden.ProjectId, request.ProjectId, StringComparison.Ordinal) &&
					string.Equals(overridden.Language, request.Language, StringComparison.Ordinal))
				{
					targets.Add(ToResolverTarget(overridden));
				}
				else
				{
					targets.Add(target);
				}
			}

			var overridePaths = new List<string>();
			foreach (var pair in _overrides)
			{
				var overridden = pair.Value;
				if (!_deleted.Contains(pair.Key) &&
					string.Equals(overridden.ProjectId, request.ProjectId, StringComparison.Ordinal) &&
					string.Equals(overridden.Language, request.Language, StringComparison.Ordinal) &&
					IsInPackage(pair.Key, request) &&
					string.CompareOrdinal(pair.Key, request.AfterSourcePath) > 0)
				{
					overridePaths.Add(pair.Key);
				}
			}

			overridePaths.Sort(StringComparer.Ordinal);
			var limit = Math.Min(overridePaths.Count, request.Limit);
			for (var i = 0; i < limit; i++)
			{
				var path = overridePaths[i];
				if (seen.Add(path))
				{
					targets.Add(ToResolverTarget(_overrides[path]));
				}
			}

			targets.Sort(static (left, right) => string.CompareOrdinal(left.SourcePath, right.SourcePath));
			if (targets.Count > request.Limit)
			{
				targets.RemoveRange(request.Limit, targets.Count - request.Limit);
			}

			return targets;
		}

		private static bool IsInPackage(string sourcePath, ResolverPackagePageRequest request)
		{
			var lastSlash = sourcePath.LastIndexOf('/');
			var dir = lastSlash < 0 ? "." : sourcePath[..lastSlash];
			if (!request.Recursive)
			{
				return string.Equals(dir, request.PackagePath, StringComparison.Ordinal);
			}
			return string.Equals(request.PackagePath, ".", StringComparison.Ordinal) ||
				(sourcePath.Length > request.PackagePath.Length &&
					sourcePath.StartsWith(request.PackagePath, StringComparison.Ordinal) &&
					sourcePath[request.PackagePath.Length] == '/');
		}

		private static ResolverTarget ToResolverTarget(InitialIndexPipeline.ExtractedSource source)
		{
			var contribution = source.Contribution;
			return new ResolverTarget(
				source.ProjectId,
				contribution.SourcePath,
				contribution.Metadata,
				contribution.Facts.Nodes,
				contribution.UnresolvedReferences,
				contribution.SymbolReferences,
				contribution.ExportedSurfaces,
				contribution.Diagnostics);
		}
	}
}
