using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentLogbook.Client;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tools of this release. Each one is registered in <see cref="AgentLogbookMcp"/>; there is no stub for a tool that is not ported.</summary>
internal sealed partial class AgentLogbookTools(AgentLogbookMcpOptions options)
{
	private readonly ConfirmationTokens confirmations = new(() => DateTimeOffset.UtcNow);

	private readonly PageContinuations continuations = new();

	/// <summary>The most bytes of one tool result, as in the TypeScript server.</summary>
	private const int ResponseBudgetBytes = 65536;

	private static readonly JsonSerializerOptions Json = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.Never,
		Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	public async Task<CallToolResult> ProjectIdentityAsync(McpServer server, CancellationToken cancellationToken)
	{
		var scope = await ResolveScopeAsync(server, cancellationToken);
		return Result(new ProjectIdentityResult(scope.ProjectIdentity, scope.WorkspaceRoot));
	}

	public async Task<CallToolResult> ResourceShowAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		if (request.Resource == "planEntry")
		{
			return await ReadPlanEntryAsync(server, request, cancellationToken);
		}

		if (request.Resource is "context" or "contextTerm")
		{
			return await ReadContextAsync(server, request, cancellationToken);
		}

		if (request.Resource == "issueBreakdown")
		{
			return await ReadIssueBreakdownAsync(server, request, cancellationToken);
		}

		if (request.Resource != "entity")
		{
			return Failure($"Unsupported resource: {request.Resource}. This release reads the entity, planEntry, context, contextTerm and issueBreakdown resources only.", string.Empty, string.Empty);
		}

		try
		{
			if (string.IsNullOrEmpty(request.Reference) || request.Action is not null || request.DraftId is not null || request.TargetId is not null || request.ScopeRef is not null || request.Term is not null || request.EntryId is not null || request.View is not null || request.Revision is not null || request.Offset is not null || request.DocumentHash is not null)
			{
				throw new ToolInputException("Invalid resource_show input: an entity needs reference and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var details = await store.GetEntityDetailsAsync(request.Reference, cancellationToken);
			var entity = details.Entity;
			var reference = entity.Reference;
			var reads = new EntityReads(
				new ToolRead("resource_body", new { request = new { resource = "entity", entityId = reference } }),
				new ToolRead("relation_query", new { entityId = reference }),
				new CommandRead("agent-logbook", ["show", reference, "--json"]));
			var result = Result(new EntityShown(entity.ToSummary(), reads));
			if (Size(result) <= ResponseBudgetBytes)
			{
				return result;
			}

			var oversized = Result(new { error = "Entity metadata exceeds the 65536-byte response budget. No metadata was returned. Use the complete CLI detail read.", reference, reads });
			oversized.IsError = true;
			return oversized;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, "Resource metadata read failed.", "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or use the complete CLI detail read.");
		}
	}


	// ---- lifecycle tools ----

