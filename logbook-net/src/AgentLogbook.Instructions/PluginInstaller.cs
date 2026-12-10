using System.Text;

namespace AgentLogbook.Instructions;

/// <summary>The result of an install. <see cref="Changed"/> is false when the folder already held exactly the generated files.</summary>
public sealed record PluginInstallResult(string Folder, string Version, bool Changed, int Written, int Removed);

/// <summary>
/// Writes a <see cref="PluginPackage"/> to a folder. A second run with the same package changes nothing: a file with equal
/// content is not written again. Files of an older plugin version that the package no longer has are removed, but only in a folder
/// that is empty or that already holds this plugin, so a wrong folder path never deletes foreign files.
/// </summary>
public static class PluginInstaller
{
	// Links are neither read nor deleted, so a link below the folder never reaches files outside it.
	private static readonly EnumerationOptions Unlinked = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

	private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

	/// <exception cref="InstructionException">The folder holds files that are not of this plugin.</exception>
	public static PluginInstallResult Install(PluginPackage package, string folder)
	{
		ArgumentNullException.ThrowIfNull(package);
		ArgumentException.ThrowIfNullOrEmpty(folder);

		var root = Path.GetFullPath(folder);
		if (Directory.Exists(root) && new DirectoryInfo(root).LinkTarget is not null)
		{
			throw new InstructionException($"The folder '{root}' is a link. Choose a real folder.");
		}

		var existing = Directory.Exists(root)
			? Directory.EnumerateFiles(root, "*", Unlinked).Select(path => Relative(root, path)).ToList()
			: [];
		if (existing.Count > 0 && !IsThisPlugin(Path.Combine(root, "plugin.json")))
		{
			throw new InstructionException($"The folder '{root}' is not empty and holds no {PluginPackage.PluginName} plugin. Choose an empty folder.");
		}

		var wanted = package.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
		var written = 0;
		// plugin.json is written first, so an interrupted first install is still recognized as this plugin.
		foreach (var file in package.Files.OrderBy(file => file.Path == "plugin.json" ? 0 : 1))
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
		foreach (var stale in existing.Where(path => !wanted.Contains(path)))
		{
			File.Delete(Path.Combine(root, stale));
			removed++;
		}

		RemoveEmptyFolders(root);
		return new PluginInstallResult(root, package.Version, written + removed > 0, written, removed);
	}

	private static bool IsThisPlugin(string manifestPath)
	{
		try
		{
			using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifestPath));
			return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
				&& document.RootElement.TryGetProperty("name", out var name)
				&& name.ValueKind == System.Text.Json.JsonValueKind.String
				&& name.GetString() == PluginPackage.PluginName;
		}
		catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException)
		{
			return false;
		}
	}

	private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

	private static void RemoveEmptyFolders(string root)
	{
		foreach (var folder in Directory.EnumerateDirectories(root, "*", Unlinked).OrderByDescending(path => path.Length))
		{
			if (!Directory.EnumerateFileSystemEntries(folder).Any())
			{
				Directory.Delete(folder);
			}
		}
	}
}
