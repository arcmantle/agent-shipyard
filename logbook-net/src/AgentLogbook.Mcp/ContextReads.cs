using AgentLogbook.Core.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The context and contextTerm reads of <c>resource_show</c>, <c>resource_list</c> and <c>resource_history</c>. A summary never holds a summary text or a definition.</summary>
internal sealed partial class AgentLogbookTools
{
	private const string ContextShowFallback = "Resource metadata read failed.";
	private const string ContextShowOversized = "Resource metadata read failed. Check the resource identifiers or read the context with the resource_show tool.";

	/// <summary>A glossary with its terms (resource context), or one term (resource contextTerm), without summary text and definitions.</summary>
	private async Task<CallToolResult> ReadContextAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		try
		{
			var isTerm = request.Resource == "contextTerm";
			if (request.ScopeRef is "" || isTerm && string.IsNullOrEmpty(request.Term) || !isTerm && request.Term is not null
				|| request.Reference is not null || request.EntryId is not null || request.Action is not null || request.DraftId is not null || request.TargetId is not null
				|| request.View is not null || request.Revision is not null)
			{
				throw new ToolInputException($"Invalid resource_show input: a {request.Resource} takes an optional scopeRef{(isTerm ? " and needs term" : string.Empty)}, and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(request.ScopeRef), cancellationToken);
			var detailRead = ContextDetailRead(request.ScopeRef);
			var terms = details.Terms.Select(term => ContextTermWithReads(term, request.ScopeRef, detailRead)).ToList();
			JsonObject result;
			if (isTerm)
			{
				var term = terms.FirstOrDefault(item => (string?)item["term"] == request.Term) ?? throw new InvalidOperationException("Context term not found.");
				result = new JsonObject { ["term"] = term, ["reads"] = term["reads"]!.DeepClone() };
			}
			else
			{
				var body = new JsonObject { ["resource"] = "context" };
				SetScopeRef(body, request.ScopeRef);
				if (details.Context.Revision > 0)
				{
					body["revision"] = details.Context.Revision;
				}

				result = new JsonObject
				{
					["context"] = JsonTypes.SerializeToNode(ToContextSummary(details.Context), Json),
					["terms"] = new JsonArray([.. terms]),
					["reads"] = ReadsOf(body, detailRead),
				};
			}

			return Result(result, "resource_show", details.Context.Reference);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, ContextShowFallback, ContextShowOversized);
		}
	}

	/// <summary>The glossaries as summaries in key order (view list), or the merged directory (view directory).</summary>
	private async Task<CallToolResult> ListContextsAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Context collection read failed.";
		const string oversized = "Context collection read failed. Check the request.";
		try
		{
			if (request.View is not (null or "list" or "directory") || request.Kind is not null || request.IssueId is not null || request.PlanId is not null || request.Statuses is not null || request.ParentId is not null || request.Limit is not null)
			{
				throw new ToolInputException("Invalid resource_list input: a context takes view list or directory.");
			}

			var view = request.View ?? "list";
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			if (view == "directory")
			{
				var directory = await store.GetContextDirectoryAsync(cancellationToken);
				return FormatContextDirectory(directory.Shared, directory.Initiatives, directory.Terms, null);
			}

			var contexts = (await store.ListContextsAsync(cancellationToken)).Contexts
				.OrderBy(item => item.Context.Key, StringComparer.Ordinal)
				.ToList();
			return ListResult("contexts", contexts.Select(item => ContextPageSummary(item.Context, item.TermCount)));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The metadata of one revision of a glossary or of a term, without the summary text or the definition.</summary>
	private async Task<CallToolResult> ReadContextRevisionAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Resource history read failed.";
		try
		{
			var isTerm = request.Resource == "contextTerm";
			if (request.Action != "revision" || request.Revision is not > 0 || request.ScopeRef is "" || isTerm && string.IsNullOrEmpty(request.Term) || !isTerm && request.Term is not null
				|| request.EntityId is not null || request.EntryId is not null)
			{
				throw new ToolInputException($"Invalid resource_history input: a {request.Resource} revision needs action revision and a positive revision, takes an optional scopeRef{(isTerm ? " and needs term" : string.Empty)}.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var body = new JsonObject { ["resource"] = request.Resource };
			SetScopeRef(body, request.ScopeRef);
			if (isTerm)
			{
				body["term"] = request.Term;
			}

			body["revision"] = request.Revision;
			JsonObject metadata;
			if (isTerm)
			{
				var selected = await store.MaterializeContextTermRevisionAsync(new MaterializeContextTermRevisionRequest(request.ScopeRef, request.Term, request.Revision.Value), cancellationToken);
				// The key order of the text: the term follows the two revisions.
				var serialized = (JsonObject)JsonTypes.SerializeToNode(selected, Json)!;
				metadata = new JsonObject();
				foreach (var key in new[] { "id", "contextKey", "targetRevision", "headRevision", "term", "avoid", "tombstone", "author", "createdAt", "restoredFromRevision" })
				{
					metadata[key] = serialized[key]?.DeepClone();
				}

				metadata["reference"] = CanonicalReference.Encode(ReferenceKind.ContextTerm, selected.Id);
			}
			else
			{
				var context = (await store.GetContextDetailsAsync(new GetContextDetailsRequest(request.ScopeRef), cancellationToken)).Context;
				var selected = await store.MaterializeContextRevisionAsync(new MaterializeContextRevisionRequest(request.ScopeRef, request.Revision.Value), cancellationToken);
				metadata = (JsonObject)JsonTypes.SerializeToNode(selected, Json)!;
				metadata.Remove("summary");
				metadata["reference"] = context.Reference;
			}

			metadata["reads"] = new JsonObject { ["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = new JsonObject { ["request"] = body } } };
			return Result(metadata);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	private static ContextSummary ToContextSummary(ContextRecord context) => new(
		context.Id, context.Reference, context.ShortReference, context.CreatedBy, context.UpdatedBy, context.Key, context.ScopeKind, context.ScopeEntityId,
		context.ScopeLabel, context.Title, context.Revision, context.ContentHash, context.CreatedAt, context.UpdatedAt, context.Exists);

	private static JsonObject ContextTermWithReads(ContextTermRecord term, string? scopeRef, JsonObject detailRead)
	{
		var node = (JsonObject)JsonTypes.SerializeToNode(
			new ContextTermSummary(term.Id, term.Reference, term.ShortReference, term.CreatedBy, term.UpdatedBy, term.Term, term.Avoid, term.Revision, term.ContentHash, term.CreatedAt, term.UpdatedAt),
			Json)!;
		var body = new JsonObject { ["resource"] = "contextTerm" };
		SetScopeRef(body, scopeRef);
		body["term"] = term.Term;
		body["revision"] = term.Revision;
		node["reads"] = ReadsOf(body, detailRead);
		return node;
	}

	private static void SetScopeRef(JsonObject request, string? scopeRef)
	{
		if (scopeRef is not null)
		{
			request["scopeRef"] = scopeRef;
		}
	}

	private static JsonObject ReadsOf(JsonObject bodyRequest, JsonObject detailRead) => new()
	{
		["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = new JsonObject { ["request"] = bodyRequest } },
		["details"] = detailRead.DeepClone(),
	};

	private static JsonObject ContextDetailRead(string? scopeRef)
	{
		var request = new JsonObject { ["resource"] = "context" };
		if (scopeRef is not null)
		{
			request["scopeRef"] = scopeRef;
		}

		return ToolCommandNode("resource_show", new JsonObject { ["request"] = request });
	}
}
