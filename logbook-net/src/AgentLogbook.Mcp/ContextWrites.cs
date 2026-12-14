using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The context and contextTerm variants of <c>resource_body</c>, <c>resource_create</c> and <c>resource_delete</c>.</summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>The summary text of a glossary, or the definition of a term, current or of one revision.</summary>
	private static async Task<BodyRead> ReadContextBodyAsync(HttpStore store, ResourceBodyReadRequest request, CancellationToken cancellationToken)
	{
		var isTerm = request.Resource == "contextTerm";
		if (request.EntityId is not null || request.CommentId is not null || request.EntryId is not null || request.Key is not null
			|| request.ScopeRef is "" || isTerm && string.IsNullOrEmpty(request.Term) || !isTerm && request.Term is not null
			|| request.Revision is <= 0)
		{
			throw new ToolInputException($"Invalid resource_body input: a {request.Resource} takes an optional scopeRef{(isTerm ? " and needs term" : string.Empty)}, and a positive revision.");
		}

		var details = await store.GetContextDetailsAsync(new GetContextDetailsRequest(request.ScopeRef), cancellationToken);
		string body;
		string reference;
		int revision;
		var metadata = new JsonObject { ["resource"] = request.Resource };
		if (!isTerm)
		{
			var context = details.Context;
			body = request.Revision is { } selectedRevision
				? (await store.MaterializeContextRevisionAsync(new MaterializeContextRevisionRequest(request.ScopeRef, selectedRevision), cancellationToken)).Summary
				: context.Summary;
			reference = context.Reference ?? context.Key;
			revision = request.Revision ?? context.Revision;
		}
		else if (request.Revision is { } termRevision)
		{
			var selected = await store.MaterializeContextTermRevisionAsync(new MaterializeContextTermRevisionRequest(request.ScopeRef, request.Term, termRevision), cancellationToken);
			body = selected.Definition;
			reference = CanonicalReference.Encode(ReferenceKind.ContextTerm, selected.Id);
			revision = termRevision;
		}
		else
		{
			var term = details.Terms.FirstOrDefault(item => item.Term == request.Term) ?? throw new InvalidOperationException("Context term not found.");
			body = term.Definition;
			reference = term.Reference;
			revision = term.Revision;
		}

		metadata["reference"] = reference;
		metadata["revision"] = revision;
		metadata["contextKey"] = details.Context.Key;
		if (isTerm)
		{
			metadata["term"] = request.Term;
		}

		return new BodyRead(body, metadata);
	}

	/// <summary>The removal of a term. The term stays as a tombstone.</summary>
	private static async Task<object> ForgetContextTermAsync(HttpStore store, ResourceDeleteRequest request, CancellationToken cancellationToken)
	{
		if (request.Action != "delete" || string.IsNullOrEmpty(request.Term) || request.ScopeRef is "" || request.EntityId is not null || request.CommentId is not null || request.EntryId is not null
			|| request.ConfirmationToken is not null || request.ExpectedRevision is <= 0 || request.ExpectedContentHash is "")
		{
			throw new ToolInputException("Invalid resource_delete input: a contextTerm needs action delete and term, and takes an optional scopeRef, a positive expectedRevision and an expectedContentHash.");
		}

		return await store.ForgetContextTermAsync(new ForgetContextTermRequest(request.ScopeRef, request.Term, null, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
	}
}
