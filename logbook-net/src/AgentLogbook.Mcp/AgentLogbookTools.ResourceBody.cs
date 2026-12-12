using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Identity;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tool <c>resource_body</c> for all six resources. The context and contextTerm variants stay in <c>ContextWrites.cs</c>; this part reads the others.</summary>
internal sealed partial class AgentLogbookTools
{
	/// <summary>The complete text of an entity, a Plan entry, a comment, a glossary, a term or an instruction source, current or of one revision, in parts within the response budget.</summary>
	public async Task<CallToolResult> ResourceBodyReadAsync(McpServer server, ResourceBodyReadRequest request, CancellationToken cancellationToken)
	{
		if (request.Resource is "context" or "contextTerm")
		{
			if (request.EntityId is not null || request.CommentId is not null || request.EntryId is not null || request.Key is not null)
			{
				return Failure(
					$"Invalid resource_body input: a {request.Resource} takes an optional scopeRef{(request.Resource == "contextTerm" ? " and needs term" : string.Empty)}, a positive revision, a non-negative offset and a 64-character documentHash.",
					ResourceBodyFallback,
					ResourceBodyOversized);
			}

			return await ResourceBodyAsync(
				server,
				new ResourceBodyRequest
				{
					Resource = request.Resource,
					ScopeRef = request.ScopeRef,
					Term = request.Term,
					Revision = request.Revision,
					Offset = request.Offset,
					DocumentHash = request.DocumentHash,
				},
				cancellationToken);
		}

		try
		{
			var (identifier, identifierName) = request.Resource switch
			{
				"entity" => (request.EntityId, "entityId"),
				"comment" => (request.CommentId, "commentId"),
				"planEntry" => (request.EntryId, "entryId"),
				"instructionSource" => (request.Key, "key"),
				_ => throw new ToolInputException($"Invalid resource_body input: resource must be entity, planEntry, context, contextTerm, comment or instructionSource, not {request.Resource}."),
			};
			var identifiers = new[] { request.EntityId, request.CommentId, request.EntryId, request.Key }.Count(value => value is not null);
			if (string.IsNullOrEmpty(identifier) || identifiers != 1 || request.ScopeRef is not null || request.Term is not null
				|| request.Revision is <= 0 || request.Offset is < 0 || request.DocumentHash is { } hash && !IsDigest(hash))
			{
				throw new ToolInputException($"Invalid resource_body input: a {request.Resource} needs {identifierName} only, and takes a positive revision, a non-negative offset and a 64-character documentHash.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			string body;
			string reference;
			int revision;
			var metadata = new JsonObject { ["resource"] = request.Resource };
			switch (request.Resource)
			{
				case "entity":
				{
					var entity = (await store.GetEntityDetailsAsync(identifier, cancellationToken)).Entity;
					body = request.Revision is { } entityRevision
						? (await store.MaterializeEntityRevisionAsync(entity.Id, entityRevision, cancellationToken)).Body
						: entity.Body;
					reference = entity.Reference;
					revision = request.Revision ?? entity.Revision;
					break;
				}

				case "comment":
				{
					var history = await store.ListIssueCommentHistoryAsync(identifier, cancellationToken);
					revision = request.Revision ?? (history.Count == 0 ? 0 : history.Max(entry => entry.TargetRevision));
					var selected = history.FirstOrDefault(entry => entry.TargetRevision == revision)
						?? throw new InvalidOperationException("Issue comment or revision not found.");
					body = selected.Body;
					reference = CanonicalReference.Encode(ReferenceKind.IssueComment, selected.CommentId);
					break;
				}

				case "planEntry":
				{
					var entry = await store.GetPlanEntryAsync(identifier, cancellationToken);
					revision = request.Revision ?? entry.Revision;
					var text = request.Revision is null
						? entry.Body
						: (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken)).FirstOrDefault(item => item.TargetRevision == revision) is { } target
							? target.Body
							: throw new InvalidOperationException($"Plan-entry revision {revision} is unavailable.");
					body = text ?? throw new InvalidOperationException("Plan-entry body is unavailable.");
					reference = entry.Reference;
					break;
				}

				default:
				{
					var source = request.Revision is { } sourceRevision
						? await store.ReadInstructionRevisionAsync(options.ToolVersion, identifier, sourceRevision, cancellationToken)
						: await store.ReadInstructionSourceAsync(options.ToolVersion, identifier, cancellationToken);
					var owner = (await store.InspectInstructionResetAllAsync(options.ToolVersion, cancellationToken)).Owner;
					body = source.Body;
					reference = source.Key;
					revision = source.Source.Revision;
					metadata["owner"] = JsonSerializer.SerializeToNode(owner, Json);
					metadata["version"] = options.ToolVersion;
					metadata["source"] = JsonSerializer.SerializeToNode(source.Source, Json);
					break;
				}
			}

			metadata["reference"] = reference;
			metadata["revision"] = revision;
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
}

/// <summary>The input of <c>resource_body</c>: the text of an entity, a Plan entry, a comment, a glossary, a term or an instruction source.</summary>
public sealed record ResourceBodyReadRequest
{
	[System.ComponentModel.Description("The resource kind: entity, planEntry, context, contextTerm, comment or instructionSource.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "planEntry", "context", "contextTerm", "comment", "instructionSource")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity. Required for entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("comment only: the ID or reference of the comment. Required for comment.")]
	public string? CommentId { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan entry. Required for planEntry.")]
	public string? EntryId { get; init; }

	[System.ComponentModel.Description("instructionSource only: the instruction key. Required for instructionSource.")]
	public string? Key { get; init; }

	[System.ComponentModel.Description("context and contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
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
