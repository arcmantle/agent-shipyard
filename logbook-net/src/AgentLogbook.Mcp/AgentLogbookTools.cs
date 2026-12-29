using AgentLogbook.Core.Json;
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

using AgentLogbook.Core.Output;

namespace AgentLogbook.Mcp;

/// <summary>The tools of this release. Each one is registered in <see cref="AgentLogbookMcp"/>.</summary>
internal sealed partial class AgentLogbookTools(AgentLogbookMcpOptions options)
{
	private readonly ConfirmationTokens confirmations = new(() => DateTimeOffset.UtcNow, options.PersistConfirmations ? Path.Combine(ProjectIdentityResolver.FindWorkspaceRoot(options.WorkspaceRoot), ".agent-logbook", "confirmations") : null);

	/// <summary>The workspace root of the last resolved scope. Large results are written below it.</summary>
	private string resultRoot = ProjectIdentityResolver.FindWorkspaceRoot(options.WorkspaceRoot);

	/// <summary>The most bytes of the text of one tool error. A success result has no bound: a large one goes to a file.</summary>
	private const int ResponseBudgetBytes = 65536;

	private static JsonSerializerOptions Json => McpJson.Result;

	public async Task<CallToolResult> ProjectIdentityAsync(McpServer server, CancellationToken cancellationToken)
	{
		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			return Result(new ProjectIdentityResult(scope.ProjectIdentity, scope.WorkspaceRoot));
		}
		catch (Exception exception) when (exception is ProjectNotRegisteredException or ProjectMapException)
		{
			return Failure(exception.Message, "The project of this folder is not known.", "The project of this folder is not known.");
		}
	}

	private async Task<CallToolResult> ShowOneAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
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
			if (string.IsNullOrEmpty(request.Reference) || request.Action is not null || request.DraftId is not null || request.TargetId is not null || request.ScopeRef is not null || request.Term is not null || request.EntryId is not null || request.View is not null || request.Revision is not null)
			{
				throw new ToolInputException("Invalid resource_show input: an entity needs reference and nothing else.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var details = await store.GetEntityDetailsAsync(request.Reference, cancellationToken);
			var entity = details.Entity;
			var reference = entity.Reference;
			var reads = new EntityReads(
				new ToolRead("resource_body", BodyReadArguments(McpJson.Object(("resource", "entity"), ("entityId", reference)))),
				new ToolRead("relation_query", BatchArguments(McpJson.Object(("entityId", reference)))),
				ToolCommandRead("resource_show", ShowReadArguments(new JsonObject { ["resource"] = "entity", ["reference"] = reference })));
			return Result(new EntityShown(entity.ToSummary(), reads), "resource_show", reference);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, "Resource metadata read failed.", "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or read the entity with the resource_show tool.");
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

			if (request.Resource == "planEntry")
			{
				return await EditPlanEntryAsync(store, request, cancellationToken);
			}

			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release edits the entity, comment and planEntry resources only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.CommentId is not null || request.EntryId is not null || request.ReferencedIssueIds is not null)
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
			return McpJson.Object(("entity", entity));
		}, cancellationToken);

	public Task<CallToolResult> EntityArchiveAsync(McpServer server, [NonEmpty] string entityId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity archive failed.", store => store.ArchiveEntityAsync(entityId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityMoveAsync(McpServer server, [NonEmpty] string entityId, [NonEmpty] string newParentId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity move failed.", store => store.MoveEntityAsync(entityId, newParentId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityStatusAsync(
		McpServer server,
		[NonEmpty] string entityId,
		[NonEmpty]
		[AllowedValues("todo", "in-progress", "blocked", "deferred", "done", "draft", "active", "paused", "ready", "approved", "superseded", "current", "archived", "open", "resolved")]
		[System.ComponentModel.Description("Target status. Valid values by kind: issue (todo, in-progress, blocked, deferred, done); project/epic/version/initiative (draft, active, paused, done); prd (draft, in-progress, approved, superseded); userStory (draft, ready, in-progress, done, superseded); adr (current, superseded, archived); debt (open, resolved, archived); handoff (active, done); plan (draft, in-progress, ready, superseded).")]
		string status,
		CancellationToken cancellationToken) =>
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

			if (request.Resource == "planEntry")
			{
				return await DeletePlanEntryAsync(store, request, cancellationToken);
			}

			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release deletes the entity, comment, planEntry and contextTerm resources only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.CommentId is not null || request.EntryId is not null || request.ScopeRef is not null || request.Term is not null || request.ExpectedRevision is not null || request.ExpectedContentHash is not null)
			{
				throw new ToolInputException("Invalid resource_delete input: an entity needs entityId and takes no commentId, expectedRevision or expectedContentHash.");
			}

			if (request.Action == "inspect")
			{
				var impact = await store.GetEntityDetailsAsync(request.EntityId, cancellationToken);
				var confirmation = confirmations.Issue("entity_delete", ("entityId", request.EntityId));
				return (object)McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
			}

			if (request.Action != "delete" || string.IsNullOrEmpty(request.ConfirmationToken))
			{
				throw new ToolInputException("The delete action needs the confirmationToken of an inspect call.");
			}

			confirmations.Consume(request.ConfirmationToken, "entity_delete", ("entityId", request.EntityId));
			return await store.DeleteEntityAsync(request.EntityId, cancellationToken);
		}, cancellationToken);

	/// <summary>The saved revisions of an instruction source: metadata only. The text of a revision is read with <c>resource_body</c> and its revision.</summary>
	private Task<CallToolResult> ReadInstructionSourceHistoryAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource history read failed.", async store =>
		{
			if (string.IsNullOrEmpty(request.Key) || request.Action is not ("list" or "revision") || (request.Action == "revision") != (request.Revision is > 0)
				|| request.EntityId is not null || request.EntryId is not null || request.ScopeRef is not null || request.Term is not null || request.CommentId is not null)
			{
				throw new ToolInputException("Invalid resource_history input: an instructionSource needs key and action list, or key, action revision and a positive revision.");
			}

			if (request.Action == "list")
			{
				var history = await store.ListInstructionHistoryAsync(options.ToolVersion, request.Key, cancellationToken);
				return new InstructionSourceHistoryRead(history.Version, history.Key, [.. history.Revisions.OrderBy(revision => revision.Source.Revision).Select(revision => new InstructionSourceRevisionMeta(revision.Key, revision.Kind, revision.Source))]);
			}

			var selected = await store.ReadInstructionRevisionAsync(options.ToolVersion, request.Key, request.Revision!.Value, cancellationToken);
			return new InstructionSourceRevisionRead(
				selected.Version, selected.Key, selected.Kind, selected.Source,
				new RevisionReads(new ToolRead("resource_body", BodyReadArguments(McpJson.Object(("resource", "instructionSource"), ("key", selected.Key), ("revision", request.Revision))))));
		}, cancellationToken);

	private Task<CallToolResult> ResourceHistoryOneAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken) =>
		request.Resource == "planEntry"
			? ListPlanEntryHistoryAsync(server, request, cancellationToken)
			: request.Resource is "context" or "contextTerm"
			? ReadContextRevisionAsync(server, request, cancellationToken)
			: request.Resource == "comment"
			? ListCommentHistoryAsync(server, request, cancellationToken)
			: request.Resource == "instructionSource"
			? ReadInstructionSourceHistoryAsync(server, request, cancellationToken)
			: RunEntityToolAsync(server, "Resource history read failed.", async store =>
		{
			if (request.Resource != "entity" || request.Action != "revision")
			{
				throw new ToolInputException($"Unsupported history request: {request.Resource} {request.Action}. This release reads entity, context, contextTerm and instructionSource revisions and Plan entry and comment histories only.");
			}

			if (string.IsNullOrEmpty(request.EntityId) || request.Revision is not > 0 || request.EntryId is not null || request.ScopeRef is not null || request.Term is not null)
			{
				throw new ToolInputException("Invalid resource_history input: an entity revision needs entityId and a positive revision.");
			}

			var entity = (await store.GetEntityDetailsAsync(request.EntityId, cancellationToken)).Entity;
			var selected = await store.MaterializeEntityRevisionAsync(request.EntityId, request.Revision.Value, cancellationToken);
			return new EntityRevisionRead(
				selected.EntityId, selected.TargetRevision, selected.HeadRevision, selected.Title, selected.BodySource, selected.Category, selected.Priority, selected.Type,
				selected.Status, selected.ParentId, selected.Tombstone, selected.Author, selected.CreatedAt, selected.RestoredFromRevision, entity.Reference,
				new RevisionReads(new ToolRead("resource_body", BodyReadArguments(McpJson.Object(("resource", "entity"), ("entityId", entity.Reference), ("revision", request.Revision))))));
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreInspectAsync(McpServer server, [NonEmpty] string entityId, [Range(1, McpSchemas.MaxSafeInteger)] int revision, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity restore inspection failed.", async store =>
		{
			var impact = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
			var confirmation = confirmations.Issue("entity_restore", ("entityId", entityId), ("revision", revision));
			return McpJson.Object(("impact", impact), ("confirmationToken", confirmation.Token), ("expiresAt", confirmation.ExpiresAt));
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreAsync(McpServer server, [NonEmpty] string entityId, [Range(1, McpSchemas.MaxSafeInteger)] int revision, [RegularExpression(McpSchemas.UuidPattern)] string confirmationToken, CancellationToken cancellationToken) =>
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

	/// <summary>The entities without a structural owner, in entity ID order.</summary>
	private async Task<CallToolResult> ResourceListOneAsync(McpServer server, ResourceListRequest request, CancellationToken cancellationToken)
	{
		const string fallback = "Orphan list failed.";
		const string oversized = "Orphan list failed. Check authorization.";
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

		if (request.Resource == "entity")
		{
			return await ListEntitiesAsync(server, request, cancellationToken);
		}

		if (request.Resource is "tenant" or "instructionSource")
		{
			return await ListCatalogAsync(server, request, cancellationToken);
		}

		if (request.Resource != "orphanEntity")
		{
			return Failure($"Unsupported resource: {request.Resource}. This release lists the entity, orphanEntity, planEntry, context, comment, tenant and instructionSource resources only.", fallback, oversized);
		}

		if (request.Kind is "" || request.IssueId is not null || request.PlanId is not null || request.View is not null || request.Statuses is not null || request.ParentId is not null || request.Limit is not null)
		{
			return Failure("Invalid resource_list input: kind must not be empty.", fallback, oversized);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var orphans = (await store.ListOrphansAsync(request.Kind, cancellationToken))
				.OrderBy(entity => entity.Id, StringComparer.Ordinal)
				.ToList();

			return Result(new JsonObject { ["entities"] = new JsonArray([.. orphans.Select(entity => (JsonNode)WithReads(entity))]) }, "resource_list", "orphans");
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	// ---- next work ----

	private const string NextWorkFallback = "Next-work read failed.";

	/// <summary>
	/// The next-in-line available issues of the initiative that contains the scope (at most <paramref name="limit"/>), and every blocked issue with its open blockers.
	/// Both lists sort the most unblocking first, then by issue ID. Each item names the issues that it unblocks.
	/// </summary>
	private async Task<CallToolResult> EntityNextWorkOneAsync(McpServer server, [NonEmpty] string scopeId, CancellationToken cancellationToken, [Range(1, 20)] int limit = 5, bool waves = false)
	{
		if (string.IsNullOrEmpty(scopeId) || limit is < 1 or > 20)
		{
			return Failure("Invalid entity_next_work input: scopeId must not be empty and limit must be 1 to 20.", NextWorkFallback, NextWorkFallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var work = await NextWork.ReadAsync(store, scopeId, cancellationToken);
			static IEnumerable<NextWorkItem> Sorted(IEnumerable<NextWorkItem> items) => items
				.OrderByDescending(item => item.Unblocks.Count)
				.ThenBy(item => item.Issue.Id, StringComparer.Ordinal);
			static JsonObject Item(NextWorkItem item) => McpJson.Object(("issue", WithReads(item.Issue)), ("unfinishedUnblockCount", item.Unblocks.Count), ("blockers", item.Blockers), ("unblocks", item.Unblocks));
			var candidates = Sorted(work.Available).Take(limit).ToList();
			var answer = McpJson.Object(
				("initiative", WithReads(work.Initiative)),
				("available", McpJson.List(candidates.Select(Item))),
				("blocked", McpJson.List(Sorted(work.Blocked).Select(Item))),
				("counts", McpJson.Object(("available", work.Available.Count), ("blocked", work.Blocked.Count))),
				("hasMore", work.Available.Count > candidates.Count));
			if (waves)
			{
				var plan = work.PlanWaves();
				answer["waves"] = McpJson.List(plan.Waves.Select(wave => (JsonNode?)McpJson.List(wave.Select(reference => (JsonNode?)JsonValue.Create(reference)))));
				answer["unplaced"] = McpJson.List(plan.Unplaced.Select(reference => (JsonNode?)JsonValue.Create(reference)));
			}

			return Result(answer, "entity_next_work", scopeId);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, NextWorkFallback, "Next-work read failed. No candidates were returned. Check the scope, or read the initiative with the initiative_bundle tool.");
		}
	}

	/// <summary>An entity summary with the reads that return its body and details.</summary>
	private static JsonObject WithReads(EntityRecord entity) => WithReads(entity.ToSummary());

	/// <summary>An entity summary with the reads that return its body and details.</summary>
	private static JsonObject WithReads(EntitySummary entity)
	{
		var node = (JsonObject)JsonTypes.SerializeToNode(entity, Json)!;
		node["reads"] = new JsonObject
		{
			["body"] = new JsonObject
			{
				["tool"] = "resource_body",
				["arguments"] = BodyReadArguments(new JsonObject { ["resource"] = "entity", ["entityId"] = entity.Reference }),
			},
			["details"] = ToolCommandNode("resource_show", ShowReadArguments(new JsonObject { ["resource"] = "entity", ["reference"] = entity.Reference })),
		};
		return node;
	}

	// ---- plan tools ----

	private const int DigestLength = 64;

	/// <summary>A Proposed Plan for review: the active entries by group and the digest that confirms exactly this state.</summary>
	public async Task<CallToolResult> PlanPreviewAsync(McpServer server, [NonEmpty] string planId, CancellationToken cancellationToken)
	{
		const string fallback = "Plan preview failed.";
		if (string.IsNullOrEmpty(planId))
		{
			return Failure("Invalid plan_preview input: planId must not be empty.", fallback, fallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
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
				StructuredContent = JsonTypes.SerializeToElement(new JsonObject { ["plan"] = JsonTypes.SerializeToNode(plan, Json) }, Json),
			};
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	public Task<CallToolResult> PlanConfirmAsync(McpServer server, [NonEmpty] string planId, [StringLength(64, MinimumLength = 64), RegularExpression("^[a-f0-9]+$")] string snapshotDigest, CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Plan confirmation failed.",
			store => !string.IsNullOrEmpty(planId) && IsDigest(snapshotDigest)
				? store.ConfirmPlanAsync(planId, snapshotDigest, cancellationToken)
				: throw new ToolInputException("Invalid plan_confirm input: planId must not be empty and snapshotDigest must be 64 lower-case hexadecimal characters."),
			cancellationToken);

	public Task<CallToolResult> PlanEntryEntityLinkAsync(McpServer server, [NonEmpty] string entryId, [NonEmpty] string targetId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Plan entry link failed.", store => RequireText(entryId, targetId) ? store.LinkPlanEntryEntityAsync(entryId, targetId, cancellationToken) : throw new ToolInputException(PlanEntryInputMessage), cancellationToken);

	public Task<CallToolResult> PlanEntryEntityUnlinkAsync(McpServer server, [NonEmpty] string entryId, [NonEmpty] string targetId, CancellationToken cancellationToken) =>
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

	internal sealed record PlanPreview(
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

	/// <summary>Creates a draft. The tool keeps only the fields of its schema, in the order of the schema, because the digest covers that order.</summary>
	public Task<CallToolResult> IssueBreakdownCreateAsync(McpServer server, [NonEmpty] string targetId, System.Text.Json.Nodes.JsonArray issues, CancellationToken cancellationToken) =>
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
					normalized.Add((JsonNode?)NormalizeBreakdownIssue(issue));
				}

				var target = await store.GetEntityDetailsAsync(targetId, cancellationToken);
				return McpJson.Object(("draft", await store.CreateIssueBreakdownDraftAsync(target.Entity.Id, normalized, cancellationToken)));
			},
			cancellationToken);

	/// <summary>A proposed issue breakdown for review.</summary>
	public async Task<CallToolResult> IssueBreakdownPreviewAsync(McpServer server, [NonEmpty] string draftId, CancellationToken cancellationToken)
	{
		const string fallback = "Issue breakdown preview failed.";
		try
		{
			if (string.IsNullOrEmpty(draftId))
			{
				throw new ToolInputException("Invalid issue_breakdown_preview input: draftId must not be empty.");
			}

			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var draft = await store.GetIssueBreakdownDraftAsync(draftId, cancellationToken);
			return new CallToolResult
			{
				Content = [new TextContentBlock { Text = FormatIssueBreakdownPreview(draft) }],
				StructuredContent = JsonTypes.SerializeToElement(new JsonObject { ["draft"] = JsonTypes.SerializeToNode(draft, Json) }, Json),
			};
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	public Task<CallToolResult> IssueBreakdownApproveAsync(McpServer server, [NonEmpty] string draftId, [StringLength(64, MinimumLength = 64), RegularExpression("^[a-f0-9]+$")] string snapshotDigest, CancellationToken cancellationToken) =>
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

			result.Add((JsonNode?)relation);
		}

		return result;
	}

	private static System.Text.Json.Nodes.JsonArray TextArrayNode(System.Text.Json.Nodes.JsonNode? node, string field)
	{
		var array = node as System.Text.Json.Nodes.JsonArray ?? throw new ToolInputException($"Invalid issue_breakdown_create input: {field} must be an array.");
		var result = new System.Text.Json.Nodes.JsonArray();
		foreach (var item in array)
		{
			result.Add((JsonNode?)TextNode(item, field));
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
		[NonEmpty] string term,
		[NonEmpty] string definition,
		CancellationToken cancellationToken,
		[NonEmpty] string? scopeRef = null,
		string[]? avoid = null,
		[Range(1, McpSchemas.MaxSafeInteger)] int? expectedRevision = null,
		[NonEmpty] string? expectedContentHash = null) =>
		RunEntityToolAsync(
			server,
			"Context term definition failed.",
			store => !string.IsNullOrEmpty(term) && !string.IsNullOrEmpty(definition) && scopeRef is not "" && expectedRevision is null or > 0 && expectedContentHash is not ""
				&& avoid?.Any(string.IsNullOrEmpty) != true
				? store.DefineContextTermAsync(new DefineContextTermRequest(scopeRef, term, definition, avoid, null, expectedRevision, expectedContentHash), cancellationToken)
				: throw new ToolInputException("Invalid context_term_define input: term and definition must not be empty, scopeRef, avoid items and expectedContentHash must not be empty, and expectedRevision must be positive."),
			cancellationToken);

	private Task<CallToolResult> ContextConflictsOneAsync(McpServer server, CancellationToken cancellationToken, [NonEmpty] string? query = null, [AllowedValues("all", "initiatives", null)] string? view = null) =>
		RunEntityToolAsync(
			server,
			"Context conflict read failed.",
			store => query is not "" && view is null or "all" or "initiatives"
				? store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(true, query, view), cancellationToken)
				: throw new ToolInputException("Invalid context_conflicts input: query must not be empty and view must be all or initiatives."),
			cancellationToken);

	private async Task<CallToolResult> ContextSearchOneAsync(
		McpServer server, CancellationToken cancellationToken, [NonEmpty] string? query = null, [AllowedValues("all", "global", "initiatives", null)] string? view = null, bool termsOnly = false)
	{
		const string fallback = "Context collection read failed.";
		const string oversized = "Context collection read failed. Check the request.";
		if (query is "" || view is not (null or "all" or "global" or "initiatives"))
		{
			return Failure("Invalid context_search input: query must not be empty, and view must be all, global or initiatives.", fallback, oversized);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var trimmed = JavaScriptWhiteSpace.Trim(query ?? string.Empty);
			var selectedView = view ?? "all";
			var directory = await store.QueryContextDirectoryAsync(new QueryContextDirectoryRequest(null, trimmed, selectedView), cancellationToken);
			return FormatContextDirectory(directory.Shared, directory.Initiatives, directory.Terms, directory, termsOnly);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, oversized);
		}
	}

	/// <summary>
	/// The merged glossaries. The echo of the query (query, view, conflictsOnly) is set for a search only. <paramref name="termsOnly"/> leaves out the
	/// glossary sections (shared and initiatives): the result then has the echo, terms and duplicateTerms only.
	/// </summary>
	internal CallToolResult FormatContextDirectory(
		ContextDetails? shared, IReadOnlyList<ContextDetails> initiatives, IReadOnlyList<ContextDirectoryTerm> directoryTerms, QueryContextDirectoryResult? query, bool termsOnly = false)
	{
		var details = (shared is null ? [] : new[] { shared }).Concat(initiatives).ToList();
		var contextsByKey = details.ToDictionary(item => item.Context.Key);
		var items = details
			.Select(item => (
				Section: item == shared ? "shared" : "initiatives",
				Key: JsonTypes.Serialize(new[] { item == shared ? "shared" : "initiatives", item.Context.Key }, Json),
				Value: (JsonNode)ContextPageSummary(item.Context, item.Terms.Count)))
			.Concat(directoryTerms.Select(term => (
				Section: "terms",
				Key: JsonTypes.Serialize(new[] { "terms", term.Term.ToLowerInvariant(), term.Term }, Json),
				Value: (JsonNode)ContextTermPageSummary(term, contextsByKey))))
			.OrderBy(item => item.Key, StringComparer.Ordinal)
			.ToList();

		var termItems = items.Where(item => item.Section == "terms").Select(item => item.Value).ToList();
		var result = new JsonObject();
		if (query is not null)
		{
			result["query"] = query.Query;
			result["view"] = query.View;
			result["conflictsOnly"] = query.ConflictsOnly;
		}

		foreach (var (key, value) in new JsonObject
		{
			["shared"] = items.FirstOrDefault(item => item.Section == "shared").Value?.DeepClone(),
			["initiatives"] = new JsonArray([.. items.Where(item => item.Section == "initiatives").Select(item => item.Value.DeepClone())]),
			["terms"] = new JsonArray([.. termItems.Select(item => item!.DeepClone())]),
			["duplicateTerms"] = new JsonArray([.. termItems.Where(item => item!["hasDuplicates"]!.GetValue<bool>()).Select(item => (JsonNode)item!["term"]!.GetValue<string>())]),
		}.ToList())
		{
			if (termsOnly && key is "shared" or "initiatives")
			{
				continue;
			}

			result[key] = value?.DeepClone();
		}

		return Result(result, "context_search");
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

		var showRequest = new JsonObject { ["resource"] = "context" };
		if (context.ScopeEntityId is { } scopeEntityId)
		{
			showRequest["scopeRef"] = scopeEntityId;
		}

		return new JsonObject
		{
			["context"] = JsonTypes.SerializeToNode(ToContextSummary(context), Json),
			["termCount"] = termCount,
			["reads"] = new JsonObject
			{
				["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = BodyReadArguments(request) },
				["details"] = ToolCommandNode("resource_show", ShowReadArguments(showRequest)),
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

			sources.Add((JsonNode)new JsonObject
			{
				["contextKey"] = source.ContextKey,
				["contextTitle"] = source.ContextTitle,
				["scopeKind"] = source.ScopeKind,
				["scopeEntityId"] = source.ScopeEntityId,
				["scopeLabel"] = source.ScopeLabel,
				["avoid"] = new JsonArray([.. source.Avoid.Select(item => (JsonNode)item)]),
				["updatedAt"] = source.UpdatedAt,
				["reads"] = new JsonObject { ["body"] = new JsonObject { ["tool"] = "resource_body", ["arguments"] = BodyReadArguments(request) } },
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

	public Task<CallToolResult> RelationLinkAsync(McpServer server, [NonEmpty] string fromId, [NonEmpty] string relationType, [NonEmpty] string toId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Relation link failed.", store => RequireText(fromId, relationType, toId) ? store.LinkEntitiesAsync(fromId, toId, relationType, cancellationToken) : throw new ToolInputException(RelationInputMessage), cancellationToken);

	public Task<CallToolResult> RelationUnlinkAsync(McpServer server, [NonEmpty] string fromId, [NonEmpty] string relationType, [NonEmpty] string toId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Relation unlink failed.", store => RequireText(fromId, relationType, toId) ? store.UnlinkEntitiesAsync(fromId, toId, relationType, cancellationToken) : throw new ToolInputException(RelationInputMessage), cancellationToken);

	private const string RelationInputMessage = "fromId, relationType and toId must not be empty.";

	private static bool RequireText(params string[] values) => values.All(value => !string.IsNullOrEmpty(value));

	private async Task<CallToolResult> RelationQueryOneAsync(
		McpServer server, [NonEmpty] string entityId, CancellationToken cancellationToken, [AllowedValues("incoming", "outgoing", "both", null)] string? direction = null, string[]? types = null)
	{
		const string fallback = "Relation page read failed.";
		if (string.IsNullOrEmpty(entityId)
			|| direction is not (null or "incoming" or "outgoing" or "both")
			|| types?.Any(string.IsNullOrEmpty) == true)
		{
			return Failure("Invalid relation_query input: entityId, direction (incoming, outgoing or both) and types must be valid.", fallback, fallback);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
			var result = await store.QueryEntityRelationsAsync(new QueryEntityRelationsRequest { EntityId = entityId, Direction = direction, Types = types }, cancellationToken);
			return FormatRelations(result);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, "Relation page read failed. Use resource_show with resource entity for related entity details.");
		}
	}

	/// <summary>All relations of the entity, in key order.</summary>
	private CallToolResult FormatRelations(EntityRelations result)
	{
		var relations = result.Incoming.Select(link => (Direction: "incoming", Link: link))
			.Concat(result.Outgoing.Select(link => (Direction: "outgoing", Link: link)))
			.Select(item => (item.Direction, Edge: (object)item.Link, Key: JsonTypes.Serialize(new[] { item.Direction, item.Link.RelationType, item.Link.Entity.Id }, Json)));
		var planEntries = result.PlanEntries.Select(entry => (
			Direction: "planEntries",
			Edge: (object)PlanEntryEdge(entry),
			Key: JsonTypes.Serialize(new[] { "planEntries", "informs", entry.Id }, Json)));
		var remaining = relations.Concat(planEntries)
			.OrderBy(item => item.Key, StringComparer.Ordinal)
			.ToList();
		var entity = McpJson.Object(("id", result.Entity.Id), ("reference", result.Entity.Reference), ("kind", result.Entity.Kind), ("revision", result.Entity.Revision));

		return Result(McpJson.Object(
			("entity", entity),
			("incoming", McpJson.List(remaining.Where(item => item.Direction == "incoming").Select(item => item.Edge))),
			("outgoing", McpJson.List(remaining.Where(item => item.Direction == "outgoing").Select(item => item.Edge))),
			("planEntries", McpJson.List(remaining.Where(item => item.Direction == "planEntries").Select(item => item.Edge)))), "relation_query", result.Entity.Reference);
	}

	/// <summary>A Plan entry without its body, and the reads that return its body and details.</summary>
	private static JsonObject PlanEntryEdge(PlanEntryRecord entry)
	{
		var node = (JsonObject)JsonTypes.SerializeToNode(entry.ToSummary(), Json)!;
		node["reads"] = new JsonObject
		{
			["body"] = new JsonObject
			{
				["tool"] = "resource_body",
				["arguments"] = BodyReadArguments(new JsonObject { ["resource"] = "planEntry", ["entryId"] = entry.Reference, ["revision"] = entry.Revision }),
			},
			["details"] = new JsonObject
			{
				["tool"] = "resource_show",
				["arguments"] = ShowReadArguments(new JsonObject { ["resource"] = "planEntry", ["view"] = "details", ["entryId"] = entry.Reference, ["revision"] = entry.Revision }),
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
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			var store = lease.Store;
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
		// The reads of one batch share the scope: the host is asked for its roots once.
		if (batch.Value is { } shared)
		{
			return shared.Scope ??= await ResolveNewScopeAsync(server, cancellationToken);
		}

		return await ResolveNewScopeAsync(server, cancellationToken);
	}

	private async Task<Scope> ResolveNewScopeAsync(McpServer server, CancellationToken cancellationToken)
	{
		// The host lists its roots in its own order. Antigravity started from the home folder lists the home folder first and the added folders after it,
		// so the first root that has a project decides, not the first root. The folder of the host environment follows the roots.
		// The folder of the process is used only when the host names no folder at all: a host can start the process in any folder.
		var candidates = (await ClientWorkspaceRootsAsync(server, cancellationToken))
			.Concat([HostWorkspaceFolder()])
			.OfType<string>()
			.DistinctBy(ProjectMap.Normalize)
			.ToList();
		if (candidates.Count == 0)
		{
			candidates.Add(options.WorkspaceRoot);
		}

		var workspaceRoot = options.ProjectIdentity is not null
			? candidates[0]
			: candidates.FirstOrDefault(candidate => ProjectIdentityResolver.TryResolve(candidate, options.GetEnvironmentVariable) is not null) ?? candidates[0];
		if (options.ProjectIdentity is null && candidates.Count > 1 && ProjectIdentityResolver.TryResolve(workspaceRoot, options.GetEnvironmentVariable) is null)
		{
			var map = ProjectIdentityResolver.OpenMap(options.GetEnvironmentVariable);
			throw new ProjectChoiceNeededException([.. candidates.Select(candidate => new SessionFolder(ProjectMap.Normalize(candidate), map.IsBlocked(candidate)))]);
		}

		var resolution = ResolveProject(workspaceRoot, options.ProjectIdentity);
		resultRoot = ProjectIdentityResolver.FindWorkspaceRoot(workspaceRoot);
		return new Scope(resolution.Identity, workspaceRoot, resolution.Alias, resolution.Login, resolution.Tenant);
	}

	/// <summary>The variables in which a host names the folder of its session. Claude Code sets the first; the Copilot CLI starts the server in the plugin folder and sets the second.</summary>
	private static readonly string[] HostWorkspaceVariables = ["CLAUDE_PROJECT_DIR", "COPILOT_SESSION_CWD"];

	/// <summary>The folder that the host names in its environment, when the host sent no root. It is used before the folder of the process, which a host can set to any folder.</summary>
	private string? HostWorkspaceFolder() =>
		!options.ReadHostFolder ? null : HostWorkspaceVariables.Select(options.GetEnvironmentVariable).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && Directory.Exists(value));

	private const string NoCommandLineFallback =
		" Stop and tell the user that this folder has no project. Do not switch to the alog command line for this task: it does not find the project by another way.";

	private ProjectIdentityResolution ResolveProject(string workspaceRoot, string? projectOption)
	{
		try
		{
			return ProjectIdentityResolver.Resolve(workspaceRoot, options.GetEnvironmentVariable, projectOption);
		}
		catch (ProjectNotRegisteredException exception)
		{
			throw new ProjectMapException(exception.Message + NoCommandLineFallback, exception);
		}
		catch (ProjectBlockedException exception)
		{
			throw new ProjectMapException(exception.Message + NoCommandLineFallback, exception);
		}
	}

	// MCP clients still send workspace roots, and the server reads them. The SDK marks roots as deprecated.
#pragma warning disable MCP9005
	/// <summary>The file roots of the client. A client without the roots capability, and a failed roots request, have none.</summary>
	private static async Task<IReadOnlyList<string>> ClientWorkspaceRootsAsync(McpServer server, CancellationToken cancellationToken)
	{
		if (server.ClientCapabilities?.Roots is null)
		{
			return [];
		}

		try
		{
			var roots = await server.RequestRootsAsync(new ListRootsRequestParams(), cancellationToken);
			return WorkspaceRoots.SelectAll(roots.Roots.Select(root => root.Uri));
		}
		catch (Exception exception) when (exception is McpException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
		{
			return [];
		}
	}
#pragma warning restore MCP9005

	/// <summary>
	/// A result. Text above <see cref="ResultFile.InlineThresholdBytes"/> goes to a file in <c>.agent-logbook/out/</c> of the workspace,
	/// and the result is the description of that file, so a large result does not fill the chat.
	/// </summary>
	private CallToolResult Result(object value, string command = "result", string? subject = null)
	{
		var node = JsonTypes.SerializeToNode(value, Json) ?? throw new InvalidOperationException("A tool result cannot be null.");
		if (ResultFile.WriteIfLarge(resultRoot, command, node.ToJsonString(Json), "json", subject) is { } file)
		{
			node = new JsonObject { ["file"] = new JsonObject { ["path"] = file.Path, ["bytes"] = file.Bytes, ["lines"] = file.Lines, ["format"] = file.Format } };
		}

		return ToResult(node);
	}

	/// <summary>The arguments of a <c>resource_body</c> read of one resource: the batch form with one item.</summary>
	private static JsonObject BodyReadArguments(JsonObject item) => new() { ["request"] = new JsonObject { ["requests"] = new JsonArray((JsonNode)item) } };

	private static CallToolResult ToResult(JsonNode node) => new()
	{
		Content = [new TextContentBlock { Text = node.ToJsonString(Json) }],
		StructuredContent = JsonTypes.SerializeToElement(node, Json),
	};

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

	private static int Size(CallToolResult result) => System.Text.Encoding.UTF8.GetByteCount(JsonTypes.Serialize(result, McpJsonUtilities.DefaultOptions));

	internal sealed record Scope(
		string ProjectIdentity,
		string WorkspaceRoot,
		string? Alias = null,
		string? Login = null,
		string? Tenant = null);

	internal sealed record ProjectIdentityResult(string ProjectIdentity, string WorkspaceRoot);

	internal sealed record EntityShown(EntitySummary Entity, EntityReads Reads);

	internal sealed record EntityReads(ToolRead Body, ToolRead Relations, CommandRead Details);

	internal sealed record ToolRead(string Tool, object Arguments);

	internal sealed record CommandRead(string Command, string[] Arguments);

	/// <summary>The command line that runs <paramref name="tool"/> with <paramref name="arguments"/>: <c>alog tool &lt;tool&gt; &lt;json&gt;</c>.</summary>
	private static CommandRead ToolCommandRead(string tool, JsonObject arguments) => new("alog", ["tool", tool, arguments.ToJsonString()]);

	/// <summary>The same command line as <see cref="ToolCommandRead"/>, as a JSON object.</summary>
	private static JsonObject ToolCommandNode(string tool, JsonObject arguments) =>
		new() { ["command"] = "alog", ["arguments"] = new JsonArray("tool", tool, arguments.ToJsonString()) };

	internal sealed record RevisionReads(ToolRead Body);

	internal sealed record InstructionSourceRevisionMeta(string Key, string Kind, InstructionSource Source);

	internal sealed record InstructionSourceHistoryRead(string Version, string Key, IReadOnlyList<InstructionSourceRevisionMeta> Revisions);

	internal sealed record InstructionSourceRevisionRead(string Version, string Key, string Kind, InstructionSource Source, RevisionReads Reads);

	internal sealed record EntityRevisionRead(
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

/// <summary>The input of <c>resource_show</c>: the reads to make.</summary>
public sealed record ResourceShowBatchRequest
{
	[System.ComponentModel.Description("The reads to make, from 1 to 20. Each item names one resource and its identifiers. The result has one item for each, in the same order.")]
	public required List<ResourceShowRequest> Requests { get; init; }
}

/// <summary>One read of <c>resource_show</c>: the entity, planEntry, context, contextTerm and issueBreakdown resources.</summary>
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

	[System.ComponentModel.Description("Plan entry only: summary (default), or details for the complete metadata as JSON.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("summary", "details")]
	public string? View { get; init; }

	[System.ComponentModel.Description("Plan entry details only: the revision to read, from 1. Default: the current revision.")]
	public int? Revision { get; init; }
}

/// <summary>The input of <c>resource_list</c>: the entities without a structural owner, the entries of a Plan, and the glossaries.</summary>
public sealed record ResourceListRequest
{
	[System.ComponentModel.Description("The resource kind: entity, orphanEntity, planEntry, context, comment, tenant or instructionSource.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "orphanEntity", "planEntry", "context", "comment", "tenant", "instructionSource")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("context only: list (default) for the glossaries, or directory for the merged glossaries and terms.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("list", "directory")]
	public string? View { get; init; }

	[System.ComponentModel.Description("entity (required) or orphanEntity (optional): only entities of this kind.")]
	public string? Kind { get; init; }

	[System.ComponentModel.Description("entity only: only entities with one of these statuses.")]
	public string[]? Statuses { get; init; }

	[System.ComponentModel.Description("entity only: only entities under this structural parent (ID, reference, or short reference).")]
	public string? ParentId { get; init; }

	[System.ComponentModel.Description("entity only: the largest number of entities to return.")]
	[System.ComponentModel.DataAnnotations.Range(1, McpSchemas.MaxSafeInteger)]
	public int? Limit { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan. Required for planEntry.")]
	public string? PlanId { get; init; }

	[System.ComponentModel.Description("comment only: the ID, reference, or short reference of the issue. Required for comment.")]
	public string? IssueId { get; init; }
}

/// <summary>The input of <c>resource_edit</c>: an entity edit or a comment edit.</summary>
public sealed record ResourceEditRequest
{
	[System.ComponentModel.Description("The resource kind: entity, comment or planEntry.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "comment", "planEntry")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity. Required for entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan entry. Required for planEntry. The body field is the new text.")]
	public string? EntryId { get; init; }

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
	[System.ComponentModel.Description("The resource kind: entity, comment, planEntry or contextTerm.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "comment", "planEntry", "contextTerm")]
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

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan entry. Required for planEntry.")]
	public string? EntryId { get; init; }

	[System.ComponentModel.Description("contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to remove. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("planEntry and comment (required) and contextTerm (optional): the revision that the delete starts from.")]
	public int? ExpectedRevision { get; init; }

	[System.ComponentModel.Description("planEntry and comment (required) and contextTerm (optional): the content hash that the delete starts from.")]
	public string? ExpectedContentHash { get; init; }
}

/// <summary>The input of <c>resource_history</c>: one revision of an entity, a glossary or a term, and the revision list of a Plan entry or a comment.</summary>
public sealed record ResourceHistoryRequest
{
	[System.ComponentModel.Description("The resource kind: entity, planEntry, comment, context, contextTerm or instructionSource.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "planEntry", "comment", "context", "contextTerm", "instructionSource")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("context and contextTerm only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("contextTerm only: the term to read. Required for contextTerm.")]
	public string? Term { get; init; }

	[System.ComponentModel.Description("comment only: the ID or reference of the comment. Required for comment.")]
	public string? CommentId { get; init; }

	[System.ComponentModel.Description("revision for entity, context and contextTerm; list for planEntry and comment; list or revision for instructionSource.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("revision", "list")]
	public required string Action { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the entity.")]
	public string? EntityId { get; init; }

	[System.ComponentModel.Description("entity, context, contextTerm and instructionSource only: the revision to read, from 1.")]
	public int? Revision { get; init; }

	[System.ComponentModel.Description("instructionSource only: the instruction key, for example skill/plan.")]
	public string? Key { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the Plan entry.")]
	public string? EntryId { get; init; }
}
