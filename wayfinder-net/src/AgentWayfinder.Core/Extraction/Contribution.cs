using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction;

public sealed class ContributionInput
{
	public string ProjectId { get; init; } = string.Empty;

	public string SourcePath { get; init; } = string.Empty;

	public required ExtractorMetadata Metadata { get; init; }

	public Facts Facts { get; init; } = Facts.Empty;

	public IReadOnlyList<CatalogUnit> CatalogUnits { get; init; } = [];

	public bool CatalogUnitsOmitted { get; init; }

	public IReadOnlyList<UnresolvedReference> UnresolvedReferences { get; init; } = [];

	public IReadOnlyList<SymbolReference> SymbolReferences { get; init; } = [];

	public IReadOnlyList<ExportedSurface> ExportedSurfaces { get; init; } = [];

	public IReadOnlyList<Dependency> Dependencies { get; init; } = [];

	public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = [];
}

public sealed class Contribution
{
	private Contribution(
		string projectId,
		string sourcePath,
		ExtractorMetadata metadata,
		Facts facts,
		IReadOnlyList<CatalogUnit> catalogUnits,
		bool catalogUnitsOmitted,
		IReadOnlyList<UnresolvedReference> unresolvedReferences,
		IReadOnlyList<SymbolReference> symbolReferences,
		IReadOnlyList<ExportedSurface> exportedSurfaces,
		IReadOnlyList<Dependency> dependencies,
		IReadOnlyList<Diagnostic> diagnostics)
	{
		ProjectId = projectId;
		SourcePath = sourcePath;
		Metadata = metadata;
		Facts = facts;
		CatalogUnits = catalogUnits;
		CatalogUnitsOmitted = catalogUnitsOmitted;
		UnresolvedReferences = unresolvedReferences;
		SymbolReferences = symbolReferences;
		ExportedSurfaces = exportedSurfaces;
		Dependencies = dependencies;
		Diagnostics = diagnostics;
	}

	public string ProjectId { get; }

	public string SourcePath { get; }

	public ExtractorMetadata Metadata { get; }

	public Facts Facts { get; }

	public IReadOnlyList<CatalogUnit> CatalogUnits { get; }

	public bool CatalogUnitsOmitted { get; }

	public IReadOnlyList<UnresolvedReference> UnresolvedReferences { get; }

	public IReadOnlyList<SymbolReference> SymbolReferences { get; }

	public IReadOnlyList<ExportedSurface> ExportedSurfaces { get; }

	public IReadOnlyList<Dependency> Dependencies { get; }

	public IReadOnlyList<Diagnostic> Diagnostics { get; }

