using System.Text;
using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction.Go;

public static class GoResolver
{
	private const int ResolverPackagePageSize = 128;

	public static ResolutionResult ResolveWorkspace(
		IReadOnlyList<Contribution> contributions,
		ResolverFileView? fileView = null)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		var view = fileView ?? ResolverFileView.Empty;
		var modules = GoModuleResolver.Create(view);

		var files = new Dictionary<string, Node>(contributions.Count, StringComparer.Ordinal);
		var byPath = new Dictionary<string, Contribution>(contributions.Count, StringComparer.Ordinal);
		var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
		var packages = new Dictionary<string, string>(contributions.Count, StringComparer.Ordinal);
		var surfaces = new Dictionary<string, IReadOnlyList<ExportedSurface>>(contributions.Count, StringComparer.Ordinal);

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!TryGetFileFact(contribution.Facts.Nodes, out var file))
			{
				throw new InvalidOperationException($"resolve Go contribution \"{contribution.SourcePath}\": file fact is required.");
			}

			files[contribution.SourcePath] = file;
			byPath[contribution.SourcePath] = contribution;

			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (string.Equals(node.Kind, GoKinds.PackageNodeKind, StringComparison.Ordinal))
				{
					packages[contribution.SourcePath] = node.Label;
				}
				if (GoKinds.IsResolverNodeKind(node.Kind))
				{
					nodes[node.Id] = node;
				}
			}

			surfaces[contribution.SourcePath] = contribution.ExportedSurfaces;
		}

		var paths = new List<string>(files.Keys);
		paths.Sort(StringComparer.Ordinal);

		var edges = new List<Edge>();
		var diagnostics = new List<Diagnostic>();

		AppendLocalCallFacts(contributions, edges);

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var contribution = byPath[sourcePath];
			var refs = contribution.UnresolvedReferences;
			for (var j = 0; j < refs.Count; j++)
			{
				var reference = refs[j];
				var targetPaths = GetPackageFiles(reference.Target, modules, files, packages);
				if (targetPaths.Count == 0)
				{
					if (modules.TryGetPackagePath(reference.Target, out _))
					{
						diagnostics.Add(new Diagnostic(
							DiagnosticSeverity.Warning,
							$"Go package \"{reference.Target}\" from \"{sourcePath}\" is not indexed"));
					}
					continue;
				}

				for (var t = 0; t < targetPaths.Count; t++)
				{
					var targetPath = targetPaths[t];
					var evidence = files[sourcePath].Evidence;
					edges.Add(new Edge(reference.SourceId, files[targetPath].Id, GoKinds.ImportsFromRelation, evidence));
					var targetSurfaces = surfaces[targetPath];
					for (var s = 0; s < targetSurfaces.Count; s++)
					{
						edges.Add(new Edge(reference.SourceId, targetSurfaces[s].NodeId, GoKinds.ImportsFromRelation, evidence));
					}
				}
			}
		}

		AppendPackageCallFacts(contributions, modules, files, packages, surfaces, nodes, edges, diagnostics);
		AppendLocalMethodCallFacts(contributions, edges, diagnostics);
		AppendImplementationFacts(contributions, edges);

		return FinalizeResolution(nodes, edges, diagnostics, "resolution");
	}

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
			throw new ArgumentException("resolve Go page: project and resolver index are required.");
		}

		var cachedIndex = new PageResolverIndex(index);
		var modules = GoModuleResolver.Create(fileView ?? ResolverFileView.Empty);

		var files = new Dictionary<string, Node>(contributions.Count, StringComparer.Ordinal);
		var byPath = new Dictionary<string, Contribution>(contributions.Count, StringComparer.Ordinal);
		var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			if (!TryGetFileFact(contribution.Facts.Nodes, out var file))
			{
				throw new InvalidOperationException($"resolve Go contribution \"{contribution.SourcePath}\": file fact is required.");
			}

			files[contribution.SourcePath] = file;
			byPath[contribution.SourcePath] = contribution;

			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (GoKinds.IsResolverNodeKind(node.Kind))
				{
					nodes[node.Id] = node;
				}
			}
		}

		var paths = new List<string>(files.Keys);
		paths.Sort(StringComparer.Ordinal);

		var edges = new List<Edge>();
		var diagnostics = new List<Diagnostic>();

		AppendLocalCallFacts(contributions, edges);
		AppendLocalMethodCallFacts(contributions, edges, diagnostics);

		for (var i = 0; i < paths.Count; i++)
		{
			var sourcePath = paths[i];
			var contribution = byPath[sourcePath];

			var unresolvedRefs = contribution.UnresolvedReferences;
			for (var j = 0; j < unresolvedRefs.Count; j++)
			{
				var reference = unresolvedRefs[j];
				if (!modules.TryGetPackagePath(reference.Target, out var packagePath))
				{
					continue;
				}

				var foundTarget = false;
				await VisitPackageTargetsAsync(
					cachedIndex,
					projectId,
					packagePath,
					target =>
					{
						if (!TryGetFileFact(target.Nodes, out var targetFile))
						{
							throw new InvalidOperationException($"resolve Go target \"{target.SourcePath}\": file fact is required.");
						}

						for (var k = 0; k < target.Nodes.Count; k++)
						{
							var node = target.Nodes[k];
							if (GoKinds.IsResolverNodeKind(node.Kind))
							{
								nodes[node.Id] = node;
							}
						}

						foundTarget = true;
						var evidence = files[sourcePath].Evidence;
						edges.Add(new Edge(reference.SourceId, targetFile.Id, GoKinds.ImportsFromRelation, evidence));
						for (var s = 0; s < target.ExportedSurfaces.Count; s++)
						{
							edges.Add(new Edge(reference.SourceId, target.ExportedSurfaces[s].NodeId, GoKinds.ImportsFromRelation, evidence));
						}
					},
					cancellationToken).ConfigureAwait(false);

				if (!foundTarget)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go package \"{reference.Target}\" from \"{sourcePath}\" is not indexed"));
				}
			}

			var symbolRefs = contribution.SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				if (!string.Equals(reference.Relation, GoKinds.CallsRelation, StringComparison.Ordinal))
				{
					continue;
				}
				if (!TryCutDot(reference.Target, out var packageName, out var symbolName))
				{
					continue;
				}

				var matches = new List<string>();
				var matchingImport = false;
				var resolvedPackage = false;

				for (var u = 0; u < unresolvedRefs.Count; u++)
				{
					var imported = unresolvedRefs[u];
					if (ImportHasLocalBinding(imported, packageName))
					{
						matchingImport = true;
					}

					if (!modules.TryGetPackagePath(imported.Target, out var packagePath))
					{
						if (string.Equals(PosixPath.Base(imported.Target), packageName, StringComparison.Ordinal))
						{
							matchingImport = true;
						}
						continue;
					}

					await VisitPackageTargetsAsync(
						cachedIndex,
						projectId,
						packagePath,
						target =>
						{
							for (var k = 0; k < target.Nodes.Count; k++)
							{
								var node = target.Nodes[k];
								if (GoKinds.IsResolverNodeKind(node.Kind))
								{
									nodes[node.Id] = node;
								}
							}

							if (!ImportMatchesPackage(imported, packageName, PackageNameForNodes(target.Nodes)))
							{
								return;
							}

							matchingImport = true;
							resolvedPackage = true;
							for (var s = 0; s < target.ExportedSurfaces.Count; s++)
							{
								var surface = target.ExportedSurfaces[s];
								if (string.Equals(surface.Name, symbolName, StringComparison.Ordinal) &&
									IsCallableTargetSurface(surface.NodeId, target.Nodes))
								{
									matches.Add(surface.NodeId);
								}
							}
						},
						cancellationToken).ConfigureAwait(false);
				}

				if (!matchingImport)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go call \"{reference.Target}\" from \"{sourcePath}\" is unsupported or ambiguous"));
					continue;
				}
				if (!resolvedPackage)
				{
					continue;
				}
				if (matches.Count != 1)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go call \"{reference.Target}\" from \"{sourcePath}\" is unsupported or ambiguous"));
					continue;
				}

				edges.Add(new Edge(reference.SourceId, matches[0], GoKinds.CallsRelation, reference.Evidence));
			}
		}

		await AppendImportedMethodCallFactsAsync(
			cachedIndex,
			projectId,
			modules,
			contributions,
			nodes,
			edges,
			cancellationToken).ConfigureAwait(false);

		await AppendPageImplementationFactsAsync(
			cachedIndex,
			projectId,
			modules,
			contributions,
			nodes,
			edges,
			cancellationToken).ConfigureAwait(false);

		return FinalizeResolution(nodes, edges, diagnostics, "page resolution");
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

		var facts = new Facts(nodes, edges);
		try
		{
			GoKinds.ResolverVocabulary.Validate(facts);
		}
		catch (GraphValidationException ex)
		{
			throw new InvalidOperationException($"validate Go {contextName}: {ex.Message}", ex);
		}

		return new ResolutionResult(facts, diagnostics);
	}

	private static void AppendLocalCallFacts(IReadOnlyList<Contribution> contributions, List<Edge> edges)
	{
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribEdges = contributions[i].Facts.Edges;
			for (var j = 0; j < contribEdges.Count; j++)
			{
				var edge = contribEdges[j];
				if (string.Equals(edge.Relation, GoKinds.CallsRelation, StringComparison.Ordinal))
				{
					edges.Add(edge);
				}
			}
		}
	}

	private static void AppendLocalMethodCallFacts(
		IReadOnlyList<Contribution> contributions,
		List<Edge> edges,
		List<Diagnostic> diagnostics)
	{
		var methodsByType = new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribNodes = contributions[i].Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (!string.Equals(node.Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal))
				{
					continue;
				}

				var receiverType = ReceiverTypeFromQualifiedName(node.QualifiedName);
				if (!methodsByType.TryGetValue(receiverType, out var byMethod))
				{
					byMethod = new Dictionary<string, List<string>>(StringComparer.Ordinal);
					methodsByType[receiverType] = byMethod;
				}
				if (!byMethod.TryGetValue(node.Label, out var list))
				{
					list = new List<string>();
					byMethod[node.Label] = list;
				}
				list.Add(node.Id);
			}
		}

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var importedPackages = new HashSet<string>(StringComparer.Ordinal);
			var unresolved = contribution.UnresolvedReferences;
			for (var j = 0; j < unresolved.Count; j++)
			{
				var imported = unresolved[j];
				importedPackages.Add(PosixPath.Base(imported.Target));
				for (var b = 0; b < imported.Bindings.Count; b++)
				{
					var binding = imported.Bindings[b];
					if (string.Equals(binding.ImportedName, "*", StringComparison.Ordinal) &&
						!string.IsNullOrEmpty(binding.LocalName))
					{
						importedPackages.Add(binding.LocalName);
					}
				}
			}

			var symbolRefs = contribution.SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				if (!string.Equals(reference.Relation, GoKinds.CallsRelation, StringComparison.Ordinal))
				{
					continue;
				}
				if (!TryCutDot(reference.Target, out var receiver, out var method))
				{
					continue;
				}
				if (importedPackages.Contains(receiver))
				{
					continue;
				}

				List<string>? matches = null;
				if (!string.IsNullOrEmpty(reference.ReceiverType) &&
					methodsByType.TryGetValue(reference.ReceiverType, out var byMethod))
				{
					byMethod.TryGetValue(method, out matches);
				}

				if (string.IsNullOrEmpty(reference.ReceiverType) || matches is null || matches.Count != 1)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go call \"{reference.Target}\" from \"{contribution.SourcePath}\" is unsupported or ambiguous"));
					continue;
				}

				edges.Add(new Edge(reference.SourceId, matches[0], GoKinds.CallsRelation, reference.Evidence));
			}
		}
	}

	private static async ValueTask AppendImportedMethodCallFactsAsync(
		PageResolverIndex index,
		string projectId,
		GoModuleResolver modules,
		IReadOnlyList<Contribution> contributions,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		CancellationToken cancellationToken)
	{
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var importedPackages = new HashSet<string>(StringComparer.Ordinal);
			var unresolved = contribution.UnresolvedReferences;
			for (var j = 0; j < unresolved.Count; j++)
			{
				importedPackages.Add(PosixPath.Base(unresolved[j].Target));
			}

			var symbolRefs = contribution.SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				if (!string.Equals(reference.Relation, GoKinds.CallsRelation, StringComparison.Ordinal))
				{
					continue;
				}
				if (!TryCutDot(reference.Target, out var receiver, out var method))
				{
					continue;
				}
				if (!importedPackages.Contains(receiver))
				{
					continue;
				}

				var seen = new HashSet<string>(StringComparer.Ordinal);
				for (var u = 0; u < unresolved.Count; u++)
				{
					if (!modules.TryGetPackagePath(unresolved[u].Target, out var packagePath))
					{
						continue;
					}

					await VisitPackageTargetsAsync(
						index,
						projectId,
						packagePath,
						target =>
						{
							for (var k = 0; k < target.Nodes.Count; k++)
							{
								var node = target.Nodes[k];
								if (GoKinds.IsResolverNodeKind(node.Kind))
								{
									nodes[node.Id] = node;
								}
								if (!string.Equals(node.Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal) ||
									!string.Equals(node.Label, method, StringComparison.Ordinal))
								{
									continue;
								}
								if (seen.Add(node.Id))
								{
									edges.Add(new Edge(reference.SourceId, node.Id, GoKinds.CallsRelation, reference.Evidence));
								}
							}
						},
						cancellationToken).ConfigureAwait(false);
				}
			}
		}
	}

	private static async ValueTask AppendPageImplementationFactsAsync(
		PageResolverIndex index,
		string projectId,
		GoModuleResolver modules,
		IReadOnlyList<Contribution> contributions,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		CancellationToken cancellationToken)
	{
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var packageName = PackageNameForNodes(contribution.Facts.Nodes);
			if (string.IsNullOrEmpty(packageName))
			{
				continue;
			}

			var packagePath = PosixPath.Dir(contribution.SourcePath);
			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var current = contribNodes[j];
				if (string.Equals(current.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal))
				{
					await AppendEmbeddedInterfacesAsync(
						index,
						projectId,
						packagePath,
						packageName,
						current,
						contribution.SymbolReferences,
						nodes,
						edges,
						cancellationToken).ConfigureAwait(false);
					continue;
				}

				if (!GoKinds.IsImplementationNodeKind(current.Kind))
				{
					continue;
				}

				var methods = await GetPackageMethodsAsync(
					index,
					projectId,
					packagePath,
					packageName,
					current.Label,
					nodes,
					cancellationToken).ConfigureAwait(false);

				await AppendImplementedInterfacesAsync(
					index,
					projectId,
					packagePath,
					packageName,
					current,
					methods,
					nodes,
					edges,
					cancellationToken).ConfigureAwait(false);

				await AppendImportedInterfaceImplementationsAsync(
					index,
					projectId,
					modules,
					contribution,
					current,
					methods,
					nodes,
					edges,
					cancellationToken).ConfigureAwait(false);
			}
		}
	}

	private static async ValueTask<HashSet<string>> GetPackageMethodsAsync(
		PageResolverIndex index,
		string projectId,
		string packagePath,
		string expectedPackageName,
		string typeName,
		Dictionary<string, Node> nodes,
		CancellationToken cancellationToken)
	{
		var methods = new HashSet<string>(StringComparer.Ordinal);
		await VisitPackageTargetsAsync(
			index,
			projectId,
			packagePath,
			target =>
			{
				if (!string.Equals(expectedPackageName, PackageNameForNodes(target.Nodes), StringComparison.Ordinal))
				{
					return;
				}
				for (var i = 0; i < target.Nodes.Count; i++)
				{
					var node = target.Nodes[i];
					if (GoKinds.IsResolverNodeKind(node.Kind))
					{
						nodes[node.Id] = node;
					}
					if (string.Equals(node.Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal) &&
						string.Equals(ReceiverTypeFromQualifiedName(node.QualifiedName), typeName, StringComparison.Ordinal))
					{
						methods.Add(node.Label);
					}
				}
			},
			cancellationToken).ConfigureAwait(false);
		return methods;
	}

	private static ValueTask AppendImplementedInterfacesAsync(
		PageResolverIndex index,
		string projectId,
		string packagePath,
		string expectedPackageName,
		Node current,
		HashSet<string> methods,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		CancellationToken cancellationToken) =>
		VisitPackageTargetsAsync(
			index,
			projectId,
			packagePath,
			target =>
			{
				if (!string.Equals(expectedPackageName, PackageNameForNodes(target.Nodes), StringComparison.Ordinal))
				{
					return;
				}
				for (var i = 0; i < target.Nodes.Count; i++)
				{
					var node = target.Nodes[i];
					if (GoKinds.IsResolverNodeKind(node.Kind))
					{
						nodes[node.Id] = node;
					}
					if (!string.Equals(node.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal) ||
						string.Equals(node.Id, current.Id, StringComparison.Ordinal))
					{
						continue;
					}

					var requirements = GetRelationReferencesForSource(target.SymbolReferences, node.Id, GoKinds.ImplementsRelation);
					if (ImplementsAll(methods, requirements))
					{
						edges.Add(new Edge(current.Id, node.Id, GoKinds.ImplementsRelation, current.Evidence));
					}
				}
			},
			cancellationToken);

	private static async ValueTask AppendImportedInterfaceImplementationsAsync(
		PageResolverIndex index,
		string projectId,
		GoModuleResolver modules,
		Contribution contribution,
		Node current,
		HashSet<string> methods,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		CancellationToken cancellationToken)
	{
		var seen = new HashSet<string>(StringComparer.Ordinal);
		var unresolved = contribution.UnresolvedReferences;
		for (var i = 0; i < unresolved.Count; i++)
		{
			if (!modules.TryGetPackagePath(unresolved[i].Target, out var packagePath))
			{
				continue;
			}

			await VisitPackageTargetsAsync(
				index,
				projectId,
				packagePath,
				target =>
				{
					for (var k = 0; k < target.Nodes.Count; k++)
					{
						var node = target.Nodes[k];
						if (GoKinds.IsResolverNodeKind(node.Kind))
						{
							nodes[node.Id] = node;
						}
					}
					for (var k = 0; k < target.Nodes.Count; k++)
					{
						var node = target.Nodes[k];
						if (!string.Equals(node.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal) ||
							string.Equals(node.Id, current.Id, StringComparison.Ordinal))
						{
							continue;
						}
						var requirements = GetRelationReferencesForSource(target.SymbolReferences, node.Id, GoKinds.ImplementsRelation);
						if (requirements.Count == 0 || !ImplementsAll(methods, requirements))
						{
							continue;
						}
						if (seen.Add(node.Id))
						{
							edges.Add(new Edge(current.Id, node.Id, GoKinds.ImplementsRelation, current.Evidence));
						}
					}
				},
				cancellationToken).ConfigureAwait(false);
		}
	}

	private static ValueTask AppendEmbeddedInterfacesAsync(
		PageResolverIndex index,
		string projectId,
		string packagePath,
		string expectedPackageName,
		Node current,
		IReadOnlyList<SymbolReference> references,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		CancellationToken cancellationToken)
	{
		var embedRefs = GetRelationReferencesForSource(references, current.Id, GoKinds.EmbedsRelation);
		if (embedRefs.Count == 0)
		{
			return ValueTask.CompletedTask;
		}

		return VisitPackageTargetsAsync(
			index,
			projectId,
			packagePath,
			target =>
			{
				if (!string.Equals(expectedPackageName, PackageNameForNodes(target.Nodes), StringComparison.Ordinal))
				{
					return;
				}
				for (var i = 0; i < target.Nodes.Count; i++)
				{
					var node = target.Nodes[i];
					if (GoKinds.IsResolverNodeKind(node.Kind))
					{
						nodes[node.Id] = node;
					}
					if (!string.Equals(node.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal) ||
						string.Equals(node.Id, current.Id, StringComparison.Ordinal))
					{
						continue;
					}
					for (var r = 0; r < embedRefs.Count; r++)
					{
						if (string.Equals(node.Label, embedRefs[r].Target, StringComparison.Ordinal))
						{
							edges.Add(new Edge(current.Id, node.Id, GoKinds.EmbedsRelation, embedRefs[r].Evidence));
						}
					}
				}
			},
			cancellationToken);
	}

	private static async ValueTask VisitPackageTargetsAsync(
		PageResolverIndex index,
		string projectId,
		string packagePath,
		Action<ResolverTarget> visit,
		CancellationToken cancellationToken)
	{
		var after = string.Empty;
		while (true)
		{
			var page = await index.GetResolverPackagePageAsync(
				new ResolverPackagePageRequest(
					projectId,
					GoKinds.ExtractorName,
					packagePath,
					Recursive: false,
					AfterSourcePath: after,
					Limit: ResolverPackagePageSize),
				cancellationToken).ConfigureAwait(false);
			if (page.Count == 0)
			{
				return;
			}

			for (var i = 0; i < page.Count; i++)
			{
				var target = page[i];
				after = target.SourcePath;
				visit(target);
			}
		}
	}

	private static void AppendPackageCallFacts(
		IReadOnlyList<Contribution> contributions,
		GoModuleResolver modules,
		Dictionary<string, Node> files,
		Dictionary<string, string> packages,
		Dictionary<string, IReadOnlyList<ExportedSurface>> surfaces,
		Dictionary<string, Node> nodes,
		List<Edge> edges,
		List<Diagnostic> diagnostics)
	{
		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var symbolRefs = contribution.SymbolReferences;
			var unresolvedRefs = contribution.UnresolvedReferences;

			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				if (!string.Equals(reference.Relation, GoKinds.CallsRelation, StringComparison.Ordinal))
				{
					continue;
				}
				if (!TryCutDot(reference.Target, out var packageName, out var symbolName))
				{
					continue;
				}

				var matches = new List<string>();
				var matchingImport = false;
				var resolvedPackage = false;

				for (var u = 0; u < unresolvedRefs.Count; u++)
				{
					var imported = unresolvedRefs[u];
					if (ImportHasLocalBinding(imported, packageName))
					{
						matchingImport = true;
					}

					var targetPaths = GetPackageFiles(imported.Target, modules, files, packages);
					if (targetPaths.Count == 0)
					{
						if (!modules.TryGetPackagePath(imported.Target, out _) &&
							string.Equals(PosixPath.Base(imported.Target), packageName, StringComparison.Ordinal))
						{
							matchingImport = true;
						}
						continue;
					}

					for (var t = 0; t < targetPaths.Count; t++)
					{
						var targetPath = targetPaths[t];
						if (!ImportMatchesPackage(imported, packageName, packages[targetPath]))
						{
							continue;
						}

						matchingImport = true;
						resolvedPackage = true;
						var targetSurfaces = surfaces[targetPath];
						for (var s = 0; s < targetSurfaces.Count; s++)
						{
							var surface = targetSurfaces[s];
							if (string.Equals(surface.Name, symbolName, StringComparison.Ordinal) &&
								IsCallableNode(surface.NodeId, nodes))
							{
								matches.Add(surface.NodeId);
							}
						}
					}
				}

				if (!matchingImport)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go call \"{reference.Target}\" from \"{contribution.SourcePath}\" is unsupported or ambiguous"));
					continue;
				}
				if (!resolvedPackage)
				{
					continue;
				}
				if (matches.Count != 1)
				{
					diagnostics.Add(new Diagnostic(
						DiagnosticSeverity.Warning,
						$"Go call \"{reference.Target}\" from \"{contribution.SourcePath}\" is unsupported or ambiguous"));
					continue;
				}

				edges.Add(new Edge(reference.SourceId, matches[0], GoKinds.CallsRelation, reference.Evidence));
			}
		}
	}

	private static void AppendImplementationFacts(IReadOnlyList<Contribution> contributions, List<Edge> edges)
	{
		var methodsByType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
		var typesByPackage = new Dictionary<string, List<Node>>(StringComparer.Ordinal);
		var interfaces = new Dictionary<string, List<SymbolReference>>(StringComparer.Ordinal);
		var packageByNodeId = new Dictionary<string, string>(StringComparer.Ordinal);

		for (var i = 0; i < contributions.Count; i++)
		{
			var contribution = contributions[i];
			var packageName = string.Empty;
			var contribNodes = contribution.Facts.Nodes;
			for (var j = 0; j < contribNodes.Count; j++)
			{
				var node = contribNodes[j];
				if (string.Equals(node.Kind, GoKinds.PackageNodeKind, StringComparison.Ordinal))
				{
					packageName = node.Label;
				}
				if (GoKinds.IsImplementationNodeKind(node.Kind) ||
					string.Equals(node.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal))
				{
					if (!typesByPackage.TryGetValue(packageName, out var list))
					{
						list = new List<Node>();
						typesByPackage[packageName] = list;
					}
					list.Add(node);
					packageByNodeId[node.Id] = packageName;
				}
				if (string.Equals(node.Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal))
				{
					var typeName = ReceiverTypeFromQualifiedName(node.QualifiedName);
					if (!string.IsNullOrEmpty(typeName))
					{
						var key = string.Concat(packageName, "\0", typeName);
						if (!methodsByType.TryGetValue(key, out var methodSet))
						{
							methodSet = new HashSet<string>(StringComparer.Ordinal);
							methodsByType[key] = methodSet;
						}
						methodSet.Add(node.Label);
					}
				}
			}

			var symbolRefs = contribution.SymbolReferences;
			for (var j = 0; j < symbolRefs.Count; j++)
			{
				var reference = symbolRefs[j];
				if (string.Equals(reference.Relation, GoKinds.ImplementsRelation, StringComparison.Ordinal) ||
					string.Equals(reference.Relation, GoKinds.EmbedsRelation, StringComparison.Ordinal))
				{
					if (!interfaces.TryGetValue(reference.SourceId, out var list))
					{
						list = new List<SymbolReference>();
						interfaces[reference.SourceId] = list;
					}
					list.Add(reference);
				}
			}
		}

		foreach (var types in typesByPackage.Values)
		{
			for (var c = 0; c < types.Count; c++)
			{
				var contract = types[c];
				if (!string.Equals(contract.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal))
				{
					continue;
				}
				if (!interfaces.TryGetValue(contract.Id, out var references))
				{
					continue;
				}

				var requirements = GetRelationReferences(references, GoKinds.ImplementsRelation);
				for (var implIdx = 0; implIdx < types.Count; implIdx++)
				{
					var implementation = types[implIdx];
					if (!GoKinds.IsImplementationNodeKind(implementation.Kind) ||
						string.Equals(implementation.Id, contract.Id, StringComparison.Ordinal))
					{
						continue;
					}

					var key = string.Concat(packageByNodeId[implementation.Id], "\0", implementation.Label);
					if (methodsByType.TryGetValue(key, out var methodSet) && ImplementsAll(methodSet, requirements))
					{
						edges.Add(new Edge(implementation.Id, contract.Id, GoKinds.ImplementsRelation, implementation.Evidence));
					}
				}

				var embedRefs = GetRelationReferences(references, GoKinds.EmbedsRelation);
				for (var r = 0; r < embedRefs.Count; r++)
				{
					var reference = embedRefs[r];
					for (var t = 0; t < types.Count; t++)
					{
						var target = types[t];
						if (!string.Equals(target.Kind, GoKinds.InterfaceNodeKind, StringComparison.Ordinal) ||
							!string.Equals(target.Label, reference.Target, StringComparison.Ordinal))
						{
							continue;
						}
						edges.Add(new Edge(contract.Id, target.Id, GoKinds.EmbedsRelation, reference.Evidence));
					}
				}
			}
		}
	}

	private static List<string> GetPackageFiles(
		string importPath,
		GoModuleResolver modules,
		Dictionary<string, Node> files,
		Dictionary<string, string> packages)
	{
		if (!modules.TryGetPackagePath(importPath, out var directory))
		{
			return [];
		}

		var paths = new List<string>();
		foreach (var sourcePath in files.Keys)
		{
			if (string.Equals(PosixPath.Dir(sourcePath), directory, StringComparison.Ordinal) &&
				packages.TryGetValue(sourcePath, out var pkg) &&
				!string.IsNullOrEmpty(pkg))
			{
				paths.Add(sourcePath);
			}
		}
		paths.Sort(StringComparer.Ordinal);
		return paths;
	}

	private static bool ImportHasLocalBinding(UnresolvedReference reference, string localName)
	{
		for (var i = 0; i < reference.Bindings.Count; i++)
		{
			var binding = reference.Bindings[i];
			if (string.Equals(binding.ImportedName, "*", StringComparison.Ordinal) &&
				string.Equals(binding.LocalName, localName, StringComparison.Ordinal))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ImportMatchesPackage(UnresolvedReference reference, string localName, string targetPackageName)
	{
		if (ImportHasLocalBinding(reference, localName))
		{
			return true;
		}
		return reference.Bindings.Count == 0 && string.Equals(localName, targetPackageName, StringComparison.Ordinal);
	}

	private static string PackageNameForNodes(IReadOnlyList<Node> nodes)
	{
		for (var i = 0; i < nodes.Count; i++)
		{
			if (string.Equals(nodes[i].Kind, GoKinds.PackageNodeKind, StringComparison.Ordinal))
			{
				return nodes[i].Label;
			}
		}
		return string.Empty;
	}

	private static bool IsCallableNode(string nodeId, Dictionary<string, Node> nodes) =>
		nodes.TryGetValue(nodeId, out var node) &&
		(string.Equals(node.Kind, GoKinds.FunctionNodeKind, StringComparison.Ordinal) ||
		string.Equals(node.Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal));

	private static bool IsCallableTargetSurface(string nodeId, IReadOnlyList<Node> nodes)
	{
		for (var i = 0; i < nodes.Count; i++)
		{
			if (string.Equals(nodes[i].Id, nodeId, StringComparison.Ordinal))
			{
				return string.Equals(nodes[i].Kind, GoKinds.FunctionNodeKind, StringComparison.Ordinal) ||
					string.Equals(nodes[i].Kind, GoKinds.MethodNodeKind, StringComparison.Ordinal);
			}
		}
		return false;
	}

	private static List<SymbolReference> GetRelationReferences(List<SymbolReference> references, string relation)
	{
		var matching = new List<SymbolReference>(references.Count);
		for (var i = 0; i < references.Count; i++)
		{
			if (string.Equals(references[i].Relation, relation, StringComparison.Ordinal))
			{
				matching.Add(references[i]);
			}
		}
		return matching;
	}

	private static List<SymbolReference> GetRelationReferencesForSource(
		IReadOnlyList<SymbolReference> references,
		string sourceId,
		string relation)
	{
		var matching = new List<SymbolReference>();
		for (var i = 0; i < references.Count; i++)
		{
			var reference = references[i];
			if (string.Equals(reference.SourceId, sourceId, StringComparison.Ordinal) &&
				string.Equals(reference.Relation, relation, StringComparison.Ordinal))
			{
				matching.Add(reference);
			}
		}
		return matching;
	}

	private static bool ImplementsAll(HashSet<string>? methods, List<SymbolReference> requirements)
	{
		if (requirements.Count == 0 || methods is null)
		{
			return false;
		}
		for (var i = 0; i < requirements.Count; i++)
		{
			if (!methods.Contains(requirements[i].Target))
			{
				return false;
			}
		}
		return true;
	}

	private static string ReceiverTypeFromQualifiedName(string qualifiedName)
	{
		var parts = qualifiedName.Split('.');
		return parts.Length < 3 ? string.Empty : parts[^2];
	}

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

	private static bool TryCutDot(string value, out string before, out string after)
	{
		var dot = value.IndexOf('.');
		if (dot < 0)
		{
			before = string.Empty;
			after = string.Empty;
			return false;
		}
		before = value[..dot];
		after = value[(dot + 1)..];
		return true;
	}

	private readonly record struct GoModuleMapping(string Path, string Directory);

	private sealed class GoModuleResolver
	{
		private readonly List<GoModuleMapping> _mappings = [];

		internal static GoModuleResolver Create(ResolverFileView view)
		{
			var resolver = new GoModuleResolver();
			var rootDirectory = string.IsNullOrEmpty(view.ProjectRoot) ? "." : PosixPath.Clean(view.ProjectRoot);
			if (view.TryGetFile("go.mod", out var modContents))
			{
				resolver.AddModuleFile(modContents.Span, rootDirectory, includeReplacements: true);
			}

			if (!view.TryGetFile("go.work", out var workContents))
			{
				return resolver;
			}

			var useDirectories = ParseGoWorkUseDirectives(workContents.Span);
			for (var i = 0; i < useDirectories.Count; i++)
			{
				if (!TryGetLocalModuleDirectory(useDirectories[i], out var directory))
				{
					continue;
				}
				var modPath = PosixPath.Join(directory, "go.mod");
				if (view.TryGetFile(modPath, out var memberContents))
				{
					resolver.AddModuleFile(memberContents.Span, directory, includeReplacements: false);
				}
			}

			return resolver;
		}

		internal bool TryGetPackagePath(string importPath, out string packagePath)
		{
			var best = default(GoModuleMapping);
			var found = false;
			for (var i = 0; i < _mappings.Count; i++)
			{
				var mapping = _mappings[i];
				if (!string.Equals(importPath, mapping.Path, StringComparison.Ordinal) &&
					!(importPath.Length > mapping.Path.Length &&
					importPath.StartsWith(mapping.Path, StringComparison.Ordinal) &&
					importPath[mapping.Path.Length] == '/'))
				{
					continue;
				}
				if (!found || mapping.Path.Length > best.Path.Length)
				{
					best = mapping;
					found = true;
				}
			}

			if (!found)
			{
				packagePath = string.Empty;
				return false;
			}

			packagePath = string.Equals(importPath, best.Path, StringComparison.Ordinal)
				? best.Directory
				: PosixPath.Join(best.Directory, importPath[(best.Path.Length + 1)..]);
			return true;
		}

		private void AddModuleFile(ReadOnlySpan<byte> contents, string directory, bool includeReplacements)
		{
			if (!TryParseGoMod(contents, out var modulePath, out var replacements) ||
				string.IsNullOrEmpty(modulePath))
			{
				return;
			}

			_mappings.Add(new GoModuleMapping(modulePath, directory));
			if (!includeReplacements)
			{
				return;
			}

			for (var i = 0; i < replacements.Count; i++)
			{
				var replacement = replacements[i];
				if (!string.IsNullOrEmpty(replacement.NewVersion) ||
					!TryGetLocalModuleDirectory(replacement.NewPath, out var replacementDirectory))
				{
					continue;
				}

				_mappings.Add(new GoModuleMapping(
					replacement.OldPath,
					PosixPath.Join(directory, replacementDirectory)));
			}
		}

		private static bool TryGetLocalModuleDirectory(string value, out string directory)
		{
			var cleaned = PosixPath.Clean(value.Trim());
			if (string.Equals(cleaned, ".", StringComparison.Ordinal))
			{
				directory = ".";
				return true;
			}
			if (cleaned.StartsWith('/') ||
				string.Equals(cleaned, "..", StringComparison.Ordinal) ||
				cleaned.StartsWith("../", StringComparison.Ordinal))
			{
				directory = string.Empty;
				return false;
			}

			directory = cleaned;
			return true;
		}

		private readonly record struct GoModReplace(string OldPath, string NewPath, string NewVersion);

		private static bool TryParseGoMod(
			ReadOnlySpan<byte> contents,
			out string modulePath,
			out List<GoModReplace> replacements)
		{
			modulePath = string.Empty;
			replacements = [];

			var text = Encoding.UTF8.GetString(contents);
			var lines = text.Split('\n');
			var inReplaceBlock = false;
			var inOtherBlock = false;

			for (var i = 0; i < lines.Length; i++)
			{
				var tokens = TokenizeModLine(lines[i]);
				if (tokens.Count == 0)
				{
					continue;
				}

				if (inReplaceBlock)
				{
					if (string.Equals(tokens[0], ")", StringComparison.Ordinal))
					{
						inReplaceBlock = false;
						continue;
					}
					if (TryParseReplaceTokens(tokens, 0, out var blockReplace))
					{
						replacements.Add(blockReplace);
					}
					continue;
				}

				if (inOtherBlock)
				{
					if (string.Equals(tokens[0], ")", StringComparison.Ordinal))
					{
						inOtherBlock = false;
					}
					continue;
				}

				var verb = tokens[0];
				if (string.Equals(verb, "module", StringComparison.Ordinal) && tokens.Count >= 2)
				{
					modulePath = tokens[1];
				}
				else if (string.Equals(verb, "replace", StringComparison.Ordinal))
				{
					if (tokens.Count >= 2 && string.Equals(tokens[1], "(", StringComparison.Ordinal))
					{
						if (tokens.Count == 2 || !string.Equals(tokens[^1], ")", StringComparison.Ordinal))
						{
							inReplaceBlock = true;
						}
						else if (tokens.Count >= 4 && TryParseReplaceTokens(tokens, 2, out var inlineBlockReplace))
						{
							replacements.Add(inlineBlockReplace);
						}
					}
					else if (TryParseReplaceTokens(tokens, 1, out var singleReplace))
					{
						replacements.Add(singleReplace);
					}
				}
				else if (tokens.Count >= 2 &&
					string.Equals(tokens[1], "(", StringComparison.Ordinal) &&
					!string.Equals(tokens[^1], ")", StringComparison.Ordinal))
				{
					inOtherBlock = true;
				}
			}

			return !string.IsNullOrEmpty(modulePath);
		}

		private static bool TryParseReplaceTokens(List<string> tokens, int startIndex, out GoModReplace replacement)
		{
			var arrowIndex = -1;
			var endIndex = tokens.Count;
			if (endIndex > startIndex && string.Equals(tokens[endIndex - 1], ")", StringComparison.Ordinal))
			{
				endIndex--;
			}

			for (var i = startIndex; i < endIndex; i++)
			{
				if (string.Equals(tokens[i], "=>", StringComparison.Ordinal))
				{
					arrowIndex = i;
					break;
				}
			}

			if (arrowIndex <= startIndex || arrowIndex + 1 >= endIndex)
			{
				replacement = default;
				return false;
			}

			var oldPath = tokens[startIndex];
			var newPath = tokens[arrowIndex + 1];
			var newVersion = arrowIndex + 2 < endIndex ? tokens[arrowIndex + 2] : string.Empty;
			replacement = new GoModReplace(oldPath, newPath, newVersion);
			return true;
		}

		private static List<string> ParseGoWorkUseDirectives(ReadOnlySpan<byte> contents)
		{
			var uses = new List<string>();
			var text = Encoding.UTF8.GetString(contents);
			var lines = text.Split('\n');
			var inUseBlock = false;
			var inOtherBlock = false;

			for (var i = 0; i < lines.Length; i++)
			{
				var tokens = TokenizeModLine(lines[i]);
				if (tokens.Count == 0)
				{
					continue;
				}

				if (inUseBlock)
				{
					if (string.Equals(tokens[0], ")", StringComparison.Ordinal))
					{
						inUseBlock = false;
						continue;
					}
					uses.Add(tokens[0]);
					continue;
				}

				if (inOtherBlock)
				{
					if (string.Equals(tokens[0], ")", StringComparison.Ordinal))
					{
						inOtherBlock = false;
					}
					continue;
				}

				if (string.Equals(tokens[0], "use", StringComparison.Ordinal))
				{
					if (tokens.Count >= 2 && string.Equals(tokens[1], "(", StringComparison.Ordinal))
					{
						if (tokens.Count == 2 || !string.Equals(tokens[^1], ")", StringComparison.Ordinal))
						{
							inUseBlock = true;
						}
						else if (tokens.Count >= 4)
						{
							uses.Add(tokens[2]);
						}
					}
					else if (tokens.Count >= 2)
					{
						uses.Add(tokens[1]);
					}
				}
				else if (tokens.Count >= 2 &&
					string.Equals(tokens[1], "(", StringComparison.Ordinal) &&
					!string.Equals(tokens[^1], ")", StringComparison.Ordinal))
				{
					inOtherBlock = true;
				}
			}

			return uses;
		}

		private static List<string> TokenizeModLine(string line)
		{
			var tokens = new List<string>();
			var i = 0;
			var length = line.Length;

			while (i < length)
			{
				while (i < length && char.IsWhiteSpace(line[i]))
				{
					i++;
				}
				if (i >= length)
				{
					break;
				}
				if (line[i] == '/' && i + 1 < length && line[i + 1] == '/')
				{
					break;
				}
				if (line[i] is '(' or ')')
				{
					tokens.Add(line[i] == '(' ? "(" : ")");
					i++;
					continue;
				}
				if (line[i] == '"')
				{
					var start = i + 1;
					i++;
					var builder = new StringBuilder();
					while (i < length && line[i] != '"')
					{
						if (line[i] == '\\' && i + 1 < length)
						{
							builder.Append(line[i + 1]);
							i += 2;
						}
						else
						{
							builder.Append(line[i]);
							i++;
						}
					}
					if (i < length && line[i] == '"')
					{
						i++;
					}
					tokens.Add(builder.Length > 0 || start < i ? builder.ToString() : string.Empty);
					continue;
				}
				if (line[i] == '`')
				{
					var start = ++i;
					while (i < length && line[i] != '`')
					{
						i++;
					}
					tokens.Add(line[start..i]);
					if (i < length && line[i] == '`')
					{
						i++;
					}
					continue;
				}

				var tokenStart = i;
				while (i < length &&
					!char.IsWhiteSpace(line[i]) &&
					line[i] is not ('(' or ')' or '"' or '`') &&
					!(line[i] == '/' && i + 1 < length && line[i + 1] == '/'))
				{
					i++;
				}
				tokens.Add(line[tokenStart..i]);
			}

			return tokens;
		}
	}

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
