using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Workspaces;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

// The lifecycle of an entity after its creation: edit, status, body, move, archive, delete, and the revision chain that records every
// one of them. The SQL is the SQL of the TypeScript Postgres storage, one statement for one statement.
internal sealed partial class EntitySession
{
	private const string ReservedSystemAuthor = "system";

	/// <summary>The fields of an entity that a revision patch records, as they were before the change that the patch undoes.</summary>
	private sealed record PriorState
	{
		public string? Status { get; init; }

		public bool HasParent { get; init; }

		public string? ParentId { get; init; }

		public bool? Tombstone { get; init; }

		public bool HasCategory { get; init; }

		public string? Category { get; init; }

		public bool HasPriority { get; init; }

		public string? Priority { get; init; }

		public bool HasType { get; init; }

		public string? Type { get; init; }

		public int? RestoredFromRevision { get; init; }
	}

	private sealed class RevisionRow
	{
		public string Id { get; init; } = "";

		public int Revision { get; init; }

		public string Author { get; init; } = "";

		public string CreatedAt { get; init; } = "";

		public int PatchFormat { get; init; }

		public byte[] ReversePatch { get; init; } = [];

		public byte[] SourceHash { get; init; } = [];

		public byte[] TargetHash { get; init; } = [];

		public int? RestoredFromRevision { get; init; }

		public ReverseFieldPatchTransition ToTransition() =>
			new(PatchFormat, ReversePatch, Convert.ToHexStringLower(SourceHash), Convert.ToHexStringLower(TargetHash));
	}

	// ---- status ----

