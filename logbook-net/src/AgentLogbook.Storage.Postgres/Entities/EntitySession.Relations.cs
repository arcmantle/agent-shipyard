using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

internal sealed partial class EntitySession
{
	// ---- relations ----

	/// <summary>The user that a relation without a stored creator reports.</summary>
	private static readonly string SystemUserId = StableIdentity.DeriveUser(StableIdentity.SystemAuthenticationSubject).Id;

	public async Task<LinkResult> LinkAsync(string actorSubject, RelationRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var fromSelector = request.FromId ?? "undefined";
		var toSelector = request.ToId ?? "undefined";
		await AssertSelectedProjectEntityAsync(fromSelector, includeTombstone: false);
		await AssertSelectedProjectEntityAsync(toSelector, includeTombstone: false);
		return await LinkCoreAsync(actorId, request);
	}

	/// <summary>The link without the project checks. Entity creation uses it for the initial links of the new entity.</summary>
	private async Task<LinkResult> LinkCoreAsync(string actorId, RelationRequest request)
	{
		var fromSelector = request.FromId ?? "undefined";
		var toSelector = request.ToId ?? "undefined";
		if (request.FromId is not null && request.FromId == request.ToId)
		{
			throw new EntityException("Cannot create a relation from an entity to itself.");
		}

		var from = await GetEntityOrThrowAsync(fromSelector);
		var to = await GetEntityOrThrowAsync(toSelector);
		var relationType = request.RelationType ?? "undefined";
		if (!EntityRules.IsAllowedRelation(from.Kind, to.Kind, relationType))
		{
			var valid = EntityRules.AllowedRelationTypes(from.Kind, to.Kind);
			throw new EntityException($"Relation {relationType} is not allowed from {from.Kind} to {to.Kind}. Valid relation types: {(valid.Count == 0 ? "none" : string.Join(", ", valid))}.");
		}

		if (to.Kind == "debt" && EntityRules.IsStructuralRelationType(relationType)
			&& (await GetStructuralParentRelationsAsync(to.Id)).Any(relation => relation.FromId != from.Id || relation.Type != relationType))
		{
			throw new EntityException($"Debt {to.Id} already has a structural owner.");
		}

		if (relationType is "blocks" or "supersedes" && await HasTypedPathAsync(to.Id, from.Id, relationType))
		{
			throw new EntityException($"Linking {from.Id} -> {to.Id} as {relationType} would create a cycle.");
		}

		if (relationType == "supersedes" && to.Kind == "adr" && to.Status == "archived")
		{
			await UpdateStatusCoreAsync(SystemUserId, to.Id, "current");
		}

		var createdAt = TenantWorkspace.Now();
		var inserted = await InsertRelationAsync(from.Id, to.Id, relationType, actorId, createdAt);
		return new LinkResult(new RelationRecord(from.Id, to.Id, relationType, actorId, createdAt), inserted > 0);
	}

	public async Task<UnlinkResult> UnlinkAsync(RelationRequest request)
	{
		await AssertSelectedProjectEntityAsync(request.FromId ?? "undefined", includeTombstone: false);
		await AssertSelectedProjectEntityAsync(request.ToId ?? "undefined", includeTombstone: false);
		var relation = await GetRelationOrThrowAsync(request);
		if (await WouldOrphanSubtreeAsync(relation))
		{
			throw new EntityException($"Unlinking {relation.FromId} -> {relation.ToId} as {relation.Type} would orphan a subtree. Relink or delete descendants first.");
		}

		if (await WouldBreakFullChainInvariantAsync(relation))
		{
			var target = await GetEntityOrThrowAsync(relation.ToId);
			throw new EntityException(
				$"Cannot unlink {relation.FromId} -> {relation.ToId} as {relation.Type}: it is the only remaining structural parent, and every {target.Kind} must have one.");
		}

		return new UnlinkResult(await ReadRelationRecordAsync(relation), await DeleteRelationAsync(relation) > 0);
	}

	public async Task<EntityRelations> QueryRelationsAsync(QueryEntityRelationsRequest request)
	{
		var projectScoped = selector is not null;
		var entityId = request.EntityId ?? "undefined";
		var entity = await ResolveEntityAsync(entityId, includeTombstone: false, projectFilter: projectId)
			?? throw new EntityException($"Entity not found: {entityId}");
		var types = request.Types is { Count: > 0 } ? request.Types.ToArray() : null;
		var typeFilter = types is null ? string.Empty : "AND relations.type = ANY(@types)";
		var includeIncoming = request.Direction is null or "both" or "incoming";
		var includeOutgoing = request.Direction is null or "both" or "outgoing";
		var incomingScope = projectScoped
			? "AND (entities.project_id = @projectId::uuid OR (entities.id = @projectId::uuid AND relations.type = ANY(@structural)))"
			: string.Empty;
		var outgoingScope = projectScoped ? "AND entities.project_id = @projectId::uuid" : string.Empty;
		var parameters = new { tenantId, entityId = entity.Id, projectId, structural = EntityRules.StructuralRelationTypes.ToArray(), types };
		var incoming = includeIncoming
			? await Query<LinkRow>(
				$"""
				SELECT relations.type AS RelationType, {SummaryColumns}
				FROM relations
				JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.from_id
				WHERE relations.tenant_id = @tenantId AND relations.to_id = @entityId::uuid {incomingScope}
					AND entities.tombstone = false {typeFilter}
				ORDER BY entities.id
				""",
				parameters)
			: [];
		var outgoing = includeOutgoing
			? await Query<LinkRow>(
				$"""
				SELECT relations.type AS RelationType, {SummaryColumns}
				FROM relations
				JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.to_id
				WHERE relations.tenant_id = @tenantId AND relations.from_id = @entityId::uuid {outgoingScope}
					AND entities.tombstone = false {typeFilter}
				ORDER BY entities.id
				""",
				parameters)
			: [];
		var statuses = await GetDerivedStatusesAsync();
		return new EntityRelations(
			entity.ToSummary(StatusOf(statuses, entity.Id, entity.Status)),
			[.. incoming.Select(row => new EntityRelationLink(row.RelationType, row.ToSummary(StatusOf(statuses, row.Id, row.Status))))],
			[.. outgoing.Select(row => new EntityRelationLink(row.RelationType, row.ToSummary(StatusOf(statuses, row.Id, row.Status))))],
			PlanEntries: entity.Kind == "issue" ? await GetRelatedPlanEntriesAsync(entity.Id) : []);
	}

