using System.Text;

namespace AgentLogbook.Instructions;

/// <summary>What <see cref="PluginRepository.Write"/> did. <see cref="Changed"/> is false when the repository already held exactly the generated files.</summary>
public sealed record PluginRepositoryResult(string Root, string Version, bool Changed, int Written, int Removed);

/// <summary>
/// Writes <see cref="PluginPackage.RepositoryFiles"/> into a git repository and checks that the files there are the generated ones.
/// It touches the marketplace files at the root and the folder <see cref="PluginPackage.RepositoryFolder"/>, and nothing else.
/// </summary>
public static class PluginRepository
{
	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
	private static readonly EnumerationOptions Unlinked = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

	/// <summary>Writes the files that differ and removes the files of the plugin folder that the package no longer has.</summary>
	public static PluginRepositoryResult Write(PluginPackage package, string repositoryRoot)
	{
		ArgumentNullException.ThrowIfNull(package);
		var root = Path.GetFullPath(repositoryRoot);
		var written = 0;
		foreach (var file in package.RepositoryFiles)
		{
			var target = Path.Combine(root, file.Path);
			var bytes = Utf8.GetBytes(file.Content);
			if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
			{
				continue;
			}

			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			var temporary = $"{target}.{Guid.NewGuid():N}.tmp";
			File.WriteAllBytes(temporary, bytes);
			File.Move(temporary, target, overwrite: true);
			written++;
		}

		var removed = 0;
		foreach (var stale in Stale(package, root))
		{
			File.Delete(Path.Combine(root, stale));
			removed++;
		}

		return new PluginRepositoryResult(root, package.Version, written + removed > 0, written, removed);
	}

	/// <summary>The paths, relative to the root, of generated files that are missing or different, and of files in the plugin folder that the package does not have.</summary>
	public static IReadOnlyList<string> Differences(PluginPackage package, string repositoryRoot)
	{
		ArgumentNullException.ThrowIfNull(package);
		var root = Path.GetFullPath(repositoryRoot);
		var differences = new List<string>();
		foreach (var file in package.RepositoryFiles)
		{
			var target = Path.Combine(root, file.Path);
			if (!File.Exists(target) || !File.ReadAllBytes(target).AsSpan().SequenceEqual(Utf8.GetBytes(file.Content)))
			{
				differences.Add(file.Path);
			}
		}

		differences.AddRange(Stale(package, root));
		return differences;
	}

	private static List<string> Stale(PluginPackage package, string root)
	{
		var folder = Path.Combine(root, PluginPackage.RepositoryFolder);
		if (!Directory.Exists(folder))
		{
			return [];
		}

		var wanted = package.RepositoryFiles.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
		return Directory.EnumerateFiles(folder, "*", Unlinked)
			.Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
			.Where(path => !wanted.Contains(path))
			.Order(StringComparer.Ordinal)
			.ToList();
	}
}
