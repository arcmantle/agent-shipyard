using System.Net;
using System.Text.Json;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>Who creates, archives and lists hosted tenants.</summary>
public class TenantManagementTests
{
	private static readonly string[] InstanceAdmin = ["Logbook.Admin"];

	[Test]
	public async Task An_instance_admin_creates_archives_and_reenables_a_shared_tenant_and_every_user_lists_only_their_own_active_tenants()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = api.User(1, roles: InstanceAdmin);
		var ada = api.User(2);
		await ada.ListProjectsAsync();

		var own = Result(await operatorUser.RpcAsync("createSharedTenant", """{"slug":"ops","displayName":"Operations"}"""));
		var team = Result(await operatorUser.RpcAsync(
			"createSharedTenant", $$$"""{"slug":"team","displayName":"Team","firstAdmin":{"objectId":"{{{ada.ObjectId}}}"}}"""));
		var listed = Result(await ada.RpcAsync("listAccessibleTenants"));
		var archived = Result(await operatorUser.RpcAsync("archiveTenant", """{"tenant":"team"}"""));
		var whileArchived = await ada.ListProjectsAsync(tenant: "team");
		var listedWhileArchived = Result(await ada.RpcAsync("listAccessibleTenants"));
		var archivedList = Result(await operatorUser.RpcAsync("listInstanceTenants", """{"status":"archived"}"""));
		var reenabled = Result(await operatorUser.RpcAsync("reenableTenant", $$"""{"tenant":"{{team.GetProperty("id").GetString()}}"}"""));
		var afterReenable = await ada.ListProjectsAsync(tenant: "team");

		await Assert.That(own.GetProperty("status").GetString()).IsEqualTo("active");
		await Assert.That(listed.GetProperty("isInstanceAdmin").GetBoolean()).IsFalse();
		var personal = await api.PersonalTenantAsync(ada);
		await Assert.That(listed.GetProperty("personalTenantId").GetString()).IsEqualTo(personal.DataTenantId);
		await Assert.That(listed.GetProperty("currentTenantId").GetString()).IsEqualTo(personal.DataTenantId);
		// The instance admin is not a member of the tenant that names another first admin.
		await Assert.That(Tenants(listed)).IsEqualTo($"{personal.Slug}:personal:admin,team:shared:admin");
		await Assert.That(Tenants(listedWhileArchived)).IsEqualTo($"{personal.Slug}:personal:admin");
		await Assert.That(archived.GetProperty("status").GetString()).IsEqualTo("archived");
		await Assert.That(whileArchived.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(string.Join(",", archivedList.EnumerateArray().Select(tenant => tenant.GetProperty("slug").GetString()))).IsEqualTo("team");
		await Assert.That(reenabled.GetProperty("status").GetString()).IsEqualTo("active");
		await Assert.That(afterReenable.Error).IsNull();
		await Assert.That(Tenants(Result(await operatorUser.RpcAsync("listAccessibleTenants")))).Contains("ops:shared:admin").And.DoesNotContain("team:");
	}

	[Test]
	public async Task Only_an_instance_admin_creates_lists_and_archives_tenants()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var team = await api.SharedTenantAsync("team", ada);

		foreach (var (method, parameters) in new[]
		{
			("createSharedTenant", """{"slug":"mine","displayName":"Mine"}"""),
			("registerDedicatedTenant", """{"slug":"vault","displayName":"Vault"}"""),
			("listInstanceTenants", "{}"),
			("archiveTenant", """{"tenant":"team"}"""),
			("reenableTenant", """{"tenant":"team"}"""),
		})
		{
			var answer = await ada.RpcAsync(method, parameters);

			await Assert.That(answer.Error).IsEqualTo("This operation requires the instance admin role.").Because(method);
		}

		await Assert.That(string.Join(",", (await api.Control.ListTenantsAsync()).Where(tenant => tenant.Kind == TenantKind.Shared).Select(tenant => $"{tenant.Slug}:{tenant.Status}")))
			.IsEqualTo($"{team.Slug}:Active");
	}

	[Test]
	public async Task An_instance_admin_cannot_archive_the_personal_tenant_that_their_own_requests_default_to()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = api.User(1, roles: InstanceAdmin);
		await operatorUser.ListProjectsAsync();
		var personal = await api.PersonalTenantAsync(operatorUser);

		var answer = await operatorUser.RpcAsync("archiveTenant", $$"""{"tenant":"{{personal.Slug}}"}""");

		await Assert.That(answer.Error).IsEqualTo("You cannot archive your own personal tenant. Your requests use it when they name no tenant.");
		await Assert.That((await operatorUser.ListProjectsAsync()).Status).IsEqualTo(HttpStatusCode.OK);
	}

	/// <summary>Each tenant of a <c>listAccessibleTenants</c> result as <c>slug:kind:role</c>.</summary>
	private static string Tenants(JsonElement result) => string.Join(",", result.GetProperty("tenants").EnumerateArray()
		.Select(tenant => $"{tenant.GetProperty("slug").GetString()}:{tenant.GetProperty("kind").GetString()}:{tenant.GetProperty("role").GetString()}"));

	private static JsonElement Result(Answer answer)
	{
		using var document = JsonDocument.Parse(answer.Body);
		return document.RootElement.TryGetProperty("result", out var result)
			? result.Clone()
			: throw new InvalidOperationException($"The call did not succeed: {answer.Body}");
	}
}
