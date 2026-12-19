using System.ComponentModel;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	public Task<CallToolResult> AsanaLinkAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to link.")] string initiativeId,
		[NonEmpty, Description("Asana parent task URL or raw numeric task GID.")] string target,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana link failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId) || string.IsNullOrWhiteSpace(target))
				{
					throw new ToolInputException("Invalid asana_link input: initiativeId and target must not be empty.");
				}

				var result = await store.LinkExternalTrackerAsync(
					new LinkExternalTrackerRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
						Target = target.Trim(),
					},
					cancellationToken);
				return McpJson.Object(("link", result.Link), ("verifiedTask", result.VerifiedTask));
			},
			cancellationToken);

	public Task<CallToolResult> AsanaRelinkAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to relink.")] string initiativeId,
		[NonEmpty, Description("New Asana parent task URL or raw numeric task GID.")] string target,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana relink failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId) || string.IsNullOrWhiteSpace(target))
				{
					throw new ToolInputException("Invalid asana_relink input: initiativeId and target must not be empty.");
				}

				var result = await store.RelinkExternalTrackerAsync(
					new RelinkExternalTrackerRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
						Target = target.Trim(),
					},
					cancellationToken);
				return McpJson.Object(("link", result.Link), ("verifiedTask", result.VerifiedTask));
			},
			cancellationToken);

	public Task<CallToolResult> AsanaShowAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to inspect.")] string initiativeId,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana link read failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId))
				{
					throw new ToolInputException("Invalid asana_show input: initiativeId must not be empty.");
				}

				var result = await store.GetExternalTrackerLinkAsync(
					new GetExternalTrackerLinkRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(("linked", result.Linked), ("link", result.Link));
			},
			cancellationToken);

	public Task<CallToolResult> AsanaUnlinkAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to unlink in Logbook without modifying Asana.")] string initiativeId,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana unlink failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId))
				{
					throw new ToolInputException("Invalid asana_unlink input: initiativeId must not be empty.");
				}

				var result = await store.UnlinkExternalTrackerAsync(
					new UnlinkExternalTrackerRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(("unlinked", result.Unlinked), ("initiativeId", result.InitiativeId), ("provider", result.Provider));
			},
			cancellationToken);

	public Task<CallToolResult> AsanaPreviewAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to preview in dry-run mode without writing to Asana.")] string initiativeId,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana Progress summary preview failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId))
				{
					throw new ToolInputException("Invalid asana_preview input: initiativeId must not be empty.");
				}

				var result = await store.PreviewExternalTrackerProgressAsync(
					new PreviewExternalTrackerProgressRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(
					("dryRun", result.DryRun),
					("provider", result.Provider),
					("linked", result.Linked),
					("link", result.Link),
					("summary", result.Summary),
					("htmlNotes", result.HtmlNotes),
					("contentHash", result.ContentHash),
					("lastUpdatedAt", result.LastUpdatedAt));
			},
			cancellationToken);

	public Task<CallToolResult> AsanaPushAsync(
		McpServer server,
		[NonEmpty, Description("Initiative ID or reference to push to its Managed tracker subtask in Asana.")] string initiativeId,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Asana Progress summary push failed.",
			async store =>
			{
				if (string.IsNullOrWhiteSpace(initiativeId))
				{
					throw new ToolInputException("Invalid asana_push input: initiativeId must not be empty.");
				}

				var result = await store.PushExternalTrackerProgressAsync(
					new PushExternalTrackerProgressRequest
					{
						InitiativeId = initiativeId.Trim(),
						Provider = AsanaTaskIdentifier.ProviderName,
					},
					cancellationToken);
				return McpJson.Object(
					("provider", result.Provider),
					("link", result.Link),
					("subtask", result.Subtask),
					("created", result.Created),
					("recreated", result.Recreated),
					("completed", result.Completed),
					("summary", result.Summary),
					("htmlNotes", result.HtmlNotes),
					("contentHash", result.ContentHash),
					("lastUpdatedAt", result.LastUpdatedAt));
			},
			cancellationToken);
}
