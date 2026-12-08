using System.Reflection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>
/// The two UI resources of the MCP server: the Plan preview page and the issue preview page. Each page is the page that the TypeScript server
/// sends, with the bundled script of the page inside it. The script is a copy of the TypeScript build (bun logbook-net/tools/export-ui-resources.ts).
/// </summary>
internal static class UiResources
{
	public const string PlanPreviewUri = "ui://agent-issues/plan-preview.html";

	public const string IssuePreviewUri = "ui://agent-issues/issue-preview.html";

	public const string MimeType = "text/html;profile=mcp-app";

	/// <summary>The page of a resource: the element of the page and its bundled script.</summary>
	public static string Page(string element, string bundle) =>
		$"<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"></head><body><{element}></{element}><script type=\"module\">{ReadBundle(bundle)}</script></body></html>";

	public static IEnumerable<McpServerResource> Create() =>
	[
		Resource("Plan Preview", PlanPreviewUri, "plan-preview-app", "plan-preview.js"),
		Resource("Issue Preview", IssuePreviewUri, "issue-preview-app", "issue-preview.js"),
	];

	private static McpServerResource Resource(string name, string uri, string element, string bundle) =>
		McpServerResource.Create(
			() => new TextResourceContents { Uri = uri, MimeType = MimeType, Text = Page(element, bundle) },
			new McpServerResourceCreateOptions { UriTemplate = uri, Name = name, MimeType = MimeType });

	private static string ReadBundle(string bundle)
	{
		using var stream = typeof(UiResources).Assembly.GetManifestResourceStream($"AgentLogbook.Mcp.UiResources.{bundle}")
			?? throw new InvalidOperationException($"The embedded UI bundle {bundle} is missing.");
		using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
		return reader.ReadToEnd();
	}
}
