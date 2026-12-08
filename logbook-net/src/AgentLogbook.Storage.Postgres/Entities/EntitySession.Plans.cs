using System.Buffers.Text;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

internal sealed partial class EntitySession
{
	private const int PlanEntryPageSize = 50;

	private const string PlanEntryColumns =
		"plan_entries.id::text AS Id, plan_entries.reference AS Reference, plan_entries.short_reference AS ShortReference, plan_entries.plan_id::text AS PlanId, " +
		"plan_entries.created_by::text AS CreatedBy, plan_entries.updated_by::text AS UpdatedBy, plan_entries.role AS Role, plan_entries.body AS Body, " +
		"plan_entries.scope_direction AS ScopeDirection, plan_entries.revision AS Revision, plan_entries.content_hash AS ContentHash, " +
		"plan_entries.tombstone AS Tombstone, plan_entries.created_at AS CreatedAt, plan_entries.updated_at AS UpdatedAt";

	private sealed class PlanEntryRow
	{
		public string Id { get; init; } = "";

		public string Reference { get; init; } = "";

		public string ShortReference { get; init; } = "";

		public string PlanId { get; init; } = "";

		public string CreatedBy { get; init; } = "";

		public string UpdatedBy { get; init; } = "";

		public string Role { get; init; } = "";

		public string Body { get; init; } = "";

		public string? ScopeDirection { get; init; }

		public int Revision { get; init; }

		public string ContentHash { get; init; } = "";

		public bool Tombstone { get; init; }

		public string CreatedAt { get; init; } = "";

		public string UpdatedAt { get; init; } = "";
	}

	private sealed record PlanEntryState(string Role, string Body, string? ScopeDirection, IReadOnlyList<string> ReferencedEntityIds, IReadOnlyList<string> SupersededEntryIds, bool Tombstone);

	private sealed record PlanRow(string Id, string Status);

	// ---- plan entries ----

	public async Task<PlanEntrySummary> CreatePlanEntryAsync(string actorSubject, CreatePlanEntryRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var planId = request.PlanId ?? "undefined";
		var plan = await GetProjectPlanOrThrowAsync(planId);
		await LockPlanAsync(plan.Id);
		plan = await GetProjectPlanOrThrowAsync(planId);
		var role = request.Role ?? "undefined";
		if (!PlanEntryRules.IsRole(request.Role))
		{
			throw new EntityException($"Invalid Plan entry role: {role}");
		}

		var body = request.Body ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')");
		if (JavaScriptWhiteSpace.Trim(body).Length == 0)
		{
			throw new EntityException("Plan entry body must not be empty.");
		}

		if (role == "scope" && request.ScopeDirection is null)
		{
			throw new EntityException("Scope Plan entries require a scope direction.");
		}

		if (request.ScopeDirection is not null && !PlanEntryRules.IsScopeDirection(request.ScopeDirection))
		{
			throw new EntityException($"Invalid Plan entry scope direction: {request.ScopeDirection}");
		}

		if (role != "scope" && request.ScopeDirection is not null)
		{
			throw new EntityException("Only scope Plan entries can have a scope direction.");
		}

		var referencedEntityIds = await ValidateReferencedEntityIdsAsync(request.ReferencedEntityIds ?? []);
		var supersededEntryIds = await ValidateSupersededEntryIdsAsync(plan.Id, role, request.SupersededEntryIds ?? []);
		var hasExistingEntries = (await Query<int>(
			"SELECT 1 FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid LIMIT 1", new { tenantId, planId = plan.Id })).Count > 0;
		var id = Guid.NewGuid().ToString("D");
		var reference = CanonicalReference.Encode(ReferenceKind.PlanEntry, id);
		var shortReference = await AllocatePlanEntryShortReferenceAsync(id);
		var createdAt = await NextPlanEntryCreatedAtAsync(plan.Id);
		var state = new PlanEntryState(role, body, request.ScopeDirection, referencedEntityIds, supersededEntryIds, false);
		var contentHash = HashOf(state);

		await Execute(
			"""
			INSERT INTO plan_entries (tenant_id, id, reference, short_reference, plan_id, created_by, updated_by, role, body, scope_direction, revision, content_hash, tombstone, created_at, updated_at)
			VALUES (@tenantId, @id::uuid, @reference, @shortReference, @planId::uuid, @actorId::uuid, @actorId::uuid, @role, @body, @scopeDirection, 1, @contentHash, false, @createdAt, @createdAt)
			""",
			new { tenantId, id, reference, shortReference, planId = plan.Id, actorId, role, body, scopeDirection = state.ScopeDirection, contentHash, createdAt });
		await ReplacePlanEntryReferencesAsync(id, referencedEntityIds);
		await ReplacePlanEntrySupersessionsAsync(id, supersededEntryIds);
		await AppendPlanEntryDeltaAsync(id, 1, state, state, actorId, createdAt);
		if (plan.Status == "draft" && !hasExistingEntries)
		{
			await UpdateStatusCoreAsync(actorId, plan.Id, "in-progress");
		}
		else if (plan.Status == "ready")
		{
			await UpdateStatusCoreAsync(actorId, plan.Id, "in-progress");
		}

		return new PlanEntryRecord(
			id, reference, shortReference, plan.Id, actorId, actorId, role, body, state.ScopeDirection, referencedEntityIds, supersededEntryIds,
			false, 1, contentHash, createdAt, createdAt).ToSummary();
	}

