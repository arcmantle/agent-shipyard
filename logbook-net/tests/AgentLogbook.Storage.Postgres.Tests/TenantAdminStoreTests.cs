using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Tenant administration on real PostgreSQL with the runtime role. The shared storage-driver suite leaves it out, because each store sees
/// one tenant only, so these tests cover the guard, the copy, and the counts.
/// </summary>
public class TenantAdminStoreTests
{
	private const string Tenant = "tenant-admin-a";
	private const string Renamed = "tenant-admin-b";

	private static async Task<(TestDatabase Database, Npgsql.NpgsqlDataSource Runtime)> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return (database, database.Runtime());
	}

	[Test]
	public async Task A_tenant_without_rows_is_not_listed_and_a_tenant_with_rows_reports_its_counts()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;

		await Assert.That(await TenantAdmin.ListAsync(runtime, Tenant)).IsEmpty();

		var initiative = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = initiative.Id });

		var listed = await TenantAdmin.ListAsync(runtime, Tenant);

		await Assert.That(listed.Count).IsEqualTo(1);
		await Assert.That(listed[0].Id).IsEqualTo(Tenant);
		await Assert.That(listed[0].DisplayName).IsEqualTo("Tenant Admin A");
		await Assert.That(listed[0].Counts.Entities).IsGreaterThanOrEqualTo(2);
		await Assert.That(listed[0].Counts.Relations).IsGreaterThanOrEqualTo(1);
		await Assert.That(await TenantAdmin.ListAsync(runtime, "tenant-admin-other")).IsEmpty();
	}

	[Test]
	public async Task Delete_removes_every_row_of_the_tenant_and_reports_what_it_removed()
	{
		var (database, runtime) = await StartAsync();
		await using var _ = runtime;
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		var issue = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = initiative.Id });
		await EntityStore.CreateIssueCommentAsync(runtime, Tenant, null, "alice", new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A comment" });
		await EntityStore.CreateAsync(runtime, "tenant-admin-keep", null, "bob", new CreateEntityRequest { Kind = "initiative", Title = "Other tenant" });

		var result = await TenantAdmin.DeleteAsync(runtime, Tenant, Tenant);
		var again = await TenantAdmin.DeleteAsync(runtime, Tenant, Tenant);

		await Assert.That(result.Removed).IsTrue();
		await Assert.That(result.Counters).IsGreaterThan(0);
		await Assert.That(result.Counts.Entities).IsGreaterThanOrEqualTo(2);
		await Assert.That(again.Removed).IsFalse();
		await Assert.That(await TenantAdmin.ListAsync(runtime, Tenant)).IsEmpty();
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM issue_comments WHERE tenant_id = 'tenant-admin-a'")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM revision_entries WHERE tenant_id = 'tenant-admin-a'")).IsEqualTo(0L);
		await Assert.That((await TenantAdmin.ListAsync(runtime, "tenant-admin-keep")).Count).IsEqualTo(1);
	}

	[Test]
	public async Task Rename_moves_every_row_with_all_its_columns_and_leaves_nothing_behind()
	{
		var (database, runtime) = await StartAsync();
		await using var _ = runtime;
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Initiative" });
		var issue = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = initiative.Id });
		await EntityStore.CreateIssueCommentAsync(runtime, Tenant, null, "alice", new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A comment" });
		await EntityStore.UpdateStatusAsync(runtime, Tenant, null, "alice", issue.Id, "done");
		var before = await EntityStore.GetDetailsAsync(runtime, Tenant, null, issue.Id);
		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, null, issue.Id);
		var counts = (await TenantAdmin.ListAsync(runtime, Tenant))[0].Counts;
		var observations = await database.ScalarAsync<long>("SELECT count(*) FROM completion_observations WHERE tenant_id = 'tenant-admin-a'");

		var result = await TenantAdmin.RenameAsync(runtime, Tenant, Tenant, Renamed);

		await Assert.That(result.Renamed).IsTrue();
		await Assert.That(result.PreviousTenantId).IsEqualTo(Tenant);
		await Assert.That(result.NewDisplayName).IsEqualTo("Tenant Admin B");
		await Assert.That(result.Counts).IsEqualTo(counts);
		await Assert.That(await TenantAdmin.ListAsync(runtime, Tenant)).IsEmpty();
		await Assert.That((await TenantAdmin.ListAsync(runtime, Renamed))[0].Counts).IsEqualTo(counts);
		var after = await EntityStore.GetDetailsAsync(runtime, Renamed, null, issue.Id);
		await Assert.That(after.Entity).IsEqualTo(before.Entity);
		await Assert.That((await EntityStore.ListHistoryAsync(runtime, Renamed, null, issue.Id)).Select(entry => entry.Version)).IsEquivalentTo(history.Select(entry => entry.Version));
		await Assert.That((await EntityStore.ListIssueCommentsAsync(runtime, Renamed, null, new ListIssueCommentsRequest { IssueId = issue.Id })).Total).IsEqualTo(1);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM completion_observations WHERE tenant_id = 'tenant-admin-b'")).IsEqualTo(observations);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM entities WHERE tenant_id = 'tenant-admin-a'")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM counters WHERE tenant_id = 'tenant-admin-a'")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM revision_entries WHERE tenant_id = 'tenant-admin-a'")).IsEqualTo(0L);
	}

	[Test]
	public async Task Rename_of_a_tenant_without_rows_changes_nothing_and_a_target_with_rows_is_refused()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;

		var empty = await TenantAdmin.RenameAsync(runtime, Tenant, Tenant, Renamed);
		await Assert.That(empty.Renamed).IsFalse();
		await Assert.That(await TenantAdmin.ListAsync(runtime, Renamed)).IsEmpty();

		await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Source" });
		await EntityStore.CreateAsync(runtime, Renamed, null, "bob", new CreateEntityRequest { Kind = "initiative", Title = "Target" });

		var failure = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.RenameAsync(runtime, Tenant, Tenant, Renamed));

		await Assert.That(failure!.Message).IsEqualTo($"Target tenant already exists: {Renamed}");
		await Assert.That((await TenantAdmin.ListAsync(runtime, Tenant)).Count).IsEqualTo(1);
		await Assert.That((await TenantAdmin.ListAsync(runtime, Renamed)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task A_call_may_act_on_the_tenant_of_the_login_only_and_the_names_must_differ()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		await EntityStore.CreateAsync(runtime, "tenant-admin-other", null, "bob", new CreateEntityRequest { Kind = "initiative", Title = "Other" });

		var delete = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.DeleteAsync(runtime, Tenant, "tenant-admin-other"));
		var renameOther = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.RenameAsync(runtime, Tenant, "tenant-admin-other", Renamed));
		var renameSame = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.RenameAsync(runtime, Tenant, Tenant, Tenant));
		var missing = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.DeleteAsync(runtime, Tenant, null));

		await Assert.That(delete!.Message).IsEqualTo($"deleteTenant may only act on this store's own tenant ({Tenant}), not tenant-admin-other.");
		await Assert.That(renameOther!.Message).IsEqualTo($"renameTenant may only act on this store's own tenant ({Tenant}), not tenant-admin-other.");
		await Assert.That(renameSame!.Message).IsEqualTo("Source and destination tenant ids are the same.");
		await Assert.That(missing!.Message).Contains("not undefined");
		await Assert.That((await TenantAdmin.ListAsync(runtime, "tenant-admin-other")).Count).IsEqualTo(1);
	}

	[Test]
	[Arguments("local-user", "Local User")]
	[Arguments("tenant-0123456789ab", "Tenant")]
	[Arguments("Payments_Sandbox--x", "Payments Sandbox X")]
	[Arguments("--", "")]
	public async Task The_display_name_drops_the_hash_suffix_and_capitalizes_each_word(string tenantId, string expected) =>
		await Assert.That(TenantAdminRpc.FormatDisplayName(tenantId)).IsEqualTo(expected);

	[Test]
	public async Task Project_delete_inspects_counts_without_changes_and_deletes_only_that_project()
	{
		var (database, runtime) = await StartAsync();
		await using var _ = runtime;
		var alpha = await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "alpha");
		var beta = await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "beta");

		await EntityStore.UpsertContextAsync(runtime, Tenant, null, "alice", new UpsertContextRequest(null, "Shared Ctx", "Shared summary", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, null, "alice", new DefineContextTermRequest(null, "shared-term", "Shared def", null, null, null, null));

		var alphaInit = await EntityStore.CreateAsync(runtime, Tenant, "alpha", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Alpha Init" });
		var alphaIssue = await EntityStore.CreateAsync(runtime, Tenant, "alpha", "alice", new CreateEntityRequest { Kind = "issue", Title = "Alpha Issue", ParentId = alphaInit.Id });
		var alphaPlan = await EntityStore.CreateAsync(runtime, Tenant, "alpha", "alice", new CreateEntityRequest { Kind = "plan", Title = "Alpha Plan", ParentId = alphaInit.Id });
		await EntityStore.CreateIssueCommentAsync(runtime, Tenant, "alpha", "alice", new CreateIssueCommentRequest { IssueId = alphaIssue.Id, Body = "Alpha comment" });
		await EntityStore.CreatePlanEntryAsync(runtime, Tenant, "alpha", "alice", new CreatePlanEntryRequest { PlanId = alphaPlan.Id, Role = "decision", Body = "Alpha decision" });
		await EntityStore.UpsertContextAsync(runtime, Tenant, "alpha", "alice", new UpsertContextRequest(null, "Alpha Project Ctx", "Project summary", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, "alpha", "alice", new DefineContextTermRequest(null, "alpha-project-term", "Project def", null, null, null, null));
		await EntityStore.UpsertContextAsync(runtime, Tenant, "alpha", "alice", new UpsertContextRequest(alphaInit.Id, "Alpha Ctx", "Summary", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, "alpha", "alice", new DefineContextTermRequest(alphaInit.Id, "alpha-term", "Def", null, null, null, null));
		await EntityStore.UpdateStatusAsync(runtime, Tenant, "alpha", "alice", alphaIssue.Id, "done");

		var betaInit = await EntityStore.CreateAsync(runtime, Tenant, "beta", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Beta Init" });
		var betaIssue = await EntityStore.CreateAsync(runtime, Tenant, "beta", "alice", new CreateEntityRequest { Kind = "issue", Title = "Beta Issue", ParentId = betaInit.Id });
		await EntityStore.CreateIssueCommentAsync(runtime, Tenant, "beta", "alice", new CreateIssueCommentRequest { IssueId = betaIssue.Id, Body = "Beta comment" });
		await EntityStore.UpsertContextAsync(runtime, Tenant, "beta", "alice", new UpsertContextRequest(betaInit.Id, "Beta Ctx", "Summary", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, "beta", "alice", new DefineContextTermRequest(betaInit.Id, "beta-term", "Def", null, null, null, null));

		var preview = await TenantAdmin.InspectProjectDeleteAsync(runtime, Tenant, "alpha");

		await Assert.That(preview.ProjectId).IsEqualTo(alpha.Project.Id);
		await Assert.That(preview.ProjectTitle).IsEqualTo("alpha");
		await Assert.That(preview.Counts.Entities).IsGreaterThanOrEqualTo(4);
		await Assert.That(preview.Counts.Relations).IsGreaterThanOrEqualTo(3);
		await Assert.That(preview.Counts.Contexts).IsEqualTo(2);
		await Assert.That(preview.Counts.ContextTerms).IsEqualTo(2);
		await Assert.That(preview.Counts.IssueComments).IsEqualTo(1);
		await Assert.That(preview.Counts.PlanEntries).IsEqualTo(1);
		await Assert.That(preview.Counts.RevisionEntries).IsGreaterThanOrEqualTo(1);
		// Inspect changed nothing.
		await Assert.That((await EntityStore.GetDetailsAsync(runtime, Tenant, "alpha", alphaIssue.Id)).Entity.Title).IsEqualTo("Alpha Issue");

		var deleted = await TenantAdmin.DeleteProjectAsync(runtime, Tenant, "alpha");

		await Assert.That(deleted.Removed).IsTrue();
		await Assert.That(deleted.ProjectId).IsEqualTo(alpha.Project.Id);
		await Assert.That(deleted.Counts).IsEqualTo(preview.Counts);
		// All alpha records are gone.
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM entities WHERE tenant_id = '{Tenant}' AND (id = '{alpha.Project.Id}'::uuid OR project_id = '{alpha.Project.Id}'::uuid)")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM revision_entries WHERE tenant_id = '{Tenant}' AND project_id = '{alpha.Project.Id}'::uuid")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM contexts WHERE tenant_id = '{Tenant}' AND (key = '{ContextRpc.DefaultKey}:{alpha.Project.Id}' OR scope_entity_id = '{alpha.Project.Id}'::uuid OR scope_entity_id = '{alphaInit.Id}'::uuid)")).IsEqualTo(0L);
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM context_terms WHERE tenant_id = '{Tenant}' AND context_key = '{ContextRpc.DefaultKey}:{alpha.Project.Id}'")).IsEqualTo(0L);
		// Shared tenant context remains intact.
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM contexts WHERE tenant_id = '{Tenant}' AND key = '{ContextRpc.DefaultKey}'")).IsEqualTo(1L);
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM context_terms WHERE tenant_id = '{Tenant}' AND context_key = '{ContextRpc.DefaultKey}'")).IsEqualTo(1L);
		var sharedContext = await EntityStore.GetContextDetailsAsync(runtime, Tenant, null, new GetContextDetailsRequest(null));
		await Assert.That(sharedContext.Context.Exists).IsTrue();
		await Assert.That(sharedContext.Context.Title).IsEqualTo("Shared Ctx");
		await Assert.That(sharedContext.Terms.Select(term => term.Term)).Contains("shared-term");
		// Beta records remain intact.
		var betaPreview = await TenantAdmin.InspectProjectDeleteAsync(runtime, Tenant, beta.Project.Reference);
		await Assert.That(betaPreview.ProjectId).IsEqualTo(beta.Project.Id);
		await Assert.That(betaPreview.Counts.IssueComments).IsEqualTo(1);
		await Assert.That(betaPreview.Counts.ContextTerms).IsEqualTo(1);
		await Assert.That((await EntityStore.GetDetailsAsync(runtime, Tenant, "beta", betaIssue.Id)).Entity.Title).IsEqualTo("Beta Issue");
		// Deleting an unknown project throws TenantAdminException.
		var missing = await Assert.ThrowsAsync<TenantAdminException>(() => TenantAdmin.InspectProjectDeleteAsync(runtime, Tenant, "alpha"));
		await Assert.That(missing!.Message).Contains("was not found");
	}

	[Test]
	public async Task Moving_an_initiative_across_projects_moves_descendants_handoffs_contexts_orchestration_runs_and_revision_entries()
	{
		var (database, runtime) = await StartAsync();
		await using var _ = runtime;
		var source = await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "source-proj");
		var target = await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "target-proj");

		var initiative = await EntityStore.CreateAsync(runtime, Tenant, "source-proj", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Movable Initiative", ParentId = source.Epic.Id, Body = "Body" });
		var issue = await EntityStore.CreateAsync(runtime, Tenant, "source-proj", "alice", new CreateEntityRequest { Kind = "issue", Title = "Child Issue", ParentId = initiative.Id, Body = "Issue body" });
		var handoff = await EntityStore.CreateAsync(runtime, Tenant, "source-proj", "alice", new CreateEntityRequest
		{
			Kind = "handoff",
			Title = "Active Handoff",
			Body = "Handoff body",
			Links = [new EntityLinkRequest("handsOff", issue.Id)],
		});
		await EntityStore.UpsertContextAsync(runtime, Tenant, "source-proj", "alice", new UpsertContextRequest(initiative.Id, "Init Ctx", "Init summary", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, "source-proj", "alice", new DefineContextTermRequest(initiative.Id, "Widget", "A widget", null, null, null, null));
		var orchestration = new PostgresOrchestrationStore(runtime);
		var run = await orchestration.StartRunAsync(Tenant, "source-proj", "alice", new StartOrchestrationRunRequest { InitiativeId = initiative.Id });

		var preview = await TenantAdmin.InspectInitiativeMoveAsync(runtime, Tenant, new InspectInitiativeMoveRequest([initiative.Reference], "target-proj"));
		await Assert.That(preview.TargetProjectExists).IsTrue();
		await Assert.That(preview.TargetProjectId).IsEqualTo(target.Project.Id);
		await Assert.That(preview.Items.Count).IsEqualTo(1);
		await Assert.That(preview.Items[0].DescendantCount).IsEqualTo(2);
		await Assert.That(preview.Items[0].HandoffCount).IsEqualTo(1);
		await Assert.That(preview.Items[0].ContextCount).IsEqualTo(1);
		await Assert.That(preview.Items[0].OrchestrationRunCount).IsEqualTo(1);
		await Assert.That(preview.TotalEntitiesToMove).IsEqualTo(3);
		await Assert.That(preview.TotalRevisionEntriesToMove).IsGreaterThan(0);

		var moved = await TenantAdmin.MoveInitiativesAsync(runtime, Tenant, "alice", new MoveInitiativesRequest([initiative.Reference], "target-proj"));
		await Assert.That(moved.CreatedProject).IsFalse();
		await Assert.That(moved.MovedInitiativeCount).IsEqualTo(1);
		await Assert.That(moved.MovedEntityCount).IsEqualTo(3);
		await Assert.That(moved.MovedOrchestrationRunCount).IsEqualTo(1);
		await Assert.That(moved.MovedRevisionEntryCount).IsGreaterThan(0);

		// Initiative, issue, and handoff must all belong to target-proj (handoff must NOT fall back to Default Project).
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM entities WHERE id = '{initiative.Id}'")).IsEqualTo(target.Project.Id);
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM entities WHERE id = '{issue.Id}'")).IsEqualTo(target.Project.Id);
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM entities WHERE id = '{handoff.Id}'")).IsEqualTo(target.Project.Id);
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM orchestration_runs WHERE id = '{run.Id}'")).IsEqualTo(target.Project.Id);

		// Deleting source-proj must leave the moved initiative, its handoff, its context, and its full revision history intact.
		await TenantAdmin.DeleteProjectAsync(runtime, Tenant, source.Project.Id);
		var details = await EntityStore.GetDetailsAsync(runtime, Tenant, "target-proj", initiative.Id);
		await Assert.That(details.Entity.Title).IsEqualTo("Movable Initiative");
		await Assert.That(details.Incoming.Select(link => link.Entity.Id)).Contains(target.Epic.Id);
		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, "target-proj", initiative.Id);
		await Assert.That(history.Count).IsEqualTo(2);
		var ctx = await EntityStore.GetContextDetailsAsync(runtime, Tenant, "target-proj", new GetContextDetailsRequest(initiative.Id));
		await Assert.That(ctx.Terms.Select(term => term.Term)).Contains("Widget");
	}

	[Test]
	public async Task Moving_initiatives_with_create_project_creates_the_target_project_and_refuses_non_initiatives()
	{
		var (database, runtime) = await StartAsync();
		await using var _ = runtime;
		var source = await WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "source-proj");
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, "source-proj", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Homelab VPN", ParentId = source.Epic.Id, Body = "Body" });
		var issue = await EntityStore.CreateAsync(runtime, Tenant, "source-proj", "alice", new CreateEntityRequest { Kind = "issue", Title = "Setup task", ParentId = initiative.Id, Body = "Task" });

		var missingTarget = await Assert.ThrowsAsync<TenantAdminException>(() =>
			TenantAdmin.InspectInitiativeMoveAsync(runtime, Tenant, new InspectInitiativeMoveRequest([initiative.Reference], "beelink", CreateProject: false)));
		await Assert.That(missingTarget!.Message).Contains("--create-project");

		var notInitiative = await Assert.ThrowsAsync<TenantAdminException>(() =>
			TenantAdmin.InspectInitiativeMoveAsync(runtime, Tenant, new InspectInitiativeMoveRequest([issue.Reference], "beelink", CreateProject: true)));
		await Assert.That(notInitiative!.Message).Contains("not an initiative");

		var preview = await TenantAdmin.InspectInitiativeMoveAsync(runtime, Tenant, new InspectInitiativeMoveRequest([initiative.Reference], "beelink", CreateProject: true));
		await Assert.That(preview.TargetProjectExists).IsFalse();
		await Assert.That(preview.WillCreateProject).IsTrue();

		var moved = await TenantAdmin.MoveInitiativesAsync(runtime, Tenant, "alice", new MoveInitiativesRequest([initiative.Reference], "beelink", CreateProject: true));
		await Assert.That(moved.CreatedProject).IsTrue();
		await Assert.That(moved.TargetProjectTitle).IsEqualTo("beelink");
		await Assert.That(moved.MovedInitiativeCount).IsEqualTo(1);
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM entities WHERE id = '{initiative.Id}'")).IsEqualTo(moved.TargetProjectId);
		await Assert.That(await database.ScalarAsync<string>($"SELECT project_id::text FROM entities WHERE id = '{issue.Id}'")).IsEqualTo(moved.TargetProjectId);
	}
}