	/// <summary>
	/// The relation between two entities that the selectors name. A selector can be an ID, a reference or a short reference. A selector that
	/// names no entity, and a pair without the relation, report the selectors as the caller wrote them.
	/// </summary>
	private async Task<RelationRow> GetRelationOrThrowAsync(RelationRequest request)
	{
		var (from, to, type) = (request.FromId ?? "undefined", request.ToId ?? "undefined", request.RelationType ?? "undefined");
		var fromId = await ResolveRelationEndAsync(from);
		var toId = await ResolveRelationEndAsync(to);
		var found = fromId is null || toId is null
			? null
			: (await Query<RelationRow>(
				"SELECT from_id::text AS FromId, to_id::text AS ToId, type AS Type FROM relations WHERE tenant_id = @tenantId AND from_id = @fromId::uuid AND to_id = @toId::uuid AND type = @type",
				new { tenantId, fromId, toId, type })).FirstOrDefault();
		return found ?? throw new EntityException($"Relation not found: {from} -> {to} as {type}");
	}

	/// <summary>An ID is used as given, so the relations of a deleted entity can still be removed. A reference or short reference resolves to the ID of a live entity.</summary>
	private async Task<string?> ResolveRelationEndAsync(string selector) =>
		UuidPattern().IsMatch(selector) ? selector : (await ResolveEntityAsync(selector, includeTombstone: false, projectFilter: null))?.Id;

	private async Task<RelationRecord> ReadRelationRecordAsync(RelationRow relation) =>
		(await Query<RelationRecord>(
			"SELECT from_id::text AS FromId, to_id::text AS ToId, type AS Type, coalesce(created_by::text, @system) AS CreatedBy, created_at AS CreatedAt FROM relations WHERE tenant_id = @tenantId AND from_id = @fromId::uuid AND to_id = @toId::uuid AND type = @type",
			new { tenantId, fromId = relation.FromId, toId = relation.ToId, type = relation.Type, system = SystemUserId })).First();

	private async Task<List<RelationRow>> GetProjectRelationsAsync(string? scopeProjectId = null) =>
		await Query<RelationRow>(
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
			new { tenantId, projectId = scopeProjectId ?? projectId });

	private async Task<bool> HasTypedPathAsync(string startId, string targetId, string relationType) =>
		CollectReachable([.. (await GetProjectRelationsAsync()).Where(relation => relation.Type == relationType)], startId).Contains(targetId);

	/// <summary>True when removing a structural relation leaves its target, and everything below it, unreachable from every initiative.</summary>
	private async Task<bool> WouldOrphanSubtreeAsync(RelationRow relation)
	{
		if (!EntityRules.IsStructuralRelationType(relation.Type))
		{
			return false;
		}

		var remaining = (await GetProjectRelationsAsync())
			.Where(candidate => !(candidate.FromId == relation.FromId && candidate.ToId == relation.ToId && candidate.Type == relation.Type))
			.ToList();
		var initiativeIds = await Query<string>(
			"SELECT id::text FROM entities WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND tombstone = false AND kind = 'initiative'",
			new { tenantId, projectId });
		var stillReachable = new HashSet<string>();
		foreach (var initiativeId in initiativeIds)
		{
			stillReachable.UnionWith(CollectReachable(remaining, initiativeId));
		}

		return !stillReachable.Contains(relation.ToId) && remaining.Any(candidate => candidate.FromId == relation.ToId);
	}

	/// <summary>True when the relation is the last <c>contains</c> parent of an epic or an initiative.</summary>
	private async Task<bool> WouldBreakFullChainInvariantAsync(RelationRow relation)
	{
		if (relation.Type != "contains")
		{
			return false;
		}

		var target = await GetEntityOrThrowAsync(relation.ToId);
		if (target.Kind is not ("epic" or "initiative"))
		{
			return false;
		}

		var others = await Query<long>(
			"SELECT count(*) FROM relations WHERE tenant_id = @tenantId AND to_id = @toId::uuid AND type = 'contains' AND from_id <> @fromId::uuid",
			new { tenantId, toId = relation.ToId, fromId = relation.FromId });
		return others[0] == 0;
	}
}
