using System.Security.Cryptography;
using System.Text;

namespace AgentLogbook.Core.Output;

/// <summary>What a result file holds, so a reader can decide whether to open it.</summary>
public sealed record ResultFileInfo(string Path, long Bytes, int Lines, string Format);

/// <summary>
/// Writes a large result to <c>.agent-logbook/out/</c> in the workspace. The CLI and the MCP tools return the path instead of the text,
/// so a large result does not fill the chat. Text below <see cref="InlineThresholdBytes"/> stays inline.
/// </summary>
public static class ResultFile
{
	public const int InlineThresholdBytes = 2048;

	private const int MaxSubjectLength = 48;

	/// <summary>Files older than this are removed when a new file is written.</summary>
	public static readonly TimeSpan Retention = TimeSpan.FromHours(24);

	public static string OutFolder(string workspaceRoot) => Path.Combine(workspaceRoot, ".agent-logbook", "out");

	/// <summary>
	/// Returns null when <paramref name="text"/> is small enough to return inline, or when the file cannot be written (a read-only workspace):
	/// the caller then returns the text inline, so a result is never lost. Otherwise it writes the text and returns the file.
	/// The file is named <c>command-subject-hash.format</c>: the subject is the reference or key that the result is about (it can be null), and the hash is of the text.
	/// The same command, subject and text always give the same path.
	/// </summary>
	public static ResultFileInfo? WriteIfLarge(string workspaceRoot, string command, string text, string format, string? subject = null)
	{
		return Encoding.UTF8.GetByteCount(text) <= InlineThresholdBytes ? null : Write(workspaceRoot, command, text, format, subject);
	}

	/// <summary>
	/// Writes the text to a result file whatever its size. Returns null only when the file cannot be written (a read-only workspace).
	/// The naming rule is the same as for <see cref="WriteIfLarge"/>.
	/// </summary>
	public static ResultFileInfo? Write(string workspaceRoot, string command, string text, string format, string? subject = null)
	{
		var bytes = Encoding.UTF8.GetByteCount(text);
		try
		{
			var folder = OutFolder(workspaceRoot);
			Directory.CreateDirectory(folder);
			// The folder ignores itself, so a result file never shows up in the Git status of the workspace.
			var ignoreFile = Path.Combine(folder, ".gitignore");
			if (!File.Exists(ignoreFile))
			{
				File.WriteAllText(ignoreFile, "*\n");
			}

			RemoveStale(folder);

			var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12].ToLowerInvariant();
			var name = string.IsNullOrWhiteSpace(subject) ? Sanitize(command) : $"{Sanitize(command)}-{Sanitize(subject, MaxSubjectLength)}";
			var path = Path.Combine(folder, $"{name}-{hash}.{Sanitize(format)}");
			// A reader never sees a half-written file: the text goes to a temporary file, which then replaces the target.
			var temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
			try
			{
				File.WriteAllText(temporary, text, new UTF8Encoding(false));
				File.Move(temporary, path, overwrite: true);
			}
			catch
			{
				File.Delete(temporary);
				throw;
			}

			return new ResultFileInfo(path, bytes, CountLines(text), format);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private static void RemoveStale(string folder)
	{
		var limit = DateTime.UtcNow - Retention;
		foreach (var file in Directory.EnumerateFiles(folder).Where(file => !Path.GetFileName(file).StartsWith('.')))
		{
			try
			{
				if (File.GetLastWriteTimeUtc(file) < limit)
				{
					File.Delete(file);
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Another process uses the file. The next write removes it.
			}
		}
	}

	private static string Sanitize(string value, int maxLength = 64)
	{
		var clean = new string([.. value.Take(maxLength).Select(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' ? character : '-')]);
		return clean.Trim('-').Length == 0 ? "result" : clean.Trim('-');
	}

	private static int CountLines(string text) => text.Count(character => character == '\n') + (text.EndsWith('\n') ? 0 : 1);
}
