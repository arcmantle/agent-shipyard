using AgentWayfinder.Core.Graph;

namespace AgentWayfinder.Core.Extraction;

public static class ModuleReferenceKind
{
	public const string Import = "import";
	public const string ReExport = "re_export";
	public const string Require = "require";

	public static bool IsValid(string? value) =>
		string.Equals(value, Import, StringComparison.Ordinal) ||
		string.Equals(value, ReExport, StringComparison.Ordinal) ||
		string.Equals(value, Require, StringComparison.Ordinal);
}

public static class DiagnosticSeverity
{
	public const string Error = "error";
	public const string Warning = "warning";
	public const string Info = "info";

	public static bool IsValid(string? value) =>
		string.Equals(value, Error, StringComparison.Ordinal) ||
		string.Equals(value, Warning, StringComparison.Ordinal) ||
		string.Equals(value, Info, StringComparison.Ordinal);
}

public readonly record struct ModuleBinding(
	string ImportedName,
	string ExportedName,
	string LocalName);

public sealed record UnresolvedReference(
	string SourceId,
	string Target,
	string Kind,
	bool Ambiguous,
	IReadOnlyList<ModuleBinding> Bindings);

public readonly record struct SymbolReference(
	string SourceId,
	string Target,
	string ReceiverType,
	string Relation,
	FactEvidence Evidence);

public readonly record struct ExportedSurface(
	string NodeId,
	string Name);

public readonly record struct Dependency(
	string SourcePath,
	string TargetPath);

public readonly record struct Diagnostic(
	string Severity,
	string Message);

public sealed record CatalogUnit(
	string NodeId,
	string Name,
	string Kind,
	string Owner,
	string Signature,
	string DeclarationSource,
	IReadOnlyList<string> Comments,
	IReadOnlyList<string> IdentifierTokens);

public readonly record struct ResolverTargetRequest(
	string ProjectId,
	string Language,
	string SourcePath);

public sealed record ResolverTarget(
	string ProjectId,
	string SourcePath,
	ExtractorMetadata Metadata,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<UnresolvedReference> UnresolvedReferences,
	IReadOnlyList<SymbolReference> SymbolReferences,
	IReadOnlyList<ExportedSurface> ExportedSurfaces,
	IReadOnlyList<Diagnostic> Diagnostics);

public readonly record struct ResolverPackagePageRequest(
	string ProjectId,
	string Language,
	string PackagePath,
	bool Recursive,
	string AfterSourcePath,
	int Limit);

public sealed record ResolverProjection(
	string ProjectId,
	string SourcePath,
	ExtractorMetadata Metadata,
	IReadOnlyList<Node> Nodes,
	IReadOnlyList<Edge> Edges,
	IReadOnlyList<UnresolvedReference> UnresolvedReferences,
	IReadOnlyList<SymbolReference> SymbolReferences,
	IReadOnlyList<ExportedSurface> ExportedSurfaces,
	IReadOnlyList<Dependency> Dependencies,
	IReadOnlyList<Diagnostic> Diagnostics);

public sealed class ResolverFileView
{
	private readonly Dictionary<string, byte[]> _files;

	public static ResolverFileView Empty { get; } = new(".", new Dictionary<string, byte[]>(StringComparer.Ordinal));

	private ResolverFileView(string projectRoot, Dictionary<string, byte[]> files)
	{
		ProjectRoot = projectRoot;
		_files = files;
	}

	public string ProjectRoot { get; }

	public static ResolverFileView Create(string projectRoot, IReadOnlyDictionary<string, byte[]> files)
	{
		ArgumentNullException.ThrowIfNull(files);
		var normalizedRoot = NormalizePath(projectRoot);
		var copy = new Dictionary<string, byte[]>(files.Count, StringComparer.Ordinal);
		foreach (var pair in files)
		{
			var normalizedPath = NormalizePath(pair.Key);
			copy[normalizedPath] = pair.Value.ToArray();
		}
		return new ResolverFileView(normalizedRoot, copy);
	}

	public bool TryGetFile(string filePath, out ReadOnlyMemory<byte> contents)
	{
		if (TryNormalizePath(filePath, out var normalized) && _files.TryGetValue(normalized, out var bytes))
		{
			contents = bytes;
			return true;
		}
		contents = default;
		return false;
	}

	private static string NormalizePath(string value)
	{
		if (!TryNormalizePath(value, out var normalized))
		{
			throw new ArgumentException($"resolver file view path \"{value}\" must be a relative path inside the project", nameof(value));
		}
		return normalized;
	}

	private static bool TryNormalizePath(string value, out string normalized)
	{
		normalized = string.Empty;
		if (string.IsNullOrWhiteSpace(value))
		{
			return false;
		}
		var trimmed = value.Trim().Replace('\\', '/');
		if (trimmed.StartsWith('/'))
		{
			return false;
		}
		var segments = new List<string>();
		foreach (var part in trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (string.Equals(part, ".", StringComparison.Ordinal))
			{
				continue;
			}
			if (string.Equals(part, "..", StringComparison.Ordinal))
			{
				if (segments.Count == 0)
				{
					return false;
				}
				segments.RemoveAt(segments.Count - 1);
				continue;
			}
			segments.Add(part);
		}
		normalized = segments.Count == 0 ? "." : string.Join('/', segments);
		return true;
	}
}

public sealed record ResolutionResult(
	Facts Facts,
	IReadOnlyList<Diagnostic> Diagnostics)
{
	public static ResolutionResult Empty { get; } = new(Facts.Empty, []);
}

public sealed class GraphUpdate
{
	private readonly Contribution[] _contributions;

	private GraphUpdate(Contribution[] contributions)
	{
		_contributions = contributions;
	}

	public IReadOnlyList<Contribution> Contributions => _contributions;

	public static GraphUpdate Create(IReadOnlyList<Contribution> contributions)
	{
		ArgumentNullException.ThrowIfNull(contributions);
		if (contributions.Count == 0)
		{
			throw new ArgumentException("graph update has no contributions", nameof(contributions));
		}
		var copy = new Contribution[contributions.Count];
		for (var i = 0; i < contributions.Count; i++)
		{
			copy[i] = contributions[i] ?? throw new ArgumentException("graph update contains null contribution", nameof(contributions));
		}
		return new GraphUpdate(copy);
	}
}
