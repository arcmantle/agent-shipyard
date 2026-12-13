using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Mcp;

/// <summary>The Plan entry variants of <c>resource_edit</c> and <c>resource_delete</c>. Both start from the revision and the content hash that the caller read.</summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>The new body of a Plan entry.</summary>
	private static async Task<object> EditPlanEntryAsync(HttpStore store, ResourceEditRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(request.EntryId) || string.IsNullOrEmpty(request.Body) || request.ExpectedRevision <= 0 || string.IsNullOrEmpty(request.ExpectedContentHash)
			|| request.EntityId is not null || request.CommentId is not null || request.ReferencedIssueIds is not null || request.Title is not null || request.Category is not null || request.Priority is not null || request.Type is not null)
		{
			throw new ToolInputException("Invalid resource_edit input: a planEntry needs entryId, a body that is not empty, expectedRevision and expectedContentHash.");
		}

		var entry = await store.UpdatePlanEntryAsync(new UpdatePlanEntryRequest((await store.GetPlanEntryAsync(request.EntryId, cancellationToken)).Id, request.Body, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
		return McpJson.Object(("entry", entry));
	}

	/// <summary>The delete of a Plan entry. It needs no inspection and no confirmation token.</summary>
	private static async Task<object> DeletePlanEntryAsync(HttpStore store, ResourceDeleteRequest request, CancellationToken cancellationToken)
	{
		if (request.Action != "delete" || string.IsNullOrEmpty(request.EntryId) || request.EntityId is not null || request.CommentId is not null || request.ConfirmationToken is not null || request.ScopeRef is not null || request.Term is not null
			|| request.ExpectedRevision is not > 0 || string.IsNullOrEmpty(request.ExpectedContentHash))
		{
			throw new ToolInputException("Invalid resource_delete input: a planEntry needs action delete, entryId, expectedRevision and expectedContentHash.");
		}

		var entry = await store.DeletePlanEntryAsync(new DeletePlanEntryRequest((await store.GetPlanEntryAsync(request.EntryId, cancellationToken)).Id, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
		return McpJson.Object(("entry", entry));
	}
}
