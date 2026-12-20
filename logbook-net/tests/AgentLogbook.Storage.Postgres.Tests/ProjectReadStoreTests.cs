using AgentLogbook.Core.Entities;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class ProjectReadStoreTests
{
	private const string Tenant = "tenant-reads";

	private static async Task<NpgsqlDataSource> NewRuntimeAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static Task<EntitySummary> CreateAsync(NpgsqlDataSource runtime, string kind, string title, string? parent = null, string? status = null) =>
		EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = kind, Title = title, ParentId = parent, Status = status });

	[Test]
	public async Task The_summary_counts_the_initiatives_of_each_epic_and_reports_a_missing_project_as_unavailable()
	{
		await using var runtime = await NewRuntimeAsync();
		var project = await CreateAsync(runtime, "project", "Project");
		var epic = await CreateAsync(runtime, "epic", "Epic", project.Id);
		var initiative = await CreateAsync(runtime, "initiative", "Initiative", epic.Id);
		await CreateAsync(runtime, "issue", "Open", initiative.Id);
		await CreateAsync(runtime, "issue", "Done", initiative.Id, "done");
		await CreateAsync(runtime, "issue", "Deferred", initiative.Id, "deferred");

		var summary = await EntityStore.GetProjectSummaryAsync(runtime, Tenant, null, project.Id);
		var missing = await EntityStore.GetProjectSummaryAsync(runtime, Tenant, null, "PROJ404");

		await Assert.That(summary.Kind).IsEqualTo("available");
		await Assert.That(summary.Counts).IsEqualTo(new ProjectSummaryCounts(1, 1, 0));
		var rollup = summary.Epics![0].Initiatives[0];
		await Assert.That((rollup.IssueCount, rollup.TotalIssueCount, rollup.CompletedIssueCount, rollup.ContextTermCount)).IsEqualTo((2, 3, 1, 0));
		await Assert.That(missing.Kind).IsEqualTo("unavailable");
		await Assert.That(missing.Epics).IsNull();
	}

	[Test]
	public async Task The_initiative_tabs_return_their_records_and_refuse_an_unknown_tab_or_a_non_initiative()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);
		var adr = await CreateAsync(runtime, "adr", "Decision", initiative.Id);

		var issues = await EntityStore.GetInitiativeTabAsync(runtime, Tenant, null, initiative.Id, "issues");
		var adrs = await EntityStore.GetInitiativeTabAsync(runtime, Tenant, null, initiative.Id, "adrs");
		var context = await EntityStore.GetInitiativeTabAsync(runtime, Tenant, null, initiative.Id, "context");

		await Assert.That(issues.Records.Select(record => record.Id)).IsEquivalentTo(new[] { issue.Id });
		await Assert.That(adrs.Records.Select(record => record.Id)).IsEquivalentTo(new[] { adr.Id });
		await Assert.That(context.Context!.Context.Exists).IsFalse();
		await Assert.That(context.Context.Context.Title).IsEqualTo("Initiative Context");
		await Assert.That((await Assert.ThrowsAsync<EntityException>(() => EntityStore.GetInitiativeTabAsync(runtime, Tenant, null, initiative.Id, "nonsense")))!.Message)
			.IsEqualTo("Initiative tab nonsense is not supported.");
		await Assert.That((await Assert.ThrowsAsync<EntityException>(() => EntityStore.GetInitiativeTabAsync(runtime, Tenant, null, issue.Id, "issues")))!.Message)
			.IsEqualTo($"{issue.Id} is not an initiative.");
	}

	[Test]
	public async Task Applying_relations_adds_only_the_new_ones()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);
		var link = await EntityStore.LinkAsync(runtime, Tenant, null, "alice", new RelationRequest(first.Id, second.Id, "blocks"));
		var extra = new RelationRecord(second.Id, first.Id, "relatesTo", "system", link.Relation.CreatedAt);

		var firstRun = await EntityStore.ApplyRelationsAsync(runtime, Tenant, null, [link.Relation, extra]);
		var secondRun = await EntityStore.ApplyRelationsAsync(runtime, Tenant, null, [extra]);

		await Assert.That(firstRun.Inserted).IsEqualTo(1);
		await Assert.That(secondRun.Inserted).IsEqualTo(0);
		var all = await EntityStore.ListAllRelationsAsync(runtime, Tenant, null);
		await Assert.That(all.Count(relation => relation.Type == "relatesTo")).IsEqualTo(1);
	}

	[Test]
	public async Task A_user_is_registered_once_and_a_blank_display_name_keeps_the_stored_one()
	{
		await using var runtime = await NewRuntimeAsync();

		var named = await EntityStore.UpsertUserAsync(runtime, Tenant, null, "entra:alice", "Alice");
		var blank = await EntityStore.UpsertUserAsync(runtime, Tenant, null, "entra:alice", "   ");
		var renamed = await EntityStore.UpsertUserAsync(runtime, Tenant, null, "entra:alice", "  Alice B  ");

		await Assert.That(blank).IsEqualTo(named);
		await Assert.That(renamed.DisplayName).IsEqualTo("Alice B");
		await Assert.That(renamed.Id).IsEqualTo(named.Id);
		var users = await EntityStore.ListUsersAsync(runtime, Tenant, null);
		await Assert.That(users.Count).IsEqualTo(1);
		await Assert.That(users[0].DisplayName).IsEqualTo("Alice B");
	}

	[Test]
	public async Task Project_discovery_of_an_unused_tenant_registers_nothing_and_does_not_touch_other_tenants()
	{
		await using var runtime = await NewRuntimeAsync();
		await EntityStore.CreateAsync(runtime, "tenant-other", null, "alice", new CreateEntityRequest { Kind = "project", Title = "Other tenant project" });
		var before = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);

		var all = await EntityStore.GetProjectDiscoveryAsync(runtime, Tenant, null, null);
		var missing = await EntityStore.GetProjectDiscoveryAsync(runtime, Tenant, null, "PROJ404");
		var after = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);

		await Assert.That(all.Kind).IsEqualTo("available");
		await Assert.That(all.Projects).IsEmpty();
		await Assert.That(missing.Kind).IsEqualTo("unavailable");
		await Assert.That(after).IsEqualTo(before);
	}

	[Test]
	public async Task Project_discovery_includes_ordered_tenant_groups_and_each_project_group_id()
	{
		await using var runtime = await NewRuntimeAsync();
		var alpha = await CreateAsync(runtime, "project", "Alpha");
		var beta = await CreateAsync(runtime, "project", "Beta");
		var ungrouped = await CreateAsync(runtime, "project", "Ungrouped");
		var otherTenantProject = await EntityStore.CreateAsync(runtime, "tenant-other", null, "alice", new CreateEntityRequest { Kind = "project", Title = "Other" });

		var zeta = await ProjectGroupStore.CreateAsync(runtime, Tenant, new CreateProjectGroupRequest { Name = "Zeta", SortOrder = 2, Color = "blue", Icon = "ship" });
		var shipyard = await ProjectGroupStore.CreateAsync(runtime, Tenant, new CreateProjectGroupRequest { Name = "Shipyard", SortOrder = 1, Color = "teal", Icon = "anchor" });
		var alphaGroup = await ProjectGroupStore.CreateAsync(runtime, Tenant, new CreateProjectGroupRequest { Name = "Alpha Group", SortOrder = 2 });
		var otherGroup = await ProjectGroupStore.CreateAsync(runtime, "tenant-other", new CreateProjectGroupRequest { Name = "Other Tenant Group" });

		await ProjectGroupStore.AssignProjectAsync(runtime, Tenant, shipyard.Id, alpha.Id);
		await ProjectGroupStore.AssignProjectAsync(runtime, Tenant, zeta.Id, beta.Id);
		await ProjectGroupStore.AssignProjectAsync(runtime, "tenant-other", otherGroup.Id, otherTenantProject.Id);

		var discovery = await EntityStore.GetProjectDiscoveryAsync(runtime, Tenant, null, null);

		await Assert.That(discovery.Kind).IsEqualTo("available");
		await Assert.That(discovery.Groups!.Select(group => group.Id)).IsEquivalentTo([shipyard.Id, alphaGroup.Id, zeta.Id]);
		await Assert.That(discovery.Groups!.Single(group => group.Id == shipyard.Id).ProjectIds).IsEquivalentTo([alpha.Id]);
		await Assert.That(discovery.Groups!.Single(group => group.Id == alphaGroup.Id).ProjectIds).IsEmpty();
		await Assert.That(discovery.Projects!.Single(rollup => rollup.Project.Id == alpha.Id).GroupId).IsEqualTo(shipyard.Id);
		await Assert.That(discovery.Projects!.Single(rollup => rollup.Project.Id == beta.Id).GroupId).IsEqualTo(zeta.Id);
		await Assert.That(discovery.Projects!.Single(rollup => rollup.Project.Id == ungrouped.Id).GroupId).IsNull();
	}

	[Test]
	public async Task The_snapshot_signature_changes_when_a_relation_is_swapped_for_another_with_the_same_count()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);
		await EntityStore.LinkAsync(runtime, Tenant, null, "alice", new RelationRequest(first.Id, second.Id, "blocks"));
		var before = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);
		var again = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);

		await EntityStore.UnlinkAsync(runtime, Tenant, null, new RelationRequest(first.Id, second.Id, "blocks"));
		await EntityStore.LinkAsync(runtime, Tenant, null, "alice", new RelationRequest(second.Id, first.Id, "blocks"));
		var after = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);

		await Assert.That(again).IsEqualTo(before);
		await Assert.That(after).IsNotEqualTo(before);
	}

	[Test]
	public async Task The_snapshot_holds_the_project_data_with_a_comment_page_the_plan_entries_the_orphans_and_the_glossaries()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);
		var plan = await CreateAsync(runtime, "plan", "Plan", initiative.Id);
		var loose = await CreateAsync(runtime, "prd", "Loose PRD");
		await EntityStore.CreateIssueCommentAsync(runtime, Tenant, null, "alice", new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A comment." });
		await EntityStore.CreatePlanEntryAsync(runtime, Tenant, null, "alice", new CreatePlanEntryRequest { PlanId = plan.Id, Role = "question", Body = "Why?" });
		await EntityStore.DefineContextTermAsync(runtime, Tenant, null, "alice", new DefineContextTermRequest(initiative.Id, "Order", "A purchase.", null, null, null, null));

		var snapshot = await EntityStore.GetDatabaseSnapshotAsync(runtime, Tenant, null);

		await Assert.That(snapshot.Entities.Select(entity => entity.Id)).Contains(issue.Id);
		await Assert.That(snapshot.Initiatives.Select(bundle => bundle.Initiative.Id)).IsEquivalentTo(new[] { initiative.Id });
		await Assert.That(snapshot.IssueComments.Keys).IsEquivalentTo(new[] { issue.Id });
		await Assert.That(snapshot.IssueComments[issue.Id].Comments.Count).IsEqualTo(1);
		await Assert.That(snapshot.PlanEntries.Count).IsEqualTo(1);
		await Assert.That(snapshot.Orphans.Select(entity => entity.Id)).IsEquivalentTo(new[] { loose.Id });
		await Assert.That(snapshot.Contexts.Initiatives.Single().Terms.Single().Term).IsEqualTo("Order");
		await Assert.That(snapshot.Users.Count).IsEqualTo(1);
	}

	[Test]
	public async Task The_project_snapshot_holds_only_what_the_project_reaches_and_a_missing_project_is_unavailable()
	{
		await using var runtime = await NewRuntimeAsync();
		var project = await CreateAsync(runtime, "project", "Project");
		var epic = await CreateAsync(runtime, "epic", "Epic", project.Id);
		var initiative = await CreateAsync(runtime, "initiative", "Initiative", epic.Id);
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);
		var adr = await CreateAsync(runtime, "adr", "Project decision", project.Id);
		var elsewhere = await CreateAsync(runtime, "issue", "Issue of the default project");

		var available = await EntityStore.GetProjectSnapshotAsync(runtime, Tenant, null, project.Id);
		var missing = await EntityStore.GetProjectSnapshotAsync(runtime, Tenant, null, "PROJ404");

		await Assert.That(available.Kind).IsEqualTo("available");
		var snapshot = available.Snapshot!;
		await Assert.That(snapshot.Entities.Select(entity => entity.Id)).IsEquivalentTo(new[] { project.Id, epic.Id, initiative.Id, issue.Id, adr.Id });
		await Assert.That(snapshot.Entities.Select(entity => entity.Id)).DoesNotContain(elsewhere.Id);
		await Assert.That(snapshot.Orphans).IsEmpty();
		await Assert.That(snapshot.ProjectAdrs.Select(entity => entity.Id)).IsEquivalentTo(new[] { adr.Id });
		await Assert.That(snapshot.Contexts.Shared.Context.ScopeKind).IsEqualTo("project");
		await Assert.That(snapshot.Contexts.Initiatives.Count).IsEqualTo(1);
		await Assert.That(missing.Kind).IsEqualTo("unavailable");
		await Assert.That(missing.Snapshot).IsNull();
	}

	[Test]
	public async Task The_signature_of_an_unused_tenant_does_not_register_the_default_project()
	{
		await using var runtime = await NewRuntimeAsync();

		var signature = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant);

		await Assert.That(signature).IsEqualTo("entities:0:null|relations:0:null|contexts:0:null|terms:0:null");
	}
}
