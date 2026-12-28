using System.Net;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Api.Tenants;

namespace AgentLogbook.Api.Tests.Tenants;

/// <summary>Tenant management belongs to a hosted deployment with a control database.</summary>
public class TenantManagementRpcTests
{
	[Test]
	public async Task Every_management_method_has_the_read_level_so_the_role_in_the_request_tenant_does_not_limit_it()
	{
		var registry = new RpcMethodRegistry()
			.AddTenantManagementMethods(new HostedTenantAdministration(null!, null!))
			.AddTenantMembershipMethods(null!);

		await Assert.That(registry.Names).IsNotEmpty();
		foreach (var method in registry.Names)
		{
			// A method without a level has the admin level.
			await Assert.That(RpcMethodAccess.For(method)).IsEqualTo(RpcAccess.Read).Because(method);
		}
	}

	[Test]
	public async Task A_local_host_has_no_management_method_and_no_management_route()
	{
		await using var host = await TestApi.StartAsync(new FakeStores());
		using var client = new HttpClient { BaseAddress = host.Url };

		var rpc = await TestApi.CallAsync(host, "listAccessibleTenants");
		using var site = await client.GetAsync("/api/tenants");

		await Assert.That(rpc.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Method not found: listAccessibleTenants");
		await Assert.That(site.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}
}
