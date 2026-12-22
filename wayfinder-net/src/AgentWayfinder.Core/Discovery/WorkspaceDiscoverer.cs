using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace AgentWayfinder.Core.Discovery;

public sealed partial class WorkspaceDiscoverer : IWorkspaceDiscoverer
{
	private readonly record struct DirectoryItem(string Name, bool IsDirectory);

	private readonly record struct ScanArtifacts(
		List<(string Root, string FullPath)> GitIgnoreFiles,
		List<string> ManifestRelativePaths,
		List<string> SolutionRelativePaths);

	private readonly record struct SourceRules(
		IReadOnlyList<string>? Include,
		IReadOnlyList<string>? Exclude,
		GitIgnoreRuleSet GitIgnores);

	[GeneratedRegex(@"^\s*Project\(""[^""]*""\)\s*=\s*""[^""]*""\s*,\s*""([^""]+)""", RegexOptions.Multiline)]
	private static partial Regex SolutionProjectPattern();

	public DiscoveryResult Discover(string root, DiscoverOptions? options = null)
	{
		var sources = new List<DiscoveredSource>();
		var (projects, _) = DiscoverStreamAsync(
			root,
			options ?? DiscoverOptions.Default,
			(source, _) =>
			{
				sources.Add(source);
				return ValueTask.CompletedTask;
			},
			CancellationToken.None).AsTask().GetAwaiter().GetResult();

		return new DiscoveryResult(projects, sources);
	}

	public async ValueTask<(IReadOnlyList<DiscoveredProject> Projects, int SourceCount)> DiscoverStreamAsync(
		string root,
		DiscoverOptions options,
		Func<DiscoveredSource, CancellationToken, ValueTask> emit,
		CancellationToken cancellationToken)
	{
		ArgumentException.ThrowIfNullOrEmpty(root);
		ArgumentNullException.ThrowIfNull(options);
		ArgumentNullException.ThrowIfNull(emit);

		var workspaceRoot = Path.GetFullPath(root);
		if (!Directory.Exists(workspaceRoot))
		{
			throw new DirectoryNotFoundException($"workspace root \"{workspaceRoot}\" does not exist");
		}

		var configuredRoots = options.ConfiguredRoots ?? [];
		var projectRoots = new List<string>(configuredRoots.Count);
		for (var i = 0; i < configuredRoots.Count; i++)
		{
			projectRoots.Add(NormalizeRoot(workspaceRoot, configuredRoots[i]));
		}

		var artifacts = ScanMetadata(workspaceRoot, cancellationToken);
		var sourceRules = BuildSourceRules(workspaceRoot, artifacts.GitIgnoreFiles);

		for (var i = 0; i < artifacts.ManifestRelativePaths.Count; i++)
		{
			var relativePath = artifacts.ManifestRelativePaths[i];
			if (IsNonSourcePathExcluded(relativePath, sourceRules))
			{
				continue;
			}
			projectRoots.Add(GetProjectRoot(relativePath));
		}

		for (var i = 0; i < artifacts.SolutionRelativePaths.Count; i++)
		{
			var relativePath = artifacts.SolutionRelativePaths[i];
			if (IsNonSourcePathExcluded(relativePath, sourceRules))
			{
				continue;
			}
			AddSolutionProjectRoots(workspaceRoot, relativePath, sourceRules, projectRoots);
		}

		var uniqueRoots = DeduplicateAndSort(projectRoots);
		var projects = new DiscoveredProject[uniqueRoots.Length];
		for (var i = 0; i < uniqueRoots.Length; i++)
		{
			projects[i] = new DiscoveredProject(CreateProjectId(uniqueRoots[i]), uniqueRoots[i]);
		}

		var sourceCount = await StreamSourcesAsync(
			workspaceRoot,
			string.Empty,
			uniqueRoots,
			sourceRules,
			emit,
			cancellationToken).ConfigureAwait(false);

		return (projects, sourceCount);
	}

