using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

/// <summary>The database snapshot: the reads of the other features, for the whole current project or for one selected project.</summary>
internal sealed partial class EntitySession
{
	/// <summary>The snapshot of the current project.</summary>
	public async Task<DatabaseSnapshot> GetDatabaseSnapshotAsync()
	{
		var rows = await ListProjectEntityRowsAsync();
		var statuses = await GetDerivedStatusesAsync();
		var entities = rows.Select(row => row.ToRecord(StatusOf(statuses, row.Id, row.Status))).ToList();
		var initiatives = entities.Where(entity => entity.Kind == "initiative").ToList();
		var bundles = new List<InitiativeBundle>();
		var initiativeContexts = new List<ContextDetails>();
		foreach (var initiative in initiatives)
		{
			bundles.Add(await GetInitiativeBundleAsync(initiative.Id));
		}

		foreach (var initiative in initiatives)
		{
			initiativeContexts.Add(await ReadContextDetailsAsync(await ResolveContextScopeAsync(initiative.Id)));
		}

		return new DatabaseSnapshot(
			TenantWorkspace.Now(),
			await ListUsersAsync(),
			await ListSnapshotIssueCommentsAsync(entities),
			await ListSnapshotPlanEntriesAsync(entities),
			entities,
			await ListAllRelationsAsync(),
			await ListOrphansAsync(null),
			await ListProjectAdrsAsync(),
			bundles,
			new SnapshotContexts(await ReadContextDetailsAsync(await ResolveDefaultContextScopeAsync()), initiativeContexts));
	}

	/// <summary>
	/// The snapshot of one project: what its project entity reaches along structural relations. A project that discovery does not list
	/// is <c>unavailable</c>.
	/// </summary>
	public async Task<ProjectSnapshot> GetProjectSnapshotAsync(string requestedProjectId)
	{
		var discovery = await GetProjectDiscoveryAsync(requestedProjectId);
		if (discovery.Kind == "unavailable")
		{
			return new ProjectSnapshot("unavailable");
		}

		var project = discovery.Projects!.First(entry => entry.Project.Id == requestedProjectId).Project;
		var pinned = new EntitySession(connection, transaction, tenantId, project.Id, projectIdentity, workspace, cancellationToken);
		return new ProjectSnapshot("available") { Snapshot = await pinned.ReadProjectSnapshotAsync(project.Id) };
	}

	private async Task<DatabaseSnapshot> ReadProjectSnapshotAsync(string projectEntityId)
	{
		var projectRow = await GetEntityOrThrowAsync(projectEntityId);
		var rows = await ListProjectEntityRowsAsync();
		var statuses = await GetDerivedStatusesAsync();
		var structural = await GetStructuralProjectRelationsAsync();
		var selectedIds = CollectReachable(structural, projectEntityId);
		var entities = rows.Where(row => selectedIds.Contains(row.Id)).Select(row => row.ToRecord(StatusOf(statuses, row.Id, row.Status))).ToList();
		var relations = (await ListAllRelationsAsync()).Where(relation => selectedIds.Contains(relation.FromId) && selectedIds.Contains(relation.ToId)).ToList();
		var initiatives = entities.Where(entity => entity.Kind == "initiative").ToList();
		var bundles = new List<InitiativeBundle>();
		var initiativeContexts = new List<ContextDetails>();
		foreach (var initiative in initiatives)
		{
			bundles.Add(await GetInitiativeBundleAsync(initiative.Id, CollectReachable(structural, initiative.Id)));
		}

		foreach (var initiative in initiatives)
		{
			initiativeContexts.Add(await ReadContextDetailsAsync(await ResolveContextScopeAsync(initiative.Id)));
		}

		var initiativeIds = rows.Where(row => row.Kind == "initiative").Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
		var initiativeAdrIds = (await GetProjectRelationsAsync())
			.Where(relation => relation.Type == "records" && initiativeIds.Contains(relation.FromId))
			.Select(relation => relation.ToId)
			.ToHashSet(StringComparer.Ordinal);
		var adrs = rows
			.Where(row => row.Kind == "adr" && !initiativeAdrIds.Contains(row.Id))
			.OrderBy(row => row.Id, StringComparer.Ordinal)
			.Select(row => row.ToRecord())
			.ToList();

		return new DatabaseSnapshot(
			TenantWorkspace.Now(),
			await ListUsersAsync(),
			await ListSnapshotIssueCommentsAsync(entities),
			await ListSnapshotPlanEntriesAsync(entities),
			entities,
			relations,
			[],
			adrs,
			bundles,
			new SnapshotContexts(await ReadContextDetailsAsync(CreateProjectScope(projectRow)), initiativeContexts));
	}

	private async Task<List<EntityRow>> ListProjectEntityRowsAsync() =>
		await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.tombstone = false ORDER BY entities.id",
			new { tenantId, projectId });

	private async Task<Dictionary<string, IssueCommentPage>> ListSnapshotIssueCommentsAsync(IEnumerable<EntityRecord> entities)
	{
		var pages = new Dictionary<string, IssueCommentPage>(StringComparer.Ordinal);
		foreach (var issue in entities.Where(entity => entity.Kind == "issue"))
		{
			pages[issue.Id] = await ReadIssueCommentPageAsync(issue.Id);
		}

		return pages;
	}

	private async Task<List<PlanEntryRecord>> ListSnapshotPlanEntriesAsync(IEnumerable<EntityRecord> entities)
	{
		var entries = new List<PlanEntryRecord>();
		foreach (var plan in entities.Where(entity => entity.Kind == "plan"))
		{
			entries.AddRange(await ListPlanEntriesOfAsync(plan.Id));
		}

		return entries;
	}
}
