using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The issueBreakdown read of <c>resource_show</c>: a draft by ID (action show) or the active draft of a target (action latest), without its issue list.</summary>
internal sealed partial class AgentLogbookTools
{
	private const string IssueBreakdownShowFallback = "Resource metadata read failed.";
	private const string IssueBreakdownShowOversized = "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or use the complete CLI detail read.";

	private async Task<CallToolResult> ReadIssueBreakdownAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		try
		{
			var isShow = request.Action == "show";
			var isLatest = request.Action == "latest";
			if (!isShow && !isLatest
				|| isShow && (string.IsNullOrEmpty(request.DraftId) || request.TargetId is not null)
				|| isLatest && (string.IsNullOrEmpty(request.TargetId) || request.DraftId is not null)
				|| request.Reference is not null || request.EntryId is not null || request.ScopeRef is not null || request.Term is not null
				|| request.View is not null || request.Revision is not null || request.Offset is not null || request.DocumentHash is not null)
			{
				throw new ToolInputException("Invalid resource_show input: an issueBreakdown needs action show with draftId, or action latest with targetId, and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var draft = isShow
				? await store.GetIssueBreakdownDraftAsync(request.DraftId!, cancellationToken)
				: await store.GetLatestIssueBreakdownDraftAsync((await store.GetEntityDetailsAsync(request.TargetId!, cancellationToken)).Entity.Id, cancellationToken);
			var summary = (JsonObject)JsonSerializer.SerializeToNode(draft, Json)!;
			summary.Remove("issues");
			return Result(new JsonObject
			{
				["draft"] = summary,
				["reads"] = new JsonObject
				{
					["details"] = new JsonObject { ["command"] = "agent-logbook", ["arguments"] = new JsonArray("issue-breakdown", "show", draft.Id, "--json") },
				},
			});
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, IssueBreakdownShowFallback, IssueBreakdownShowOversized);
		}
	}
}
