using AgentLogbook.Core.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.Output;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The Plan entry reads of <c>resource_show</c>, <c>resource_list</c> and <c>resource_history</c>. A summary never holds the body of an entry.</summary>
internal sealed partial class AgentLogbookTools
{
	private const string PlanEntryDetailFallback = "Plan-entry detail read failed.";

	/// <summary>The summary of one entry (the default view), or its metadata as JSON (view details).</summary>
	private async Task<CallToolResult> ReadPlanEntryAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		var details = request.View == "details";
		var fallback = details ? PlanEntryDetailFallback : "Resource metadata read failed.";
		var oversized = details
			? PlanEntryDetailFallback
			: "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or read the entry with the resource_show tool.";
		try
		{
			if (string.IsNullOrEmpty(request.EntryId) || request.Action is not null || request.DraftId is not null || request.TargetId is not null || request.ScopeRef is not null || request.Term is not null || request.Reference is not null || request.View is not (null or "summary" or "details")
				|| request.Revision is <= 0
				|| !details && request.Revision is not null)
			{
				throw new ToolInputException("Invalid resource_show input: a planEntry needs entryId; view is summary or details; only details accepts revision.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var entry = await store.GetPlanEntryAsync(request.EntryId, cancellationToken);
			if (!details)
			{
				return Result(new JsonObject
				{
					["entry"] = JsonTypes.SerializeToNode(entry.ToSummary(), Json),
					["reads"] = PlanEntryReads(entry.Reference, entry.Revision),
				}, "resource_show", entry.Reference);
			}

			var revision = request.Revision ?? entry.Revision;
			JsonObject metadata;
			if (request.Revision is { } selectedRevision)
			{
				var target = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken)).FirstOrDefault(item => item.TargetRevision == selectedRevision)
					?? throw new InvalidOperationException($"Plan-entry revision {selectedRevision} is unavailable.");
				metadata = (JsonObject)JsonTypes.SerializeToNode(target, Json)!;
				metadata.Remove("headRevision");
				metadata["reference"] = entry.Reference;
				metadata["planId"] = entry.PlanId;
				metadata["revision"] = revision;
			}
			else
			{
				metadata = (JsonObject)JsonTypes.SerializeToNode(entry, Json)!;
			}

			metadata.Remove("body");
			var text = metadata.ToJsonString(Json);
			return MarkdownResult(text, new JsonObject { ["reference"] = entry.Reference, ["revision"] = revision, ["format"] = "json" }, "resource_show");
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The entries of a Plan, without bodies, in entry ID order.</summary>
	private async Task<CallToolResult> ListPlanEntriesAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Plan-entry list failed.";
		const string oversized = "Plan-entry list failed. Check the Plan.";
		try
		{
			if (string.IsNullOrEmpty(request.PlanId) || request.Kind is not null || request.View is not null || request.IssueId is not null || request.Statuses is not null || request.ParentId is not null || request.Limit is not null)
			{
				throw new ToolInputException("Invalid resource_list input: a planEntry needs planId and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var plan = (await store.GetEntityDetailsAsync(request.PlanId, cancellationToken)).Entity;
			var entries = (await store.ListPlanEntriesAsync(plan.Id, cancellationToken))
				.OrderBy(entry => entry.Id, StringComparer.Ordinal)
				.ToList();
			return ListResult("entries", entries.Select(entry =>
			{
				var node = (JsonObject)JsonTypes.SerializeToNode(entry.ToSummary(), Json)!;
				node["reads"] = PlanEntryReads(entry.Reference, entry.Revision);
				return node;
			}));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The revisions of one entry, without bodies, oldest first.</summary>
	private async Task<CallToolResult> ListPlanEntryHistoryAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Plan-entry history failed.";
		const string oversized = "Plan-entry history failed. Check the entry.";
		try
		{
			if (request.Action != "list" || string.IsNullOrEmpty(request.EntryId) || request.Revision is not null || request.EntityId is not null || request.ScopeRef is not null || request.Term is not null)
			{
				throw new ToolInputException("Invalid resource_history input: a planEntry history needs action list and entryId.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, cancellationToken: cancellationToken);
			var entry = await store.GetPlanEntryAsync(request.EntryId, cancellationToken);
			var history = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken))
				.OrderBy(revision => revision.TargetRevision)
				.ToList();
			return ListResult("history", history.Select(revision =>
			{
				var node = (JsonObject)JsonTypes.SerializeToNode(revision, Json)!;
				node.Remove("body");
				node["reads"] = PlanEntryReads(entry.Reference, revision.TargetRevision);
				return node;
			}));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>The reads that return the body and the details of one revision of an entry.</summary>
	private static JsonObject PlanEntryReads(string entryReference, int revision) => new()
	{
		["body"] = new JsonObject
		{
			["tool"] = "resource_body",
			["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "planEntry", ["entryId"] = entryReference, ["revision"] = revision } },
		},
		["details"] = new JsonObject
		{
			["tool"] = "resource_show",
			["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "planEntry", ["view"] = "details", ["entryId"] = entryReference, ["revision"] = revision } },
		},
	};

	/// <summary>A collection of summaries as one result. A large result goes to a file, as for every tool result.</summary>
	private CallToolResult ListResult(string collection, IEnumerable<JsonObject> summaries) =>
		Result(new JsonObject { [collection] = new JsonArray([.. summaries.Select(summary => (JsonNode)summary)]) });

	/// <summary>
	/// A text document. A small document is a metadata block and a text block. A large document is written to a <c>.md</c> or <c>.json</c> file
	/// in <c>.agent-logbook/out/</c>, and the metadata block names the file, so the document does not fill the chat.
	/// </summary>
	internal CallToolResult MarkdownResult(string body, JsonObject metadata, string toolName, string? subject = null)
	{
		var part = new JsonObject();
		foreach (var (key, value) in metadata)
		{
			part[key] = value?.DeepClone();
		}

		var format = metadata["format"]?.GetValue<string>() == "json" ? "json" : "md";
		// The reference of the document (or the key of an instruction) names the file.
		subject ??= (metadata["reference"] ?? metadata["key"])?.GetValue<string>();
		if (ResultFile.WriteIfLarge(resultRoot, toolName, body, format, subject) is { } file)
		{
			part["file"] = new JsonObject { ["path"] = file.Path, ["bytes"] = file.Bytes, ["lines"] = file.Lines, ["format"] = file.Format };
			return new CallToolResult { Content = [new TextContentBlock { Text = part.ToJsonString(Json) }] };
		}

		return new CallToolResult { Content = [new TextContentBlock { Text = part.ToJsonString(Json) }, new TextContentBlock { Text = body }] };
	}
}
