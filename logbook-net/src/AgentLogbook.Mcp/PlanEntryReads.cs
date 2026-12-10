using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The Plan entry reads of <c>resource_show</c>, <c>resource_list</c> and <c>resource_history</c>. A summary never holds the body of an entry.</summary>
internal sealed partial class AgentLogbookTools
{
	private const string PlanEntryDetailFallback = "Plan-entry detail read failed.";

	/// <summary>The summary of one entry (the default view), or its metadata in bounded JSON parts (view details).</summary>
	private async Task<CallToolResult> ReadPlanEntryAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		var details = request.View == "details";
		var fallback = details ? PlanEntryDetailFallback : "Resource metadata read failed.";
		var oversized = details
			? "Plan-entry detail read failed. No part was returned. Restart without offset and documentHash."
			: "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or use the complete CLI detail read.";
		try
		{
			if (string.IsNullOrEmpty(request.EntryId) || request.Action is not null || request.DraftId is not null || request.TargetId is not null || request.ScopeRef is not null || request.Term is not null || request.Reference is not null || request.View is not (null or "summary" or "details")
				|| request.Revision is <= 0 || request.Offset is < 0
				|| request.DocumentHash is { } hash && !IsDigest(hash)
				|| !details && (request.Revision is not null || request.Offset is not null || request.DocumentHash is not null))
			{
				throw new ToolInputException("Invalid resource_show input: a planEntry needs entryId; view is summary or details; only details accepts revision, offset and documentHash.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var entry = await store.GetPlanEntryAsync(request.EntryId, cancellationToken);
			if (!details)
			{
				return Result(new JsonObject
				{
					["entry"] = JsonSerializer.SerializeToNode(entry.ToSummary(), Json),
					["reads"] = PlanEntryReads(entry.Reference, entry.Revision),
				});
			}

			var revision = request.Revision ?? entry.Revision;
			JsonObject metadata;
			if (request.Revision is { } selectedRevision)
			{
				var target = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken)).FirstOrDefault(item => item.TargetRevision == selectedRevision)
					?? throw new InvalidOperationException($"Plan-entry revision {selectedRevision} is unavailable.");
				metadata = (JsonObject)JsonSerializer.SerializeToNode(target, Json)!;
				metadata.Remove("headRevision");
				metadata["reference"] = entry.Reference;
				metadata["planId"] = entry.PlanId;
				metadata["revision"] = revision;
			}
			else
			{
				metadata = (JsonObject)JsonSerializer.SerializeToNode(entry, Json)!;
			}

			metadata.Remove("body");
			var text = metadata.ToJsonString(Json);
			var documentHash = Sha256(new JsonObject
			{
				["toolName"] = "resource_show",
				["resource"] = "planEntry",
				["view"] = "details",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["entryId"] = entry.Id,
				["revision"] = revision,
				["text"] = text,
			}.ToJsonString());
			return FormatMarkdownParts(
				text,
				new JsonObject { ["reference"] = entry.Reference, ["revision"] = revision, ["format"] = "json" },
				documentHash,
				"resource_show",
				request.Offset ?? 0,
				request.DocumentHash);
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
		const string oversized = "Plan-entry list failed. No page was returned. Check the Plan and restart without continuation.";
		try
		{
			if (string.IsNullOrEmpty(request.PlanId) || request.Kind is not null || request.View is not null || request.IssueId is not null || request.Before is not null || request.All is not null || request.Continuation is { Length: 0 or > 2048 })
			{
				throw new ToolInputException("Invalid resource_list input: a planEntry needs planId and takes only an optional continuation, which must have 1 to 2048 characters.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var plan = (await store.GetEntityDetailsAsync(request.PlanId, cancellationToken)).Entity;
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["tool"] = "resource_list",
				["resource"] = "planEntry",
				["operation"] = "list",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["planId"] = plan.Id,
				["order"] = "id-asc",
			});
			var after = continuations.Read(request.Continuation, requestHash, "plan_entry_list");
			var entries = (await store.ListPlanEntriesAsync(plan.Id, cancellationToken))
				.Where(entry => after is null || string.CompareOrdinal(entry.Id, after) > 0)
				.OrderBy(entry => entry.Id, StringComparer.Ordinal)
				.ToList();
			return PageBySize(
				"entries",
				entries,
				entry => entry.Id,
				entry =>
				{
					var node = (JsonObject)JsonSerializer.SerializeToNode(entry.ToSummary(), Json)!;
					node["reads"] = PlanEntryReads(entry.Reference, entry.Revision);
					return node;
				},
				requestHash,
				first => $"Plan-entry summary exceeds the 65536-byte response budget. No page was returned. Use resource_show with resource planEntry, view details, entryId {first.Reference}, and revision {first.Revision}, or agent-logbook plan-entry list {plan.Reference} --json.",
				fallback,
				oversized);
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
		const string oversized = "Plan-entry history failed. No page was returned. Check the entry and restart without continuation.";
		try
		{
			if (request.Action != "list" || string.IsNullOrEmpty(request.EntryId) || request.Revision is not null || request.EntityId is not null || request.ScopeRef is not null || request.Term is not null || request.Continuation is { Length: 0 or > 2048 })
			{
				throw new ToolInputException("Invalid resource_history input: a planEntry history needs action list and entryId; continuation must have 1 to 2048 characters.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var entry = await store.GetPlanEntryAsync(request.EntryId, cancellationToken);
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["tool"] = "resource_history",
				["resource"] = "planEntry",
				["action"] = "list",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["entryId"] = entry.Id,
				["order"] = "revision-asc",
			});
			var after = continuations.Read(request.Continuation, requestHash, "resource_history");
			var history = (await store.ListPlanEntryHistoryAsync(entry.Id, cancellationToken))
				.Where(revision => after is null || revision.TargetRevision > int.Parse(after, System.Globalization.CultureInfo.InvariantCulture))
				.OrderBy(revision => revision.TargetRevision)
				.ToList();
			return PageBySize(
				"history",
				history,
				revision => revision.TargetRevision.ToString(System.Globalization.CultureInfo.InvariantCulture),
				revision =>
				{
					var node = (JsonObject)JsonSerializer.SerializeToNode(revision, Json)!;
					node.Remove("body");
					node["reads"] = PlanEntryReads(entry.Reference, revision.TargetRevision);
					return node;
				},
				requestHash,
				_ => $"Plan-entry revision metadata exceeds the 65536-byte response budget. No page was returned. Use resource_show with resource planEntry, view details, and entryId {entry.Reference}, or agent-logbook plan-entry history {entry.Reference} --json.",
				fallback,
				oversized);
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

	/// <summary>
	/// The largest page of <paramref name="items"/> (already after the continuation, in key order) that fits the response budget, with the continuation of the next page.
	/// When not even the first item fits, an error with <paramref name="tooLarge"/> for it.
	/// </summary>
	private CallToolResult PageBySize<T>(string collection, IReadOnlyList<T> items, Func<T, string> keyOf, Func<T, JsonObject> summarize, string requestHash, Func<T, string> tooLarge, string fallback, string oversized)
	{
		var summaries = items.Select(summarize).ToList();
		CallToolResult ResponseAt(int count) => Result(new JsonObject
		{
			[collection] = new JsonArray([.. summaries.Take(count).Select(summary => (JsonNode)summary.DeepClone())]),
			["nextContinuation"] = count > 0 && count < items.Count ? continuations.Issue(requestHash, keyOf(items[count - 1])) : null,
		});

		var response = ResponseAt(0);
		for (var count = 1; count <= items.Count; count++)
		{
			var candidate = ResponseAt(count);
			if (Size(candidate) > ResponseBudgetBytes)
			{
				if (count == 1)
				{
					return Failure(tooLarge(items[0]), fallback, oversized);
				}

				break;
			}

			response = candidate;
		}

		return response;
	}

	private static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

	/// <summary>
	/// One part of a text document: a metadata block and a text block, within the response budget. The offsets count UTF-16 units, as in the TypeScript server.
	/// The document hash binds the parts to one document, so a part of another document is refused.
	/// </summary>
	internal static CallToolResult FormatMarkdownParts(string body, JsonObject metadata, string documentHash, string toolName, int offset, string? expectedDocumentHash)
	{
		var restart = $"Discard all parts and restart {toolName} without offset and documentHash.";
		if (offset > 0 && expectedDocumentHash is null)
		{
			throw new InvalidOperationException($"Continuation requires documentHash. {restart}");
		}

		if (expectedDocumentHash is not null && expectedDocumentHash != documentHash)
		{
			throw new InvalidOperationException($"Document changed or documentHash belongs to another source. {restart}");
		}

		if (offset > 0 && (offset >= body.Length || char.IsHighSurrogate(body[offset - 1]) && char.IsLowSurrogate(body[offset])))
		{
			throw new InvalidOperationException($"Invalid document offset. {restart}");
		}

		CallToolResult ResponseAt(int position)
		{
			var end = position;
			if (end > 0 && end < body.Length && char.IsHighSurrogate(body[end - 1]) && char.IsLowSurrogate(body[end]))
			{
				end--;
			}

			var part = new JsonObject();
			foreach (var (key, value) in metadata)
			{
				part[key] = value?.DeepClone();
			}

			part["documentHash"] = documentHash;
			part["offset"] = offset;
			part["nextOffset"] = end < body.Length ? end : null;
			return new CallToolResult
			{
				Content = [new TextContentBlock { Text = part.ToJsonString(Json) }, new TextContentBlock { Text = body[offset..end] }],
			};
		}

		var lower = offset;
		var upper = Math.Min(body.Length, offset + ResponseBudgetBytes);
		while (lower < upper)
		{
			var middle = lower + (upper - lower + 1) / 2;
			if (Size(ResponseAt(middle)) <= ResponseBudgetBytes)
			{
				lower = middle;
			}
			else
			{
				upper = middle - 1;
			}
		}

		var response = ResponseAt(lower);
		if (Size(response) > ResponseBudgetBytes || offset < body.Length && ((TextContentBlock)response.Content[1]).Text.Length == 0)
		{
			throw new InvalidOperationException($"Document metadata exceeds the response budget. {restart}");
		}

		return response;
	}
}