	public async Task<PlanEntryRecord> GetPlanEntryAsync(string entryId) => await GetPlanEntryOrThrowAsync(entryId);

	public async Task<PlanEntryRecord> UpdatePlanEntryAsync(string actorSubject, UpdatePlanEntryRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entryId = request.EntryId ?? "undefined";
		var existing = await GetLockedPlanEntryAsync(entryId);
		AssertPlanEntryHead(existing, entryId, request.ExpectedRevision, request.ExpectedContentHash);
		var body = request.Body ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')");
		if (JavaScriptWhiteSpace.Trim(body).Length == 0)
		{
			throw new EntityException("Plan entry body must not be empty.");
		}

		var predecessor = StateOf(existing);
		var successor = predecessor with { Body = body, Tombstone = false };
		var revision = existing.Revision + 1;
		var updatedAt = TenantWorkspace.Now();
		var contentHash = HashOf(successor);
		var changed = await Execute(
			"""
			UPDATE plan_entries SET body = @body, updated_by = @actorId::uuid, revision = @revision, content_hash = @contentHash, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash AND tombstone = false
			""",
			new { tenantId, body, actorId, revision, contentHash, updatedAt, id = existing.Id, expectedRevision = request.ExpectedRevision, expectedContentHash = request.ExpectedContentHash });
		if (changed == 0)
		{
			throw await PlanEntryConflictAsync(entryId);
		}

		await AppendPlanEntryDeltaAsync(existing.Id, revision, successor, predecessor, actorId, updatedAt);
		await ReopenReadyPlanAsync(existing.PlanId, actorId);
		return await GetPlanEntryOrThrowAsync(existing.Id);
	}

	public async Task<PlanEntryRecord> DeletePlanEntryAsync(string actorSubject, DeletePlanEntryRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entryId = request.EntryId ?? "undefined";
		var existing = await GetLockedPlanEntryAsync(entryId);
		AssertPlanEntryHead(existing, entryId, request.ExpectedRevision, request.ExpectedContentHash);
		var predecessor = StateOf(existing);
		var successor = predecessor with { Tombstone = true };
		var revision = existing.Revision + 1;
		var updatedAt = TenantWorkspace.Now();
		var contentHash = HashOf(successor);
		var changed = await Execute(
			"""
			UPDATE plan_entries SET updated_by = @actorId::uuid, revision = @revision, content_hash = @contentHash, tombstone = true, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash AND tombstone = false
			""",
			new { tenantId, actorId, revision, contentHash, updatedAt, id = existing.Id, expectedRevision = request.ExpectedRevision, expectedContentHash = request.ExpectedContentHash });
		if (changed == 0)
		{
			throw await PlanEntryConflictAsync(entryId);
		}

		await AppendPlanEntryDeltaAsync(existing.Id, revision, successor, predecessor, actorId, updatedAt);
		await ReopenReadyPlanAsync(existing.PlanId, actorId);
		return await GetPlanEntryOrThrowAsync(existing.Id);
	}