	public async Task<StatusUpdateResult> UpdateStatusAsync(string actorSubject, string entityId, string? status, JsonElement? workspaceObservation = null)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		return await UpdateStatusCoreAsync(actorId, entityId, status, workspaceObservation);
	}

	private async Task<StatusUpdateResult> UpdateStatusCoreAsync(string actorId, string entityId, string? status, JsonElement? workspaceObservation = null)
	{
		var entity = await GetEntityOrThrowAsync(entityId);
		if (status is null || !EntityRules.IsValidStatus(entity.Kind, status))
		{
			throw new EntityException($"Invalid status for {entity.Kind}: {status ?? "undefined"}");
		}

		var tracksSupersession = entity.Kind is "prd" or "userStory" or "adr";
		if (tracksSupersession && status == "superseded")
		{
			throw new EntityException($"{entity.Id} status is derived (superseded); link a replacement record with supersedes instead.");
		}

		if (tracksSupersession && await GetSupersedingEntityIdAsync(entity.Id, entity.Kind) is { } supersedingId)
		{
			throw new EntityException($"{entity.Id} status is derived (superseded) because {supersedingId} supersedes it.");
		}

		if (entity.Kind == "userStory" && (await GetFixingIssueStatusesAsync(entity.Id)).Count > 0)
		{
			throw new EntityException($"{entity.Id} status is derived from its fixing issues; update those issues instead of setting it directly.");
		}

		if (entity.Kind == "prd" && (await GetCreatedStoryStatusesAsync(entity.Id)).Count > 0)
		{
			throw new EntityException($"{entity.Id} status is derived from its user stories; update the underlying issues instead of setting it directly.");
		}

		if (entity.Kind == "initiative")
		{
			var (trackedIssueStatuses, ownedPrdStatuses) = await GetInitiativeChildStatusesAsync(entity.Id);
			if (IsInitiativeComplete(trackedIssueStatuses, ownedPrdStatuses))
			{
				throw new EntityException($"{entity.Id} status is derived (done) from its tracked issues and PRDs; reopen a child to change it.");
			}

			if (status == "done" && trackedIssueStatuses.Count > 0)
			{
				throw new EntityException($"{entity.Id} cannot be marked done while tracked issues remain open; it completes automatically when they are all done.");
			}
		}

		if (entity.Kind == "issue" && status is "in-progress" or "done")
		{
			var openSubIssues = await GetOpenSubIssueIdsAsync(entity.Id);
			if (openSubIssues.Count > 0)
			{
				throw new EntityException($"Cannot set {entity.Id} to {status} while sub-issues remain open: {string.Join(", ", openSubIssues)}.");
			}

			var blockingIssues = await GetActiveBlockingIssueIdsAsync(entity.Id);
			if (blockingIssues.Count > 0)
			{
				throw new EntityException($"Cannot set {entity.Id} to {status} while blocked by {string.Join(", ", blockingIssues)}.");
			}
		}

		var previousStatus = entity.Status;
		var updatedAt = TenantWorkspace.Now();
		var newRevision = (entity.Revision ?? 1) + 1;
		var updated = await Execute(
			"""
			UPDATE entities SET status = @status, revision = @newRevision, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @revision
			""",
			new { status, newRevision, actorId, updatedAt, tenantId, id = entity.Id, revision = entity.Revision ?? 1 });
		if (updated == 0)
		{
			throw await ConflictAsync(entityId, entity.Id);
		}

		await AppendDeltaEntryAsync(entity.Id, newRevision, entity.Title, entity.Body ?? string.Empty, entity.BodySource ?? "authored", actorId, updatedAt, new PriorState { Status = entity.Status });
		if (entity.Kind == "issue" && entity.Status != "done" && status == "done" && workspaceObservation is { ValueKind: JsonValueKind.Object } observation)
		{
			await InsertCompletionObservationAsync(entity.Id, observation);
		}

		return new StatusUpdateResult((await GetEntityOrThrowAsync(entity.Id)).ToSummary(), previousStatus);
	}

	public async Task<StatusUpdateResult> ArchiveAsync(string actorSubject, string entityId)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		var entity = await GetEntityOrThrowAsync(entityId);
		return await UpdateStatusCoreAsync(actorId, entityId, ArchiveStatus(entity.Kind));
	}

	private static string ArchiveStatus(string kind) => kind switch
	{
		"prd" => "approved",
		"adr" or "debt" => "archived",
		"plan" => "superseded",
		_ => "done",
	};

	private static bool IsInitiativeComplete(List<string> trackedIssueStatuses, List<string> ownedPrdStatuses) =>
		trackedIssueStatuses.Count > 0
		&& trackedIssueStatuses.All(status => status is "done" or "deferred")
		&& ownedPrdStatuses.All(status => status is "approved" or "superseded");

	private async Task<string?> GetSupersedingEntityIdAsync(string entityId, string kind) =>
		(await Query<string>(
			"""
			SELECT entities.id::text
			FROM relations
			JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.from_id
			WHERE relations.tenant_id = @tenantId AND relations.type = 'supersedes' AND relations.to_id = @entityId::uuid
				AND entities.kind = @kind AND entities.tombstone = false
			LIMIT 1
			""",
			new { tenantId, entityId, kind })).FirstOrDefault();

	private Task<List<string>> GetFixingIssueStatusesAsync(string storyId) =>
		Query<string>(
			"""
			SELECT entities.status
			FROM relations
			JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.from_id
			WHERE relations.tenant_id = @tenantId AND relations.type = 'fixes' AND relations.to_id = @storyId::uuid
				AND entities.kind = 'issue' AND entities.tombstone = false
			""",
			new { tenantId, storyId });

	private async Task<List<string>> GetCreatedStoryStatusesAsync(string prdId)
	{
		var statuses = await GetDerivedStatusesAsync();
		var ids = await Query<string>(
			"""
			SELECT entities.id::text
			FROM relations
			JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.to_id
			WHERE relations.tenant_id = @tenantId AND relations.type = 'creates' AND relations.from_id = @prdId::uuid
				AND entities.kind = 'userStory' AND entities.tombstone = false
			""",
			new { tenantId, prdId });
		return [.. ids.Select(id => statuses.GetValueOrDefault(id, string.Empty))];
	}

	private async Task<(List<string> TrackedIssueStatuses, List<string> OwnedPrdStatuses)> GetInitiativeChildStatusesAsync(string initiativeId)
	{
		var statuses = await GetDerivedStatusesAsync();
		var reachable = CollectReachable(await GetStructuralProjectRelationsAsync(), initiativeId);
		reachable.Remove(initiativeId);
		var rows = await Query<StatusEntityRow>(
			"SELECT id::text AS Id, kind AS Kind, status AS Status FROM entities WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND tombstone = false",
			new { tenantId, projectId });
		return (
			[.. rows.Where(row => row.Kind == "issue" && reachable.Contains(row.Id)).Select(row => statuses.GetValueOrDefault(row.Id, string.Empty))],
			[.. rows.Where(row => row.Kind == "prd" && reachable.Contains(row.Id)).Select(row => statuses.GetValueOrDefault(row.Id, string.Empty))]);
	}

	private async Task<List<string>> GetOpenSubIssueIdsAsync(string issueId)
	{
		var statuses = await GetDerivedStatusesAsync();
		var rows = await Query<StatusEntityRow>(
			"""
			SELECT entities.id::text AS Id, entities.kind AS Kind, entities.status AS Status
			FROM relations
			JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.to_id
			WHERE relations.tenant_id = @tenantId AND relations.from_id = @issueId::uuid AND relations.type = 'decomposes' AND entities.tombstone = false
			ORDER BY entities.id
			""",
			new { tenantId, issueId });
		return [.. rows.Where(row => StatusOf(statuses, row.Id, row.Status) is not ("done" or "deferred")).Select(row => row.Id)];
	}

	private Task<List<string>> GetActiveBlockingIssueIdsAsync(string entityId) =>
		Query<string>(
			"""
			SELECT entities.id::text
			FROM relations
			JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.from_id
			WHERE relations.tenant_id = @tenantId AND relations.type = 'blocks' AND relations.to_id = @entityId::uuid
				AND entities.tombstone = false AND entities.status != 'done'
			ORDER BY entities.id
			""",
			new { tenantId, entityId });

	private async Task InsertCompletionObservationAsync(string issueId, JsonElement observation)
	{
		var ordinal = (await Query<long>(
			"SELECT COALESCE(MAX(completion_ordinal), 0) + 1 FROM completion_observations WHERE tenant_id = @tenantId AND issue_id = @issueId::uuid",
			new { tenantId, issueId })).Single();

		string? Text(JsonElement element, string name) =>
			element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

		var available = Text(observation, "state") == "available";
		var calculated = available && observation.TryGetProperty("calculatedVersion", out var version) ? version : default;
		var calculatedAvailable = available && calculated.ValueKind == JsonValueKind.Object && Text(calculated, "state") == "available";
		JsonElement diagnostics = default;
		if (!available)
		{
			observation.TryGetProperty("diagnostics", out diagnostics);
		}
		else if (calculated.ValueKind == JsonValueKind.Object && !calculatedAvailable)
		{
			calculated.TryGetProperty("diagnostics", out diagnostics);
		}

		await Execute(
			"""
			INSERT INTO completion_observations (
				tenant_id, id, issue_id, completion_ordinal, repository_identity, commit_sha, branch, dirty, captured_at, calculated_version_state, calculated_version, diagnostics
			) VALUES (
				@tenantId, @id::uuid, @issueId::uuid, @ordinal, @repositoryIdentity, @commitSha, @branch, @dirty, @capturedAt, @calculatedVersionState, @calculatedVersion, @diagnostics
			)
			""",
			new
			{
				tenantId,
				id = Guid.NewGuid().ToString("D"),
				issueId,
				ordinal = (int)ordinal,
				repositoryIdentity = available ? Text(observation, "repositoryIdentity") : null,
				commitSha = available ? Text(observation, "commitSha") : null,
				branch = available ? Text(observation, "branch") : null,
				dirty = available && observation.TryGetProperty("dirty", out var dirty) && dirty.ValueKind is JsonValueKind.True or JsonValueKind.False ? (bool?)dirty.GetBoolean() : null,
				capturedAt = Text(observation, "capturedAt") ?? string.Empty,
				calculatedVersionState = calculatedAvailable ? "available" : "unknown",
				calculatedVersion = calculatedAvailable ? Text(calculated, "version") : null,
				diagnostics = diagnostics.ValueKind == JsonValueKind.Array ? diagnostics.GetRawText() : "[]",
			});
	}

	// ---- edit and body ----

	public async Task<EntityRecord> SetBodyAsync(string actorSubject, SetEntityBodyRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entityId = request.EntityId ?? "undefined";
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		var current = await GetEntityOrThrowAsync(entityId);
		if ((current.Revision ?? 1) != request.ExpectedRevision || (current.ContentHash ?? string.Empty) != request.ExpectedContentHash)
		{
			throw new EntityConflictError(entityId, current.Revision ?? 1, current.ContentHash ?? string.Empty);
		}

		var body = request.Body ?? throw new EntityException("Entity body must be a string.");
		var updatedAt = TenantWorkspace.Now();
		var bodySource = request.BodySource ?? "authored";
		var newRevision = request.ExpectedRevision + 1;
		var updated = await Execute(
			"""
			UPDATE entities SET body = @body, body_source = @bodySource, revision = @newRevision, content_hash = @contentHash, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash
			""",
			new { body, bodySource, newRevision, contentHash = ContentHash.ForEntity(current.Title, body), actorId, updatedAt, tenantId, id = current.Id, request.ExpectedRevision, request.ExpectedContentHash });
		if (updated == 0)
		{
			throw await ConflictAsync(entityId, current.Id);
		}

		await AppendDeltaEntryAsync(current.Id, newRevision, current.Title, current.Body ?? string.Empty, current.BodySource ?? "authored", actorId, updatedAt);
		if (current.Kind == "plan" && current.Status == "ready" && (current.Body ?? string.Empty) != body)
		{
			await UpdateStatusCoreAsync(actorId, current.Id, "in-progress");
		}

		return (await GetEntityOrThrowAsync(current.Id)).ToRecord();
	}

	public async Task<EntityRecord> UpdateAsync(string actorSubject, UpdateEntityRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entityId = request.EntityId ?? "undefined";
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		var current = await GetEntityOrThrowAsync(entityId);
		if (request.Title is null && request.Body is null && request.Category is null && request.Priority is null && !request.TypeIsSet)
		{
			throw new EntityException("Entity edit requires --title, --body, --category, --priority, or --type.");
		}

		if (request.Category is { } requestedCategory && !EntityRules.IsCategory(requestedCategory))
		{
			throw new EntityException($"Invalid entity category: {requestedCategory}");
		}

		if (request.Priority is { } requestedPriority && !EntityRules.IsPriority(requestedPriority))
		{
			throw new EntityException($"Invalid entity priority: {requestedPriority}");
		}

		var currentRevision = current.Revision ?? 1;
		if (currentRevision != request.ExpectedRevision || (current.ContentHash ?? string.Empty) != request.ExpectedContentHash)
		{
			throw new EntityConflictError(entityId, currentRevision, current.ContentHash ?? string.Empty);
		}

		var currentRecord = current.ToRecord();
		var title = request.Title is null ? current.Title : JavaScriptWhiteSpace.Trim(request.Title);
		if (title.Length == 0)
		{
			throw new EntityException("Entity title must not be empty.");
		}

		var body = request.Body ?? currentRecord.Body;
		var bodySource = request.Body is null ? currentRecord.BodySource : request.BodySource ?? "authored";
		var category = request.Category ?? currentRecord.Category;
		var priority = request.Priority ?? currentRecord.Priority;
		var entityType = request.TypeIsSet ? request.Type : currentRecord.Type;
		if (entityType is not null && !EntityRules.IsType(current.Kind, entityType))
		{
			throw new EntityException($"Invalid entity type: {entityType}");
		}

		var parentId = (await GetStructuralParentRelationsAsync(current.Id)).FirstOrDefault()?.FromId;
		var parent = parentId is null ? null : await GetEntityOrThrowAsync(parentId);
		if (currentRecord.Type == "pioneer-map" && entityType != "pioneer-map" && await HasPioneerTicketChildrenAsync(current.Id))
		{
			throw new EntityException("Cannot remove pioneer-map type while it has pioneer-ticket children.");
		}

		if (entityType == "pioneer-map" && parent?.Kind != "initiative")
		{
			throw new EntityException("pioneer-map requires an initiative parent.");
		}

		if (entityType == "pioneer-ticket" && (parent?.Kind != "issue" || parent.Type != "pioneer-map"))
		{
			throw new EntityException("pioneer-ticket requires a pioneer-map parent.");
		}

		var newRevision = currentRevision + 1;
		var updatedAt = TenantWorkspace.Now();
		var updated = await Execute(
			"""
			UPDATE entities SET title = @title, body = @body, body_source = @bodySource, category = @category, priority = @priority, type = @type,
				revision = @newRevision, content_hash = @contentHash, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash
			""",
			new { title, body, bodySource, category, priority, type = entityType, newRevision, contentHash = ContentHash.ForEntity(title, body), actorId, updatedAt, tenantId, id = current.Id, request.ExpectedRevision, request.ExpectedContentHash });
		if (updated == 0)
		{
			throw await ConflictAsync(entityId, current.Id);
		}

		await AppendDeltaEntryAsync(
			current.Id, newRevision, current.Title, current.Body ?? string.Empty, current.BodySource ?? "authored", actorId, updatedAt,
			new PriorState
			{
				HasCategory = request.Category is not null,
				Category = currentRecord.Category,
				HasPriority = request.Priority is not null,
				Priority = currentRecord.Priority,
				HasType = request.TypeIsSet,
				Type = currentRecord.Type,
			});
		if (current.Kind == "plan" && current.Status == "ready" && (current.Title != title || (current.Body ?? string.Empty) != body))
		{
			await UpdateStatusCoreAsync(actorId, current.Id, "in-progress");
		}

		return (await GetEntityOrThrowAsync(current.Id)).ToRecord();
	}

	private async Task<bool> HasPioneerTicketChildrenAsync(string entityId) =>
		(await GetDetailsAsync(entityId)).Outgoing.Any(link => link.RelationType == "decomposes" && link.Entity.Type == "pioneer-ticket");

	// ---- move ----

	public async Task<MoveResult> MoveAsync(string actorSubject, MoveEntityRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entityId = request.EntityId ?? "undefined";
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		if (request.EntityId is not null && request.EntityId == request.NewParentId)
		{
			throw new EntityException("Cannot move an entity under itself.");
		}

		var entity = await GetEntityOrThrowAsync(entityId);
		var newParent = await GetEntityOrThrowAsync(request.NewParentId ?? "undefined");
		var relationType = EntityRules.AllowedRelationType(newParent.Kind, entity.Kind);
		if (relationType is null || !EntityRules.IsStructuralRelationType(relationType))
		{
			throw new EntityException($"Cannot move {entity.Kind} under {newParent.Kind}.");
		}

		var entityType = entity.ToRecord().Type;
		if (entityType == "pioneer-map" && newParent.Kind != "initiative")
		{
			throw new EntityException("pioneer-map requires an initiative parent.");
		}

		if (entityType == "pioneer-ticket" && (newParent.Kind != "issue" || newParent.ToRecord().Type != "pioneer-map"))
		{
			throw new EntityException("pioneer-ticket requires a pioneer-map parent.");
		}

		var currentParents = await GetStructuralParentRelationsAsync(entity.Id);
		if (currentParents.Count > 1)
		{
			throw new EntityException($"Cannot move {entity.Id} because it has multiple structural parents.");
		}

		if (await HasStructuralPathAsync(entity.Id, newParent.Id))
		{
			throw new EntityException($"Cannot move {entity.Id} under {newParent.Id} because that would create a cycle.");
		}

		var previousParentId = currentParents.FirstOrDefault()?.FromId;
		if (previousParentId == newParent.Id && currentParents[0].Type == relationType)
		{
			return new MoveResult(entity.ToSummary(), previousParentId, newParent.Id, relationType);
		}

		var updatedAt = TenantWorkspace.Now();
		var newRevision = (entity.Revision ?? 1) + 1;
		foreach (var relation in currentParents)
		{
			await DeleteRelationAsync(relation);
		}

		await InsertRelationAsync(newParent.Id, entity.Id, relationType, actorId, updatedAt);
		await RefreshProjectAssignmentsAsync();
		var updated = await Execute(
			"UPDATE entities SET revision = @newRevision, updated_by = @actorId::uuid, updated_at = @updatedAt WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @revision",
			new { newRevision, actorId, updatedAt, tenantId, id = entity.Id, revision = entity.Revision ?? 1 });
		if (updated == 0)
		{
			throw await ConflictAsync(entity.Id, entity.Id);
		}

		await AppendDeltaEntryAsync(entity.Id, newRevision, entity.Title, entity.Body ?? string.Empty, entity.BodySource ?? "authored", actorId, updatedAt, new PriorState { HasParent = true, ParentId = previousParentId });
		return new MoveResult((await GetEntityOrThrowAsync(entity.Id)).ToSummary(), previousParentId, newParent.Id, relationType);
	}

	// ---- delete ----

	public async Task<DeleteResult> DeleteAsync(string actorSubject, string entityId)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: false);
		var entity = await GetEntityOrThrowAsync(entityId);
		var previousParentId = (await GetStructuralParentRelationsAsync(entity.Id)).FirstOrDefault()?.FromId;

		// A handoff only exists for the records it hands off: deleting one of them removes the handoff with it.
		var dependentHandoffs = await Query<string>(
			"""
			SELECT entities.id::text
			FROM entities
			JOIN relations ON relations.tenant_id = entities.tenant_id AND relations.from_id = entities.id
			WHERE entities.tenant_id = @tenantId AND entities.kind = 'handoff' AND entities.tombstone = false
				AND relations.to_id = @entityId::uuid AND relations.type = 'handsOff'
			""",
			new { tenantId, entityId = entity.Id });
		foreach (var handoffId in dependentHandoffs)
		{
			var handoff = await GetEntityOrThrowAsync(handoffId);
			var handoffUpdatedAt = TenantWorkspace.Now();
			var handoffRevision = (handoff.Revision ?? 1) + 1;
			await Execute(
				"DELETE FROM relations WHERE tenant_id = @tenantId AND (from_id = @id::uuid OR to_id = @id::uuid)",
				new { tenantId, id = handoff.Id });
			await Execute(
				"UPDATE entities SET tombstone = true, revision = @revision, updated_by = @actorId::uuid, updated_at = @updatedAt WHERE tenant_id = @tenantId AND id = @id::uuid AND tombstone = false",
				new { revision = handoffRevision, actorId, updatedAt = handoffUpdatedAt, tenantId, id = handoff.Id });
			await AppendDeltaEntryAsync(handoff.Id, handoffRevision, handoff.Title, handoff.Body ?? string.Empty, handoff.BodySource ?? "authored", actorId, handoffUpdatedAt, new PriorState { Tombstone = false });
		}

		var outgoing = (await Query<long>(
			"SELECT count(*) FROM relations WHERE tenant_id = @tenantId AND from_id = @id::uuid",
			new { tenantId, id = entity.Id })).Single();
		if (outgoing > 0)
		{
			throw new EntityException($"Cannot delete {entity.Id} while it still has outgoing relations. Unlink or delete dependents first.");
		}

		var updatedAt = TenantWorkspace.Now();
		var newRevision = (entity.Revision ?? 1) + 1;
		await Execute(
			"DELETE FROM relations WHERE tenant_id = @tenantId AND (from_id = @id::uuid OR to_id = @id::uuid)",
			new { tenantId, id = entity.Id });
		var removed = await Execute(
			"""
			UPDATE entities SET tombstone = true, revision = @newRevision, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND tombstone = false AND revision = @revision
			""",
			new { newRevision, actorId, updatedAt, tenantId, id = entity.Id, revision = entity.Revision ?? 1 });
		if (removed == 0)
		{
			throw await ConflictAsync(entity.Id, entity.Id);
		}

		await AppendDeltaEntryAsync(
			entity.Id, newRevision, entity.Title, entity.Body ?? string.Empty, entity.BodySource ?? "authored", actorId, updatedAt,
			new PriorState { HasParent = true, ParentId = previousParentId, Tombstone = false });

		// The row stays as a tombstone, so the summary reads it back with the new revision and the actor.
		return new DeleteResult(await ReadSummaryIncludingTombstoneAsync(entity.Id), true);
	}

	private async Task<EntitySummary> ReadSummaryIncludingTombstoneAsync(string entityId) =>
		(await Query<EntityRow>($"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.id = @entityId::uuid", new { tenantId, entityId })).Single().ToSummary();

	// ---- history ----

	public async Task<IReadOnlyList<HistoryEntryRecord>> ListHistoryAsync(string entityId)
	{
		if (selector is not null)
		{
			await AssertCurrentProjectEntityAsync(entityId, includeTombstone: true);
		}

		var row = await ResolveEntityAsync(entityId, includeTombstone: true, projectFilter: null);
		if (row is null)
		{
			return [];
		}

		var headRevision = row.Revision ?? 1;
		var patches = await ReadRevisionRowsAsync(row.Id);
		var patchByRevision = patches.ToDictionary(patch => patch.Revision);
		var summary = row.ToRecord();
		var headState = StateOf(summary, await GetTombstoneAsync(row.Id));
		var parentIds = (await GetStructuralParentRelationsAsync(row.Id)).Select(relation => relation.FromId).ToList();
		var state = (JsonObject)headState.DeepClone();
		state["parentId"] = ResolveRevisionHeadParentId(row.Id, headState, parentIds, patchByRevision.GetValueOrDefault(headRevision)?.SourceHash);

		var entries = new List<HistoryEntryRecord>();
		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.Entity);
		for (var revision = headRevision; revision >= 1; revision--)
		{
			if (!patchByRevision.TryGetValue(revision, out var patch))
			{
				throw new EntityRevisionError(row.Id, "broken-chain", $"Missing revision_entries row for entity {row.Id} at revision {revision}", headRevision);
			}

			entries.Add(new HistoryEntryRecord(
				patch.Id,
				row.Id,
				revision,
				patch.Author,
				state["title"]!.GetValue<string>(),
				state["body"]!.GetValue<string>(),
				state["bodySource"]!.GetValue<string>(),
				state["type"]?.GetValue<string>(),
				state["status"]!.GetValue<string>(),
				state["parentId"]?.GetValue<string>(),
				patch.CreatedAt));
			if (revision > 1)
			{
				state = ApplyPatch(state, patch, registry);
			}
		}

		entries.Reverse();
		return entries;
	}

	public async Task<MaterializedEntityRevision> MaterializeAsync(MaterializeEntityRevisionRequest request)
	{
		var entityId = request.EntityId ?? "undefined";
		var row = await ResolveEntityAsync(entityId, includeTombstone: true, projectFilter: null)
			?? throw new EntityRevisionError(entityId, "entity-not-found", $"Entity not found: {entityId}");
		return await MaterializeRowAsync(row, request.Revision);
	}

	private async Task<MaterializedEntityRevision> MaterializeRowAsync(EntityRow row, int targetRevision)
	{
		var record = row.ToRecord();
		var patches = await ReadRevisionRowsAsync(row.Id);
		var patchByRevision = patches.ToDictionary(patch => patch.Revision);
		var headRevision = record.Revision;
		var tombstone = await GetTombstoneAsync(row.Id);
		var headState = StateOf(record, tombstone);
		var parentIds = (await GetStructuralParentRelationsAsync(record.Id)).Select(relation => relation.FromId).ToList();
		var state = (JsonObject)headState.DeepClone();
		state["parentId"] = ResolveRevisionHeadParentId(record.Id, headState, parentIds, patchByRevision.GetValueOrDefault(headRevision)?.SourceHash);

		if (targetRevision < 1)
		{
			throw new EntityRevisionError(record.Id, "revision-out-of-range", $"Revision {targetRevision} is out of range for {record.Id}: revision must be >= 1.", headRevision);
		}

		if (targetRevision > headRevision)
		{
			throw new EntityRevisionError(record.Id, "revision-out-of-range", $"Revision {targetRevision} is out of range for {record.Id}: head is at revision {headRevision}.", headRevision);
		}

		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.Entity);
		for (var revision = headRevision; revision > targetRevision; revision--)
		{
			if (!patchByRevision.TryGetValue(revision, out var patch))
			{
				throw new EntityRevisionError(record.Id, "broken-chain", $"Broken delta chain for {record.Id}: delta for revision {revision} is missing.", headRevision);
			}

			state = ApplyPatch(state, patch, registry);
		}

		patchByRevision.TryGetValue(targetRevision, out var targetPatch);
		if (targetRevision > 1 && targetPatch is null)
		{
			throw new EntityRevisionError(record.Id, "broken-chain", $"Broken delta chain for {record.Id}: delta for revision {targetRevision} is missing.", headRevision);
		}

		return new MaterializedEntityRevision(
			record.Id,
			targetRevision,
			headRevision,
			state["title"]!.GetValue<string>(),
			state["body"]!.GetValue<string>(),
			state["bodySource"]!.GetValue<string>(),
			state["category"]?.GetValue<string>(),
			state["priority"]?.GetValue<string>(),
			state["type"]?.GetValue<string>(),
			state["status"]!.GetValue<string>(),
			state["parentId"]?.GetValue<string>(),
			state["tombstone"]?.GetValue<bool>(),
			targetPatch?.Author ?? "system",
			targetPatch?.CreatedAt ?? record.CreatedAt,
			targetPatch?.RestoredFromRevision);
	}

	public async Task<MaterializedEntityRevision> RestoreAsync(string actorSubject, RestoreEntityRevisionRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entityId = request.EntityId ?? "undefined";
		await AssertSelectedProjectEntityAsync(entityId, includeTombstone: true);
		var row = await ResolveEntityAsync(entityId, includeTombstone: true, projectFilter: null)
			?? throw new EntityRevisionError(entityId, "entity-not-found", $"Entity not found: {entityId}");
		var current = row.ToRecord();
		if (current.Revision != request.ExpectedRevision || current.ContentHash != request.ExpectedContentHash)
		{
			throw new EntityConflictError(entityId, current.Revision, current.ContentHash);
		}

		var source = await MaterializeRowAsync(row, request.Revision);
		var tombstone = await GetTombstoneAsync(row.Id);
		var currentParentId = (await GetStructuralParentRelationsAsync(current.Id)).FirstOrDefault()?.FromId;
		EntityRow? restoredParent = null;
		string? restoredRelationType = null;
		if (source.Tombstone != true && source.ParentId is { } sourceParentId)
		{
			restoredParent = await GetEntityOrThrowAsync(sourceParentId);
			restoredRelationType = EntityRules.AllowedRelationType(restoredParent.Kind, current.Kind);
			if (restoredRelationType is null || !EntityRules.IsStructuralRelationType(restoredRelationType))
			{
				throw new EntityException($"Cannot restore {current.Kind} under {restoredParent.Kind}.");
			}

			if (await HasStructuralPathAsync(current.Id, restoredParent.Id))
			{
				throw new EntityException($"Cannot restore {current.Id} under {restoredParent.Id} because that would create a cycle.");
			}
		}

		if (source.Type == "pioneer-map" && restoredParent?.Kind != "initiative")
		{
			throw new EntityException("pioneer-map requires an initiative parent.");
		}

		if (source.Type == "pioneer-ticket" && (restoredParent?.Kind != "issue" || restoredParent.ToRecord().Type != "pioneer-map"))
		{
			throw new EntityException("pioneer-ticket requires a pioneer-map parent.");
		}

		if (current.Type == "pioneer-map" && source.Type != "pioneer-map" && await HasPioneerTicketChildrenAsync(current.Id))
		{
			throw new EntityException("Cannot remove pioneer-map type while it has pioneer-ticket children.");
		}

		var updatedAt = TenantWorkspace.Now();
		var newRevision = current.Revision + 1;
		var updated = await Execute(
			"""
			UPDATE entities SET title = @title, body = @body, body_source = @bodySource, type = @type, status = @status, revision = @newRevision,
				content_hash = @contentHash, tombstone = @tombstone, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash
			""",
			new
			{
				title = source.Title,
				body = source.Body,
				bodySource = source.BodySource,
				type = source.Type,
				status = source.Status,
				newRevision,
				contentHash = ContentHash.ForEntity(source.Title, source.Body),
				tombstone = source.Tombstone == true,
				actorId,
				updatedAt,
				tenantId,
				id = current.Id,
				request.ExpectedRevision,
				request.ExpectedContentHash,
			});
		if (updated == 0)
		{
			throw await ConflictAsync(current.Id, current.Id);
		}

		foreach (var relation in await GetStructuralParentRelationsAsync(current.Id))
		{
			await DeleteRelationAsync(relation);
		}

		if (restoredParent is not null && restoredRelationType is not null)
		{
			await InsertRelationAsync(restoredParent.Id, current.Id, restoredRelationType, actorId, updatedAt);
		}

		await RefreshProjectAssignmentsAsync();
		await AppendDeltaEntryAsync(
			current.Id, newRevision, current.Title, current.Body, current.BodySource, actorId, updatedAt,
			new PriorState
			{
				Status = current.Status,
				HasType = true,
				Type = current.Type,
				HasParent = true,
				ParentId = currentParentId,
				Tombstone = tombstone,
				RestoredFromRevision = request.Revision,
			});
		return await MaterializeRowAsync(
			await ResolveEntityAsync(current.Id, includeTombstone: true, projectFilter: null) ?? throw new EntityRevisionError(current.Id, "entity-not-found", $"Entity not found: {current.Id}"),
			newRevision);
	}

	// ---- revision chain ----

	private async Task AppendDeltaEntryAsync(string entityId, int newRevision, string priorTitle, string priorBody, string priorBodySource, string author, string createdAt, PriorState? prior = null)
	{
		prior ??= new PriorState();
		var row = (await Query<EntityRow>(
			$"SELECT {EntityColumns}, entities.tombstone AS Tombstone FROM entities WHERE entities.tenant_id = @tenantId AND entities.id = @entityId::uuid",
			new { tenantId, entityId })).SingleOrDefault()
			?? throw new InvalidOperationException($"Cannot append reverse patch for missing entity {entityId}.");
		var parentId = (await GetStructuralParentRelationsAsync(entityId)).FirstOrDefault()?.FromId;
		var successor = StateOf(row.Title, row.Body ?? string.Empty, row.BodySource ?? "authored", row.Category, row.Priority, row.Type, row.Status, parentId, row.Tombstone);
		var predecessor = (JsonObject)successor.DeepClone();
		predecessor["title"] = priorTitle;
		predecessor["body"] = priorBody;
		predecessor["bodySource"] = priorBodySource;
		if (prior.Status is not null)
		{
			predecessor["status"] = prior.Status;
		}

		if (prior.HasParent)
		{
			predecessor["parentId"] = prior.ParentId;
		}

		if (prior.HasCategory)
		{
			predecessor["category"] = prior.Category;
		}

		if (prior.HasPriority)
		{
			predecessor["priority"] = prior.Priority;
		}

		if (prior.HasType)
		{
			predecessor["type"] = prior.Type;
		}

		if (prior.Tombstone is { } priorTombstone)
		{
			predecessor["tombstone"] = priorTombstone;
		}

		var transition = ReverseFieldPatch.Create(successor, predecessor, ReversePatchRegistry.For(RevisionPatchRecordKind.Entity));
		var entityProjectId = row.ProjectId ?? throw new InvalidOperationException($"Cannot append reverse patch for entity {entityId} without a project.");
		await Execute(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash, restored_from_revision, created_at)
			VALUES (@id, @tenantId, @entityProjectId::uuid, 'entity', @recordKey, @newRevision, @author, @patchFormat, @reversePatch, @sourceHash, @targetHash, @restoredFromRevision, @createdAt)
			""",
			new
			{
				id = Guid.NewGuid().ToString("D"),
				tenantId,
				entityProjectId,
				recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, entityId),
				newRevision,
				author = string.IsNullOrWhiteSpace(author) ? ReservedSystemAuthor : author.Trim(),
				patchFormat = transition.PatchFormat,
				reversePatch = transition.ReversePatch,
				sourceHash = Convert.FromHexString(transition.SourceHash),
				targetHash = Convert.FromHexString(transition.TargetHash),
				restoredFromRevision = prior.RestoredFromRevision,
				createdAt,
			});
	}

	private Task<List<RevisionRow>> ReadRevisionRowsAsync(string entityId) =>
		Query<RevisionRow>(
			"""
			SELECT id AS Id, revision AS Revision, author AS Author, created_at AS CreatedAt, patch_format AS PatchFormat, reverse_patch AS ReversePatch,
				source_hash AS SourceHash, target_hash AS TargetHash, restored_from_revision AS RestoredFromRevision
			FROM revision_entries
			WHERE tenant_id = @tenantId AND record_kind = 'entity' AND record_key = @recordKey
			ORDER BY revision DESC
			""",
			new { tenantId, recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, entityId) });

	private static JsonObject ApplyPatch(JsonObject state, RevisionRow patch, IReadOnlyList<ReversePatchField> registry) =>
		ReverseFieldPatch.Apply(state, patch.ToTransition(), registry);

	/// <summary>
	/// The structural parent of the head state. The newest patch records the hash of the head state, so the parent that makes the head
	/// hash match is the parent that the head had, even when a later change to the relations has moved it.
	/// </summary>
	private static string? ResolveRevisionHeadParentId(string entityId, JsonObject state, List<string> parentIds, byte[]? sourceHash)
	{
		if (sourceHash is null)
		{
			return parentIds.Count > 0 ? parentIds[0] : null;
		}

		var expected = Convert.ToHexStringLower(sourceHash);
		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.Entity);
		var matches = new List<string?>();
		foreach (var candidate in new string?[] { null }.Concat(parentIds).Distinct())
		{
			var withParent = (JsonObject)state.DeepClone();
			withParent["parentId"] = candidate;
			if (ReverseFieldPatch.ComputeCanonicalStateHash(withParent, registry) == expected)
			{
				matches.Add(candidate);
			}
		}

		return matches.Count == 1
			? matches[0]
			: throw new EntityRevisionError(entityId, "broken-chain", $"Cannot uniquely resolve revision head parent for entity {entityId}");
	}

	private static JsonObject StateOf(EntityRecord record, bool tombstone) =>
		StateOf(record.Title, record.Body, record.BodySource, record.Category, record.Priority, record.Type, record.Status, null, tombstone);

	private static JsonObject StateOf(string title, string body, string bodySource, string? category, string? priority, string? type, string status, string? parentId, bool? tombstone) =>
		new()
		{
			["title"] = title,
			["body"] = body,
			["bodySource"] = bodySource,
			["category"] = category,
			["priority"] = priority,
			["type"] = type,
			["status"] = status,
			["parentId"] = parentId,
			["tombstone"] = tombstone is { } value ? JsonValue.Create(value) : null,
		};

	private async Task<bool> GetTombstoneAsync(string entityId) =>
		(await Query<bool>("SELECT tombstone FROM entities WHERE tenant_id = @tenantId AND id = @entityId::uuid", new { tenantId, entityId })).Single();

	private async Task<EntityConflictError> ConflictAsync(string reportedEntityId, string entityId)
	{
		var current = (await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.id = @entityId::uuid", new { tenantId, entityId })).Single();
		return new EntityConflictError(reportedEntityId, current.Revision ?? 1, current.ContentHash ?? string.Empty);
	}

	// ---- relations and projects ----

	private async Task<List<RelationRow>> GetStructuralParentRelationsAsync(string entityId) =>
		[
			.. (await Query<RelationRow>(
				"""
				SELECT relations.from_id::text AS FromId, relations.to_id::text AS ToId, relations.type AS Type
				FROM relations
				JOIN entities AS source ON source.tenant_id = relations.tenant_id AND source.id = relations.from_id
				WHERE relations.tenant_id = @tenantId AND relations.to_id = @entityId::uuid AND source.tombstone = false
				ORDER BY relations.created_at, relations.from_id, relations.type
				""",
				new { tenantId, entityId })).Where(relation => EntityRules.IsStructuralRelationType(relation.Type)),
		];

	private async Task<List<RelationRow>> GetStructuralProjectRelationsAsync() =>
		[
			.. (await Query<RelationRow>(
				"""
				SELECT relations.from_id::text AS FromId, relations.to_id::text AS ToId, relations.type AS Type
				FROM relations
				JOIN entities AS source ON source.tenant_id = relations.tenant_id AND source.id = relations.from_id
				JOIN entities AS target ON target.tenant_id = relations.tenant_id AND target.id = relations.to_id
				WHERE relations.tenant_id = @tenantId
					AND source.project_id = @projectId::uuid AND target.project_id = @projectId::uuid
					AND source.tombstone = false AND target.tombstone = false
				ORDER BY relations.from_id, relations.to_id, relations.type
				""",
				new { tenantId, projectId })).Where(relation => EntityRules.IsStructuralRelationType(relation.Type)),
		];

	private async Task<bool> HasStructuralPathAsync(string startId, string targetId) =>
		CollectReachable(await GetStructuralProjectRelationsAsync(), startId).Contains(targetId);

	private static HashSet<string> CollectReachable(IReadOnlyList<RelationRow> relations, string startId)
	{
		var seen = new HashSet<string> { startId };
		var queue = new Queue<string>([startId]);
		while (queue.Count > 0)
		{
			var currentId = queue.Dequeue();
			foreach (var relation in relations)
			{
				if (relation.FromId == currentId && seen.Add(relation.ToId))
				{
					queue.Enqueue(relation.ToId);
				}
			}
		}

		return seen;
	}

	private Task<int> DeleteRelationAsync(RelationRow relation) =>
		Execute(
			"DELETE FROM relations WHERE tenant_id = @tenantId AND from_id = @fromId::uuid AND to_id = @toId::uuid AND type = @type",
			new { tenantId, fromId = relation.FromId, toId = relation.ToId, type = relation.Type });

	private Task<int> InsertRelationAsync(string fromId, string toId, string type, string createdBy, string createdAt) =>
		Execute(
			"INSERT INTO relations (tenant_id, from_id, to_id, type, created_by, created_at) VALUES (@tenantId, @fromId::uuid, @toId::uuid, @type, @createdBy::uuid, @createdAt) ON CONFLICT DO NOTHING",
			new { tenantId, fromId, toId, type, createdBy, createdAt });

	/// <summary>
	/// Gives every entity of the tenant the project it is structurally reachable from. An entity that no project reaches joins the default
	/// project, or the only project of the tenant, as the TypeScript storage assigns it.
	/// </summary>
	private async Task RefreshProjectAssignmentsAsync()
	{
		var all = await Query<StatusEntityRow>("SELECT id::text AS Id, kind AS Kind, status AS Status FROM entities WHERE tenant_id = @tenantId ORDER BY id", new { tenantId });
		var relations = (await Query<RelationRow>(
			"SELECT from_id::text AS FromId, to_id::text AS ToId, type AS Type FROM relations WHERE tenant_id = @tenantId ORDER BY from_id, to_id, type",
			new { tenantId })).Where(relation => EntityRules.IsStructuralRelationType(relation.Type)).ToList();
		var projectIds = all.Where(entity => entity.Kind == "project").Select(entity => entity.Id).ToList();
		var assignment = new Dictionary<string, string>();
		foreach (var project in projectIds)
		{
			foreach (var reachable in CollectReachable(relations, project))
			{
				assignment.TryAdd(reachable, project);
			}
		}

		var fallback = projectIds.Contains(DefaultWorkspace.Project.StableId)
			? DefaultWorkspace.Project.StableId
			: projectIds.Count == 1 ? projectIds[0] : null;
		if (fallback is not null)
		{
			foreach (var entity in all)
			{
				assignment.TryAdd(entity.Id, fallback);
			}
		}

		// The write fallback is the default project, which must exist.
		var writeFallback = (await GetEntityOrThrowAsync(DefaultWorkspace.Project.StableId)).Id;
		var ids = new List<Guid>();
		var projects = new List<Guid>();
		foreach (var entity in all)
		{
			ids.Add(Guid.Parse(entity.Id));
			projects.Add(Guid.Parse(entity.Kind == "project" ? entity.Id : assignment.GetValueOrDefault(entity.Id, writeFallback)));
		}

		await Execute(
			"""
			UPDATE entities SET project_id = data.project_id
			FROM unnest(@ids::uuid[], @projects::uuid[]) AS data(id, project_id)
			WHERE entities.tenant_id = @tenantId AND entities.id = data.id
			""",
			new { tenantId, ids = ids.ToArray(), projects = projects.ToArray() });
	}

	// ---- project scope ----

	private async Task AssertSelectedProjectEntityAsync(string entityId, bool includeTombstone)
	{
		if (selector is not null && CanonicalReference.IsDirectEntitySelector(selector))
		{
			await AssertCurrentProjectEntityAsync(entityId, includeTombstone);
		}
	}

	private async Task AssertCurrentProjectEntityAsync(string entityId, bool includeTombstone)
	{
		if (!await ProjectEntityExistsAsync(entityId, includeTombstone))
		{
			throw new EntityException($"Entity not found: {entityId}");
		}
	}
}
