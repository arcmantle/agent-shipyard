namespace AgentLogbook.Core.Synchronize;

/// <summary>Path rules of the project archive that need the physical file system.</summary>
public static class ArchivePaths
{
	private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

	/// <summary>The path with every symbolic link resolved, as the operating system names it. Every part of the path must exist.</summary>
	/// <exception cref="FileNotFoundException">A part of the path does not exist.</exception>
	/// <exception cref="IOException">The path has too many symbolic links.</exception>
	public static string RealPath(string path)
	{
		var full = Path.GetFullPath(path);
		var resolved = Path.GetPathRoot(full)!;
		var pending = new Stack<string>(full[resolved.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries).Reverse());
		var links = 0;
		while (pending.Count > 0)
		{
			var candidate = Path.Combine(resolved, pending.Pop());
			FileSystemInfo info = Directory.Exists(candidate) ? new DirectoryInfo(candidate) : new FileInfo(candidate);
			if (info.LinkTarget is null)
			{
				if (!info.Exists)
				{
					throw new FileNotFoundException($"Path not found: {candidate}", candidate);
				}

				resolved = candidate;
				continue;
			}

			if (++links > 40)
			{
				throw new IOException($"Too many symbolic links: {path}");
			}

			var target = Path.GetFullPath(info.LinkTarget, resolved);
			resolved = Path.GetPathRoot(target)!;
			foreach (var piece in target[resolved.Length..].Split(Separators, StringSplitOptions.RemoveEmptyEntries).Reverse())
			{
				pending.Push(piece);
			}
		}

		return resolved;
	}
}
