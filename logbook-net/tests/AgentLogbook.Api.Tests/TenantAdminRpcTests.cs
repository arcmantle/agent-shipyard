using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The tenant-administration methods through real HTTP requests on fake stores. The host has one tenant for its login, so these tests prove that the host passes the
/// tenant of the login as the own tenant and the tenant of the request as the requested tenant, and that a refusal of the store reaches the caller.
/// The rule that a store acts on its own tenant only is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class TenantAdminRpcTests
{
	private const string Tenant = "local-tenant-wire";

	private const string Counts = """{"contexts":0,"contextTerms":0,"entities":1,"historyEntries":1,"relations":0}""";

	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Tenant
			.Returns("ListAsync", new[] { Wire.Read<TenantSummary>($$"""{"id":"{{Tenant}}","displayName":"Local Tenant Wire","counts":{{Counts}}}""") })
			.On("DeleteAsync", arguments => (string?)arguments[1] == Tenant
				? Wire.Read<DeleteTenantResult>($$"""{"counters":0,"counts":{{Counts}},"displayName":"Local Tenant Wire","removed":true,"tenantId":"{{Tenant}}"}""")
				: throw new TenantAdminException($"deleteTenant may only act on this store's own tenant ({arguments[0]}), not {arguments[1] ?? "undefined"}."))
			.On("RenameAsync", arguments => (string?)arguments[1] == Tenant
				? Wire.Read<RenameTenantResult>($$"""{"counters":0,"counts":{{Counts}},"newDisplayName":"Moved Tenant","newTenantId":"{{arguments[2]}}","previousDisplayName":"Local Tenant Wire","previousTenantId":"{{Tenant}}","renamed":true}""")
				: throw new TenantAdminException($"renameTenant may only act on this store's own tenant ({arguments[0]}), not {arguments[1] ?? "undefined"}."));
		return stores;
	}

	[Test]
	public async Task The_tenant_methods_pass_the_tenant_of_the_login_as_the_own_tenant_and_the_tenant_of_the_request_as_the_requested_one()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "tenant-wire");

		var listed = await TestApi.ResultAsync(host, "listTenants");
		var other = (await TestApi.CallAsync(host, "deleteTenant", new { tenantId = "another" })).GetProperty("error");
		var renamed = await TestApi.ResultAsync(host, "renameTenant", new { previousTenantId = Tenant, newTenantId = "moved-tenant" });
		var deleted = await TestApi.ResultAsync(host, "deleteTenant", new { tenantId = Tenant });

		await Assert.That(listed.GetArrayLength()).IsEqualTo(1);
		await Assert.That(listed[0].GetProperty("id").GetString()).IsEqualTo(Tenant);
		await Assert.That(listed[0].GetProperty("displayName").GetString()).IsEqualTo("Local Tenant Wire");
		await Assert.That(other.GetProperty("code").GetInt32()).IsEqualTo(RpcWire.ServerErrorCode);
		await Assert.That(other.GetProperty("message").GetString()).IsEqualTo($"deleteTenant may only act on this store's own tenant ({Tenant}), not another.");
		await Assert.That(renamed.GetProperty("renamed").GetBoolean()).IsTrue();
		await Assert.That(renamed.GetProperty("newTenantId").GetString()).IsEqualTo("moved-tenant");
		await Assert.That(deleted.GetProperty("removed").GetBoolean()).IsTrue();
		await Assert.That(stores.Tenant.Single("ListAsync").Arguments[0]).IsEqualTo(Tenant);
		var rename = stores.Tenant.Single("RenameAsync").Arguments;
		await Assert.That(rename[0]).IsEqualTo(Tenant);
		await Assert.That(rename[1]).IsEqualTo(Tenant);
		await Assert.That(rename[2]).IsEqualTo("moved-tenant");
	}

	[Test]
	public async Task A_request_without_a_tenant_id_reaches_the_store_without_one_and_its_refusal_is_the_answer()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "tenant-missing");

		var answer = (await TestApi.CallAsync(host, "renameTenant", new { newTenantId = "x" })).GetProperty("error");

		await Assert.That(answer.GetProperty("message").GetString()).Contains("own tenant").And.Contains("not undefined");
		await Assert.That(stores.Tenant.Single("RenameAsync").Arguments[1]).IsNull();
	}
}
