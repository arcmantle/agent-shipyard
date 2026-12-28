using System.Text.Json;
using AgentLogbook.Storage.ControlDatabase;
using static AgentLogbook.ProductionApi.Tests.Sql;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>Which operator-created database an instance admin can register for a dedicated tenant.</summary>
public class DedicatedTenantRegistrationTests
{
	private static readonly string[] InstanceAdmin = ["Logbook.Admin"];

	[Test]
	public async Task An_instance_admin_registers_an_empty_database_of_the_operator_which_serves_after_the_setup()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = api.User(1, roles: InstanceAdmin);
		var database = $"agent_logbook_tenant_acme{api.Deployment.Number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {database}");

		var registered = await operatorUser.RpcAsync(
			"registerDedicatedTenant", $$"""{"slug":"acme{{api.Deployment.Number}}","displayName":"Acme"}""");
		await api.RestartAsync();
		operatorUser = api.User(1, roles: InstanceAdmin);
		var write = await operatorUser.CreateProjectAsync("vault", tenant: $"acme{api.Deployment.Number}");

		await Assert.That(registered.Error).IsNull();
		await Assert.That(registered.Body).Contains($"\"dedicatedDatabase\":\"{database}\"");
		await Assert.That(write.Error).IsNull();
		await Assert.That(await ScalarAsync(api.Deployment.AdminOf(database), "SELECT count(*) FROM entities WHERE title = 'vault'")).IsEqualTo("1");
	}

	[Test]
	public async Task A_database_that_is_not_free_for_a_tenant_is_refused_and_nothing_is_registered()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = api.User(1, roles: InstanceAdmin);
		var number = api.Deployment.Number;
		var taken = $"taken_{number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {taken}");
		await api.Control.RegisterDedicatedTenantAsync(new NewTenant("first", "First", new MemberSelector(MemberKey.ObjectId, operatorUser.ObjectId)), taken);
		// The setup prepares the database, so it is an Agent Logbook database like any other.
		await api.RestartAsync();
		operatorUser = api.User(1, roles: InstanceAdmin);
		var foreign = $"crm_{number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {foreign}");
		await ExecuteAsync(api.Deployment.AdminOf(foreign), "CREATE TABLE customers (id int)");
		var closed = $"closed_{number}";
		await ExecuteAsync(api.Deployment.Admin, $"CREATE DATABASE {closed}");
		await ExecuteAsync(api.Deployment.Admin, $"REVOKE CONNECT ON DATABASE {closed} FROM PUBLIC");

		foreach (var (database, expected) in new[]
		{
			(api.Deployment.ControlDatabase, "is the control database"),
			(api.Deployment.Database, "cannot be the database of a dedicated tenant"),
			("postgres", "cannot be the database of a dedicated tenant"),
			("template1", "cannot be the database of a dedicated tenant"),
			($"nowhere_{number}", "does not exist"),
			(foreign, "is not an Agent Logbook database"),
			(closed, "The API cannot check the database"),
			(taken, "belongs to another tenant"),
		})
		{
			var answer = await operatorUser.RpcAsync(
				"registerDedicatedTenant", JsonSerializer.Serialize(new { slug = "next", displayName = "Next", database }));

			await Assert.That(answer.Error).Contains(expected).Because(database);
		}

		await Assert.That(string.Join(",", (await api.Control.ListTenantsAsync()).Where(tenant => tenant.Kind == TenantKind.Shared).Select(tenant => tenant.Slug)))
			.IsEqualTo("first");
	}
}