	public async Task<LinkResult> LinkPlanEntryEntityAsync(string actorSubject, PlanEntryLinkRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entryId = request.EntryId ?? "undefined";
		var entry = await GetLockedPlanEntryAsync(entryId);
		AssertPlanEntryHead(entry, entryId, entry.Revision, entry.ContentHash);
		var targetId = await GetProjectEntityIdOrThrowAsync(request.TargetId ?? "undefined");
		if (entry.ReferencedEntityIds.Contains(targetId))
		{
			return new LinkResult(new RelationRecord(entry.Id, targetId, "informs", entry.UpdatedBy, entry.UpdatedAt), false);
		}

		var updated = await RevisePlanEntryReferencesAsync(entry, [.. entry.ReferencedEntityIds, targetId], actorId);
		return new LinkResult(new RelationRecord(updated.Id, targetId, "informs", actorId, updated.UpdatedAt), true);
	}

	public async Task<UnlinkResult> UnlinkPlanEntryEntityAsync(string actorSubject, PlanEntryLinkRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var entryId = request.EntryId ?? "undefined";
		var entry = await GetLockedPlanEntryAsync(entryId);
		AssertPlanEntryHead(entry, entryId, entry.Revision, entry.ContentHash);
		var targetId = await GetProjectEntityIdOrThrowAsync(request.TargetId ?? "undefined");
		if (!entry.ReferencedEntityIds.Contains(targetId))
		{
			return new UnlinkResult(new RelationRecord(entry.Id, targetId, "informs", entry.UpdatedBy, entry.UpdatedAt), false);
		}

		var updated = await RevisePlanEntryReferencesAsync(entry, [.. entry.ReferencedEntityIds.Where(id => id != targetId)], actorId);
		return new UnlinkResult(new RelationRecord(updated.Id, targetId, "informs", actorId, updated.UpdatedAt), true);
	}

	public async Task<IReadOnlyList<PlanEntryRecord>> ListPlanEntriesAsync(string? requestedPlanId)
	{
		var plan = await GetProjectPlanOrThrowAsync(requestedPlanId ?? "undefined");
		return await ListPlanEntriesOfAsync(plan.Id);
	}

	public async Task<PlanEntryPage> ListPlanEntryPageAsync(ListPlanEntryPageRequest request)
	{
		var plan = await GetProjectPlanOrThrowAsync(request.PlanId ?? "undefined");
		(string CreatedAt, string Reference)? cursor = string.IsNullOrEmpty(request.Before) ? null : DecodePlanEntryCursor(request.Before);
		var beforePredicate = cursor is null ? string.Empty : "AND (created_at < @cursorCreatedAt OR (created_at = @cursorCreatedAt AND reference < @cursorReference))";
		var parameters = new { tenantId, planId = plan.Id, cursorCreatedAt = cursor?.CreatedAt, cursorReference = cursor?.Reference, limit = PlanEntryPageSize };
		var available = (await Query<long>($"SELECT COUNT(*) FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid {beforePredicate}", parameters)).Single();
		var total = (await Query<long>("SELECT COUNT(*) FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid", parameters)).Single();
		var all = request.All == true;
		var rows = all
			? await Query<PlanEntryRow>(
				$"SELECT {PlanEntryColumns} FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid {beforePredicate} ORDER BY created_at ASC, reference ASC", parameters)
			: await Query<PlanEntryRow>(
				$"""
				SELECT * FROM (
					SELECT {PlanEntryColumns} FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid {beforePredicate}
					ORDER BY created_at DESC, reference DESC LIMIT @limit
				) AS page ORDER BY CreatedAt ASC, Reference ASC
				""",
				parameters);
		var entries = await ToPlanEntryRecordsAsync(rows);
		var oldest = entries.Count > 0 ? entries[0] : null;
		return new PlanEntryPage(
			entries,
			(int)total,
			!all && oldest is not null && available > entries.Count ? EncodePlanEntryCursor(oldest.CreatedAt, oldest.Reference) : null);
	}

