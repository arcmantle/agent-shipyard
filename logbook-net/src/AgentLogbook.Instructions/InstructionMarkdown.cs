using System.Text.RegularExpressions;

namespace AgentLogbook.Instructions;

/// <summary>The backend owns the split of an instruction text into frontmatter and body.</summary>
public static partial class InstructionMarkdown
{
	/// <summary>
	/// Splits at the end of the frontmatter. The frontmatter starts at the first character (a byte order mark is allowed)
	/// with <c>---</c> and ends with a line <c>---</c> or <c>...</c>. It keeps its line breaks. Without frontmatter it is empty.
	/// </summary>
	public static (string Frontmatter, string Body) Split(string markdown)
	{
		var frontmatter = Frontmatter().Match(markdown);
		return frontmatter.Success ? (frontmatter.Value, markdown[frontmatter.Length..]) : (string.Empty, markdown);
	}

	/// <summary>The inverse of <see cref="Split"/>: the two parts joined without change.</summary>
	public static string Join(string frontmatter, string body) => frontmatter + body;

	[GeneratedRegex(@"^(?:﻿)?---\r?\n[\s\S]*?\r?\n(?:---|\.\.\.)(?:\r?\n|\z)")]
	private static partial Regex Frontmatter();
}
