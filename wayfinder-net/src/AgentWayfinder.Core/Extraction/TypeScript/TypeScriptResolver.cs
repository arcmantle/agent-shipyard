using System.Text.Json;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.TypeScript;

public static class TypeScriptResolver
{
	private static readonly string[] StripExtensions =
	[
		".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx", ".mts", ".cts",
	];

	private static readonly string[] CandidateExtensions =
	[
		".ts", ".tsx", ".mts", ".cts", ".js", ".jsx", ".mjs", ".cjs",
	];

	public static async ValueTask<ResolutionResult> ResolvePageAsync(
		IReadOnlyList<Contribution> contributions,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		if (string.IsNullOrEmpty(projectId) || index is null)
		{
			throw new ArgumentException("resolve TypeScript page: project and resolver index are required.");
		}

		var cachedIndex = new PageResolverIndex(index);
		var files = new Dictionary<string, Node>(contributions.Count, StringComparer.Ordinal);
		var contributionsByPath = new Dictionary<string, Contribution>(contributions.Count, StringComparer.Ordinal);
		var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!TryGetFileFact(contribution.Facts.Nodes, out var file))
			{
				throw new InvalidOperationException($"resolve TypeScript contribution \"{contribution.SourcePath}\": file fact is required.");
			}
			files[contribution.SourcePath] = file;
			contributionsByPath[contribution.SourcePath] = contribution;

			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (TypeScriptKinds.IsResolverNodeKind(node.Kind))
				{
					nodes[node.Id] = node;
				}
			}
		}

		var paths = new List<string>(files.Keys);
		paths.Sort(StringComparer.Ordinal);

		var edges = new List<Edge>();
		var diagnostics = new List<Diagnostic>();

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var contribution = contributionsByPath[sourcePath];
			var sortedRefs = SortReferences(contribution.UnresolvedReferences);

			for (var j = 0; j < sortedRefs.Count; j++)
			{
				var reference = sortedRefs[j];
				var (target, found) = await ResolvePageTargetAsync(
					sourcePath,
					reference.Target,
					projectId,
					cachedIndex,
					fileView,
					cancellationToken).ConfigureAwait(false);

				if (!found || target is null)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"TypeScript module \"{reference.Target}\" from \"{sourcePath}\" is not indexed"));
					continue;
				}

				if (!TryGetFileFact(target.Nodes, out var targetFile))
				{
					throw new InvalidOperationException($"resolve TypeScript target \"{target.SourcePath}\": file fact is required.");
				}

				for (var k = 0; k < target.Nodes.Count; k++)
				{
					var node = target.Nodes[k];
					if (TypeScriptKinds.IsResolverNodeKind(node.Kind))
					{
						nodes[node.Id] = node;
					}
				}

				var relation = RelationFor(reference.Kind);
				var evidence = files[sourcePath].Evidence;
				if (reference.Ambiguous)
				{
					evidence = evidence with { Confidence = Confidence.Ambiguous };
				}

				edges.Add(new Edge(reference.SourceId, targetFile.Id, relation, evidence));

				if (reference.Bindings.Count > 0)
				{
					var exportedSurfaces = await ResolvePageExportedSurfacesAsync(
						target,
						cachedIndex,
						fileView,
						new HashSet<string>(StringComparer.Ordinal),
						nodes,
						cancellationToken).ConfigureAwait(false);

					for (var b = 0; b < reference.Bindings.Count; b++)
					{
						var binding = reference.Bindings[b];
						var matches = MatchBindingSurfaces(exportedSurfaces, reference.Kind, binding);
						if (matches.Count == 0 && !string.Equals(binding.ImportedName, "*", StringComparison.Ordinal))
						{
							diagnostics.Add(new Diagnostic(
								DiagnosticSeverity.Warning,
								$"TypeScript export \"{binding.ImportedName}\" from \"{reference.Target}\" is not indexed"));
						}
						for (var m = 0; m < matches.Count; m++)
						{
							edges.Add(new Edge(reference.SourceId, matches[m].NodeId, relation, evidence));
						}
					}
				}
			}

			var symbolRefs = contribution.SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				var targets = await ResolvePageSymbolTargetsAsync(
					sourcePath,
					reference.Target,
					projectId,
					cachedIndex,
					fileView,
					contribution.UnresolvedReferences,
					nodes,
					cancellationToken).ConfigureAwait(false);

				for (var t = 0; t < targets.Count; t++)
				{
					var targetId = targets[t];
					if (string.Equals(reference.Relation, TypeScriptKinds.ImplementsRelation, StringComparison.Ordinal) &&
						(!nodes.TryGetValue(targetId, out var targetNode) ||
						!string.Equals(targetNode.Kind, TypeScriptKinds.InterfaceNodeKind, StringComparison.Ordinal)))
					{
						continue;
					}
					edges.Add(new Edge(reference.SourceId, targetId, reference.Relation, reference.Evidence));
				}
			}
		}

		return FinalizeResolution(nodes, edges, diagnostics, "page resolution");
	}

	public static ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		var view = fileView ?? ResolverFileView.Empty;

		var files = new Dictionary<string, Node>(contributions.Count, StringComparer.Ordinal);
		var byPath = new Dictionary<string, Contribution>(contributions.Count, StringComparer.Ordinal);
		var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!TryGetFileFact(contribution.Facts.Nodes, out var file))
			{
				throw new InvalidOperationException($"resolve TypeScript contribution \"{contribution.SourcePath}\": file fact is required.");
			}
			files[contribution.SourcePath] = file;
			byPath[contribution.SourcePath] = contribution;

			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (TypeScriptKinds.IsResolverNodeKind(node.Kind))
				{
					nodes[node.Id] = node;
				}
			}
		}

		var paths = new List<string>(files.Keys);
		paths.Sort(StringComparer.Ordinal);

		var surfaces = ResolveAllSurfaces(paths, byPath, files);
		var edges = new List<Edge>();
		var diagnostics = CollectConfigurationDiagnostics(paths, view);

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var sortedRefs = SortReferences(byPath[sourcePath].UnresolvedReferences);
			for (var j = 0; j < sortedRefs.Count; j++)
			{
				var reference = sortedRefs[j];
				if (!TryResolveSpecifier(sourcePath, reference.Target, reference.Kind, files, view, out var targetPath))
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"TypeScript module \"{reference.Target}\" from \"{sourcePath}\" is not indexed"));
					continue;
				}

				var relation = RelationFor(reference.Kind);
				var evidence = files[sourcePath].Evidence;
				if (reference.Ambiguous)
				{
					evidence = evidence with { Confidence = Confidence.Ambiguous };
				}

				edges.Add(new Edge(reference.SourceId, files[targetPath].Id, relation, evidence));

				var targetSurfaces = surfaces.TryGetValue(targetPath, out var list) ? list : [];
				for (var b = 0; b < reference.Bindings.Count; b++)
				{
					var binding = reference.Bindings[b];
					var matches = MatchBindingSurfaces(targetSurfaces, reference.Kind, binding);
					if (matches.Count == 0 && !string.Equals(binding.ImportedName, "*", StringComparison.Ordinal))
					{
						diagnostics.Add(new Diagnostic(
							DiagnosticSeverity.Warning,
							$"TypeScript export \"{binding.ImportedName}\" from \"{reference.Target}\" is not indexed"));
					}
					for (var m = 0; m < matches.Count; m++)
					{
						edges.Add(new Edge(reference.SourceId, matches[m].NodeId, relation, evidence));
					}
				}
			}
		}

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var symbolRefs = byPath[sourcePath].SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				var targets = ResolveWorkspaceSymbolTargets(sourcePath, reference.Target, byPath, surfaces, files, view);
				for (var t = 0; t < targets.Count; t++)
				{
					var targetId = targets[t];
					if (string.Equals(reference.Relation, TypeScriptKinds.ImplementsRelation, StringComparison.Ordinal) &&
						(!nodes.TryGetValue(targetId, out var targetNode) ||
						!string.Equals(targetNode.Kind, TypeScriptKinds.InterfaceNodeKind, StringComparison.Ordinal)))
					{
						continue;
					}
					edges.Add(new Edge(reference.SourceId, targetId, reference.Relation, reference.Evidence));
				}
			}
		}

		return FinalizeResolution(nodes, edges, diagnostics, "resolution");
	}

	private static ResolutionResult FinalizeResolution(
		Dictionary<string, Node> nodesById,
		List<Edge> edges,
		List<Diagnostic> diagnostics,
		string contextName)
	{
		var nodes = new List<Node>(nodesById.Values);
		nodes.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Id, right.Id));

		edges.Sort(static (left, right) =>
		{
			var cmp = StringComparer.Ordinal.Compare(left.SourceId, right.SourceId);
			if (cmp != 0)
			{
				return cmp;
			}
			cmp = StringComparer.Ordinal.Compare(left.TargetId, right.TargetId);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Relation, right.Relation);
		});

		diagnostics.Sort(static (left, right) => StringComparer.Ordinal.Compare(left.Message, right.Message));

		var facts = new Facts(nodes, edges);
		try
		{
			TypeScriptKinds.ResolverVocabulary.Validate(facts);
		}
		catch (GraphValidationException ex)
		{
			throw new InvalidOperationException($"validate TypeScript {contextName}: {ex.Message}", ex);
		}

		return new ResolutionResult(facts, diagnostics);
	}

	private static async ValueTask<List<string>> ResolvePageSymbolTargetsAsync(
		string sourcePath,
		string name,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		IReadOnlyList<UnresolvedReference> references,
		Dictionary<string, Node> nodes,
		CancellationToken cancellationToken)
	{
		var targets = new List<string>();
		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			if (!string.Equals(reference.Kind, ModuleReferenceKind.Import, StringComparison.Ordinal))
			{
				continue;
			}

			var hasMatchingBinding = false;
			for (var b = 0; b < reference.Bindings.Count; b++)
			{
				var binding = reference.Bindings[b];
				var localName = string.IsNullOrEmpty(binding.LocalName) ? binding.ImportedName : binding.LocalName;
				if (string.Equals(localName, name, StringComparison.Ordinal))
				{
					hasMatchingBinding = true;
					break;
				}
			}
			if (!hasMatchingBinding)
			{
				continue;
			}

			var (target, found) = await ResolvePageTargetAsync(
				sourcePath,
				reference.Target,
				projectId,
				index,
				fileView,
				cancellationToken).ConfigureAwait(false);
			if (!found || target is null)
			{
				continue;
			}

			var exportedSurfaces = await ResolvePageExportedSurfacesAsync(
				target,
				index,
				fileView,
				new HashSet<string>(StringComparer.Ordinal),
				nodes,
				cancellationToken).ConfigureAwait(false);

			for (var b = 0; b < reference.Bindings.Count; b++)
			{
				var binding = reference.Bindings[b];
				var localName = string.IsNullOrEmpty(binding.LocalName) ? binding.ImportedName : binding.LocalName;
				if (!string.Equals(localName, name, StringComparison.Ordinal))
				{
					continue;
				}

				var matches = MatchBindingSurfaces(exportedSurfaces, reference.Kind, binding);
				for (var m = 0; m < matches.Count; m++)
				{
					targets.Add(matches[m].NodeId);
				}
			}
		}

		return targets;
	}

	private static async ValueTask<List<ExportedSurface>> ResolvePageExportedSurfacesAsync(
		ResolverTarget target,
		IResolverIndex index,
		ResolverFileView? fileView,
		HashSet<string> visited,
		Dictionary<string, Node> nodes,
		CancellationToken cancellationToken)
	{
		var key = string.Concat(target.ProjectId, "\0", target.SourcePath);
		if (!visited.Add(key))
		{
			return [];
		}

		for (var i = 0; i < target.Nodes.Count; i++)
		{
			var node = target.Nodes[i];
			if (TypeScriptKinds.IsResolverNodeKind(node.Kind))
			{
				nodes[node.Id] = node;
			}
		}

		var surfaces = new List<ExportedSurface>(target.ExportedSurfaces.Count);
		surfaces.AddRange(target.ExportedSurfaces);

		for (var i = 0; i < target.UnresolvedReferences.Count; i++)
		{
			var reference = target.UnresolvedReferences[i];
			if (!string.Equals(reference.Kind, ModuleReferenceKind.ReExport, StringComparison.Ordinal))
			{
				continue;
			}

			var (reexport, found) = await ResolvePageTargetAsync(
				target.SourcePath,
				reference.Target,
				target.ProjectId,
				index,
				fileView,
				cancellationToken).ConfigureAwait(false);
			if (!found || reexport is null)
			{
				continue;
			}

			var reexported = await ResolvePageExportedSurfacesAsync(
				reexport,
				index,
				fileView,
				visited,
				nodes,
				cancellationToken).ConfigureAwait(false);

			for (var b = 0; b < reference.Bindings.Count; b++)
			{
				var binding = reference.Bindings[b];
				var matches = MatchBindingSurfaces(reexported, reference.Kind, binding);
				for (var m = 0; m < matches.Count; m++)
				{
					var surface = matches[m];
					var exportName = !string.IsNullOrEmpty(binding.ExportedName) &&
						!string.Equals(binding.ExportedName, "*", StringComparison.Ordinal)
						? binding.ExportedName
						: surface.Name;
					surfaces.Add(new ExportedSurface(surface.NodeId, exportName));
				}
			}
		}

		return surfaces;
	}

	private static async ValueTask<(ResolverTarget? Target, bool Found)> ResolvePageTargetAsync(
		string sourcePath,
		string specifier,
		string projectId,
		IResolverIndex index,
		ResolverFileView? fileView,
		CancellationToken cancellationToken)
	{
		if (!specifier.StartsWith('.'))
		{
			var packageResult = await ResolvePagePackageTargetAsync(specifier, index, cancellationToken).ConfigureAwait(false);
			if (packageResult.Found || fileView is null)
			{
				return packageResult;
			}

			if (TryGetPathAliasCandidates(sourcePath, specifier, fileView, out var aliasCandidates))
			{
				for (var i = 0; i < aliasCandidates.Count; i++)
				{
					var candidateResult = await ResolvePageCandidatesAsync(
						aliasCandidates[i],
						projectId,
						index,
						cancellationToken).ConfigureAwait(false);
					if (candidateResult.Found)
					{
						return candidateResult;
					}
				}
			}

			return (null, false);
		}

		var basePath = PosixPath.Clean(PosixPath.Join(PosixPath.Dir(sourcePath), specifier));
		return await ResolvePageCandidatesAsync(basePath, projectId, index, cancellationToken).ConfigureAwait(false);
	}

	private static async ValueTask<(ResolverTarget? Target, bool Found)> ResolvePageCandidatesAsync(
		string basePath,
		string projectId,
		IResolverIndex index,
		CancellationToken cancellationToken)
	{
		var candidates = GetResolverPathCandidates(basePath);
		for (var i = 0; i < candidates.Count; i++)
		{
			var result = await index.TryGetResolverTargetAsync(
				new ResolverTargetRequest(projectId, TypeScriptKinds.ExtractorName, candidates[i]),
				cancellationToken).ConfigureAwait(false);
			if (result.Found && result.Target is not null)
			{
				return result;
			}
		}
		return (null, false);
	}

	private static async ValueTask<(ResolverTarget? Target, bool Found)> ResolvePagePackageTargetAsync(
		string specifier,
		IResolverIndex index,
		CancellationToken cancellationToken)
	{
		if (!TrySplitPackageSpecifier(specifier, out var packageName, out var subpath))
		{
			return (null, false);
		}

		var packageBase = PosixPath.Base(packageName);
		var projectId = "project:packages/" + packageBase;
		var packagePath = PosixPath.Join("packages", packageBase, "src");
		if (!string.IsNullOrEmpty(subpath))
		{
			packagePath = PosixPath.Join(packagePath, subpath);
		}

		var after = string.Empty;
		while (true)
		{
			var targets = await index.GetResolverPackagePageAsync(
				new ResolverPackagePageRequest(
					projectId,
					TypeScriptKinds.ExtractorName,
					packagePath,
					Recursive: false,
					AfterSourcePath: after,
					Limit: 128),
				cancellationToken).ConfigureAwait(false);
			if (targets.Count == 0)
			{
				break;
			}

			for (var i = 0; i < targets.Count; i++)
			{
				var target = targets[i];
				if (PackageTargetMatches(target.SourcePath, subpath))
				{
					return (target, true);
				}
				after = target.SourcePath;
			}

			if (targets.Count < 128)
			{
				break;
			}
		}

		return (null, false);
	}

	private static bool PackageTargetMatches(string sourcePath, string subpath)
	{
		var fileName = PosixPath.Base(sourcePath);
		var stem = PosixPath.TrimExtension(fileName);
		if (string.IsNullOrEmpty(subpath))
		{
			return string.Equals(stem, "index", StringComparison.Ordinal);
		}

		var wanted = PosixPath.TrimExtension(PosixPath.Base(subpath));
		return string.Equals(stem, wanted, StringComparison.Ordinal);
	}

	private static List<string> GetResolverPathCandidates(string basePath)
	{
		var normalized = basePath;
		for (var i = 0; i < StripExtensions.Length; i++)
		{
			if (normalized.EndsWith(StripExtensions[i], StringComparison.Ordinal))
			{
				normalized = normalized[..^StripExtensions[i].Length];
				break;
			}
		}

		var candidates = new List<string>(1 + (CandidateExtensions.Length * 2))
		{
			normalized,
		};
		for (var i = 0; i < CandidateExtensions.Length; i++)
		{
			candidates.Add(normalized + CandidateExtensions[i]);
		}
		for (var i = 0; i < CandidateExtensions.Length; i++)
		{
			candidates.Add(PosixPath.Join(normalized, "index" + CandidateExtensions[i]));
		}
		return candidates;
	}

	private static string RelationFor(string referenceKind) => referenceKind switch
	{
		ModuleReferenceKind.Import or ModuleReferenceKind.Require => TypeScriptKinds.ImportsFromRelation,
		ModuleReferenceKind.ReExport => TypeScriptKinds.ReExportsRelation,
		_ => throw new InvalidOperationException($"resolve TypeScript module reference: unsupported kind \"{referenceKind}\""),
	};

	private static bool TryGetFileFact(IReadOnlyList<Node> nodes, out Node fileNode)
	{
		for (var i = 0; i < nodes.Count; i++)
		{
			if (string.Equals(nodes[i].Kind, "file", StringComparison.Ordinal))
			{
				fileNode = nodes[i];
				return true;
			}
		}
		fileNode = default;
		return false;
	}

	private static List<ExportedSurface> MatchBindingSurfaces(
		List<ExportedSurface> surfaces,
		string referenceKind,
		ModuleBinding binding)
	{
		var isStar = string.Equals(binding.ImportedName, "*", StringComparison.Ordinal);
		var excludeDefault = string.Equals(referenceKind, ModuleReferenceKind.ReExport, StringComparison.Ordinal) &&
			isStar &&
			string.Equals(binding.ExportedName, "*", StringComparison.Ordinal);

		var matches = new List<ExportedSurface>();
		for (var i = 0; i < surfaces.Count; i++)
		{
			var surface = surfaces[i];
			if (!isStar && !string.Equals(surface.Name, binding.ImportedName, StringComparison.Ordinal))
			{
				continue;
			}
			if (excludeDefault && string.Equals(surface.Name, "default", StringComparison.Ordinal))
			{
				continue;
			}
			matches.Add(surface);
		}
		return matches;
	}

	private static List<string> ResolveWorkspaceSymbolTargets(
		string sourcePath,
		string name,
		Dictionary<string, Contribution> contributions,
		Dictionary<string, List<ExportedSurface>> surfaces,
		Dictionary<string, Node> files,
		ResolverFileView view)
	{
		var targets = new List<string>();
		var references = contributions[sourcePath].UnresolvedReferences;
		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			if (!string.Equals(reference.Kind, ModuleReferenceKind.Import, StringComparison.Ordinal))
			{
				continue;
			}
			if (!TryResolveSpecifier(sourcePath, reference.Target, reference.Kind, files, view, out var targetPath))
			{
				continue;
			}
			if (!surfaces.TryGetValue(targetPath, out var targetSurfaces))
			{
				continue;
			}

			for (var b = 0; b < reference.Bindings.Count; b++)
			{
				var binding = reference.Bindings[b];
				var localName = string.IsNullOrEmpty(binding.LocalName) ? binding.ImportedName : binding.LocalName;
				if (!string.Equals(localName, name, StringComparison.Ordinal))
				{
					continue;
				}
				var matches = MatchBindingSurfaces(targetSurfaces, reference.Kind, binding);
				for (var m = 0; m < matches.Count; m++)
				{
					targets.Add(matches[m].NodeId);
				}
			}
		}
		return targets;
	}

	private static Dictionary<string, List<ExportedSurface>> ResolveAllSurfaces(
		List<string> paths,
		Dictionary<string, Contribution> contributions,
		Dictionary<string, Node> files)
	{
		var surfaces = new Dictionary<string, List<ExportedSurface>>(paths.Count, StringComparer.Ordinal);
		var seen = new Dictionary<string, HashSet<(string Name, string NodeId)>>(paths.Count, StringComparer.Ordinal);

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var exported = contributions[sourcePath].ExportedSurfaces;
			for (var j = 0; j < exported.Count; j++)
			{
				AddSurface(surfaces, seen, sourcePath, exported[j]);
			}
		}

		for (var pass = 0; pass < paths.Count; pass++)
		{
			var changed = false;
			for (var i = 0; i < paths.Count; i++)
			{
				var sourcePath = paths[i];
				var sortedRefs = SortReferences(contributions[sourcePath].UnresolvedReferences);
				for (var j = 0; j < sortedRefs.Count; j++)
				{
					var reference = sortedRefs[j];
					if (!string.Equals(reference.Kind, ModuleReferenceKind.ReExport, StringComparison.Ordinal))
					{
						continue;
					}
					if (!TryResolveRelativeSpecifier(sourcePath, reference.Target, files, out var targetPath))
					{
						continue;
					}
					if (!surfaces.TryGetValue(targetPath, out var targetSurfaces))
					{
						continue;
					}

					for (var b = 0; b < reference.Bindings.Count; b++)
					{
						var binding = reference.Bindings[b];
						var matches = MatchBindingSurfaces(targetSurfaces, reference.Kind, binding);
						for (var m = 0; m < matches.Count; m++)
						{
							var surface = matches[m];
							var exportName = !string.IsNullOrEmpty(binding.ExportedName) &&
								!string.Equals(binding.ExportedName, "*", StringComparison.Ordinal)
								? binding.ExportedName
								: surface.Name;
							if (AddSurface(surfaces, seen, sourcePath, new ExportedSurface(surface.NodeId, exportName)))
							{
								changed = true;
							}
						}
					}
				}
			}

			if (!changed)
			{
				break;
			}
		}

		return surfaces;
	}

	private static bool AddSurface(
		Dictionary<string, List<ExportedSurface>> surfaces,
		Dictionary<string, HashSet<(string Name, string NodeId)>> seen,
		string sourcePath,
		ExportedSurface surface)
	{
		if (!seen.TryGetValue(sourcePath, out var set))
		{
			set = new HashSet<(string Name, string NodeId)>();
			seen[sourcePath] = set;
		}
		if (!set.Add((surface.Name, surface.NodeId)))
		{
			return false;
		}
		if (!surfaces.TryGetValue(sourcePath, out var list))
		{
			list = new List<ExportedSurface>();
			surfaces[sourcePath] = list;
		}
		list.Add(surface);
		return true;
	}

	private static bool TryResolveSpecifier(
		string sourcePath,
		string specifier,
		string referenceKind,
		Dictionary<string, Node> files,
		ResolverFileView view,
		out string targetPath)
	{
		if (specifier.StartsWith('.'))
		{
			return TryResolveRelativeSpecifier(sourcePath, specifier, files, out targetPath);
		}
		if (TryResolveTypeScriptPathAlias(sourcePath, specifier, files, view, out targetPath))
		{
			return true;
		}
		return TryResolvePackageSpecifier(sourcePath, specifier, referenceKind, files, view, out targetPath);
	}

	private static bool TryResolveRelativeSpecifier(
		string sourcePath,
		string specifier,
		Dictionary<string, Node> files,
		out string targetPath)
	{
		if (!specifier.StartsWith('.'))
		{
			targetPath = string.Empty;
			return false;
		}

		var basePath = PosixPath.Clean(PosixPath.Join(PosixPath.Dir(sourcePath), specifier));
		return TryResolvePath(basePath, files, out targetPath);
	}

	private static bool TryResolvePath(string basePath, Dictionary<string, Node> files, out string resolved)
	{
		if (files.ContainsKey(basePath))
		{
			resolved = basePath;
			return true;
		}

		var candidates = GetResolverPathCandidates(basePath);
		for (var i = 0; i < candidates.Count; i++)
		{
			if (files.ContainsKey(candidates[i]))
			{
				resolved = candidates[i];
				return true;
			}
		}

		resolved = string.Empty;
		return false;
	}

	private static bool TryResolveTypeScriptPathAlias(
		string sourcePath,
		string specifier,
		Dictionary<string, Node> files,
		ResolverFileView view,
		out string targetPath)
	{
		if (!TryGetPathAliasCandidates(sourcePath, specifier, view, out var candidates))
		{
			targetPath = string.Empty;
			return false;
		}

		for (var i = 0; i < candidates.Count; i++)
		{
			if (TryResolvePath(candidates[i], files, out targetPath))
			{
				return true;
			}
		}

		targetPath = string.Empty;
		return false;
	}

	private static bool TryGetPathAliasCandidates(
		string sourcePath,
		string specifier,
		ResolverFileView view,
		out List<string> candidates)
	{
		candidates = [];
		if (!TryFindNearestTsConfig(sourcePath, view, out var configPath, out var config) || config.Paths is null)
		{
			return false;
		}

		if (!TryFindLongestMatchingPathPattern(specifier, config.Paths, out var pattern, out var suffix))
		{
			return false;
		}

		var basePath = PosixPath.Dir(configPath);
		if (!string.IsNullOrEmpty(config.BaseUrl))
		{
			basePath = PosixPath.Join(basePath, config.BaseUrl);
		}

		var targets = config.Paths[pattern];
		candidates = new List<string>(targets.Count);
		for (var i = 0; i < targets.Count; i++)
		{
			var replaced = targets[i].Replace("*", suffix, StringComparison.Ordinal);
			candidates.Add(PosixPath.Clean(PosixPath.Join(basePath, replaced)));
		}

		return candidates.Count > 0;
	}

	private static List<Diagnostic> CollectConfigurationDiagnostics(List<string> paths, ResolverFileView view)
	{
		var diagnostics = new List<Diagnostic>();
		var seen = new HashSet<string>(StringComparer.Ordinal);
		for (var i = 0; i < paths.Count; i++)
		{
			if (!TryFindNearestTsConfig(paths[i], view, out var configPath, out var config))
			{
				continue;
			}
			if (!seen.Add(configPath))
			{
				continue;
			}

			var mode = config.ModuleResolution;
			if (string.IsNullOrEmpty(mode) ||
				string.Equals(mode, "node16", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(mode, "nodenext", StringComparison.OrdinalIgnoreCase) ||
				string.Equals(mode, "bundler", StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			diagnostics.Add(new Diagnostic(
				DiagnosticSeverity.Warning,
				$"TypeScript moduleResolution \"{mode}\" in \"{configPath}\" is unsupported"));
		}
		return diagnostics;
	}

	private static bool TryFindNearestTsConfig(
		string sourcePath,
		ResolverFileView view,
		out string configPath,
		out TsConfigData config)
	{
		var projectRoot = view.ProjectRoot;
		if (string.IsNullOrEmpty(projectRoot))
		{
			configPath = string.Empty;
			config = default;
			return false;
		}

		for (var dir = PosixPath.Dir(sourcePath); ; dir = PosixPath.Dir(dir))
		{
			var candidate = PosixPath.Join(dir, "tsconfig.json");
			if (view.TryGetFile(candidate, out var bytes) && TryParseTsConfig(bytes, out config))
			{
				configPath = candidate;
				return true;
			}
			if (string.Equals(dir, projectRoot, StringComparison.Ordinal) ||
				string.Equals(dir, ".", StringComparison.Ordinal))
			{
				break;
			}
		}

		configPath = string.Empty;
		config = default;
		return false;
	}

	private static bool TryParseTsConfig(ReadOnlyMemory<byte> bytes, out TsConfigData config)
	{
		try
		{
			using var document = JsonDocument.Parse(bytes);
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				config = default;
				return false;
			}

			string? baseUrl = null;
			string? moduleResolution = null;
			Dictionary<string, List<string>>? paths = null;

			if (document.RootElement.TryGetProperty("compilerOptions", out var options) &&
				options.ValueKind == JsonValueKind.Object)
			{
				if (options.TryGetProperty("baseUrl", out var baseUrlEl) && baseUrlEl.ValueKind == JsonValueKind.String)
				{
					baseUrl = baseUrlEl.GetString();
				}
				if (options.TryGetProperty("moduleResolution", out var modResEl) && modResEl.ValueKind == JsonValueKind.String)
				{
					moduleResolution = modResEl.GetString();
				}
				if (options.TryGetProperty("paths", out var pathsEl) && pathsEl.ValueKind == JsonValueKind.Object)
				{
					paths = new Dictionary<string, List<string>>(StringComparer.Ordinal);
					foreach (var prop in pathsEl.EnumerateObject())
					{
						if (prop.Value.ValueKind != JsonValueKind.Array)
						{
							continue;
						}
						var list = new List<string>();
						foreach (var item in prop.Value.EnumerateArray())
						{
							if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
							{
								list.Add(s);
							}
						}
						paths[prop.Name] = list;
					}
				}
			}

			config = new TsConfigData(baseUrl, moduleResolution, paths);
			return true;
		}
		catch (JsonException)
		{
			config = default;
			return false;
		}
	}

	private static bool TryFindLongestMatchingPathPattern(
		string specifier,
		Dictionary<string, List<string>> paths,
		out string pattern,
		out string suffix)
	{
		pattern = string.Empty;
		suffix = string.Empty;
		foreach (var candidate in paths.Keys)
		{
			if (candidate.EndsWith('*'))
			{
				var prefix = candidate[..^1];
				if (!specifier.StartsWith(prefix, StringComparison.Ordinal) || candidate.Length <= pattern.Length)
				{
					continue;
				}
				pattern = candidate;
				suffix = specifier[prefix.Length..];
				continue;
			}

			if (string.Equals(candidate, specifier, StringComparison.Ordinal) && candidate.Length > pattern.Length)
			{
				pattern = candidate;
				suffix = string.Empty;
			}
		}
		return pattern.Length > 0;
	}

	private static bool TryResolvePackageSpecifier(
		string sourcePath,
		string specifier,
		string referenceKind,
		Dictionary<string, Node> files,
		ResolverFileView view,
		out string targetPath)
	{
		if (!TrySplitPackageSpecifier(specifier, out var packageName, out var subpath) ||
			string.IsNullOrEmpty(view.ProjectRoot))
		{
			targetPath = string.Empty;
			return false;
		}

		var projectRoot = view.ProjectRoot;
		for (var dir = PosixPath.Dir(sourcePath); ; dir = PosixPath.Dir(dir))
		{
			var packageDir = PosixPath.Join(dir, "node_modules", packageName);
			if (view.TryGetFile(PosixPath.Join(packageDir, "package.json"), out var bytes))
			{
				try
				{
					using var doc = JsonDocument.Parse(bytes);
					if (doc.RootElement.ValueKind == JsonValueKind.Object)
					{
						if (doc.RootElement.TryGetProperty("exports", out var exportsEl) &&
							exportsEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
						{
							if (TrySelectPackageExport(exportsEl, subpath, referenceKind, out var target))
							{
								return TryResolvePath(PosixPath.Clean(PosixPath.Join(packageDir, target)), files, out targetPath);
							}
							targetPath = string.Empty;
							return false;
						}

						var entry = subpath;
						if (string.IsNullOrEmpty(entry))
						{
							entry = doc.RootElement.TryGetProperty("main", out var mainEl) && mainEl.ValueKind == JsonValueKind.String
								? mainEl.GetString() ?? "index"
								: "index";
							if (string.IsNullOrEmpty(entry))
							{
								entry = "index";
							}
						}
						return TryResolvePath(PosixPath.Clean(PosixPath.Join(packageDir, entry)), files, out targetPath);
					}
				}
				catch (JsonException)
				{
					// Ignore malformed package.json and continue walking up.
				}
			}

			if (string.Equals(dir, projectRoot, StringComparison.Ordinal) ||
				string.Equals(dir, ".", StringComparison.Ordinal))
			{
				break;
			}
		}

		targetPath = string.Empty;
		return false;
	}

	private static bool TrySelectPackageExport(
		JsonElement element,
		string subpath,
		string referenceKind,
		out string target)
	{
		if (element.ValueKind == JsonValueKind.String && element.GetString() is { } str)
		{
			target = str;
			return true;
		}

		if (element.ValueKind != JsonValueKind.Object)
		{
			target = string.Empty;
			return false;
		}

		if (!string.IsNullOrEmpty(subpath))
		{
			if (element.TryGetProperty("./" + subpath, out var subEl))
			{
				return TrySelectPackageExport(subEl, string.Empty, referenceKind, out target);
			}
			target = string.Empty;
			return false;
		}

		if (element.TryGetProperty(".", out var rootEl))
		{
			return TrySelectPackageExport(rootEl, string.Empty, referenceKind, out target);
		}

		var primaryCondition = string.Equals(referenceKind, ModuleReferenceKind.Require, StringComparison.Ordinal)
			? "require"
			: "import";
		if (element.TryGetProperty(primaryCondition, out var primaryEl))
		{
			return TrySelectPackageExport(primaryEl, string.Empty, referenceKind, out target);
		}
		if (element.TryGetProperty("default", out var defaultEl))
		{
			return TrySelectPackageExport(defaultEl, string.Empty, referenceKind, out target);
		}

		target = string.Empty;
		return false;
	}

	private static bool TrySplitPackageSpecifier(string specifier, out string packageName, out string subpath)
	{
		if (string.IsNullOrEmpty(specifier) || specifier.StartsWith('.'))
		{
			packageName = string.Empty;
			subpath = string.Empty;
			return false;
		}

		var parts = specifier.Split('/');
		if (specifier.StartsWith('@'))
		{
			if (parts.Length < 2 || string.IsNullOrEmpty(parts[1]))
			{
				packageName = string.Empty;
				subpath = string.Empty;
				return false;
			}
			packageName = string.Concat(parts[0], "/", parts[1]);
			subpath = parts.Length > 2 ? string.Join('/', parts, 2, parts.Length - 2) : string.Empty;
			return true;
		}

		packageName = parts[0];
		subpath = parts.Length > 1 ? string.Join('/', parts, 1, parts.Length - 1) : string.Empty;
		return true;
	}

	private static List<UnresolvedReference> SortReferences(IReadOnlyList<UnresolvedReference> references)
	{
		var sorted = new List<UnresolvedReference>(references.Count);
		sorted.AddRange(references);
		sorted.Sort(static (left, right) =>
		{
			var cmp = StringComparer.Ordinal.Compare(left.SourceId, right.SourceId);
			return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Target, right.Target);
		});
		return sorted;
	}

	private readonly record struct TsConfigData(
		string? BaseUrl,
		string? ModuleResolution,
		Dictionary<string, List<string>>? Paths);

	private static class PosixPath
	{
		internal static string Dir(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return ".";
			}
			var slash = path.LastIndexOf('/');
			if (slash < 0)
			{
				return ".";
			}
			if (slash == 0)
			{
				return "/";
			}
			return Clean(path[..slash]);
		}

		internal static string Base(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return ".";
			}
			var trimmed = path.TrimEnd('/');
			if (trimmed.Length == 0)
			{
				return "/";
			}
			var slash = trimmed.LastIndexOf('/');
			return slash < 0 ? trimmed : trimmed[(slash + 1)..];
		}

		internal static string TrimExtension(string fileName)
		{
			var dot = fileName.LastIndexOf('.');
			return dot <= 0 ? fileName : fileName[..dot];
		}

		internal static string Join(string a, string b)
		{
			if (string.IsNullOrEmpty(a) || string.Equals(a, ".", StringComparison.Ordinal))
			{
				return Clean(b);
			}
			if (string.IsNullOrEmpty(b))
			{
				return Clean(a);
			}
			return Clean(string.Concat(a, "/", b));
		}

		internal static string Join(string a, string b, string c) => Join(Join(a, b), c);

		internal static string Clean(string path)
		{
			if (string.IsNullOrEmpty(path))
			{
				return ".";
			}

			var rooted = path.StartsWith('/');
			var segments = new List<string>();
			var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
			for (var i = 0; i < parts.Length; i++)
			{
				var part = parts[i];
				if (string.Equals(part, ".", StringComparison.Ordinal))
				{
					continue;
				}
				if (string.Equals(part, "..", StringComparison.Ordinal))
				{
					if (segments.Count > 0 && !string.Equals(segments[^1], "..", StringComparison.Ordinal))
					{
						segments.RemoveAt(segments.Count - 1);
					}
					else if (!rooted)
					{
						segments.Add("..");
					}
					continue;
				}
				segments.Add(part);
			}

			if (segments.Count == 0)
			{
				return rooted ? "/" : ".";
			}

			var joined = string.Join('/', segments);
			return rooted ? "/" + joined : joined;
		}
	}
}
