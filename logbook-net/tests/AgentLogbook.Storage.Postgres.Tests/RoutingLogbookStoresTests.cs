using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres;

namespace AgentLogbook.Storage.Postgres.Tests;

public class RoutingLogbookStoresTests
{
	private const string TenantId = "local-tester";

	[Test]
	public async Task Router_isolates_reads_and_writes_between_two_tenant_databases_with_the_same_tenant_id()
	{
		var defaultDb = await PostgresFixture.CreateDatabaseAsync();
		var workDb = await PostgresFixture.CreateDatabaseAsync();
		await defaultDb.InitializeAsync();
		await workDb.InitializeAsync();

		await using var defaultSource = defaultDb.Runtime();
		await using var workSource = workDb.Runtime();

		var stores = new RoutingLogbookStores(new Dictionary<string, ILogbookStores>(StringComparer.Ordinal)
		{
			[LocalTenantRegistry.DefaultTenantName] = new PostgresLogbookStores(defaultSource),
			["work"] = new PostgresLogbookStores(workSource),
		});
		var directQueries = new RoutingDirectQueryStore(new Dictionary<string, IDirectQueryStore>(StringComparer.Ordinal)
		{
			[LocalTenantRegistry.DefaultTenantName] = new PostgresDirectQueryStore(defaultSource),
			["work"] = new PostgresDirectQueryStore(workSource),
		});

		// No active route scope uses default.
		var defaultWorkspace = await stores.Workspaces.CreateProjectAsync(TenantId, "project-default");
		await stores.Entities.CreateAsync(
			TenantId,
			defaultWorkspace.Project.Id,
			"tester",
			new CreateEntityRequest { Kind = "issue", Title = "Default-only issue" });

		using (TenantRouteContext.Enter("work"))
		{
			var workWorkspace = await stores.Workspaces.CreateProjectAsync(TenantId, "project-work");
			await stores.Entities.CreateAsync(
				TenantId,
				workWorkspace.Project.Id,
				"tester",
				new CreateEntityRequest { Kind = "issue", Title = "Work-only issue" });

			var workIssues = await stores.Entities.ListAsync(TenantId, workWorkspace.Project.Id, "issue");
			await Assert.That(workIssues.Select(e => e.Title).ToArray()).IsEquivalentTo(["Work-only issue"]);

			var workDbName = (await directQueries.RunAsync("SELECT current_database() AS db"))[0].Columns[0].Value?.ToString();
			await Assert.That(workDbName).IsNotNull();

			var defaultDbName = await defaultDb.ScalarAsync<string>("SELECT current_database()");
			await Assert.That(workDbName).IsNotEqualTo(defaultDbName);
		}

		// Back on default: work data is invisible and default data is intact.
		var defaultIssues = await stores.Entities.ListAsync(TenantId, defaultWorkspace.Project.Id, "issue");
		await Assert.That(defaultIssues.Select(e => e.Title).ToArray()).IsEquivalentTo(["Default-only issue"]);
	}

	[Test]
	public async Task Router_throws_unknown_tenant_for_an_unregistered_name_and_never_falls_back()
	{
		var defaultDb = await PostgresFixture.CreateDatabaseAsync();
		await defaultDb.InitializeAsync();
		await using var defaultSource = defaultDb.Runtime();

		var stores = new RoutingLogbookStores(new Dictionary<string, ILogbookStores>(StringComparer.Ordinal)
		{
			[LocalTenantRegistry.DefaultTenantName] = new PostgresLogbookStores(defaultSource),
		});
		var directQueries = new RoutingDirectQueryStore(new Dictionary<string, IDirectQueryStore>(StringComparer.Ordinal)
		{
			[LocalTenantRegistry.DefaultTenantName] = new PostgresDirectQueryStore(defaultSource),
		});

		using (TenantRouteContext.Enter("unregistered"))
		{
			await Assert.That(() => stores.Workspaces).Throws<UnknownLocalTenantException>();
			await Assert.That(async () => await directQueries.RunAsync("SELECT 1")).Throws<UnknownLocalTenantException>();
		}
	}
}