	public static Contribution Create(Vocabulary vocabulary, ContributionInput input)
	{
		ArgumentNullException.ThrowIfNull(vocabulary);
		ArgumentNullException.ThrowIfNull(input);

		if (string.IsNullOrEmpty(input.SourcePath))
		{
			throw new ArgumentException("contribution source path is empty", nameof(input));
		}

		input.Metadata.Validate();
		vocabulary.Validate(input.Facts);

		var nodes = input.Facts.Nodes;
		var nodeIds = new HashSet<string>(nodes.Count, StringComparer.Ordinal);
		for (var i = 0; i < nodes.Count; i++)
		{
			nodeIds.Add(nodes[i].Id);
		}

		for (var i = 0; i < input.CatalogUnits.Count; i++)
		{
			var unit = input.CatalogUnits[i];
			if (string.IsNullOrEmpty(unit.NodeId) ||
				string.IsNullOrEmpty(unit.Name) ||
				string.IsNullOrEmpty(unit.Kind) ||
				string.IsNullOrEmpty(unit.Signature))
			{
				throw new ArgumentException("catalog unit is incomplete", nameof(input));
			}
			if (!nodeIds.Contains(unit.NodeId))
			{
				throw new ArgumentException($"catalog unit node \"{unit.NodeId}\" is not a local node", nameof(input));
			}
			for (var j = 0; j < unit.IdentifierTokens.Count; j++)
			{
				if (string.IsNullOrEmpty(unit.IdentifierTokens[j]))
				{
					throw new ArgumentException("catalog unit identifier token is empty", nameof(input));
				}
			}
		}

		for (var i = 0; i < input.UnresolvedReferences.Count; i++)
		{
			var reference = input.UnresolvedReferences[i];
			if (string.IsNullOrEmpty(reference.SourceId) ||
				string.IsNullOrEmpty(reference.Target) ||
				string.IsNullOrEmpty(reference.Kind))
			{
				throw new ArgumentException("unresolved reference is incomplete", nameof(input));
			}
			if (!nodeIds.Contains(reference.SourceId))
			{
				throw new ArgumentException($"unresolved reference source \"{reference.SourceId}\" is not a local node", nameof(input));
			}
			if (!ModuleReferenceKind.IsValid(reference.Kind))
			{
				throw new ArgumentException($"unresolved reference kind \"{reference.Kind}\" is unsupported", nameof(input));
			}
			for (var j = 0; j < reference.Bindings.Count; j++)
			{
				if (string.IsNullOrEmpty(reference.Bindings[j].ImportedName))
				{
					throw new ArgumentException("module binding imported name is empty", nameof(input));
				}
			}
		}

		for (var i = 0; i < input.SymbolReferences.Count; i++)
		{
			var reference = input.SymbolReferences[i];
			if (string.IsNullOrEmpty(reference.SourceId) ||
				string.IsNullOrEmpty(reference.Target) ||
				string.IsNullOrEmpty(reference.Relation))
			{
				throw new ArgumentException("symbol reference is incomplete", nameof(input));
			}
			if (!nodeIds.Contains(reference.SourceId))
			{
				throw new ArgumentException($"symbol reference source \"{reference.SourceId}\" is not a local node", nameof(input));
			}
			Vocabulary.ValidateEvidence(reference.Evidence);
		}

		for (var i = 0; i < input.ExportedSurfaces.Count; i++)
		{
			var surface = input.ExportedSurfaces[i];
			if (string.IsNullOrEmpty(surface.NodeId) || string.IsNullOrEmpty(surface.Name))
			{
				throw new ArgumentException("exported surface is incomplete", nameof(input));
			}
			if (!nodeIds.Contains(surface.NodeId))
			{
				throw new ArgumentException($"exported surface node \"{surface.NodeId}\" is not a local node", nameof(input));
			}
		}

		for (var i = 0; i < input.Dependencies.Count; i++)
		{
			var dependency = input.Dependencies[i];
			if (string.IsNullOrEmpty(dependency.SourcePath) || string.IsNullOrEmpty(dependency.TargetPath))
			{
				throw new ArgumentException("dependency is incomplete", nameof(input));
			}
		}

		for (var i = 0; i < input.Diagnostics.Count; i++)
		{
			var diagnostic = input.Diagnostics[i];
			if (string.IsNullOrEmpty(diagnostic.Message))
			{
				throw new ArgumentException("diagnostic message is empty", nameof(input));
			}
			if (!DiagnosticSeverity.IsValid(diagnostic.Severity))
			{
				throw new ArgumentException($"diagnostic severity \"{diagnostic.Severity}\" is unsupported", nameof(input));
			}
		}

		return new Contribution(
			input.ProjectId,
			input.SourcePath,
			input.Metadata,
			input.Facts,
			input.CatalogUnits,
			input.CatalogUnitsOmitted,
			input.UnresolvedReferences,
			input.SymbolReferences,
			input.ExportedSurfaces,
			input.Dependencies,
			input.Diagnostics);
	}

	public Contribution WithDependencies(IReadOnlyList<Dependency> dependencies)
	{
		ArgumentNullException.ThrowIfNull(dependencies);
		for (var i = 0; i < dependencies.Count; i++)
		{
			var dependency = dependencies[i];
			if (!string.Equals(dependency.SourcePath, SourcePath, StringComparison.Ordinal) ||
				string.IsNullOrEmpty(dependency.TargetPath))
			{
				throw new ArgumentException($"dependency must have source \"{SourcePath}\" and a target path", nameof(dependencies));
			}
		}

		return new Contribution(
			ProjectId,
			SourcePath,
			Metadata,
			Facts,
			CatalogUnits,
			CatalogUnitsOmitted,
			UnresolvedReferences,
			SymbolReferences,
			ExportedSurfaces,
			dependencies,
			Diagnostics);
	}
}
