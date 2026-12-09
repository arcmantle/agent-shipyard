using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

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
	[Arguments("local-roen", "Local Roen")]
	[Arguments("tenant-0123456789ab", "Tenant")]
	[Arguments("Payments_Sandbox--x", "Payments Sandbox X")]
	[Arguments("--", "")]
	public async Task The_display_name_drops_the_hash_suffix_and_capitalizes_each_word(string tenantId, string expected) =>
		await Assert.That(TenantAdminRpc.FormatDisplayName(tenantId)).IsEqualTo(expected);
}
