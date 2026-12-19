using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Core.Asana;

/// <summary>Rendered Asana <c>html_notes</c> payload with its projection, deterministic content hash, and UTC timestamp.</summary>
public sealed record RenderedAsanaProgressSummary(
	InitiativeProgressSummary Summary,
	string HtmlNotes,
	string ContentHash,
	string LastUpdatedAt);

/// <summary>
/// Renders an <see cref="InitiativeProgressSummary"/> into valid Asana <c>html_notes</c>
/// (well-formed XML wrapped in <c>&lt;body&gt;...&lt;/body&gt;</c> using only Asana-allowed elements)
/// together with a deterministic SHA-256 content hash.
/// </summary>
public static class AsanaProgressSummaryRenderer
{
	/// <summary>Elements permitted by the Asana task <c>html_notes</c> API.</summary>
	public static IReadOnlySet<string> AllowedHtmlNotesElements { get; } = new HashSet<string>(StringComparer.Ordinal)
	{
		"body",
		"strong",
		"em",
		"u",
		"s",
		"code",
		"ol",
		"ul",
		"li",
		"a",
		"blockquote",
		"pre",
		"h1",
		"h2",
		"hr",
		"img",
		"table",
		"tr",
		"td",
	};

	public static RenderedAsanaProgressSummary Render(InitiativeBundle bundle, DateTimeOffset lastUpdatedAt) =>
		Render(InitiativeProgressSummaryProjector.Project(bundle), lastUpdatedAt);

	public static RenderedAsanaProgressSummary Render(InitiativeProgressSummary summary, DateTimeOffset lastUpdatedAt)
	{
		ArgumentNullException.ThrowIfNull(summary);

		var contentXml = BuildContentXml(summary);
		var contentHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(contentXml)));
		var lastUpdatedText = lastUpdatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
		var htmlNotes = $"<body>{contentXml}<hr/><em>Last updated: {lastUpdatedText}</em></body>";

		return new RenderedAsanaProgressSummary(
			Summary: summary,
			HtmlNotes: htmlNotes,
			ContentHash: contentHash,
			LastUpdatedAt: lastUpdatedText);
	}

	private static string BuildContentXml(InitiativeProgressSummary summary)
	{
		var counts = summary.Counts;
		var builder = new StringBuilder();

		builder.Append("<h1>");
		AppendXmlEscaped(builder, summary.InitiativeTitle);
		builder.Append(" (");
		AppendXmlEscaped(builder, DisplayReference(summary.InitiativeShortReference, summary.InitiativeReference));
		builder.Append(")</h1>\n");

		builder.Append("<strong>Status:</strong> ");
		AppendXmlEscaped(builder, summary.InitiativeStatus);
		builder.Append('\n');

		builder.Append("<strong>Progress:</strong> ");
		builder.Append(counts.Done.ToString(CultureInfo.InvariantCulture));
		builder.Append('/');
		builder.Append(counts.ActiveTotal.ToString(CultureInfo.InvariantCulture));
		builder.Append(" active issues done (");
		builder.Append(counts.Done.ToString(CultureInfo.InvariantCulture));
		builder.Append(" done, ");
		builder.Append(counts.InProgressAndBlocked.ToString(CultureInfo.InvariantCulture));
		builder.Append(" in progress/blocked, ");
		builder.Append(counts.Remaining.ToString(CultureInfo.InvariantCulture));
		builder.Append(" remaining)\n");

		if (counts.Deferred > 0)
		{
			builder.Append("<strong>Deferred:</strong> ");
			builder.Append(counts.Deferred.ToString(CultureInfo.InvariantCulture));
			builder.Append('\n');
		}

		AppendSection(builder, "Done", summary.Done, includeStatus: false);
		AppendSection(builder, "In Progress and Blocked", summary.InProgressAndBlocked, includeStatus: true);
		AppendSection(builder, "Remaining (Todo)", summary.Remaining, includeStatus: false);

		return builder.ToString();
	}

	private static void AppendSection(
		StringBuilder builder,
		string heading,
		IReadOnlyList<ProgressSummaryIssue> issues,
		bool includeStatus)
	{
		builder.Append("<h2>");
		AppendXmlEscaped(builder, heading);
		builder.Append(" (");
		builder.Append(issues.Count.ToString(CultureInfo.InvariantCulture));
		builder.Append(")</h2>");

		if (issues.Count == 0)
		{
			builder.Append("<em>None</em>\n");
			return;
		}

		builder.Append("<ul>");
		foreach (var issue in issues)
		{
			builder.Append("<li><code>");
			AppendXmlEscaped(builder, DisplayReference(issue.ShortReference, issue.Reference));
			builder.Append("</code> ");
			if (includeStatus)
			{
				builder.Append('[');
				AppendXmlEscaped(builder, issue.Status);
				builder.Append("] ");
			}

			AppendXmlEscaped(builder, issue.Title);
			builder.Append("</li>");
		}

		builder.Append("</ul>");
	}

	private static string DisplayReference(string? shortReference, string reference) =>
		!string.IsNullOrWhiteSpace(shortReference) ? shortReference : reference;

	private static void AppendXmlEscaped(StringBuilder builder, string? text)
	{
		if (string.IsNullOrEmpty(text))
		{
			return;
		}

		for (var index = 0; index < text.Length; index++)
		{
			var current = text[index];
			if (char.IsHighSurrogate(current))
			{
				if (index + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[index + 1], current))
				{
					builder.Append(current);
					builder.Append(text[index + 1]);
					index++;
				}

				continue;
			}

			if (char.IsLowSurrogate(current) || !XmlConvert.IsXmlChar(current))
			{
				continue;
			}

			switch (current)
			{
				case '&':
					builder.Append("&amp;");
					break;
				case '<':
					builder.Append("&lt;");
					break;
				case '>':
					builder.Append("&gt;");
					break;
				case '"':
					builder.Append("&quot;");
					break;
				case '\'':
					builder.Append("&apos;");
					break;
				default:
					builder.Append(current);
					break;
			}
		}
	}
}
