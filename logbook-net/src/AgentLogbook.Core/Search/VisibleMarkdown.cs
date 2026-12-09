using System.Globalization;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Entities;
using Markdig;
using Markdig.Extensions.EmphasisExtras;

namespace AgentLogbook.Core.Search;

/// <summary>
/// The text that a reader sees in a Markdown body: the body is rendered to HTML, the tags become spaces, the common entities are decoded,
/// and the white space is collapsed. Search matches and shows this text, not the Markdown source.
/// </summary>
public static partial class VisibleMarkdown
{
	private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseEmphasisExtras(EmphasisExtraOptions.Strikethrough).UseTaskLists().UseAutoLinks().Build();

	public static string ToText(string markdown)
	{
		ArgumentNullException.ThrowIfNull(markdown);
		var html = Markdown.ToHtml(markdown, Pipeline);
		var withoutTags = TagPattern().Replace(html, " ");
		var decoded = EntityPattern().Replace(withoutTags, Decode);
		return JavaScriptWhiteSpace.Trim(WhiteSpacePattern().Replace(decoded, " "));
	}

	private static string Decode(Match match)
	{
		var entity = match.Groups[1].Value;
		switch (entity.ToLowerInvariant())
		{
			case "amp": return "&";
			case "gt": return ">";
			case "lt": return "<";
			case "quot": return "\"";
			case "#39": return "'";
		}

		var isHex = entity.StartsWith("#x", StringComparison.OrdinalIgnoreCase);
		var digits = entity[(isHex ? 2 : 1)..];
		return int.TryParse(digits, isHex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out var codePoint) && codePoint is >= 0 and <= 0x10FFFF
			? char.ConvertFromUtf32(codePoint is >= 0xD800 and <= 0xDFFF ? 0xFFFD : codePoint)
			: match.Value;
	}

	[GeneratedRegex("<[^>]*>")]
	private static partial Regex TagPattern();

	[GeneratedRegex("&(#x[0-9a-f]+|#\\d+|amp|gt|lt|quot|#39);", RegexOptions.IgnoreCase)]
	private static partial Regex EntityPattern();

	// The JavaScript \s: white space and line terminators.
	[GeneratedRegex("[\\t\\n\\v\\f\\r \\u00a0\\u1680\\u2000-\\u200a\\u2028\\u2029\\u202f\\u205f\\u3000\\ufeff]+")]
	private static partial Regex WhiteSpacePattern();
}