	public Task<CallToolResult> ResourceEditAsync(McpServer server, ResourceEditRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource edit failed.", async store =>
		{
			if (request.Resource == "comment")
			{
				return await EditCommentAsync(store, request, cancellationToken);
			}

			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release edits the entity and comment resources only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.CommentId is not null || request.ReferencedIssueIds is not null)
			{
				throw new ToolInputException("Invalid resource_edit input: an entity needs entityId and takes no commentId or referencedIssueIds.");
			}

			var entity = await store.UpdateEntityAsync(
				new UpdateEntityRequest
				{
					EntityId = request.EntityId,
					Title = request.Title,
					Body = request.Body,
					Category = request.Category,
					Priority = request.Priority,
					Type = request.Type,
					TypeIsSet = request.Type is not null,
					ExpectedRevision = request.ExpectedRevision,
					ExpectedContentHash = request.ExpectedContentHash,
				},
				cancellationToken);
			return (object)new { entity };
		}, cancellationToken);

	public Task<CallToolResult> EntityArchiveAsync(McpServer server, [MinLength(1)] string entityId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity archive failed.", store => store.ArchiveEntityAsync(entityId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityMoveAsync(McpServer server, [MinLength(1)] string entityId, [MinLength(1)] string newParentId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity move failed.", store => store.MoveEntityAsync(entityId, newParentId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityStatusAsync(McpServer server, [MinLength(1)] string entityId, [MinLength(1)] string status, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity status update failed.", async store =>
		{
			await store.GetEntityDetailsAsync(entityId, cancellationToken);
			return await store.UpdateEntityStatusAsync(entityId, status, cancellationToken);
		}, cancellationToken);

	public Task<CallToolResult> ResourceDeleteAsync(McpServer server, ResourceDeleteRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource delete failed.", async store =>
		{
			if (request.Resource == "comment")
			{
				return await DeleteCommentAsync(store, request, cancellationToken);
			}

			if (request.Resource == "contextTerm")
			{
				return await ForgetContextTermAsync(store, request, cancellationToken);
			}

			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release deletes the entity, comment and contextTerm resources only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.CommentId is not null || request.ScopeRef is not null || request.Term is not null || request.ExpectedRevision is not null || request.ExpectedContentHash is not null)
			{
				throw new ToolInputException("Invalid resource_delete input: an entity needs entityId and takes no commentId, expectedRevision or expectedContentHash.");
			}

			if (request.Action == "inspect")
			{
				var impact = await store.GetEntityDetailsAsync(request.EntityId, cancellationToken);
				var confirmation = confirmations.Issue("entity_delete", ("entityId", request.EntityId));
				return (object)new { impact, confirmationToken = confirmation.Token, expiresAt = confirmation.ExpiresAt };
			}

			if (request.Action != "delete" || string.IsNullOrEmpty(request.ConfirmationToken))
			{
				throw new ToolInputException("The delete action needs the confirmationToken of an inspect call.");
			}

			confirmations.Consume(request.ConfirmationToken, "entity_delete", ("entityId", request.EntityId));
			return await store.DeleteEntityAsync(request.EntityId, cancellationToken);
		}, cancellationToken);

	public Task<CallToolResult> ResourceHistoryAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken) =>
		request.Resource == "planEntry"
			? ListPlanEntryHistoryAsync(server, request, cancellationToken)
			: request.Resource is "context" or "contextTerm"
			? ReadContextRevisionAsync(server, request, cancellationToken)
			: request.Resource == "comment"
			? ListCommentHistoryAsync(server, request, cancellationToken)
			: RunEntityToolAsync(server, "Resource history read failed.", async store =>
		{
			if (request.Resource != "entity" || request.Action != "revision")
			{
				throw new ToolInputException($"Unsupported history request: {request.Resource} {request.Action}. This release reads entity, context and contextTerm revisions and Plan entry and comment histories only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.Revision is not > 0 || request.EntryId is not null || request.Continuation is not null || request.ScopeRef is not null || request.Term is not null)
			{
				throw new ToolInputException("Invalid resource_history input: an entity revision needs entityId and a positive revision.");
			}

			var entity = (await store.GetEntityDetailsAsync(request.EntityId, cancellationToken)).Entity;
			var selected = await store.MaterializeEntityRevisionAsync(request.EntityId, request.Revision.Value, cancellationToken);
			return new EntityRevisionRead(
				selected.EntityId, selected.TargetRevision, selected.HeadRevision, selected.Title, selected.BodySource, selected.Category, selected.Priority, selected.Type,
				selected.Status, selected.ParentId, selected.Tombstone, selected.Author, selected.CreatedAt, selected.RestoredFromRevision, entity.Reference,
				new RevisionReads(new ToolRead("resource_body", new { request = new { resource = "entity", entityId = entity.Reference, revision = request.Revision } })));
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreInspectAsync(McpServer server, [MinLength(1)] string entityId, [Range(1, McpSchemas.MaxSafeInteger)] int revision, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity restore inspection failed.", async store =>
		{
			var impact = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
			var confirmation = confirmations.Issue("entity_restore", ("entityId", entityId), ("revision", revision));
			return new { impact, confirmationToken = confirmation.Token, expiresAt = confirmation.ExpiresAt };
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreAsync(McpServer server, [MinLength(1)] string entityId, [Range(1, McpSchemas.MaxSafeInteger)] int revision, [RegularExpression(McpSchemas.UuidPattern)] string confirmationToken, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity restore failed.", async store =>
		{
			confirmations.Consume(confirmationToken, "entity_restore", ("entityId", entityId), ("revision", revision));
			var target = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
			var head = await store.MaterializeEntityRevisionAsync(entityId, target.HeadRevision, cancellationToken);
			return await store.RestoreEntityRevisionAsync(
				new RestoreEntityRevisionRequest(entityId, revision, head.HeadRevision, ContentHash.ForEntity(head.Title, head.Body)),
				cancellationToken);
		}, cancellationToken);

	// ---- resource list ----

	/// <summary>The entities without a structural owner, as pages of summaries in entity ID order. The other resources of the TypeScript tool are not ported yet.</summary>
	public async Task<CallToolResult> ResourceListAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Orphan list failed.";
		const string oversized = "Orphan list failed. Error details exceed the response budget. No page was returned. Check authorization and restart without continuation.";
		if (request.Resource == "planEntry")
		{
			return await ListPlanEntriesAsync(server, request, cancellationToken);
		}

		if (request.Resource == "context")
		{
			return await ListContextsAsync(server, request, cancellationToken);
		}

		if (request.Resource == "comment")
		{
			return await ListCommentsAsync(server, request, cancellationToken);
		}

		if (request.Resource != "orphanEntity")
		{
			return Failure($"Unsupported resource: {request.Resource}. This release lists the orphanEntity, planEntry, context and comment resources only.", fallback, oversized);
		}

		if (request.Kind is "" || request.IssueId is not null || request.Before is not null || request.All is not null || request.PlanId is not null || request.View is not null || request.Continuation is { Length: 0 or > 2048 })
		{
			return Failure("Invalid resource_list input: kind must not be empty and continuation must have 1 to 2048 characters.", fallback, oversized);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["tool"] = "resource_list",
				["resource"] = "orphanEntity",
				["operation"] = "list",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["kind"] = request.Kind,
				["order"] = "id-asc",
			});
			var after = continuations.Read(request.Continuation, requestHash, "entity_orphans");
			var orphans = (await store.ListOrphansAsync(request.Kind, cancellationToken))
				.Where(entity => after is null || string.CompareOrdinal(entity.Id, after) > 0)
				.OrderBy(entity => entity.Id, StringComparer.Ordinal)
				.ToList();

			CallToolResult ResponseAt(int count) => Result(new JsonObject
			{
				["entities"] = new JsonArray([.. orphans.Take(count).Select(entity => (JsonNode)WithReads(entity))]),
				["nextContinuation"] = count > 0 && count < orphans.Count ? continuations.Issue(requestHash, orphans[count - 1].Id) : null,
			});

			var response = ResponseAt(0);
			for (var count = 1; count <= orphans.Count; count++)
			{
				var candidate = ResponseAt(count);
				if (Size(candidate) > ResponseBudgetBytes)
				{
					if (count == 1)
					{
						throw new InvalidOperationException($"Entity summary exceeds the 65536-byte response budget. No page was returned. Use agent-logbook show {orphans[0].Reference} --json for complete details.");
					}

					break;
				}

				response = candidate;
			}

			return response;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	// ---- next work ----

	private const string NextWorkFallback = "Next-work read failed.";

	/// <summary>The next-in-line available issues of the initiative that contains the scope: the most unblocking first, then by issue ID.</summary>
	public async Task<CallToolResult> EntityNextWorkAsync(McpServer server, [MinLength(1)] string scopeId, CancellationToken cancellationToken, [Range(1, 20)] int limit = 5)
	{
		if (string.IsNullOrEmpty(scopeId) || limit is < 1 or > 20)
		{
			return Failure("Invalid entity_next_work input: scopeId must not be empty and limit must be 1 to 20.", NextWorkFallback, NextWorkFallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var work = await NextWork.ReadAsync(store, scopeId, cancellationToken);
			var candidates = work.Available
				.OrderByDescending(item => item.Unblocks.Count)
				.ThenBy(item => item.Issue.Id, StringComparer.Ordinal)
				.Take(limit)
				.ToList();
			var response = Result(new
			{
				initiative = WithReads(work.Initiative),
				available = candidates.Select(item => new { issue = WithReads(item.Issue), unfinishedUnblockCount = item.Unblocks.Count }),
				counts = new { available = work.Available.Count, blocked = work.Blocked.Count },
				hasMore = work.Available.Count > candidates.Count,
			});
			return Size(response) > ResponseBudgetBytes
				? Failure(
					$"Next-work candidates exceed the response budget. No candidates were returned. Use agent-logbook next-work {work.Initiative.Reference} --json for complete details.",
					NextWorkFallback,
					"Next-work read failed. No candidates were returned. Use agent-logbook next-work <initiative> --json for complete details.")
				: response;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, NextWorkFallback, "Next-work read failed. No candidates were returned. Use agent-logbook next-work <initiative> --json for complete details.");
		}
	}

	/// <summary>An entity summary with the reads that return its body and details.</summary>
	private static JsonObject WithReads(EntityRecord entity)
	{
		var node = (JsonObject)JsonSerializer.SerializeToNode(entity.ToSummary(), Json)!;
		node["reads"] = new JsonObject
		{
			["body"] = new JsonObject
			{
				["tool"] = "resource_body",
				["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "entity", ["entityId"] = entity.Reference } },
			},
			["details"] = new JsonObject { ["command"] = "agent-logbook", ["arguments"] = new JsonArray("show", entity.Reference, "--json") },
		};
		return node;
	}

	// ---- plan tools ----

	private const int DigestLength = 64;

	/// <summary>A Proposed Plan for review: the active entries by group and the digest that confirms exactly this state.</summary>
	public async Task<CallToolResult> PlanPreviewAsync(McpServer server, [MinLength(1)] string planId, CancellationToken cancellationToken)
	{
		const string fallback = "Plan preview failed.";
		if (string.IsNullOrEmpty(planId))
		{
			return Failure("Invalid plan_preview input: planId must not be empty.", fallback, fallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var details = await store.GetEntityDetailsAsync(planId, cancellationToken);
			if (details.Entity.Kind != "plan")
			{
				throw new ToolInputException($"Plan preview requires a Plan: {planId}");
			}

			var proposed = PlanProjection.ProjectProposed(details.Entity, await store.ListPlanEntriesAsync(details.Entity.Id, cancellationToken));
			var plan = new PlanPreview(
				proposed.Reference, proposed.Title, proposed.Goal, proposed.Context, proposed.Current, proposed.HasActiveQuestions, proposed.SnapshotDigest,
				details.Entity.Status, details.Entity.Revision);
			return new CallToolResult
			{
				Content = [new TextContentBlock { Text = FormatPlanPreview(plan) }],
				StructuredContent = JsonSerializer.SerializeToElement(new { plan }, Json),
			};
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	public Task<CallToolResult> PlanConfirmAsync(McpServer server, [MinLength(1)] string planId, [StringLength(64, MinimumLength = 64), RegularExpression("^[a-f0-9]+$")] string snapshotDigest, CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Plan confirmation failed.",
			store => !string.IsNullOrEmpty(planId) && IsDigest(snapshotDigest)
				? store.ConfirmPlanAsync(planId, snapshotDigest, cancellationToken)
				: throw new ToolInputException("Invalid plan_confirm input: planId must not be empty and snapshotDigest must be 64 lower-case hexadecimal characters."),
			cancellationToken);

	public Task<CallToolResult> PlanEntryEntityLinkAsync(McpServer server, [MinLength(1)] string entryId, [MinLength(1)] string targetId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Plan entry link failed.", store => RequireText(entryId, targetId) ? store.LinkPlanEntryEntityAsync(entryId, targetId, cancellationToken) : throw new ToolInputException(PlanEntryInputMessage), cancellationToken);

	public Task<CallToolResult> PlanEntryEntityUnlinkAsync(McpServer server, [MinLength(1)] string entryId, [MinLength(1)] string targetId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Plan entry unlink failed.", store => RequireText(entryId, targetId) ? store.UnlinkPlanEntryEntityAsync(entryId, targetId, cancellationToken) : throw new ToolInputException(PlanEntryInputMessage), cancellationToken);

	private const string PlanEntryInputMessage = "entryId and targetId must not be empty.";

	private static bool IsDigest(string? value) => value is { Length: DigestLength } && value.All(character => character is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

	private static string FormatPlanPreview(PlanPreview plan)
	{
		var sections = new List<string>
		{
			$"# {plan.Title}",
			$"Revision {plan.Revision}",
			$"Snapshot digest: {plan.SnapshotDigest}",
			$"## Goal\n\n{(plan.Goal.Length > 0 ? plan.Goal : "No Goal recorded.")}",
			$"## Context\n\n{(plan.Context.Length > 0 ? plan.Context : "No Context recorded.")}",
		};
		sections.AddRange(plan.Current.Select(group => $"## {group.Title}\n\n{string.Join("\n\n", group.Entries.Select(entry => entry.Body ?? string.Empty))}"));
		return string.Join("\n\n", sections.Where(section => section.Length > 0));
	}

	private sealed record PlanPreview(
		string Reference,
		string Title,
		string Goal,
		string Context,
		IReadOnlyList<PlanCurrentGroup> Current,
		bool HasActiveQuestions,
		string SnapshotDigest,
		string Status,
		int Revision);

	// ---- issue-breakdown tools ----

	/// <summary>Creates a draft. The tool keeps only the fields of its schema, in the order of the schema, as the TypeScript schema does, because the digest covers that order.</summary>
	public Task<CallToolResult> IssueBreakdownCreateAsync(McpServer server, [MinLength(1)] string targetId, System.Text.Json.Nodes.JsonArray issues, CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Issue breakdown creation failed.",
			async store =>
			{
				if (string.IsNullOrEmpty(targetId) || issues is not { Count: > 0 })
				{
					throw new ToolInputException("Invalid issue_breakdown_create input: targetId must not be empty and issues must have at least one issue.");
				}

				var normalized = new System.Text.Json.Nodes.JsonArray();
				foreach (var issue in issues)
				{
					normalized.Add(NormalizeBreakdownIssue(issue));
				}

				var target = await store.GetEntityDetailsAsync(targetId, cancellationToken);
				return new { draft = await store.CreateIssueBreakdownDraftAsync(target.Entity.Id, normalized, cancellationToken) };
			},
			cancellationToken);

	/// <summary>A proposed issue breakdown for review.</summary>
	public async Task<CallToolResult> IssueBreakdownPreviewAsync(McpServer server, [MinLength(1)] string draftId, CancellationToken cancellationToken)
	{
		const string fallback = "Issue breakdown preview failed.";
		try
		{
			if (string.IsNullOrEmpty(draftId))
			{
				throw new ToolInputException("Invalid issue_breakdown_preview input: draftId must not be empty.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var draft = await store.GetIssueBreakdownDraftAsync(draftId, cancellationToken);
			return new CallToolResult
			{
				Content = [new TextContentBlock { Text = FormatIssueBreakdownPreview(draft) }],
				StructuredContent = JsonSerializer.SerializeToElement(new { draft }, Json),
			};
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	public Task<CallToolResult> IssueBreakdownApproveAsync(McpServer server, [MinLength(1)] string draftId, [StringLength(64, MinimumLength = 64), RegularExpression("^[a-f0-9]+$")] string snapshotDigest, CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Issue breakdown approval failed.",
			store => !string.IsNullOrEmpty(draftId) && IsDigest(snapshotDigest)
				? store.ApproveIssueBreakdownDraftAsync(draftId, snapshotDigest, cancellationToken)
				: throw new ToolInputException("Invalid issue_breakdown_approve input: draftId must not be empty and snapshotDigest must be 64 lower-case hexadecimal characters."),
			cancellationToken);

	private static readonly string[] BreakdownIssueFields = ["key", "title", "outcome", "scope", "workMode", "acceptanceCriteria", "parentKey", "planEntryIds", "relationReferences"];
	private static readonly string[] BreakdownRelationFields = ["relationType", "targetId", "targetKey", "targetReference"];

	private static System.Text.Json.Nodes.JsonObject NormalizeBreakdownIssue(System.Text.Json.Nodes.JsonNode? node)
	{
		var source = node as System.Text.Json.Nodes.JsonObject ?? throw new ToolInputException("Invalid issue_breakdown_create input: each issue must be an object.");
		var result = new System.Text.Json.Nodes.JsonObject();
		foreach (var field in BreakdownIssueFields)
		{
			if (!source.TryGetPropertyValue(field, out var value))
			{
				if (field is "parentKey" or "planEntryIds")
				{
					continue;
				}

				throw new ToolInputException($"Invalid issue_breakdown_create input: issue {field} is required.");
			}

			result[field] = field switch
			{
				"scope" or "acceptanceCriteria" or "planEntryIds" => TextArrayNode(value, field),
				"relationReferences" => NormalizeBreakdownRelations(value),
				_ => TextNode(value, field),
			};
		}

		return result;
	}

	private static System.Text.Json.Nodes.JsonArray NormalizeBreakdownRelations(System.Text.Json.Nodes.JsonNode? node)
	{
		var array = node as System.Text.Json.Nodes.JsonArray ?? throw new ToolInputException("Invalid issue_breakdown_create input: relationReferences must be an array.");
		var result = new System.Text.Json.Nodes.JsonArray();
		foreach (var item in array)
		{
			var source = item as System.Text.Json.Nodes.JsonObject ?? throw new ToolInputException("Invalid issue_breakdown_create input: each relation reference must be an object.");
			var relation = new System.Text.Json.Nodes.JsonObject();
			foreach (var field in BreakdownRelationFields)
			{
				if (!source.TryGetPropertyValue(field, out var value))
				{
					if (field == "relationType")
					{
						throw new ToolInputException("Invalid issue_breakdown_create input: relationType is required.");
					}

					continue;
				}

				relation[field] = TextNode(value, field);
			}

			result.Add(relation);
		}

		return result;
	}

	private static System.Text.Json.Nodes.JsonArray TextArrayNode(System.Text.Json.Nodes.JsonNode? node, string field)
	{
		var array = node as System.Text.Json.Nodes.JsonArray ?? throw new ToolInputException($"Invalid issue_breakdown_create input: {field} must be an array.");
		var result = new System.Text.Json.Nodes.JsonArray();
		foreach (var item in array)
		{
			result.Add(TextNode(item, field));
		}

		return result;
	}

	private static System.Text.Json.Nodes.JsonValue TextNode(System.Text.Json.Nodes.JsonNode? node, string field) =>
		node is System.Text.Json.Nodes.JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0
			? System.Text.Json.Nodes.JsonValue.Create(text)
			: throw new ToolInputException($"Invalid issue_breakdown_create input: {field} must be a non-empty string.");

	private static string FormatIssueBreakdownPreview(IssueBreakdownDraft draft)
	{
		static string List(IEnumerable<string> items) => items.Any() ? string.Join("\n", items.Select(item => $"- {item}")) : "- None";
		static IEnumerable<string> Texts(System.Text.Json.Nodes.JsonNode? node) =>
			node is System.Text.Json.Nodes.JsonArray array ? array.Select(item => item?.GetValue<string>() ?? "") : [];
		var sections = new List<string> { $"# Issue breakdown for {draft.TargetReference}", $"Snapshot digest: {draft.SnapshotDigest}" };
		var index = 0;
		foreach (var issue in draft.Issues.OfType<System.Text.Json.Nodes.JsonObject>())
		{
			index++;
			var relations = (issue["relationReferences"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
				.Select(relation => $"{relation["relationType"]?.GetValue<string>()}: {relation["targetKey"]?.GetValue<string>() ?? relation["targetReference"]?.GetValue<string>() ?? "None"}");
			sections.Add(string.Join(
				"\n\n",
				$"## {index}. {issue["title"]?.GetValue<string>()}",
				$"Outcome: {issue["outcome"]?.GetValue<string>()}",
				$"Scope:\n{List(Texts(issue["scope"]))}",
				$"Work mode: {issue["workMode"]?.GetValue<string>()}",
				$"Acceptance criteria:\n{List(Texts(issue["acceptanceCriteria"]))}",
				$"Parent: {issue["parentKey"]?.GetValue<string>() ?? "None"}",
				$"Plan entries:\n{List(Texts(issue["planEntryIds"]))}",
				$"Relations:\n{List(relations)}"));
		}

		return string.Join("\n\n", sections);
	}

	// ---- context tools ----

	public Task<CallToolResult> ContextTermDefineAsync(
		McpServer server,
		[MinLength(1)] string term,
		[MinLength(1)] string definition,
		CancellationToken cancellationToken,
		[MinLength(1)] string? scopeRef = null,
		string[]? avoid = null,
		[Range(1, McpSchemas.MaxSafeInteger)] int? expectedRevision = null,
		[MinLength(1)] string? expectedContentHash = null) =>
		RunEntityToolAsync(
			server,
			"Context term definition failed.",
			store => !string.IsNullOrEmpty(term) && !string.IsNullOrEmpty(definition) && scopeRef is not "" && expectedRevision is null or > 0 && expectedContentHash is not ""
				&& avoid?.Any(string.IsNullOrEmpty) != true
				? store.DefineContextTermAsync(new DefineContextTermRequest(scopeRef, term, definition, avoid, null, expectedRevision, expectedContentHash), cancellationToken)
				: throw new ToolInputException("Invalid context_term_define input: term and definition must not be empty, scopeRef, avoid items and expectedContentHash must not be empty, and expectedRevision must be positive."),
			cancellationToken);

	public Task<CallToolResult> ContextConflictsAsync(McpServer server, CancellationToken cancellationToken, [MinLength(1)] string? query = null, [AllowedValues("all", "initiatives", null)] string? view = null) =>
		RunEntityToolAsync(
			server,
			"Context conflict read failed.",
			store => query is not "" && view is null or "all" or "initiatives"
				? store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(true, query, view), cancellationToken)
				: throw new ToolInputException("Invalid context_conflicts input: query must not be empty and view must be all or initiatives."),
			cancellationToken);

	public async Task<CallToolResult> ContextSearchAsync(
		McpServer server, CancellationToken cancellationToken, [MinLength(1)] string? query = null, [AllowedValues("all", "global", "initiatives", null)] string? view = null, [MinLength(1), MaxLength(2048)] string? continuation = null)
	{
		const string fallback = "Context collection read failed.";
		const string oversized = "Context collection read failed. No page was returned. Check the request and restart without continuation.";
		if (query is "" || view is not (null or "all" or "global" or "initiatives") || continuation is { Length: 0 or > 2048 })
		{
			return Failure("Invalid context_search input: query must not be empty, view must be all, global or initiatives, and continuation must have 1 to 2048 characters.", fallback, oversized);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var trimmed = JavaScriptWhiteSpace.Trim(query ?? string.Empty);
			var selectedView = view ?? "all";
			var directory = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(null, trimmed, selectedView), cancellationToken);
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["operation"] = "context_search",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["query"] = trimmed,
				["view"] = selectedView,
				["order"] = "section-key-asc",
			});
			var after = continuations.Read(continuation, requestHash, "context_search");
			return FormatContextDirectoryPage(directory.Shared, directory.Initiatives, directory.Terms, directory, after, requestHash);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>A page of the merged glossaries. The echo of the query (query, view, conflictsOnly) is set for a search only.</summary>
	private CallToolResult FormatContextDirectoryPage(
		ContextDetails? shared, IReadOnlyList<ContextDetails> initiatives, IReadOnlyList<ContextDirectoryTerm> directoryTerms, QueryContextDirectoryResult? query, string? after, string requestHash)
	{
		var details = (shared is null ? [] : new[] { shared }).Concat(initiatives).ToList();
		var contextsByKey = details.ToDictionary(item => item.Context.Key);
		var items = details
			.Select(item => (
				Section: item == shared ? "shared" : "initiatives",
				Key: JsonSerializer.Serialize(new[] { item == shared ? "shared" : "initiatives", item.Context.Key }, Json),
				Value: (JsonNode)ContextPageSummary(item.Context, item.Terms.Count)))
			.Concat(directoryTerms.Select(term => (
				Section: "terms",
				Key: JsonSerializer.Serialize(new[] { "terms", term.Term.ToLowerInvariant(), term.Term }, Json),
				Value: (JsonNode)ContextTermPageSummary(term, contextsByKey))))
			.Where(item => after is null || string.CompareOrdinal(item.Key, after) > 0)
			.OrderBy(item => item.Key, StringComparer.Ordinal)
			.ToList();

		CallToolResult ResponseAt(int count)
		{
			var page = items.Take(count).ToList();
			var termItems = page.Where(item => item.Section == "terms").Select(item => item.Value).ToList();
			var result = new JsonObject();
			if (query is not null)
			{
				result["query"] = query.Query;
				result["view"] = query.View;
				result["conflictsOnly"] = query.ConflictsOnly;
			}

			foreach (var (key, value) in new JsonObject
			{
				["shared"] = page.FirstOrDefault(item => item.Section == "shared").Value?.DeepClone(),
				["initiatives"] = new JsonArray([.. page.Where(item => item.Section == "initiatives").Select(item => item.Value.DeepClone())]),
				["terms"] = new JsonArray([.. termItems.Select(item => item!.DeepClone())]),
				["duplicateTerms"] = new JsonArray([.. termItems.Where(item => item!["hasDuplicates"]!.GetValue<bool>()).Select(item => (JsonNode)item!["term"]!.GetValue<string>())]),
				["nextContinuation"] = count > 0 && count < items.Count ? continuations.Issue(requestHash, items[count - 1].Key) : null,
			}.ToList())
			{
				result[key] = value?.DeepClone();
			}

			return Result(result);
		}

		const string detailsHint = "agent-logbook context list --json, then agent-logbook context show <scope> --json";
		var response = ResponseAt(0);
		if (Size(response) > ResponseBudgetBytes)
		{
			throw new InvalidOperationException($"Context request metadata exceeds the 65536-byte response budget. No page was returned. Use {detailsHint}.");
		}

		for (var count = 1; count <= items.Count; count++)
		{
			var candidate = ResponseAt(count);
			if (Size(candidate) > ResponseBudgetBytes)
			{
				if (count == 1)
				{
					throw new InvalidOperationException($"Context summary exceeds the 65536-byte response budget. No page was returned. Use {detailsHint} for complete details.");
				}

				break;
			}

			response = candidate;
		}

		return response;
	}

	private static JsonObject ContextPageSummary(ContextRecord context, int termCount)
	{
		var request = new JsonObject { ["resource"] = "context" };
		if (context.ScopeEntityId is { } scopeRef)
		{
			request["scopeRef"] = scopeRef;
		}

		if (context.Revision != 0)
		{
			request["revision"] = context.Revision;
		}

		var arguments = new JsonArray("context", "show");
		if (context.ScopeEntityId is { } scopeEntityId)
		{
			arguments.Add(scopeEntityId);
		}

		arguments.Add("--json");
		return new JsonObject
		{
			["context"] = JsonSerializer.SerializeToNode(ToContextSummary(context), Json),
			["termCount"] = termCount,
			["reads"] = new JsonObject
			{
				["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = new JsonObject { ["request"] = request } },
				["details"] = new JsonObject { ["command"] = "agent-logbook", ["arguments"] = arguments },
			},
		};
	}

	private static JsonObject ContextTermPageSummary(ContextDirectoryTerm term, Dictionary<string, ContextDetails> contextsByKey)
	{
		var sources = new JsonArray();
		foreach (var source in term.Sources)
		{
			var selected = contextsByKey.TryGetValue(source.ContextKey, out var details)
				? details.Terms.FirstOrDefault(item => string.Equals(item.Term.ToLowerInvariant(), term.Term.ToLowerInvariant(), StringComparison.Ordinal))
				: null;
			var request = new JsonObject { ["resource"] = "contextTerm" };
			if (source.ScopeEntityId is { } scopeRef)
			{
				request["scopeRef"] = scopeRef;
			}

			request["term"] = selected?.Term ?? term.Term;
			if (selected is not null)
			{
				request["revision"] = selected.Revision;
			}

			sources.Add(new JsonObject
			{
				["contextKey"] = source.ContextKey,
				["contextTitle"] = source.ContextTitle,
				["scopeKind"] = source.ScopeKind,
				["scopeEntityId"] = source.ScopeEntityId,
				["scopeLabel"] = source.ScopeLabel,
				["avoid"] = new JsonArray([.. source.Avoid.Select(item => (JsonNode)item)]),
				["updatedAt"] = source.UpdatedAt,
				["reads"] = new JsonObject { ["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = new JsonObject { ["request"] = request } } },
			});
		}

		return new JsonObject
		{
			["term"] = term.Term,
			["hasSharedSource"] = term.HasSharedSource,
			["hasDuplicates"] = term.HasDuplicates,
			["hasConflictingDefinitions"] = term.HasConflictingDefinitions,
			["sources"] = sources,
		};
	}

	// ---- relation tools ----

	public Task<CallToolResult> RelationLinkAsync(McpServer server, [MinLength(1)] string fromId, [MinLength(1)] string relationType, [MinLength(1)] string toId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Relation link failed.", store => RequireText(fromId, relationType, toId) ? store.LinkEntitiesAsync(fromId, toId, relationType, cancellationToken) : throw new ToolInputException(RelationInputMessage), cancellationToken);

	public Task<CallToolResult> RelationUnlinkAsync(McpServer server, [MinLength(1)] string fromId, [MinLength(1)] string relationType, [MinLength(1)] string toId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Relation unlink failed.", store => RequireText(fromId, relationType, toId) ? store.UnlinkEntitiesAsync(fromId, toId, relationType, cancellationToken) : throw new ToolInputException(RelationInputMessage), cancellationToken);

	private const string RelationInputMessage = "fromId, relationType and toId must not be empty.";

	private static bool RequireText(params string[] values) => values.All(value => !string.IsNullOrEmpty(value));

	public async Task<CallToolResult> RelationQueryAsync(
		McpServer server, [MinLength(1)] string entityId, CancellationToken cancellationToken, [AllowedValues("incoming", "outgoing", "both", null)] string? direction = null, string[]? types = null, [MinLength(1), MaxLength(2048)] string? continuation = null)
	{
		const string fallback = "Relation page read failed.";
		if (string.IsNullOrEmpty(entityId)
			|| direction is not (null or "incoming" or "outgoing" or "both")
			|| types?.Any(string.IsNullOrEmpty) == true
			|| continuation is { Length: 0 or > 2048 })
		{
			return Failure("Invalid relation_query input: entityId, direction (incoming, outgoing or both), types and continuation (1 to 2048 characters) must be valid.", fallback, fallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var result = await store.QueryEntityRelationsAsync(new QueryEntityRelationsRequest { EntityId = entityId, Direction = direction, Types = types }, cancellationToken);
			var requestHash = PageContinuations.RequestHash(new JsonObject
			{
				["operation"] = "relation_query",
				["projectIdentity"] = scope.ProjectIdentity,
				["workspaceRoot"] = scope.WorkspaceRoot,
				["entityId"] = result.Entity.Id,
				["direction"] = direction ?? "both",
				["types"] = types is null ? null : new JsonArray([.. types.Distinct().Order(StringComparer.Ordinal).Select(type => (JsonNode)type)]),
				["order"] = "section-type-id-asc",
			});
			var after = continuations.Read(continuation, requestHash, "relation_query");
			return FormatRelationPage(result, after, requestHash);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, "Relation page read failed. Use resource_show with resource entity for related entity details.");
		}
	}

	/// <summary>The relations that fit in the response budget after the key of the continuation, in key order, and the token for the rest.</summary>
	private CallToolResult FormatRelationPage(EntityRelations result, string? after, string requestHash)
	{
		var relations = result.Incoming.Select(link => (Direction: "incoming", Link: link))
			.Concat(result.Outgoing.Select(link => (Direction: "outgoing", Link: link)))
			.Select(item => (item.Direction, Edge: (object)item.Link, Key: JsonSerializer.Serialize(new[] { item.Direction, item.Link.RelationType, item.Link.Entity.Id }, Json)));
		var planEntries = result.PlanEntries.Select(entry => (
			Direction: "planEntries",
			Edge: (object)PlanEntryEdge(entry),
			Key: JsonSerializer.Serialize(new[] { "planEntries", "informs", entry.Id }, Json)));
		var remaining = relations.Concat(planEntries)
			.Where(item => after is null || string.CompareOrdinal(item.Key, after) > 0)
			.OrderBy(item => item.Key, StringComparer.Ordinal)
			.ToList();
		var entity = new { result.Entity.Id, result.Entity.Reference, result.Entity.Kind, result.Entity.Revision };

		CallToolResult ResponseAt(int count)
		{
			var page = remaining.Take(count).ToList();
			return Result(new
			{
				entity,
				incoming = page.Where(item => item.Direction == "incoming").Select(item => item.Edge),
				outgoing = page.Where(item => item.Direction == "outgoing").Select(item => item.Edge),
				planEntries = page.Where(item => item.Direction == "planEntries").Select(item => item.Edge),
				nextContinuation = count > 0 && count < remaining.Count ? continuations.Issue(requestHash, remaining[count - 1].Key) : null,
			});
		}

		var response = ResponseAt(0);
		if (Size(response) > ResponseBudgetBytes)
		{
			throw new InvalidOperationException("Relation identity exceeds the 65536-byte response budget. No page was returned.");
		}

		for (var count = 1; count <= remaining.Count; count++)
		{
			var candidate = ResponseAt(count);
			if (Size(candidate) > ResponseBudgetBytes)
			{
				if (count == 1)
				{
					throw new InvalidOperationException(
						$"Relation summary exceeds the 65536-byte response budget. No page was returned. Use resource_show with resource entity and reference {(remaining[0].Edge is EntityRelationLink first ? first.Entity.Reference : result.Entity.Reference)}.");
				}

				break;
			}

			response = candidate;
		}

		return response;
	}

	/// <summary>A Plan entry without its body, and the reads that return its body and details.</summary>
	private static JsonObject PlanEntryEdge(PlanEntryRecord entry)
	{
		var node = (JsonObject)JsonSerializer.SerializeToNode(entry.ToSummary(), Json)!;
		node["reads"] = new JsonObject
		{
			["body"] = new JsonObject
			{
				["tool"] = "resource_body",
				["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "planEntry", ["entryId"] = entry.Reference, ["revision"] = entry.Revision } },
			},
			["details"] = new JsonObject
			{
				["tool"] = "resource_show",
				["arguments"] = new JsonObject { ["request"] = new JsonObject { ["resource"] = "planEntry", ["view"] = "details", ["entryId"] = entry.Reference, ["revision"] = entry.Revision } },
			},
		};
		return node;
	}

	/// <summary>Opens the store of the workspace, runs one entity operation, and returns its result as the tool result. A failure is a tool error with its message.</summary>
	private async Task<CallToolResult> RunEntityToolAsync(McpServer server, string fallback, Func<HttpStore, Task<object?>> operation, CancellationToken cancellationToken)
	{
		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			return Result((await operation(store)) ?? throw new InvalidOperationException("A tool result cannot be null."));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	private Task<CallToolResult> RunEntityToolAsync<T>(McpServer server, string fallback, Func<HttpStore, Task<T>> operation, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, fallback, async store => (object?)await operation(store), cancellationToken);

	private async Task<Scope> ResolveScopeAsync(McpServer server, CancellationToken cancellationToken)
	{
		var workspaceRoot = await ClientWorkspaceRootAsync(server, cancellationToken) ?? options.WorkspaceRoot;
		var identity = options.ProjectIdentity
			?? ProjectIdentityResolver.Resolve(workspaceRoot, options.GetEnvironmentVariable).Identity;
		return new Scope(identity, workspaceRoot);
	}

	// MCP clients still send workspace roots; the TypeScript server reads them, so parity needs them. The SDK marks roots as deprecated.
#pragma warning disable MCP9005
	/// <summary>The first file root of the client. A client without the roots capability, and a failed roots request, give the fallback.</summary>
	private static async Task<string?> ClientWorkspaceRootAsync(McpServer server, CancellationToken cancellationToken)
	{
		if (server.ClientCapabilities?.Roots is null)
		{
			return null;
		}

		try
		{
			var roots = await server.RequestRootsAsync(new ListRootsRequestParams(), cancellationToken);
			return WorkspaceRoots.Select(roots.Roots.Select(root => root.Uri));
		}
		catch (Exception exception) when (exception is McpException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
		{
			return null;
		}
	}
#pragma warning restore MCP9005

	private static CallToolResult Result(object value)
	{
		var node = JsonSerializer.SerializeToNode(value, Json) ?? throw new InvalidOperationException("A tool result cannot be null.");
		return new CallToolResult
		{
			Content = [new TextContentBlock { Text = node.ToJsonString(Json) }],
			StructuredContent = JsonSerializer.SerializeToElement(node, Json),
		};
	}

	/// <summary>An error result. The text of the message is bounded: when it is larger than the budget, the fixed text replaces it.</summary>
	private static CallToolResult Failure(string message, string fallback, string oversized)
	{
		var text = string.IsNullOrEmpty(message) ? fallback : message;
		var result = new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = text }] };
		if (Size(result) > ResponseBudgetBytes)
		{
			result.Content = [new TextContentBlock { Text = oversized }];
		}

		return result;
	}

	private static int Size(CallToolResult result) => System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));

	private sealed record Scope(string ProjectIdentity, string WorkspaceRoot);

	private sealed record ProjectIdentityResult(string ProjectIdentity, string WorkspaceRoot);

	private sealed record EntityShown(EntitySummary Entity, EntityReads Reads);

	private sealed record EntityReads(ToolRead Body, ToolRead Relations, CommandRead Details);

	private sealed record ToolRead(string Tool, object Arguments);

	private sealed record CommandRead(string Command, string[] Arguments);

	private sealed record RevisionReads(ToolRead Body);

	private sealed record EntityRevisionRead(
		string EntityId,
		int TargetRevision,
		int HeadRevision,
		string Title,
		string BodySource,
		string? Category,
		string? Priority,
		string? Type,
		string Status,
		string? ParentId,
		bool? Tombstone,
		string Author,
		string CreatedAt,
		int? RestoredFromRevision,
		string Reference,
		RevisionReads Reads);

	/// <summary>A request that a tool refuses before it calls the API host. The message is safe to show.</summary>
	private sealed class ToolInputException(string message) : Exception(message);
}

/// <summary>The input of <c>resource_show</c>: the entity, planEntry, context, contextTerm and issueBreakdown resources. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceShowRequest
{
	[System.ComponentModel.Description("The resource kind: entity, planEntry, context, contextTerm or issueBreakdown.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "planEntry", "context", "contextTerm", "issueBreakdown")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("issueBreakdown only: show (with draftId) or latest (with targetId).")]
	[System.ComponentModel.DataAnnotations.AllowedValues("show", "latest")]
	public string? Action { get; init; }

	[System.ComponentModel.Description("issueBreakdown show only: the ID of the draft.")]
	public string? DraftId { get; init; }

	[System.ComponentModel.Description("issueBreakdown latest only: the ID, reference, or short reference of the initiative or user story.")]
	public string? TargetId { get; init; }

	[System.ComponentModel.Description("context and contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to read. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the entity. Required for entity.")]
	public string? Reference { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the Plan entry. Required for planEntry.")]
	public string? EntryId { get; init; }

	[System.ComponentModel.Description("Plan entry only: summary (default), or details for the complete metadata in bounded JSON parts.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("summary", "details")]
	public string? View { get; init; }

	[System.ComponentModel.Description("Plan entry details only: the revision to read, from 1. Default: the current revision.")]
	public int? Revision { get; init; }

	[System.ComponentModel.Description("Plan entry details only: the nextOffset of the previous part.")]
	public int? Offset { get; init; }

	[System.ComponentModel.Description("Plan entry details only: the documentHash of the previous part. Required with offset.")]
	public string? DocumentHash { get; init; }
}

/// <summary>The input of <c>resource_list</c>: the entities without a structural owner, the entries of a Plan, and the glossaries. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceListRequest
{
	[System.ComponentModel.Description("The resource kind: orphanEntity, planEntry, context or comment.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("orphanEntity", "planEntry", "context", "comment")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("context only: list (default) for the glossaries, or directory for the merged glossaries and terms.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("list", "directory")]
	public string? View { get; init; }

	[System.ComponentModel.Description("orphanEntity only: only entities of this kind.")]
	public string? Kind { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan. Required for planEntry.")]
	public string? PlanId { get; init; }

	[System.ComponentModel.Description("The nextContinuation of the previous page of the same request.")]
	public string? Continuation { get; init; }

	[System.ComponentModel.Description("comment only: the ID, reference, or short reference of the issue. Required for comment.")]
	public string? IssueId { get; init; }

	[System.ComponentModel.Description("comment only: the nextBefore of the previous (newer) page of the same request.")]
	public string? Before { get; init; }

	[System.ComponentModel.Description("comment only: accepted for compatibility. It does not turn paging off; follow nextBefore.")]
	public bool? All { get; init; }
}

/// <summary>The input of <c>resource_edit</c>: an entity edit or a comment edit. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceEditRequest
{
	[System.ComponentModel.Description("The resource kind: entity or comment.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "comment")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity. Required for entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("comment only: the ID or reference of the comment. Required for comment.")]
	public string? CommentId { get; init; }

	[System.ComponentModel.Description("comment only: the IDs, references, or short references of the issues that the comment mentions. Omit to keep the current ones.")]
	public IReadOnlyList<string>? ReferencedIssueIds { get; init; }

	public string? Title { get; init; }

	public string? Body { get; init; }

	public string? Category { get; init; }

	public string? Priority { get; init; }

	public string? Type { get; init; }

	[System.ComponentModel.Description("The revision that the edit starts from.")]
	public required int ExpectedRevision { get; init; }

	[System.ComponentModel.Description("The content hash that the edit starts from.")]
	public required string ExpectedContentHash { get; init; }
}

/// <summary>The input of <c>resource_delete</c>: inspect an entity, then delete it with the token of the inspection, delete a comment from its revision and content hash, or remove a context term.</summary>
public sealed record ResourceDeleteRequest
{
	[System.ComponentModel.Description("The resource kind: entity, comment or contextTerm.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "comment", "contextTerm")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("entity: inspect returns the impact and a confirmation token; delete needs that token. comment and contextTerm: delete only.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("inspect", "delete")]
	public required string Action { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity. Required for entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("The token of an inspect call. Required for delete of an entity.")]
	public string? ConfirmationToken { get; init; }

	[System.ComponentModel.Description("comment only: the ID or reference of the comment. Required for comment.")]
	public string? CommentId { get; init; }

	[System.ComponentModel.Description("contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to remove. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("comment (required) and contextTerm (optional): the revision that the delete starts from.")]
	public int? ExpectedRevision { get; init; }

	[System.ComponentModel.Description("comment (required) and contextTerm (optional): the content hash that the delete starts from.")]
	public string? ExpectedContentHash { get; init; }
}

/// <summary>The input of <c>resource_history</c>: one revision of an entity, a glossary or a term, and the revision list of a Plan entry or a comment. The other histories are not ported yet.</summary>
public sealed record ResourceHistoryRequest
{
	[System.ComponentModel.Description("The resource kind: entity, planEntry, comment, context or contextTerm.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "planEntry", "comment", "context", "contextTerm")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("context and contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to read. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("comment only: the ID or reference of the comment. Required for comment.")]
	public string? CommentId { get; init; }

	[System.ComponentModel.Description("revision for entity, context and contextTerm; list for planEntry and comment.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("revision", "list")]
	public required string Action { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("entity, context and contextTerm only: the revision to read, from 1.")]
	public int? Revision { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan entry.")]
	public string? EntryId { get; init; }

	[System.ComponentModel.Description("planEntry and comment only: the nextContinuation of the previous page of the same request.")]
	public string? Continuation { get; init; }
}
