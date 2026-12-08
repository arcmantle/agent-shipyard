using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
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
	public async Task The_snapshot_signature_changes_when_a_relation_is_swapped_for_another_with_the_same_count()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);
		await EntityStore.LinkAsync(runtime, Tenant, null, "alice", new RelationRequest(first.Id, second.Id, "blocks"));
		var before = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant, null);
		var again = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant, null);

		await EntityStore.UnlinkAsync(runtime, Tenant, null, new RelationRequest(first.Id, second.Id, "blocks"));
		await EntityStore.LinkAsync(runtime, Tenant, null, "alice", new RelationRequest(second.Id, first.Id, "blocks"));
		var after = await EntityStore.GetSnapshotSignatureAsync(runtime, Tenant, null);

		await Assert.That(again).IsEqualTo(before);
		await Assert.That(after).IsNotEqualTo(before);
	}
}
