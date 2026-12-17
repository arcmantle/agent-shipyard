using System.Text;
using System.Text.RegularExpressions;

namespace AgentLogbook.Core.Synchronize;

/// <summary>
/// The shared Markdown file of one plan: every plan entry of the plan, one after the other.
/// </summary>
/// <remarks>
/// Layout: for each entry, a delimiter line <c>&lt;!-- logbook-plan-entry REFERENCE --&gt;</c>, then the entry text, then one extra line feed that is not
/// part of the text (so a text with no final line feed, and an empty text, keep their exact form).
/// Escaping rule: a text line that is zero or more backslashes followed by the delimiter prefix <c>&lt;!-- logbook-plan-entry</c> gets one more backslash
/// at its start. On read, a line with one or more backslashes followed by the prefix loses one backslash. A line that starts with the prefix itself
/// is a delimiter and must have the exact form of a delimiter line. Lines end at a line feed only: a carriage return is part of the line.
/// Every text has exactly one encoded form, and the decode gives the text back, so the round trip is exact.
/// </remarks>
internal static partial class PlanEntryFile
{
	internal const string Prefix = "<!-- logbook-plan-entry";

	[GeneratedRegex(@"^<!-- logbook-plan-entry (\S+) -->\r?$")]
	private static partial Regex DelimiterPattern();

	/// <summary>The content of a shared file for the entries, in the given order.</summary>
	/// <exception cref="ArchiveException">A reference is empty or holds white space.</exception>
	public static string Encode(IEnumerable<(string Reference, string Text)> entries)
	{
		var builder = new StringBuilder();
		foreach (var (reference, text) in entries)
		{
			if (reference.Length == 0 || reference.Any(char.IsWhiteSpace))
			{
				throw new ArchiveException("A plan entry reference must not be empty or hold white space.");
			}

			builder.Append(Prefix).Append(' ').Append(reference).Append(" -->\n");
			AppendEscaped(builder, text);
			builder.Append('\n');
		}

		return builder.ToString();
	}

	private static void AppendEscaped(StringBuilder builder, string text)
	{
		if (!text.Contains(Prefix, StringComparison.Ordinal))
		{
			builder.Append(text);
			return;
		}

		var start = 0;
		while (start <= text.Length)
		{
			var end = text.IndexOf('\n', start);
			var lineEnd = end < 0 ? text.Length : end;
			if (StartsWithBackslashesAndPrefix(text, start, lineEnd))
			{
				builder.Append('\\');
			}

			builder.Append(text, start, lineEnd - start);
			if (end < 0)
			{
				break;
			}

			builder.Append('\n');
			start = end + 1;
		}
	}

	private static bool StartsWithBackslashesAndPrefix(string text, int start, int lineEnd)
	{
		var index = start;
		while (index < lineEnd && text[index] == '\\')
		{
			index++;
		}

		return lineEnd - index >= Prefix.Length && string.CompareOrdinal(text, index, Prefix, 0, Prefix.Length) == 0;
	}

	/// <summary>The texts of the entries in a shared file, by reference.</summary>
	/// <param name="file">The archive path of the file, for the messages.</param>
	/// <exception cref="ArchiveException">The file has text before the first delimiter, a delimiter line that is not valid, or the same reference twice.</exception>
	public static Dictionary<string, string> Decode(string file, string content)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		string? reference = null;
		var current = new StringBuilder();
		var lineNumber = 0;

		void Finish()
		{
			if (reference is null)
			{
				if (current.Length > 0)
				{
					throw new ArchiveException($"Invalid plan entry file {file}: text before the first delimiter line.");
				}

				return;
			}

			// The one extra line feed after the text is not part of the text. An editor can drop it at the end of the file.
			if (current.Length > 0 && current[^1] == '\n')
			{
				current.Length--;
			}

			if (!result.TryAdd(reference, current.ToString()))
			{
				throw new ArchiveException($"Invalid plan entry file {file}: the entry {reference} appears twice.");
			}

			current.Clear();
		}

		var start = 0;
		while (start < content.Length)
		{
			lineNumber++;
			var end = content.IndexOf('\n', start);
			var lineEnd = end < 0 ? content.Length : end;
			var next = end < 0 ? content.Length : end + 1;
			var line = content.AsSpan(start, lineEnd - start);
			if (line.StartsWith(Prefix, StringComparison.Ordinal))
			{
				var match = DelimiterPattern().Match(content[start..lineEnd]);
				if (!match.Success)
				{
					throw new ArchiveException($"Invalid plan entry file {file}: line {lineNumber} is not a valid delimiter line.");
				}

				Finish();
				reference = match.Groups[1].Value;
			}
			else if (StartsWithBackslashesAndPrefix(content, start, lineEnd))
			{
				current.Append(content, start + 1, next - start - 1);
			}
			else
			{
				current.Append(content, start, next - start);
			}

			start = next;
		}

		Finish();
		if (result.Count == 0)
		{
			throw new ArchiveException($"Invalid plan entry file {file}: no entry.");
		}

		return result;
	}
}
