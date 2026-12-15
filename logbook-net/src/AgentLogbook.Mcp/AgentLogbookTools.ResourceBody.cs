using AgentLogbook.Core.Output;
using AgentLogbook.Core.Json;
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
	private const string ResourceBodyFallback = "Resource body read failed.";
	private const string ResourceBodyOversized = "Resource body read failed. Check the resource and revision.";
	private const int MaxBodyReads = 20;

	/// <summary>A text and the metadata that describes it.</summary>
	private sealed record BodyRead(string Body, JsonObject Metadata);

	/// <summary>
	/// The complete text of one or more entities, Plan entries, comments, glossaries, terms or instruction sources, current or of one revision.
	/// Small texts (up to 2048 bytes) return inline in <c>body</c>; larger texts are written to files in <c>.agent-logbook/out/</c>. The result is an inline array that has one item for each request, in the order of the requests.
	/// </summary>
	public async Task<CallToolResult> ResourceBodyReadAsync(McpServer server, ResourceBodyBatchRequest request, CancellationToken cancellationToken)
	{
		try
		{
			if (request.Requests is not { Count: > 0 and <= MaxBodyReads } requests)
			{
				throw new ToolInputException($"Invalid resource_body input: requests must hold from 1 to {MaxBodyReads} items.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var items = new JsonArray();
			foreach (var item in requests)
			{
				items.Add((JsonNode)await ReadBodyToFileAsync(store, item, cancellationToken));
			}

			var allFailed = items.All(node => node!["ok"]!.GetValue<bool>() is false);
			var result = ToResult(new JsonObject { ["results"] = items });
			result.IsError = allFailed ? true : null;
			return result;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, ResourceBodyFallback, ResourceBodyOversized);
		}
	}

	/// <summary>One item of the batch. A failure of the item is data of the item: the other items still return.</summary>
	private async Task<JsonObject> ReadBodyToFileAsync(HttpStore store, ResourceBodyReadRequest item, CancellationToken cancellationToken)
	{
		try
		{
			var read = await ReadBodyAsync(store, item, cancellationToken);
			var node = new JsonObject { ["ok"] = true };
			foreach (var (key, value) in read.Metadata)
			{
				node[key] = value?.DeepClone();
			}

			var reference = read.Metadata["reference"]?.GetValue<string>();
			if (ResultFile.WriteIfLarge(resultRoot, "resource_body", read.Body, "md", reference) is { } file)
			{
				node["file"] = new JsonObject { ["path"] = file.Path, ["bytes"] = file.Bytes, ["lines"] = file.Lines, ["format"] = file.Format };
			}
			else
			{
				// Small bodies (<= 2048 bytes) and read-only workspaces return the text inline.
				node["body"] = read.Body;
			}

			return node;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			var message = string.IsNullOrEmpty(exception.Message) ? ResourceBodyFallback : exception.Message;
			return new JsonObject { ["ok"] = false, ["resource"] = item.Resource, ["error"] = message.Length > 500 ? ResourceBodyOversized : message };
		}
	}

	private async Task<BodyRead> ReadBodyAsync(HttpStore store, ResourceBodyReadRequest request, CancellationToken cancellationToken)
	{
		if (request.Resource is "context" or "contextTerm")
		{
			return await ReadContextBodyAsync(store, request, cancellationToken);
		}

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
			|| request.Revision is <= 0)
		{
			throw new ToolInputException($"Invalid resource_body input: a {request.Resource} needs {identifierName} only, and takes a positive revision.");
		}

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
				metadata["owner"] = JsonTypes.SerializeToNode(owner, Json);
				metadata["version"] = options.ToolVersion;
				metadata["source"] = JsonTypes.SerializeToNode(source.Source, Json);
				break;
			}
		}

		metadata["reference"] = reference;
		metadata["revision"] = revision;
		return new BodyRead(body, metadata);
	}
}

/// <summary>The input of <c>resource_body</c>: the reads to make, each one an entity, a Plan entry, a comment, a glossary, a term or an instruction source.</summary>
public sealed record ResourceBodyBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. Each item names one resource and its identifier. The result has one item for each, in the same order: small texts return inline in body, and texts above 2048 bytes are written to their own file.")]
	public required List<ResourceBodyReadRequest> Requests { get; init; }
}

/// <summary>One read of <c>resource_body</c>: the text of an entity, a Plan entry, a comment, a glossary, a term or an instruction source.</summary>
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
}
