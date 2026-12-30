using AgentLogbook.Core.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStorePersonalTenantDataTests
{
	[Test]
	public async Task A_personal_tenant_is_usable_in_the_shared_data_database_and_hidden_from_another_personal_tenant()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = (await control.Store.SignInAsync(ControlTestStore.Identity("ada"))).PersonalTenant!.DataTenantId;
		var bob = (await control.Store.SignInAsync(ControlTestStore.Identity("bob"))).PersonalTenant!.DataTenantId;
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		var workspaces = new PostgresWorkspaceInitializer(runtime);

		var written = await workspaces.CreateProjectAsync(ada, "ada-repo", CancellationToken.None);
		var read = await workspaces.InitializeAsync(ada, "ada-repo", CancellationToken.None);

		await Assert.That(await PostgresRuntimeRole.IsRestrictedAsync(runtime)).IsTrue();
		await Assert.That(read.Project).IsEqualTo(written.Project);
		await Assert.That(async () => await workspaces.InitializeAsync(bob, "ada-repo", CancellationToken.None)).Throws<WorkspaceException>();
		// The query has no tenant filter, so only row-level security hides the rows of the other tenant.
		var visibleToBob = await TenantTransaction.RunAsync(runtime, bob, async (connection, transaction) =>
			(await connection.QueryAsync<string>("SELECT title FROM entities WHERE title = 'ada-repo'", transaction: transaction)).AsList(),
			CancellationToken.None);
		await Assert.That(visibleToBob).IsEmpty();
		await Assert.That(await database.ScalarAsync<long>($"SELECT count(*) FROM entities WHERE title = 'ada-repo' AND tenant_id = '{ada}'")).IsEqualTo(1L);
	}
}