	public async Task<IReadOnlyList<PlanEntryHistoryEntry>> ListPlanEntryHistoryAsync(string? requestedEntryId)
	{
		var row = await FindPlanEntryAsync(requestedEntryId ?? "undefined");
		if (row is null)
		{
			return [];
		}

		var head = (await ToPlanEntryRecordsAsync([row]))[0];
		var headState = new PlanEntryState(head.Role, row.Body, head.ScopeDirection, head.ReferencedEntityIds, head.SupersededEntryIds, head.Tombstone);
		var patches = await Query<RevisionRow>(
			"""
			SELECT id::text AS Id, revision AS Revision, author AS Author, created_at AS CreatedAt, patch_format AS PatchFormat, reverse_patch AS ReversePatch,
				source_hash AS SourceHash, target_hash AS TargetHash, restored_from_revision AS RestoredFromRevision
			FROM revision_entries
			WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND record_kind = 'plan-entry' AND record_key = @recordKey
			ORDER BY revision
			""",
			new { tenantId, projectId, recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, head.Id) });
		var patchByRevision = patches.ToDictionary(patch => patch.Revision);
		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.PlanEntry);
		var history = new List<PlanEntryHistoryEntry>();
		foreach (var patch in patches)
		{
			var state = JsonOf(headState);
			for (var revision = head.Revision; revision > patch.Revision; revision--)
			{
				if (!patchByRevision.TryGetValue(revision, out var step))
				{
					throw new EntityException($"Broken delta chain for Plan entry: delta for revision {revision} is missing.");
				}

				state = ApplyPatch(state, step, registry);
			}

			var materialized = PlanEntryStateOf(state);
			history.Add(new PlanEntryHistoryEntry(
				head.Id, patch.Revision, head.Revision, materialized.Role, materialized.Body, materialized.ScopeDirection, materialized.ReferencedEntityIds,
				materialized.SupersededEntryIds, materialized.Tombstone, patch.Author, patch.CreatedAt, patch.RestoredFromRevision));
		}

		return history;
	}

	public async Task<PlanConfirmationResult> ConfirmPlanAsync(string actorSubject, ConfirmPlanRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var planId = request.PlanId ?? "undefined";
		await AssertSelectedProjectEntityAsync(planId, includeTombstone: false);
		var row = await GetEntityOrThrowAsync(planId);
		if (row.Kind == "plan")
		{
			// Entry writes lock the same row, so the digest check and the status write see one snapshot.
			await LockPlanAsync(row.Id);
			row = await GetEntityOrThrowAsync(planId);
		}

		if (row.Kind != "plan")
		{
			throw new EntityException($"Plan not found: {planId}");
		}

		var plan = row.ToRecord();
		var proposed = PlanProjection.ProjectProposed(plan, await ListPlanEntriesOfAsync(plan.Id));
		if (proposed.SnapshotDigest != request.SnapshotDigest)
		{
			throw new EntityException($"Plan snapshot is stale: {planId}");
		}

		if (proposed.HasActiveQuestions)
		{
			throw new EntityException($"Plan has active questions: {planId}");
		}

		if (plan.Status == "ready")
		{
			return new PlanConfirmationResult(plan.ToSummary(), "ready", false);
		}

		if (plan.Status != "in-progress")
		{
			throw new EntityException($"Plan is not ready for confirmation: {planId}");
		}

		var updated = await UpdateStatusCoreAsync(actorId, plan.Id, "ready");
		return new PlanConfirmationResult(updated.Entity, updated.PreviousStatus, true);
	}

	/// <summary>The entries of the Plans that reference an issue, for the issue reads. A deleted Plan has no entries here.</summary>
	private async Task<IReadOnlyList<PlanEntryRecord>> GetRelatedPlanEntriesAsync(string issueId)
	{
		var planIds = await Query<string>(
			"""
			SELECT DISTINCT plan_entries.plan_id::text
			FROM plan_entries
			JOIN plan_entry_references ON plan_entry_references.tenant_id = plan_entries.tenant_id AND plan_entry_references.plan_entry_id = plan_entries.id
			JOIN entities AS plans ON plans.tenant_id = plan_entries.tenant_id AND plans.id = plan_entries.plan_id
			WHERE plan_entries.tenant_id = @tenantId
				AND plan_entry_references.entity_id = @issueId::uuid
				AND plans.project_id = @projectId::uuid
				AND plans.kind = 'plan'
				AND plans.tombstone = false
			ORDER BY plan_entries.plan_id::text
			""",
			new { tenantId, issueId, projectId });
		var related = new List<PlanEntryRecord>();
		foreach (var planId in planIds)
		{
			related.AddRange((await ListPlanEntriesOfAsync(planId)).Where(entry => entry.ReferencedEntityIds.Contains(issueId)));
		}

		return related;
	}

	private async Task<IReadOnlyList<PlanEntryRecord>> ListPlanEntriesOfAsync(string planId) =>
		await ToPlanEntryRecordsAsync(await Query<PlanEntryRow>(
			$"SELECT {PlanEntryColumns} FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid ORDER BY created_at, reference", new { tenantId, planId }));

	/// <summary>Serializes the writes of one Plan: its entry writes and its confirmation hold this row lock until the transaction ends.</summary>
	private async Task LockPlanAsync(string planId) =>
		await Execute("SELECT 1 FROM entities WHERE tenant_id = @tenantId AND id = @planId::uuid FOR UPDATE", new { tenantId, planId });

	/// <summary>Reads an entry, locks its Plan, then reads the entry again so the caller sees the head that other writers committed.</summary>
	private async Task<PlanEntryRecord> GetLockedPlanEntryAsync(string entryId)
	{
		var entry = await GetPlanEntryOrThrowAsync(entryId);
		await LockPlanAsync(entry.PlanId);
		return await GetPlanEntryOrThrowAsync(entryId);
	}

	private async Task<PlanRow> GetProjectPlanOrThrowAsync(string planId) =>
		(await Query<PlanRow>(
			"""
			SELECT id::text AS Id, status AS Status FROM entities
			WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND kind = 'plan' AND tombstone = false
				AND (id::text = @planId OR reference = @planId OR short_reference = @planId)
			""",
			new { tenantId, projectId, planId })).FirstOrDefault()
		?? throw new EntityException($"Plan not found: {planId}");

	private async Task<PlanEntryRow?> FindPlanEntryAsync(string entryId) =>
		(await Query<PlanEntryRow>(
			$"""
			SELECT {PlanEntryColumns} FROM plan_entries
			JOIN entities AS plans ON plans.tenant_id = plan_entries.tenant_id AND plans.id = plan_entries.plan_id
			WHERE plan_entries.tenant_id = @tenantId AND plans.project_id = @projectId::uuid
				AND (plan_entries.id::text = @entryId OR plan_entries.reference = @entryId OR plan_entries.short_reference = @entryId)
			""",
			new { tenantId, projectId, entryId })).FirstOrDefault();

	private async Task<PlanEntryRecord> GetPlanEntryOrThrowAsync(string entryId)
	{
		var row = await FindPlanEntryAsync(entryId) ?? throw new EntityException($"Plan entry not found: {entryId}");
		return (await ToPlanEntryRecordsAsync([row]))[0];
	}

	private async Task<List<PlanEntryRecord>> ToPlanEntryRecordsAsync(IReadOnlyList<PlanEntryRow> rows)
	{
		if (rows.Count == 0)
		{
			return [];
		}

		var ids = rows.Select(row => row.Id).ToArray();
		var references = (await Query<(string EntryId, string EntityId)>(
			"SELECT plan_entry_id::text AS EntryId, entity_id::text AS EntityId FROM plan_entry_references WHERE tenant_id = @tenantId AND plan_entry_id = ANY(@ids::uuid[]) ORDER BY plan_entry_id, position",
			new { tenantId, ids })).ToLookup(link => link.EntryId, link => link.EntityId);
		var supersessions = (await Query<(string EntryId, string SupersededId)>(
			"SELECT plan_entry_id::text AS EntryId, superseded_entry_id::text AS SupersededId FROM plan_entry_supersessions WHERE tenant_id = @tenantId AND plan_entry_id = ANY(@ids::uuid[]) ORDER BY plan_entry_id, position",
			new { tenantId, ids })).ToLookup(link => link.EntryId, link => link.SupersededId);
		return
		[
			.. rows.Select(row => new PlanEntryRecord(
				row.Id, row.Reference, row.ShortReference, row.PlanId, row.CreatedBy, row.UpdatedBy, row.Role,
				row.Tombstone ? null : row.Body, row.ScopeDirection, [.. references[row.Id]], [.. supersessions[row.Id]],
				row.Tombstone, row.Revision, row.ContentHash, row.CreatedAt, row.UpdatedAt)),
		];
	}

	private async Task<IReadOnlyList<string>> ValidateReferencedEntityIdsAsync(IReadOnlyList<string> referencedEntityIds)
	{
		var resolved = new List<string>();
		foreach (var entityId in referencedEntityIds)
		{
			resolved.Add(await GetProjectEntityIdOrThrowAsync(entityId));
		}

		if (resolved.Distinct(StringComparer.Ordinal).Count() != resolved.Count)
		{
			throw new EntityException("Plan entry references contain duplicate entities.");
		}

		return resolved;
	}

	private async Task<string> GetProjectEntityIdOrThrowAsync(string entityId) =>
		(await Query<string>(
			"""
			SELECT id::text FROM entities WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND tombstone = false
				AND (id::text = @entityId OR reference = @entityId OR short_reference = @entityId)
			""",
			new { tenantId, projectId, entityId })).FirstOrDefault()
		?? throw new EntityException($"Entity not found: {entityId}");

	private async Task<IReadOnlyList<string>> ValidateSupersededEntryIdsAsync(string planId, string role, IReadOnlyList<string> supersededEntryIds)
	{
		var resolved = new List<string>();
		foreach (var entryId in supersededEntryIds)
		{
			var entry = await GetPlanEntryOrThrowAsync(entryId);
			if (entry.PlanId != planId || entry.Tombstone)
			{
				throw new EntityException($"Plan entry not found: {entryId}");
			}

			if (role == "decision" && entry.Role is not ("question" or "decision"))
			{
				throw new EntityException("A decision can supersede only question or decision Plan entries.");
			}

			resolved.Add(entry.Id);
		}

		if (resolved.Distinct(StringComparer.Ordinal).Count() != resolved.Count)
		{
			throw new EntityException("Plan entry supersessions contain duplicate entries.");
		}

		return resolved;
	}

	private async Task ReplacePlanEntryReferencesAsync(string entryId, IReadOnlyList<string> entityIds)
	{
		await Execute("DELETE FROM plan_entry_references WHERE tenant_id = @tenantId AND plan_entry_id = @entryId::uuid", new { tenantId, entryId });
		for (var position = 0; position < entityIds.Count; position++)
		{
			await Execute(
				"INSERT INTO plan_entry_references (tenant_id, plan_entry_id, entity_id, position) VALUES (@tenantId, @entryId::uuid, @entityId::uuid, @position)",
				new { tenantId, entryId, entityId = entityIds[position], position });
		}
	}

	private async Task ReplacePlanEntrySupersessionsAsync(string entryId, IReadOnlyList<string> supersededEntryIds)
	{
		await Execute("DELETE FROM plan_entry_supersessions WHERE tenant_id = @tenantId AND plan_entry_id = @entryId::uuid", new { tenantId, entryId });
		for (var position = 0; position < supersededEntryIds.Count; position++)
		{
			await Execute(
				"INSERT INTO plan_entry_supersessions (tenant_id, plan_entry_id, superseded_entry_id, position) VALUES (@tenantId, @entryId::uuid, @supersededId::uuid, @position)",
				new { tenantId, entryId, supersededId = supersededEntryIds[position], position });
		}
	}

	private async Task<PlanEntryRecord> RevisePlanEntryReferencesAsync(PlanEntryRecord entry, IReadOnlyList<string> referencedEntityIds, string actorId)
	{
		var predecessor = StateOf(entry);
		var successor = predecessor with { ReferencedEntityIds = referencedEntityIds };
		var revision = entry.Revision + 1;
		var updatedAt = TenantWorkspace.Now();
		var contentHash = HashOf(successor);
		var changed = await Execute(
			"""
			UPDATE plan_entries SET updated_by = @actorId::uuid, revision = @revision, content_hash = @contentHash, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash AND tombstone = false
			""",
			new { tenantId, actorId, revision, contentHash, updatedAt, id = entry.Id, expectedRevision = entry.Revision, expectedContentHash = entry.ContentHash });
		if (changed == 0)
		{
			throw await PlanEntryConflictAsync(entry.Id);
		}

		await ReplacePlanEntryReferencesAsync(entry.Id, referencedEntityIds);
		await AppendPlanEntryDeltaAsync(entry.Id, revision, successor, predecessor, actorId, updatedAt);
		return await GetPlanEntryOrThrowAsync(entry.Id);
	}

	private async Task ReopenReadyPlanAsync(string planId, string actorId)
	{
		var plan = await GetProjectPlanOrThrowAsync(planId);
		if (plan.Status == "ready")
		{
			await UpdateStatusCoreAsync(actorId, plan.Id, "in-progress");
		}
	}

	private async Task<PlanEntryConflictError> PlanEntryConflictAsync(string entryId)
	{
		var current = await GetPlanEntryOrThrowAsync(entryId);
		return new PlanEntryConflictError(current.Id, current.Revision, current.ContentHash);
	}

	private static void AssertPlanEntryHead(PlanEntryRecord entry, string entryId, int? expectedRevision, string? expectedContentHash)
	{
		if (entry.Tombstone)
		{
			throw new EntityException($"Plan entry not found: {entryId}");
		}

		if (entry.Revision != expectedRevision || entry.ContentHash != expectedContentHash)
		{
			throw new PlanEntryConflictError(entry.Id, entry.Revision, entry.ContentHash);
		}
	}

	private static PlanEntryState StateOf(PlanEntryRecord entry) =>
		new(
			entry.Role,
			entry.Body ?? throw new EntityException($"Plan entry body is unavailable: {entry.Id}"),
			entry.ScopeDirection,
			entry.ReferencedEntityIds,
			entry.SupersededEntryIds,
			entry.Tombstone);

	private static string HashOf(PlanEntryState state) =>
		ContentHash.ForPlanEntry(state.Role, state.Body, state.ScopeDirection, state.ReferencedEntityIds, state.SupersededEntryIds, state.Tombstone);

	private static JsonObject JsonOf(PlanEntryState state) =>
		new()
		{
			["role"] = state.Role,
			["body"] = state.Body,
			["scopeDirection"] = state.ScopeDirection,
			["referencedEntityIds"] = new JsonArray([.. state.ReferencedEntityIds.Select(id => (JsonNode?)JsonValue.Create(id))]),
			["supersededEntryIds"] = new JsonArray([.. state.SupersededEntryIds.Select(id => (JsonNode?)JsonValue.Create(id))]),
			["tombstone"] = state.Tombstone,
		};

	private static PlanEntryState PlanEntryStateOf(JsonObject state) =>
		new(
			state["role"]!.GetValue<string>(),
			state["body"]!.GetValue<string>(),
			state["scopeDirection"]?.GetValue<string>(),
			[.. state["referencedEntityIds"]!.AsArray().Select(node => node!.GetValue<string>())],
			[.. state["supersededEntryIds"]!.AsArray().Select(node => node!.GetValue<string>())],
			state["tombstone"]!.GetValue<bool>());

	private async Task AppendPlanEntryDeltaAsync(string entryId, int revision, PlanEntryState successor, PlanEntryState predecessor, string author, string createdAt)
	{
		var transition = ReverseFieldPatch.Create(JsonOf(successor), JsonOf(predecessor), ReversePatchRegistry.For(RevisionPatchRecordKind.PlanEntry));
		await Execute(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash, restored_from_revision, created_at)
			VALUES (@id, @tenantId, @projectId::uuid, 'plan-entry', @recordKey, @revision, @author, @patchFormat, @reversePatch, @sourceHash, @targetHash, NULL, @createdAt)
			""",
			new
			{
				id = Guid.NewGuid().ToString("D"),
				tenantId,
				projectId,
				recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, entryId),
				revision,
				author,
				patchFormat = transition.PatchFormat,
				reversePatch = transition.ReversePatch,
				sourceHash = Convert.FromHexString(transition.SourceHash),
				targetHash = Convert.FromHexString(transition.TargetHash),
				createdAt,
			});
	}

	private async Task<string> AllocatePlanEntryShortReferenceAsync(string id)
	{
		var baseReference = CanonicalReference.ShortReference(id, "planEntry");
		var reference = baseReference;
		for (var suffix = 2; (await Query<string>("SELECT id::text FROM plan_entries WHERE tenant_id = @tenantId AND short_reference = @reference", new { tenantId, reference })).Count > 0; suffix++)
		{
			reference = $"{baseReference}-{suffix}";
		}

		return reference;
	}

	/// <summary>The time of the next entry: now, or one millisecond after the newest entry of the Plan, so the order of creation is strict.</summary>
	private async Task<string> NextPlanEntryCreatedAtAsync(string planId)
	{
		var latest = (await Query<string>(
			"SELECT created_at FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = @planId::uuid ORDER BY created_at DESC, reference DESC LIMIT 1", new { tenantId, planId })).FirstOrDefault();
		var now = DateTimeOffset.UtcNow;
		if (latest is not null && DateTimeOffset.TryParse(latest, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var newest) && newest.AddMilliseconds(1) > now)
		{
			now = newest.AddMilliseconds(1);
		}

		return now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
	}

	private static string EncodePlanEntryCursor(string createdAt, string reference) =>
		Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string> { ["createdAt"] = createdAt, ["reference"] = reference })));

	private static (string CreatedAt, string Reference) DecodePlanEntryCursor(string value)
	{
		try
		{
			using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(value));
			if (document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty("createdAt", out var createdAt) && createdAt.ValueKind == JsonValueKind.String
				&& document.RootElement.TryGetProperty("reference", out var reference) && reference.ValueKind == JsonValueKind.String)
			{
				return (createdAt.GetString()!, reference.GetString()!);
			}
		}
		catch (Exception exception) when (exception is JsonException or FormatException)
		{
		}

		throw new EntityException("Invalid Plan entry cursor.");
	}
}
