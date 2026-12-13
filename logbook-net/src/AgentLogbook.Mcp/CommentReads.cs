using AgentLogbook.Core.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>
/// The issue comment variants of <c>resource_list</c>, <c>resource_history</c>, <c>resource_edit</c> and <c>resource_delete</c>.
/// A summary never holds the body of a comment. A comment is an issue-owned record and not an entity.
/// </summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>All comments of an issue, oldest first, without bodies.</summary>
	private async Task<CallToolResult> ListCommentsAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Comment list failed.";
		const string oversized = "Comment list failed. Check the issue.";
		try
		{
			if (string.IsNullOrEmpty(request.IssueId) || request.Kind is not null || request.PlanId is not null || request.View is not null || request.Statuses is not null || request.ParentId is not null || request.Limit is not null)
			{
				throw new ToolInputException("Invalid resource_list input: a comment needs issueId and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var issue = (await store.GetEntityDetailsAsync(request.IssueId, cancellationToken)).Entity;
			var page = await store.ListIssueCommentsAsync(new ListIssueCommentsRequest { IssueId = issue.Id, All = true }, cancellationToken);
			var summaries = page.Comments.Select(comment =>
			{
				var node = (JsonObject)JsonTypes.SerializeToNode(comment, Json)!;
				node.Remove("body");
				node["reads"] = CommentReads(comment.Reference, comment.Revision);
				return node;
			});
			return Result(new JsonObject
			{
				["comments"] = new JsonArray([.. summaries]),
				["users"] = new JsonArray([.. page.Users.Select(user => JsonTypes.SerializeToNode(user, Json))]),
				["total"] = page.Total,
			}, "resource_list", issue.Reference);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The revisions of one comment, without bodies, oldest first.</summary>
	private async Task<CallToolResult> ListCommentHistoryAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Comment history failed.";
		const string oversized = "Comment history failed. Check the comment.";
		try
		{
			if (request.Action != "list" || string.IsNullOrEmpty(request.CommentId) || request.Revision is not null || request.EntityId is not null || request.EntryId is not null
				|| request.ScopeRef is not null || request.Term is not null)
			{
				throw new ToolInputException("Invalid resource_history input: a comment history needs action list and commentId.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var history = await store.ListIssueCommentHistoryAsync(request.CommentId, cancellationToken);
			return ListResult("history", history.OrderBy(entry => entry.TargetRevision).Select(entry =>
			{
				var node = (JsonObject)JsonTypes.SerializeToNode(entry, Json)!;
				node.Remove("body");
				node["reads"] = CommentReads(entry.CommentId, entry.TargetRevision);
				return node;
			}));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The edit of a comment, from the revision and the content hash that the caller read.</summary>
	private static async Task<object> EditCommentAsync(HttpStore store, ResourceEditRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(request.CommentId) || string.IsNullOrEmpty(request.Body) || request.ExpectedRevision <= 0 || string.IsNullOrEmpty(request.ExpectedContentHash) || request.ReferencedIssueIds?.Any(string.IsNullOrEmpty) == true || request.EntityId is not null || request.Title is not null || request.Category is not null
			|| request.Priority is not null || request.Type is not null || request.EntryId is not null)
		{
			throw new ToolInputException("Invalid resource_edit input: a comment needs commentId, a body that is not empty, expectedRevision and expectedContentHash.");
		}

		var referencedIssueIds = request.ReferencedIssueIds is null ? null : await ResolveIssueIdsAsync(store, request.ReferencedIssueIds, cancellationToken);
		var comment = await store.UpdateIssueCommentAsync(
			new UpdateIssueCommentRequest
			{
				CommentId = request.CommentId,
				Body = request.Body,
				ReferencedIssueIds = referencedIssueIds,
				ExpectedRevision = request.ExpectedRevision,
				ExpectedContentHash = request.ExpectedContentHash,
			},
			cancellationToken);
		return McpJson.Object(("comment", comment));
	}

	/// <summary>The delete of a comment, from the revision and the content hash that the caller read. A comment needs no inspection and no confirmation token.</summary>
	private static async Task<object> DeleteCommentAsync(HttpStore store, ResourceDeleteRequest request, CancellationToken cancellationToken)
	{
		if (request.Action != "delete" || string.IsNullOrEmpty(request.CommentId) || request.EntityId is not null || request.EntryId is not null || request.ConfirmationToken is not null || request.ScopeRef is not null || request.Term is not null
			|| request.ExpectedRevision is not > 0 || string.IsNullOrEmpty(request.ExpectedContentHash))
		{
			throw new ToolInputException("Invalid resource_delete input: a comment needs action delete, commentId, expectedRevision and expectedContentHash.");
		}

		var comment = await store.DeleteIssueCommentAsync(new DeleteIssueCommentRequest(request.CommentId, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
		return McpJson.Object(("comment", comment));
	}

	private static async Task<IReadOnlyList<string>> ResolveIssueIdsAsync(HttpStore store, IReadOnlyList<string> references, CancellationToken cancellationToken)
	{
		var ids = new List<string>();
		foreach (var reference in references)
		{
			ids.Add((await store.GetEntityDetailsAsync(reference, cancellationToken)).Entity.Id);
		}

		return ids;
	}

	/// <summary>The read that returns the body of one revision of a comment.</summary>
	private static JsonObject CommentReads(string commentReference, int revision) => new()
	{
		["body"] = new JsonObject
		{
			["tool"] = "resource_body",
			["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "comment", ["commentId"] = commentReference, ["revision"] = revision } },
		},
	};
}

/// <summary>The cursor of a page of comments: the creation time and the reference of the oldest comment of the newer page, as the host encodes it.</summary>
internal static class IssueCommentCursor
{
	public static string Encode(string createdAt, string reference) =>
		System.Buffers.Text.Base64Url.EncodeToString(System.Text.Encoding.UTF8.GetBytes(JsonTypes.Serialize(new Dictionary<string, string> { ["createdAt"] = createdAt, ["reference"] = reference }, McpJson.Plain)));
}
