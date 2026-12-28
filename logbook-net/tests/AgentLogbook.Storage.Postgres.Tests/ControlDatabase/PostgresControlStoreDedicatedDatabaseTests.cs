using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStoreDedicatedDatabaseTests
{
	[Test]
	public async Task A_dedicated_tenant_routes_to_its_database_and_its_pre_assigned_first_admin_gets_it_at_sign_in()
	{
		var control = await ControlTestStore.CreateAsync();

		var byDefault = await control.Store.RegisterDedicatedTenantAsync(new NewTenant("isolated", "Isolated", new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com")));
		var byName = await control.Store.RegisterDedicatedTenantAsync(new NewTenant("other", "Other", new MemberSelector(MemberKey.ObjectId, "oid-ada")), "tenant_db_other");
		var ada = await control.SignInAsync("ada");

		await Assert.That(byDefault.DedicatedDatabase).IsEqualTo("agent_logbook_tenant_isolated");
		await Assert.That(byName.DedicatedDatabase).IsEqualTo("tenant_db_other");
		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, "isolated")).IsEqualTo(new TenantAccess(byDefault, TenantRole.Admin));
		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, "other")).IsEqualTo(new TenantAccess(byName, TenantRole.Admin));
	}

	[Test]
	[Arguments("agent_logbook_data")]
	[Arguments("postgres")]
	[Arguments("template1")]
	[Arguments("Tenant")]
	[Arguments("tenant db")]
	[Arguments("tenant_db_taken")]
	public async Task A_dedicated_database_that_is_reserved_invalid_or_taken_is_refused(string databaseName)
	{
		var control = await ControlTestStore.CreateAsync();
		var admin = new MemberSelector(MemberKey.ObjectId, "oid-ada");
		await control.Store.RegisterDedicatedTenantAsync(new NewTenant("first", "First", admin), "tenant_db_taken");

		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.RegisterDedicatedTenantAsync(new NewTenant("second", "Second", admin), databaseName));

		await Assert.That(await control.Store.ListTenantsAsync()).Count().IsEqualTo(1);
	}

	[Test]
	public async Task The_control_database_cannot_be_registered_as_a_dedicated_database()
	{
		var control = await ControlTestStore.CreateAsync();
		var name = await control.Database.ScalarAsync<string>("SELECT current_database()");

		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.RegisterDedicatedTenantAsync(new NewTenant("first", "First", new MemberSelector(MemberKey.ObjectId, "oid-ada")), name));
	}
}
