using System.Net;
using System.Text.Json;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>Values that the control database cannot hold are refused as invalid input, not reported as a failure of the host.</summary>
public class TenantInputTests
{
	private const string Nul = """\u0000""";

	[Test]
	public async Task A_management_request_with_a_value_that_cannot_be_stored_is_refused_with_its_reason()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1, roles: ["Logbook.Admin"]);
		await api.SharedTenantAsync("team", ada);
		// Text that does not compress, too large for one index entry.
		var longLogin = string.Concat(Enumerable.Range(0, 300).Select(_ => Guid.NewGuid().ToString("N"))) + "@corp.example";

		const string Text = "The request holds a NUL character.";
		const string Login = "The email address or user principal name is longer than 320 characters.";
		const string ObjectId = "An Entra object ID is a GUID such as 00000000-0000-0000-0000-000000000000.";
		foreach (var (method, path, parameters, refusal) in new[]
		{
			("createSharedTenant", "/api/tenants/create", $$"""{"slug":"next","displayName":"a{{Nul}}b"}""", Text),
			("createSharedTenant", "/api/tenants/create", """{"slug":"next","displayName":"a\ud800b"}""", "Invalid parameters for createSharedTenant."),
			("registerDedicatedTenant", "/api/tenants/register-dedicated", $$"""{"slug":"next","displayName":"a{{Nul}}b"}""", Text),
			("addTenantMember", "/api/tenants/members/add", $$"""{"tenant":"team","member":{"emailOrUpn":"a{{Nul}}@b"},"role":"reader"}""", Text),
			("addTenantMember", "/api/tenants/members/add", $$$"""{"tenant":"team","member":{"emailOrUpn":"{{{longLogin}}}"},"role":"reader"}""", Login),
			("addTenantMember", "/api/tenants/members/add", """{"tenant":"team","member":{"objectId":"ada"},"role":"reader"}""", ObjectId),
			("addTenantMember", "/api/tenants/members/add",
				"""{"tenant":"team","member":{"objectId":"{00000000-0000-4000-8000-000000000009}"},"role":"reader"}""", ObjectId),
			("removeTenantMember", "/api/tenants/members/remove", $$"""{"tenant":"team{{Nul}}","userId":"{{Guid.NewGuid()}}"}""", Text),
		})
		{
			var rpc = await ada.RpcAsync(method, parameters);
			var site = await ada.SendAsync(HttpMethod.Post, path, content: HostedUser.Json(parameters));

			await Assert.That(rpc.Error).IsEqualTo(refusal).Because($"{method} {parameters}");
			await Assert.That(site.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because($"{path} {parameters}: {site.Body}");
		}

		var target = await ada.SendAsync(HttpMethod.Get, "/api/tenants/members?target=team%00");

		await Assert.That(target.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(target.Body);
		var members = await ada.RpcAsync("listTenantMembers", """{"tenant":"team"}""");
		using var document = JsonDocument.Parse(members.Body);
		await Assert.That(document.RootElement.GetProperty("result").GetProperty("preassignments").GetArrayLength()).IsEqualTo(0);
	}
}
