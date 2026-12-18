using AgentLogbook.Core.Entities;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Workspaces;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

public static partial class TenantAdmin
{
	private sealed record InitiativeRow(Guid Id, string Reference, string? ShortReference, string Title, string Kind, Guid ProjectId, string ProjectTitle);

	private sealed record RelationEdge(Guid FromId, Guid ToId, string Type);

	private sealed record InitiativePlan(
		InitiativeRow Initiative,
		Guid[] SubtreeEntityIds,
		Guid[] HandoffIds,
		Guid[] AllEntityIds,
		Guid[] ContextIds,
		Guid[] ContextTermIds,
		Guid[] IssueCommentIds,
		Guid[] PlanEntryIds,
		int OrchestrationRunCount,
		int CrossProjectRelationCount,
		bool AlreadyInTarget);

	/// <summary>Previews moving one or more initiatives and their full subtrees to another project without modifying data.</summary>
	public static Task<InspectInitiativeMoveResult> InspectInitiativeMoveAsync(
		NpgsqlDataSource dataSource, string ownTenantId, InspectInitiativeMoveRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			var targetSelector = RequireTargetProject(request.TargetProject);
			var initiatives = await ResolveInitiativesAsync(connection, transaction, ownTenantId, request.Initiatives, cancellationToken);
			var target = await TryResolveProjectAsync(connection, transaction, ownTenantId, targetSelector, cancellationToken);
			if (target is null && !request.CreateProject)
			{
				throw new TenantAdminException($"Project \"{targetSelector}\" was not found in this tenant. Pass --create-project to create it.");
			}

			string? targetEpicId = target is null
				? null
				: await FindProjectEpicIdAsync(connection, transaction, ownTenantId, target.Id, cancellationToken);

			var plans = await BuildMovePlansAsync(connection, transaction, ownTenantId, initiatives, target?.Id, cancellationToken);
			var items = plans.Select(ToItem).ToList();
			var toMove = plans.Where(plan => !plan.AlreadyInTarget).ToList();
			var revisionCount = await CountRevisionEntriesForPlansAsync(connection, transaction, ownTenantId, toMove, target?.Id, cancellationToken);

			return new InspectInitiativeMoveResult(
				target?.Id.ToString(),
				target?.Reference,
				target?.Title ?? targetSelector,
				targetEpicId,
				TargetProjectExists: target is not null,
				WillCreateProject: target is null && request.CreateProject,
				items,
				TotalEntitiesToMove: toMove.Sum(plan => plan.AllEntityIds.Length),
				TotalContextsToMove: toMove.Sum(plan => plan.ContextIds.Length),
				TotalOrchestrationRunsToMove: toMove.Sum(plan => plan.OrchestrationRunCount),
				TotalRevisionEntriesToMove: revisionCount);
		}, cancellationToken);
	}

	/// <summary>Moves one or more initiatives and their full subtrees, handoffs, orchestration runs, and revision history to a target project inside one transaction.</summary>
	public static Task<MoveInitiativesResult> MoveInitiativesAsync(
		NpgsqlDataSource dataSource, string ownTenantId, string actorSubject, MoveInitiativesRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			var targetSelector = RequireTargetProject(request.TargetProject);
			var initiatives = await ResolveInitiativesAsync(connection, transaction, ownTenantId, request.Initiatives, cancellationToken);

			var workspace = new TenantWorkspace(connection, transaction, ownTenantId, cancellationToken);
			InitializedWorkspace initialized;
			try
			{
				initialized = await workspace.OpenByIdentityAsync(targetSelector, createIfMissing: request.CreateProject);
			}
			catch (WorkspaceException ex)
			{
				throw new TenantAdminException(ex.Message);
			}

			var targetProjectId = Guid.Parse(initialized.Project.Id);
			var targetEpicId = initialized.Epic.Id;
			var plans = await BuildMovePlansAsync(connection, transaction, ownTenantId, initiatives, targetProjectId, cancellationToken);
			var items = plans.Select(ToItem).ToList();
			var toMove = plans.Where(plan => !plan.AlreadyInTarget).ToList();

			var session = new EntitySession(connection, transaction, ownTenantId, initialized.Project.Id, null, workspace, cancellationToken);
			foreach (var plan in toMove)
			{
				await session.MoveAsync(actorSubject, new MoveEntityRequest(plan.Initiative.Id.ToString(), targetEpicId));
			}

			var movedRevisions = await MigrateRevisionEntriesAsync(connection, transaction, ownTenantId, toMove, targetProjectId, cancellationToken);

			return new MoveInitiativesResult(
				initialized.Project.Id,
				initialized.Project.Reference,
				initialized.Project.Title,
				targetEpicId,
				initialized.Created,
				items,
				MovedInitiativeCount: toMove.Count,
				MovedEntityCount: toMove.Sum(plan => plan.AllEntityIds.Length),
				MovedOrchestrationRunCount: toMove.Sum(plan => plan.OrchestrationRunCount),
				MovedRevisionEntryCount: movedRevisions);
		}, cancellationToken);
	}

	private static string RequireTargetProject(string? targetProject)
	{
		var trimmed = targetProject?.Trim() ?? string.Empty;
		if (trimmed.Length == 0)
		{
			throw new TenantAdminException("Target project must not be empty.");
		}

		return trimmed;
	}

	private static async Task<ProjectTarget?> TryResolveProjectAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string selector, CancellationToken cancellationToken)
	{
		var matches = (await connection.QueryAsync<ProjectTarget>(new CommandDefinition(
			"""
			SELECT id AS Id, reference AS Reference, title AS Title
			FROM entities
			WHERE tenant_id = @tenantId
				AND kind = 'project'
				AND NOT tombstone
				AND (
					lower(title) = lower(@selector)
					OR lower(reference) = lower(@selector)
					OR lower(coalesce(short_reference, '')) = lower(@selector)
					OR lower(id::text) = lower(@selector)
				)
			ORDER BY id
			""",
			new { tenantId, selector }, transaction, cancellationToken: cancellationToken))).AsList();

		return matches.Count switch
		{
			0 => null,
			1 => matches[0],
			_ => throw new TenantAdminException(
				$"Project \"{selector}\" matches more than one project ({string.Join(", ", matches.Select(match => match.Reference))}). Use a project reference instead."),
		};
	}

	private static async Task<string?> FindProjectEpicIdAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid projectId, CancellationToken cancellationToken) =>
		await connection.QueryFirstOrDefaultAsync<string>(new CommandDefinition(
			"""
			SELECT e.id::text
			FROM relations r
			JOIN entities e ON e.tenant_id = r.tenant_id AND e.id = r.to_id
			WHERE r.tenant_id = @tenantId
				AND r.from_id = @projectId
				AND r.type = 'contains'
				AND e.kind = 'epic'
				AND NOT e.tombstone
			ORDER BY CASE WHEN e.title = 'Default Epic' THEN 0 ELSE 1 END, e.created_at, e.id
			LIMIT 1
			""",
			new { tenantId, projectId }, transaction, cancellationToken: cancellationToken));

	private static async Task<List<InitiativeRow>> ResolveInitiativesAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, IReadOnlyList<string>? selectors, CancellationToken cancellationToken)
	{
		if (selectors is null || selectors.Count == 0)
		{
			throw new TenantAdminException("At least one initiative ID or reference is required.");
		}

		var result = new List<InitiativeRow>();
		var seenIds = new HashSet<Guid>();
		foreach (var raw in selectors)
		{
			var selector = raw?.Trim() ?? string.Empty;
			if (selector.Length == 0)
			{
				continue;
			}

			var matches = (await connection.QueryAsync<InitiativeRow>(new CommandDefinition(
				"""
				SELECT e.id AS Id, e.reference AS Reference, e.short_reference AS ShortReference, e.title AS Title, e.kind AS Kind,
					e.project_id AS ProjectId, coalesce(p.title, '') AS ProjectTitle
				FROM entities e
				LEFT JOIN entities p ON p.tenant_id = e.tenant_id AND p.id = e.project_id
				WHERE e.tenant_id = @tenantId
					AND NOT e.tombstone
					AND (
						lower(e.reference) = lower(@selector)
						OR lower(coalesce(e.short_reference, '')) = lower(@selector)
						OR lower(e.id::text) = lower(@selector)
					)
				ORDER BY e.id
				""",
				new { tenantId, selector }, transaction, cancellationToken: cancellationToken))).AsList();

			if (matches.Count == 0)
			{
				throw new TenantAdminException($"Initiative \"{selector}\" was not found in this tenant.");
			}

			if (matches.Count > 1)
			{
				throw new TenantAdminException($"Initiative selector \"{selector}\" is ambiguous ({string.Join(", ", matches.Select(match => match.Reference))}).");
			}

			var match = matches[0];
			if (match.Kind != "initiative")
			{
				throw new TenantAdminException($"Entity \"{selector}\" is a {match.Kind}, not an initiative.");
			}

			if (seenIds.Add(match.Id))
			{
				result.Add(match);
			}
		}

		if (result.Count == 0)
		{
			throw new TenantAdminException("At least one initiative ID or reference is required.");
		}

		return result;
	}

	private static async Task<List<InitiativePlan>> BuildMovePlansAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, List<InitiativeRow> initiatives, Guid? targetProjectId, CancellationToken cancellationToken)
	{
		var allRelations = (await connection.QueryAsync<RelationEdge>(new CommandDefinition(
			"SELECT from_id AS FromId, to_id AS ToId, type AS Type FROM relations WHERE tenant_id = @tenantId",
			new { tenantId }, transaction, cancellationToken: cancellationToken))).AsList();

		var structuralByFrom = allRelations
			.Where(edge => EntityRules.IsStructuralRelationType(edge.Type))
			.GroupBy(edge => edge.FromId)
			.ToDictionary(group => group.Key, group => group.Select(edge => edge.ToId).ToList());

		var handoffsByTarget = allRelations
			.Where(edge => edge.Type == "handsOff")
			.GroupBy(edge => edge.ToId)
			.ToDictionary(group => group.Key, group => group.Select(edge => edge.FromId).ToList());

		var plans = new List<InitiativePlan>(initiatives.Count);
		foreach (var initiative in initiatives)
		{
			var subtree = new HashSet<Guid> { initiative.Id };
			var queue = new Queue<Guid>();
			queue.Enqueue(initiative.Id);
			while (queue.Count > 0)
			{
				var current = queue.Dequeue();
				if (!structuralByFrom.TryGetValue(current, out var children))
				{
					continue;
				}

				foreach (var child in children)
				{
					if (subtree.Add(child))
					{
						queue.Enqueue(child);
					}
				}
			}

			var handoffs = new HashSet<Guid>();
			foreach (var nodeId in subtree)
			{
				if (!handoffsByTarget.TryGetValue(nodeId, out var linkedHandoffs))
				{
					continue;
				}

				foreach (var handoffId in linkedHandoffs)
				{
					if (!subtree.Contains(handoffId))
					{
						handoffs.Add(handoffId);
					}
				}
			}

			var allIds = subtree.Concat(handoffs).ToArray();
			var allIdSet = allIds.ToHashSet();

			var contextIds = (await connection.QueryAsync<Guid>(new CommandDefinition(
				"SELECT id FROM contexts WHERE tenant_id = @tenantId AND scope_entity_id = ANY(@allIds)",
				new { tenantId, allIds }, transaction, cancellationToken: cancellationToken))).ToArray();

			var contextTermIds = contextIds.Length == 0
				? []
				: (await connection.QueryAsync<Guid>(new CommandDefinition(
					"""
					SELECT ct.id
					FROM context_terms ct
					JOIN contexts c ON c.tenant_id = ct.tenant_id AND c.key = ct.context_key
					WHERE ct.tenant_id = @tenantId AND c.id = ANY(@contextIds)
					""",
					new { tenantId, contextIds }, transaction, cancellationToken: cancellationToken))).ToArray();

			var commentIds = (await connection.QueryAsync<Guid>(new CommandDefinition(
				"SELECT id FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = ANY(@allIds)",
				new { tenantId, allIds }, transaction, cancellationToken: cancellationToken))).ToArray();

			var planEntryIds = (await connection.QueryAsync<Guid>(new CommandDefinition(
				"SELECT id FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@allIds)",
				new { tenantId, allIds }, transaction, cancellationToken: cancellationToken))).ToArray();

			var runCount = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
				"SELECT COUNT(*)::int FROM orchestration_runs WHERE tenant_id = @tenantId AND initiative_id = @initiativeId",
				new { tenantId, initiativeId = initiative.Id }, transaction, cancellationToken: cancellationToken));

			var crossProjectLinks = allRelations.Count(edge =>
				!EntityRules.IsStructuralRelationType(edge.Type)
				&& edge.Type != "handsOff"
				&& ((allIdSet.Contains(edge.FromId) && !allIdSet.Contains(edge.ToId))
					|| (!allIdSet.Contains(edge.FromId) && allIdSet.Contains(edge.ToId))));

			plans.Add(new InitiativePlan(
				initiative,
				subtree.ToArray(),
				handoffs.ToArray(),
				allIds,
				contextIds,
				contextTermIds,
				commentIds,
				planEntryIds,
				runCount,
				crossProjectLinks,
				AlreadyInTarget: targetProjectId is not null && initiative.ProjectId == targetProjectId.Value));
		}

		return plans;
	}

	private static InitiativeMoveItem ToItem(InitiativePlan plan) => new(
		plan.Initiative.Id.ToString(),
		plan.Initiative.Reference,
		plan.Initiative.ShortReference,
		plan.Initiative.Title,
		plan.Initiative.ProjectId.ToString(),
		plan.Initiative.ProjectTitle,
		DescendantCount: Math.Max(0, plan.AllEntityIds.Length - 1),
		HandoffCount: plan.HandoffIds.Length,
		ContextCount: plan.ContextIds.Length,
		OrchestrationRunCount: plan.OrchestrationRunCount,
		CrossProjectRelationCount: plan.CrossProjectRelationCount,
		AlreadyInTarget: plan.AlreadyInTarget);

	private static (string[] EntityKeys, string[] ContextKeys, string[] ContextTermKeys, string[] CommentKeys, string[] PlanEntryKeys) CollectRevisionKeys(List<InitiativePlan> plans) =>
	(
		plans.SelectMany(plan => plan.AllEntityIds).Distinct().Select(id => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, id.ToString())).ToArray(),
		plans.SelectMany(plan => plan.ContextIds).Distinct().Select(id => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Context, id.ToString())).ToArray(),
		plans.SelectMany(plan => plan.ContextTermIds).Distinct().Select(id => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.ContextTerm, id.ToString())).ToArray(),
		plans.SelectMany(plan => plan.IssueCommentIds).Distinct().Select(id => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, id.ToString())).ToArray(),
		plans.SelectMany(plan => plan.PlanEntryIds).Distinct().Select(id => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, id.ToString())).ToArray()
	);

	private static async Task<int> CountRevisionEntriesForPlansAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, List<InitiativePlan> plans, Guid? targetProjectId, CancellationToken cancellationToken)
	{
		if (plans.Count == 0)
		{
			return 0;
		}

		var (entityKeys, contextKeys, termKeys, commentKeys, planEntryKeys) = CollectRevisionKeys(plans);
		return await connection.ExecuteScalarAsync<int>(new CommandDefinition(
			"""
			SELECT COUNT(*)::int
			FROM revision_entries
			WHERE tenant_id = @tenantId
				AND (@targetProjectId IS NULL OR project_id <> @targetProjectId)
				AND (
					(record_kind = 'entity' AND record_key = ANY(@entityKeys))
					OR (record_kind = 'context' AND record_key = ANY(@contextKeys))
					OR (record_kind = 'context-term' AND record_key = ANY(@termKeys))
					OR (record_kind = 'issue-comment' AND record_key = ANY(@commentKeys))
					OR (record_kind = 'plan-entry' AND record_key = ANY(@planEntryKeys))
				)
			""",
			new { tenantId, targetProjectId, entityKeys, contextKeys, termKeys, commentKeys, planEntryKeys }, transaction, cancellationToken: cancellationToken));
	}

	private static async Task<int> MigrateRevisionEntriesAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, List<InitiativePlan> plans, Guid targetProjectId, CancellationToken cancellationToken)
	{
		if (plans.Count == 0)
		{
			return 0;
		}

		var (entityKeys, contextKeys, termKeys, commentKeys, planEntryKeys) = CollectRevisionKeys(plans);
		return await connection.ExecuteAsync(new CommandDefinition(
			"""
			UPDATE revision_entries
			SET project_id = @targetProjectId
			WHERE tenant_id = @tenantId
				AND project_id <> @targetProjectId
				AND (
					(record_kind = 'entity' AND record_key = ANY(@entityKeys))
					OR (record_kind = 'context' AND record_key = ANY(@contextKeys))
					OR (record_kind = 'context-term' AND record_key = ANY(@termKeys))
					OR (record_kind = 'issue-comment' AND record_key = ANY(@commentKeys))
					OR (record_kind = 'plan-entry' AND record_key = ANY(@planEntryKeys))
				)
			""",
			new { tenantId, targetProjectId, entityKeys, contextKeys, termKeys, commentKeys, planEntryKeys }, transaction, cancellationToken: cancellationToken));
	}
}