	private static ScanArtifacts ScanMetadata(string workspaceRoot, CancellationToken cancellationToken)
	{
		var gitIgnores = new List<(string Root, string FullPath)>();
		var manifests = new List<string>();
		var solutions = new List<string>();

		var enumerable = new FileSystemEnumerable<(string FullPath, string RelativePath, string FileName)>(
			workspaceRoot,
			(ref FileSystemEntry entry) =>
			{
				var fullPath = entry.ToFullPath();
				var relativePath = MakeRelativeSlashPath(workspaceRoot, fullPath);
				return (fullPath, relativePath, entry.FileName.ToString());
			},
			new EnumerationOptions
			{
				RecurseSubdirectories = true,
				IgnoreInaccessible = false,
				AttributesToSkip = FileAttributes.ReparsePoint,
			})
		{
			ShouldRecursePredicate = (ref FileSystemEntry entry) => !IsInternalDirectoryName(entry.FileName),
			ShouldIncludePredicate = (ref FileSystemEntry entry) =>
			{
				if (entry.IsDirectory)
				{
					return false;
				}
				var name = entry.FileName;
				return name.Equals(".gitignore", StringComparison.Ordinal) ||
					IsProjectManifest(name) ||
					HasExtensionIgnoreCase(name, ".sln");
			},
		};

		foreach (var item in enumerable)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (string.Equals(item.FileName, ".gitignore", StringComparison.Ordinal))
			{
				var dir = GetDirectorySlashPath(item.RelativePath);
				gitIgnores.Add((dir, item.FullPath));
			}
			else if (IsProjectManifest(item.FileName))
			{
				manifests.Add(item.RelativePath);
			}
			else if (HasExtensionIgnoreCase(item.FileName, ".sln"))
			{
				solutions.Add(item.RelativePath);
			}
		}

