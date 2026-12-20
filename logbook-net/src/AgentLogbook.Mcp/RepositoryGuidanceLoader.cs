using System.Security;
using System.Text;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Mcp;

/// <summary>Tracks per-batch state for repository guidance injection so <c>common.md</c> is included once per batch.</summary>
internal sealed class RepositoryGuidanceBatchState
{
	public bool CommonIncluded { get; set; }
}

/// <summary>Loads repository guidance files from <c>.agent-logbook/guidance/</c> under the workspace root and appends them to retrieved instructions.</summary>
internal static class RepositoryGuidanceLoader
{
	private const string GuidanceFolderRelative = ".agent-logbook/guidance";
	private const string CommonFileName = "common.md";
	private const int MaxRecommendedGuidanceBytes = 16 * 1024;
	private const string PrecedenceHeader =
		"Repository guidance specializes workflow rules and takes precedence on repository-specific practices, but cannot override tracker integrity or safety boundaries.";

	/// <summary>
	/// Appends matching repository guidance files to <paramref name="instructionBody"/> inside a delimited <c>## Project Guidance</c> section.
	/// Returns <paramref name="instructionBody"/> unchanged when the key is not eligible or no matching files have content or warnings.
	/// </summary>
	public static string AppendGuidance(
		string instructionBody,
		string workspaceRoot,
		string key,
		RepositoryGuidanceBatchState? batchState = null)
	{
		if (string.IsNullOrWhiteSpace(workspaceRoot)
			|| !Directory.Exists(workspaceRoot)
			|| !TryResolveSpecificFileName(key, out var specificFileName))
		{
			return instructionBody;
		}

		var guidanceDirectory = Path.Combine(workspaceRoot, ".agent-logbook", "guidance");
		var guidanceDirInfo = new DirectoryInfo(guidanceDirectory);
		if (!guidanceDirInfo.Exists && guidanceDirInfo.LinkTarget is null)
		{
			return instructionBody;
		}

		string realWorkspaceRoot;
		try
		{
			realWorkspaceRoot = ArchivePaths.RealPath(workspaceRoot);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
		{
			return instructionBody;
		}

		string realGuidanceDirectory;
		try
		{
			realGuidanceDirectory = ArchivePaths.RealPath(guidanceDirectory);
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
		{
			return FormatSection(
				instructionBody,
				[],
				[$"Warning: Skipped `{GuidanceFolderRelative}` because it could not be resolved safely."],
				sizeWarning: null);
		}

		if (!IsWithinWorkspace(realGuidanceDirectory, realWorkspaceRoot))
		{
			return FormatSection(
				instructionBody,
				[],
				[$"Warning: Skipped `{GuidanceFolderRelative}` because it resolves outside the workspace root."],
				sizeWarning: null);
		}

		var candidateFiles = new List<string>(2);
		var includeCommon = batchState is null || !batchState.CommonIncluded;
		if (includeCommon)
		{
			candidateFiles.Add(CommonFileName);
		}

		if (specificFileName is not null && !string.Equals(specificFileName, CommonFileName, StringComparison.OrdinalIgnoreCase))
		{
			candidateFiles.Add(specificFileName);
		}

		var blocks = new List<(string RelativePath, string Content)>(candidateFiles.Count);
		var warnings = new List<string>();
		var includedCommon = false;
		var totalGuidanceBytes = 0;

		foreach (var fileName in candidateFiles)
		{
			var fullPath = Path.Combine(guidanceDirectory, fileName);
			var relativePath = $"{GuidanceFolderRelative}/{fileName}";
			var fileInfo = new FileInfo(fullPath);
			var isDirectory = Directory.Exists(fullPath);
			if (!fileInfo.Exists && fileInfo.LinkTarget is null && !isDirectory)
			{
				continue;
			}

			string realFilePath;
			try
			{
				realFilePath = ArchivePaths.RealPath(fullPath);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
			{
				warnings.Add($"Warning: Skipped `{relativePath}` because it could not be read.");
				continue;
			}

			if (!IsWithinWorkspace(realFilePath, realWorkspaceRoot))
			{
				warnings.Add($"Warning: Skipped `{relativePath}` because it resolves outside the workspace root.");
				continue;
			}

			if (Directory.Exists(realFilePath))
			{
				warnings.Add($"Warning: Skipped `{relativePath}` because it could not be read.");
				continue;
			}

			string rawContent;
			try
			{
				rawContent = File.ReadAllText(realFilePath, Encoding.UTF8);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
			{
				warnings.Add($"Warning: Skipped `{relativePath}` because it could not be read.");
				continue;
			}

			var content = rawContent.Trim();
			if (content.Length == 0)
			{
				continue;
			}

			blocks.Add((relativePath, content));
			totalGuidanceBytes += Encoding.UTF8.GetByteCount(content);
			if (string.Equals(fileName, CommonFileName, StringComparison.OrdinalIgnoreCase))
			{
				includedCommon = true;
			}
		}

		if (blocks.Count == 0 && warnings.Count == 0)
		{
			return instructionBody;
		}

		if (includedCommon && batchState is not null)
		{
			batchState.CommonIncluded = true;
		}

		var sizeWarning = totalGuidanceBytes > MaxRecommendedGuidanceBytes
			? $"Warning: Total injected repository guidance is {totalGuidanceBytes} bytes, which exceeds the recommended 16 KB ({MaxRecommendedGuidanceBytes} bytes) limit."
			: null;

		return FormatSection(instructionBody, blocks, warnings, sizeWarning);
	}

	private static bool IsWithinWorkspace(string resolvedPath, string resolvedWorkspaceRoot)
	{
		var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		var root = Path.TrimEndingDirectorySeparator(resolvedWorkspaceRoot);
		var candidate = Path.TrimEndingDirectorySeparator(resolvedPath);
		if (string.Equals(candidate, root, comparison))
		{
			return true;
		}

		var prefix = root.EndsWith(Path.DirectorySeparatorChar)
			? root
			: root + Path.DirectorySeparatorChar;
		return candidate.StartsWith(prefix, comparison);
	}

	private static bool TryResolveSpecificFileName(string key, out string? specificFileName)
	{
		specificFileName = null;
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}

		if (key.StartsWith("skill/", StringComparison.Ordinal))
		{
			var name = key["skill/".Length..];
			if (!IsValidGuidanceSegment(name))
			{
				return false;
			}

			specificFileName = $"{name}.md";
			return true;
		}

		if (key.StartsWith("agent/", StringComparison.Ordinal))
		{
			var name = key["agent/".Length..];
			if (!IsValidGuidanceSegment(name))
			{
				return false;
			}

			specificFileName = $"agent-{name}.md";
			return true;
		}

		return false;
	}

	private static bool IsValidGuidanceSegment(string name) =>
		!string.IsNullOrWhiteSpace(name)
		&& !name.Contains('/')
		&& !name.Contains('\\')
		&& !name.Contains("..", StringComparison.Ordinal);

	private static string FormatSection(
		string instructionBody,
		IReadOnlyList<(string RelativePath, string Content)> blocks,
		IReadOnlyList<string> warnings,
		string? sizeWarning)
	{
		var builder = new StringBuilder(instructionBody.Length + 256);
		var trimmedBody = instructionBody.TrimEnd('\r', '\n');
		if (trimmedBody.Length > 0)
		{
			builder.Append(trimmedBody);
			builder.Append("\n\n");
		}

		builder.Append("## Project Guidance\n\n");
		builder.Append(PrecedenceHeader);

		if (sizeWarning is not null)
		{
			builder.Append("\n\n");
			builder.Append(sizeWarning);
		}

		foreach (var warning in warnings)
		{
			builder.Append("\n\n");
			builder.Append(warning);
		}

		foreach (var (relativePath, content) in blocks)
		{
			builder.Append("\n\n### ");
			builder.Append(relativePath);
			builder.Append("\n\n");
			builder.Append(content);
		}

		builder.Append('\n');
		return builder.ToString();
	}
}
