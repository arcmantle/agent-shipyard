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
	private const string ResourceBodyFallback = "Resource body read failed.";
	private const string ResourceBodyOversized = "Resource body read failed. No body was returned. Check the resource and revision, then restart without offset and documentHash.";

	/// <summary>The summary text of a glossary, or the definition of a term, current or of one revision, in parts within the response budget.</summary>
	public async Task<CallToolResult> ResourceBodyAsync(McpServer server, ResourceBodyRequest request, CancellationToken cancellationToken)
	{
		try
		{
			if (request.Resource is not ("context" or "contextTerm"))
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release reads the context and contextTerm bodies only.");
			}

			var isTerm = request.Resource == "contextTerm";
			if (request.ScopeRef is "" || isTerm && string.IsNullOrEmpty(request.Term) || !isTerm && request.Term is not null
				|| request.Revision is <= 0 || request.Offset is < 0 || request.DocumentHash is { } hash && !IsDigest(hash))
			{
				throw new ToolInputException($"Invalid resource_body input: a {request.Resource} takes an optional scopeRef{(isTerm ? " and needs term" : string.Empty)}, a positive revision, a non-negative offset and a 64-character documentHash.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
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

			var documentHash = Sha256(new JsonObject
			{
				["toolName"] = "resource_body",
				["identity"] = metadata.DeepClone(),
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["body"] = body,
			}.ToJsonString());
			return FormatMarkdownParts(body, metadata, documentHash, "resource_body", request.Offset ?? 0, request.DocumentHash);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, ResourceBodyFallback, ResourceBodyOversized);
		}
	}

	/// <summary>Creates or updates the title and the summary text of a glossary.</summary>
	public Task<CallToolResult> ResourceCreateAsync(McpServer server, ResourceCreateRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource create failed.", async store =>
		{
			if (request.Resource != "context")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release creates the context resource only.");
			}

			if (string.IsNullOrEmpty(request.Title) || string.IsNullOrEmpty(request.Summary) || request.ScopeRef is "" || request.ExpectedRevision is <= 0 || request.ExpectedContentHash is "")
			{
				throw new ToolInputException("Invalid resource_create input: a context needs title and summary, and takes an optional scopeRef, a positive expectedRevision and an expectedContentHash.");
			}

			return (object)await store.UpsertContextAsync(new UpsertContextRequest(request.ScopeRef, request.Title, request.Summary, null, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
		}, cancellationToken);

	/// <summary>The removal of a term. The term stays as a tombstone.</summary>
	private static async Task<object> ForgetContextTermAsync(HttpStore store, ResourceDeleteRequest request, CancellationToken cancellationToken)
	{
		if (request.Action != "delete" || string.IsNullOrEmpty(request.Term) || request.ScopeRef is "" || request.EntityId is not null || request.CommentId is not null
			|| request.ConfirmationToken is not null || request.ExpectedRevision is <= 0 || request.ExpectedContentHash is "")
		{
			throw new ToolInputException("Invalid resource_delete input: a contextTerm needs action delete and term, and takes an optional scopeRef, a positive expectedRevision and an expectedContentHash.");
		}

		return await store.ForgetContextTermAsync(new ForgetContextTermRequest(request.ScopeRef, request.Term, null, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
	}
}

/// <summary>The input of <c>resource_body</c>: the text of a glossary or of a term. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceBodyRequest
{
	[System.ComponentModel.Description("The resource kind: context or contextTerm.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("context", "contextTerm")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to read. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("The revision to read, from 1. Default: the current revision.")]
	public int? Revision { get; init; }

	[System.ComponentModel.Description("The nextOffset of the previous part.")]
	public int? Offset { get; init; }

	[System.ComponentModel.Description("The documentHash of the previous part. Required with offset.")]
	public string? DocumentHash { get; init; }
}

/// <summary>The input of <c>resource_create</c>: the text of a glossary. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceCreateRequest
{
	[System.ComponentModel.Description("The resource kind: context.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("context")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("The title of the glossary. Required.")]
	public string? Title { get; init; }

	[System.ComponentModel.Description("The summary text of the glossary. Required.")]
	public string? Summary { get; init; }

	[System.ComponentModel.Description("The revision that the update starts from. Omit to create the glossary.")]
	public int? ExpectedRevision { get; init; }

	[System.ComponentModel.Description("The content hash that the update starts from.")]
	public string? ExpectedContentHash { get; init; }
}