		return new ScanArtifacts(gitIgnores, manifests, solutions);
	}

	private static SourceRules BuildSourceRules(
		string workspaceRoot,
		List<(string Root, string FullPath)> gitIgnoreFiles)
	{
		gitIgnoreFiles.Sort((left, right) => string.CompareOrdinal(left.Root, right.Root));
		var rules = new GitIgnoreRule[gitIgnoreFiles.Count];
		for (var i = 0; i < gitIgnoreFiles.Count; i++)
		{
			var patterns = GitIgnoreRuleSet.ParseFile(gitIgnoreFiles[i].FullPath);
			rules[i] = new GitIgnoreRule(gitIgnoreFiles[i].Root, patterns);
		}

		var selection = SourceSelectionReader.Read(workspaceRoot);
		return new SourceRules(selection.Include, selection.Exclude, new GitIgnoreRuleSet(rules));
	}

	private static async ValueTask<int> StreamSourcesAsync(
		string currentDirectory,
		string relativeDirectory,
		string[] projectRoots,
		SourceRules sourceRules,
		Func<DiscoveredSource, CancellationToken, ValueTask> emit,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();

		var entries = ListDirectorySorted(currentDirectory);
		var count = 0;

		for (var i = 0; i < entries.Count; i++)
		{
			cancellationToken.ThrowIfCancellationRequested();
			var entry = entries[i];
			var relativePath = relativeDirectory.Length == 0
				? entry.Name
				: string.Concat(relativeDirectory, "/", entry.Name);

			if (entry.IsDirectory)
			{
				if (IsInternalDirectoryName(entry.Name) || sourceRules.GitIgnores.IsDirectoryIgnored(relativePath))
				{
					continue;
				}
				var childDir = Path.Combine(currentDirectory, entry.Name);
				count += await StreamSourcesAsync(
					childDir,
					relativePath,
					projectRoots,
					sourceRules,
					emit,
					cancellationToken).ConfigureAwait(false);
				continue;
			}

			if (!IsSupportedSource(relativePath) || IsSourceExcluded(relativePath, sourceRules))
			{
				continue;
			}

			var ownerRoot = FindMostSpecificRoot(relativePath, projectRoots);
			if (ownerRoot is null)
			{
				continue;
			}

			await emit(new DiscoveredSource(relativePath, CreateProjectId(ownerRoot)), cancellationToken).ConfigureAwait(false);
			count++;
		}

		return count;
	}

	private static List<DirectoryItem> ListDirectorySorted(string directory)
	{
		var items = new List<DirectoryItem>();
		var enumerable = new FileSystemEnumerable<DirectoryItem>(
			directory,
			(ref FileSystemEntry entry) => new DirectoryItem(entry.FileName.ToString(), entry.IsDirectory),
			new EnumerationOptions
			{
				RecurseSubdirectories = false,
				IgnoreInaccessible = false,
				AttributesToSkip = FileAttributes.ReparsePoint,
			});

		foreach (var item in enumerable)
		{
			items.Add(item);
		}

		items.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
		return items;
	}

	private static bool IsNonSourcePathExcluded(string relativePath, SourceRules rules) =>
		HasInternalDirectoryComponent(relativePath) || rules.GitIgnores.IsIgnored(relativePath);

	private static bool IsSourceExcluded(string sourcePath, SourceRules rules)
	{
		if (HasInternalDirectoryComponent(sourcePath))
		{
			return true;
		}
		if (rules.GitIgnores.IsIgnored(sourcePath))
		{
			return true;
		}
		if (IsCSharpBuildOrGenerated(sourcePath))
		{
			return true;
		}
		if (rules.Include is not null && !MatchesAny(sourcePath, rules.Include))
		{
			return true;
		}
		if (rules.Exclude is not null && MatchesAny(sourcePath, rules.Exclude))
		{
			return true;
		}
		return false;
	}

	private static bool MatchesAny(string sourcePath, IReadOnlyList<string> patterns)
	{
		for (var i = 0; i < patterns.Count; i++)
		{
			if (GlobMatcher.IsMatch(patterns[i], sourcePath))
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsInternalDirectoryName(ReadOnlySpan<char> name) =>
		name.Equals(SourceSelectionReader.ShipyardDirectory, StringComparison.Ordinal) ||
		name.Equals(SourceSelectionReader.LegacyShipyardDirectory, StringComparison.Ordinal) ||
		name.Equals(".git", StringComparison.Ordinal) ||
		name.Equals("node_modules", StringComparison.Ordinal);

	private static bool HasInternalDirectoryComponent(string sourcePath)
	{
		var remaining = sourcePath.AsSpan();
		while (!remaining.IsEmpty)
		{
			var slash = remaining.IndexOf('/');
			ReadOnlySpan<char> component;
			if (slash < 0)
			{
				component = remaining;
				remaining = default;
			}
			else
			{
				component = remaining[..slash];
				remaining = remaining[(slash + 1)..];
			}

			if (IsInternalDirectoryName(component))
			{
				return true;
			}
		}
		return false;
	}

	private static bool IsProjectManifest(ReadOnlySpan<char> fileName) =>
		fileName.Equals("go.mod", StringComparison.Ordinal) ||
		fileName.Equals("package.json", StringComparison.Ordinal) ||
		fileName.Equals("tsconfig.json", StringComparison.Ordinal) ||
		fileName.Equals("jsconfig.json", StringComparison.Ordinal) ||
		HasExtensionIgnoreCase(fileName, ".csproj");

	private static bool IsSupportedSource(string path)
	{
		var ext = Path.GetExtension(path.AsSpan());
		return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".go", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".js", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".jsx", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".mjs", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".cjs", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".ts", StringComparison.OrdinalIgnoreCase) ||
			ext.Equals(".tsx", StringComparison.OrdinalIgnoreCase);
	}

	private static bool IsCSharpBuildOrGenerated(string sourcePath)
	{
		if (!HasExtensionIgnoreCase(sourcePath, ".cs"))
		{
			return false;
		}

		var span = sourcePath.AsSpan();
		var lastSlash = span.LastIndexOf('/');
		var dirSpan = lastSlash >= 0 ? span[..lastSlash] : default;
		while (!dirSpan.IsEmpty)
		{
			var slash = dirSpan.IndexOf('/');
			ReadOnlySpan<char> segment;
			if (slash < 0)
			{
				segment = dirSpan;
				dirSpan = default;
			}
			else
			{
				segment = dirSpan[..slash];
				dirSpan = dirSpan[(slash + 1)..];
			}

			if (segment.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
				segment.Equals("obj", StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		var fileName = lastSlash >= 0 ? span[(lastSlash + 1)..] : span;
		return fileName.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
			fileName.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase) ||
			fileName.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase) ||
			fileName.EndsWith(".designer.cs", StringComparison.OrdinalIgnoreCase) ||
			fileName.StartsWith("temporarygeneratedfile_", StringComparison.OrdinalIgnoreCase);
	}

	private static void AddSolutionProjectRoots(
		string workspaceRoot,
		string solutionRelativePath,
		SourceRules sourceRules,
		List<string> projectRoots)
	{
		var fullSolutionPath = Path.Combine(workspaceRoot, solutionRelativePath.Replace('/', Path.DirectorySeparatorChar));
		string contents;
		try
		{
			contents = File.ReadAllText(fullSolutionPath);
		}
		catch (IOException)
		{
			return;
		}

		var solutionDir = GetDirectorySlashPath(solutionRelativePath);
		var matches = SolutionProjectPattern().Matches(contents);
		for (var i = 0; i < matches.Count; i++)
		{
			var rawProjectPath = matches[i].Groups[1].Value.Replace('\\', '/');
			var combined = string.Equals(solutionDir, ".", StringComparison.Ordinal)
				? rawProjectPath
				: string.Concat(solutionDir, "/", rawProjectPath);
			var normalized = NormalizeRelativeSlashPath(combined);
			if (normalized is null || !HasExtensionIgnoreCase(normalized, ".csproj"))
			{
				continue;
			}
			if (IsNonSourcePathExcluded(normalized, sourceRules))
			{
				continue;
			}
			var fullProjectPath = Path.Combine(workspaceRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
			if (!File.Exists(fullProjectPath))
			{
				continue;
			}
			projectRoots.Add(GetProjectRoot(normalized));
		}
	}

	private static string NormalizeRoot(string workspaceRoot, string configuredRoot)
	{
		var candidate = Path.IsPathRooted(configuredRoot)
			? configuredRoot
			: Path.Combine(workspaceRoot, configuredRoot);
		var fullCandidate = Path.GetFullPath(candidate);
		var relative = Path.GetRelativePath(workspaceRoot, fullCandidate);
		if (string.Equals(relative, "..", StringComparison.Ordinal) ||
			relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
			relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
			Path.IsPathRooted(relative))
		{
			throw new ArgumentException($"configured root \"{configuredRoot}\" is outside workspace", nameof(configuredRoot));
		}

		if (string.Equals(relative, ".", StringComparison.Ordinal))
		{
			return ".";
		}
		return relative.Replace('\\', '/').TrimEnd('/');
	}

	private static string? NormalizeRelativeSlashPath(string slashPath)
	{
		var segments = new List<string>();
		foreach (var part in slashPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
		{
			if (string.Equals(part, ".", StringComparison.Ordinal))
			{
				continue;
			}
			if (string.Equals(part, "..", StringComparison.Ordinal))
			{
				if (segments.Count == 0)
				{
					return null;
				}
				segments.RemoveAt(segments.Count - 1);
				continue;
			}
			segments.Add(part);
		}
		return segments.Count == 0 ? "." : string.Join('/', segments);
	}

	private static string[] DeduplicateAndSort(List<string> values)
	{
		if (values.Count == 0)
		{
			return [];
		}
		values.Sort(StringComparer.Ordinal);
		var unique = new List<string>(values.Count) { values[0] };
		for (var i = 1; i < values.Count; i++)
		{
			if (!string.Equals(values[i], unique[^1], StringComparison.Ordinal))
			{
				unique.Add(values[i]);
			}
		}
		return [.. unique];
	}

	private static string? FindMostSpecificRoot(string sourcePath, string[] roots)
	{
		string? bestRoot = null;
		for (var i = 0; i < roots.Length; i++)
		{
			var root = roots[i];
			var matches = string.Equals(root, ".", StringComparison.Ordinal) ||
				string.Equals(sourcePath, root, StringComparison.Ordinal) ||
				(sourcePath.Length > root.Length &&
					sourcePath.StartsWith(root, StringComparison.Ordinal) &&
					sourcePath[root.Length] == '/');
			if (!matches)
			{
				continue;
			}

			if (bestRoot is null ||
				(string.Equals(bestRoot, ".", StringComparison.Ordinal) && !string.Equals(root, ".", StringComparison.Ordinal)) ||
				root.Length > bestRoot.Length)
			{
				bestRoot = root;
			}
		}
		return bestRoot;
	}

	private static string MakeRelativeSlashPath(string root, string fullPath) =>
		Path.GetRelativePath(root, fullPath).Replace('\\', '/');

	private static string GetDirectorySlashPath(string relativeSlashPath)
	{
		var lastSlash = relativeSlashPath.LastIndexOf('/');
		return lastSlash < 0 ? "." : relativeSlashPath[..lastSlash];
	}

	private static string GetProjectRoot(string manifestRelativePath) =>
		GetDirectorySlashPath(manifestRelativePath);

	private static string CreateProjectId(string root) => "project:" + root;

	private static bool HasExtensionIgnoreCase(ReadOnlySpan<char> path, ReadOnlySpan<char> extension) =>
		path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);
}
