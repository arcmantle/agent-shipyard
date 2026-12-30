using System.Net;
using System.Text.Json;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>The tenant and membership routes of the website: the same operations as the RPC methods, with HTTP status codes.</summary>
public class TenantSiteRoutesTests
{
	[Test]
	public async Task The_website_manages_tenants_and_members_through_the_site_routes()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = await api.InstanceAdminAsync(1);

		var created = await PostAsync(operatorUser, "/api/tenants/create", """{"slug":"team","displayName":"Team"}""");
		var listed = await operatorUser.SendAsync(HttpMethod.Get, "/api/tenants");
		var added = await PostAsync(operatorUser, "/api/tenants/members/add", """{"tenant":"team","member":{"emailOrUpn":"ada@corp.example"},"role":"reader"}""");
		var members = await operatorUser.SendAsync(HttpMethod.Get, "/api/tenants/members?target=team");
		var preassignmentId = Json(added.Body).GetProperty("preassignment").GetProperty("id").GetString();
		var removedPreassignment = await PostAsync(
			operatorUser, "/api/tenants/preassignments/remove", $$"""{"tenant":"team","preassignmentId":"{{preassignmentId}}"}""");
		var users = await operatorUser.SendAsync(HttpMethod.Get, "/api/tenants/users", tenant: "team");
		var userId = Json(users.Body)[0].GetProperty("id").GetString();
		var lastAdmin = await PostAsync(operatorUser, "/api/tenants/members/role", $$"""{"tenant":"team","userId":"{{userId}}","role":"reader"}""");
		var removeLastAdmin = await PostAsync(operatorUser, "/api/tenants/members/remove", $$"""{"tenant":"team","userId":"{{userId}}"}""");
		var archived = await PostAsync(operatorUser, "/api/tenants/archive", """{"tenant":"team"}""");
		var archivedList = await operatorUser.SendAsync(HttpMethod.Get, "/api/tenants/instance?status=archived");
		var reenabled = await PostAsync(operatorUser, "/api/tenants/reenable", """{"tenant":"team"}""");
		var database = await PostAsync(operatorUser, "/api/tenants/register-dedicated", """{"slug":"vault","displayName":"Vault","database":"nowhere"}""");

		foreach (var answer in new[] { created, listed, added, members, removedPreassignment, users, archived, archivedList, reenabled })
		{
			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.OK).Because(answer.Body);
		}

		await Assert.That(Json(listed.Body).GetProperty("tenants").GetArrayLength()).IsEqualTo(2);
		await Assert.That(Json(members.Body).GetProperty("preassignments")[0].GetProperty("emailOrUpn").GetString()).IsEqualTo("ada@corp.example");
		await Assert.That(Json(removedPreassignment.Body).GetProperty("removed").GetBoolean()).IsTrue();
		await Assert.That(Json(archivedList.Body)[0].GetProperty("slug").GetString()).IsEqualTo("team");
		await Assert.That(Json(reenabled.Body).GetProperty("status").GetString()).IsEqualTo("active");
		foreach (var answer in new[] { lastAdmin, removeLastAdmin, database })
		{
			await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(answer.Body);
		}

		await Assert.That(database.Error).IsEqualTo("The database 'nowhere' does not exist. An operator creates it first.");
	}

	[Test]
	public async Task The_instance_admin_routes_answer_403_to_every_other_user()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		await api.SharedTenantAsync("team", ada);

		foreach (var path in new[] { "/api/tenants/create", "/api/tenants/register-dedicated", "/api/tenants/archive", "/api/tenants/reenable" })
		{
			// The role comes before the body, also a body that is not JSON.
			foreach (var body in new[] { """{"tenant":"team","slug":"mine","displayName":"Mine"}""", "not JSON" })
			{
				var answer = await PostAsync(ada, path, body);

				await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(path);
				await Assert.That(answer.Error).IsEqualTo("This operation requires the instance admin role.");
			}
		}

		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/tenants/instance")).Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/tenants/members?target=nobody")).Status).IsEqualTo(HttpStatusCode.Forbidden);
	}

	[Test]
	public async Task The_member_routes_answer_403_to_a_reader_and_to_a_writer_of_the_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var reader = api.User(2);
		var writer = api.User(3);
		var team = await api.SharedTenantAsync("team", ada);
		await api.AddMemberAsync(team, reader, TenantRole.Reader);
		await api.AddMemberAsync(team, writer, TenantRole.Writer);
		var body = $$$"""{"tenant":"team","userId":"{{{Guid.NewGuid()}}}","preassignmentId":"{{{Guid.NewGuid()}}}","member":{"emailOrUpn":"eve@corp.example"},"role":"admin"}""";

		foreach (var user in new[] { reader, writer })
		{
			foreach (var answer in new[]
			{
				await user.SendAsync(HttpMethod.Get, "/api/tenants/users?target=team"),
				await user.SendAsync(HttpMethod.Get, "/api/tenants/members?target=team"),
				await PostAsync(user, "/api/tenants/members/add", body),
				await PostAsync(user, "/api/tenants/members/role", body),
				await PostAsync(user, "/api/tenants/members/remove", body),
				await PostAsync(user, "/api/tenants/preassignments/remove", body),
			})
			{
				await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(answer.Body);
				await Assert.That(answer.Error).IsEqualTo("This operation requires the admin role in this tenant.");
			}
		}
	}

	[Test]
	public async Task Listing_known_users_is_refused_for_a_personal_only_tenant_admin_and_allowed_for_instance_and_shared_admins()
	{
		await using var api = await HostedApi.StartAsync();
		var personalOnly = api.User(1);
		var sharedAdmin = api.User(2);
		var instanceAdmin = await api.InstanceAdminAsync(3);
		await api.SharedTenantAsync("team", sharedAdmin);
		await personalOnly.ListProjectsAsync();
		var personal = await api.PersonalTenantAsync(personalOnly);

		var personalDefault = await personalOnly.SendAsync(HttpMethod.Get, "/api/tenants/users");
		var personalExplicit = await personalOnly.SendAsync(HttpMethod.Get, $"/api/tenants/users?target={personal.Slug}");
		var personalRpc = await personalOnly.RpcAsync("listKnownUsers");
		var sharedAllowed = await sharedAdmin.SendAsync(HttpMethod.Get, "/api/tenants/users?target=team");
		var instanceAllowed = await instanceAdmin.SendAsync(HttpMethod.Get, "/api/tenants/users");

		await Assert.That(personalDefault.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(personalExplicit.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(personalRpc.Error).Contains("shared tenant");
		await Assert.That(sharedAllowed.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(instanceAllowed.Status).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Creating_or_registering_a_tenant_with_the_reserved_slug_default_returns_422()
	{
		await using var api = await HostedApi.StartAsync();
		var operatorUser = await api.InstanceAdminAsync(1);

		var created = await PostAsync(operatorUser, "/api/tenants/create", """{"slug":"default","displayName":"Default"}""");
		var registered = await PostAsync(operatorUser, "/api/tenants/register-dedicated", """{"slug":"default","displayName":"Default","database":"nowhere"}""");

		await Assert.That(created.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(created.Error).IsEqualTo("The tenant slug 'default' is reserved.");
		await Assert.That(registered.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		await Assert.That(registered.Error).IsEqualTo("The tenant slug 'default' is reserved.");
	}

	[Test]
	public async Task A_write_route_refuses_the_target_query_and_changes_nothing()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var team = await api.SharedTenantAsync("team", ada);
		await ada.ListProjectsAsync();

		// Without the refusal, this acts on the tenant of the request, which is not the one that the query names.
		var answer = await PostAsync(ada, "/api/tenants/members/add?target=team", """{"member":{"emailOrUpn":"eve@corp.example"},"role":"admin"}""");

		await Assert.That(answer.Status).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That((await api.Control.ListMembersAsync((await api.PersonalTenantAsync(ada)).Id)).Preassignments).IsEmpty();
		await Assert.That((await api.Control.ListMembersAsync(team.Id)).Preassignments).IsEmpty();
	}

	[Test]
	public async Task Instance_admins_list_approve_and_deny_access_requests_via_site_and_rpc_routes_while_non_admins_receive_403()
	{
		await using var api = await HostedApi.StartAsync(("ACCESS_APPROVAL_MODE", "required"));
		var admin = await api.InstanceAdminAsync(1, email: "admin@corp.example", emailVerified: true);
		var team = await api.SharedTenantAsync("team", admin);
		var ada = api.User(2, email: "ada@corp.example", emailVerified: true);
		var bob = api.User(3, email: "bob@corp.example", emailVerified: true);
		var carol = api.User(4, email: "carol@corp.example", emailVerified: true);

		// First sign-in records Pending requests; Ada adds a note.
		await Assert.That((await PostAsync(ada, "/api/access-request/note", """{"requestNote":"Joining Team"}""")).Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await bob.SendAsync(HttpMethod.Get, "/api/access-request")).Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await carol.SendAsync(HttpMethod.Get, "/api/access-request")).Status).IsEqualTo(HttpStatusCode.OK);

		var allPending = await admin.SendAsync(HttpMethod.Get, "/api/tenants/access-requests?status=pending");
		await Assert.That(allPending.Status).IsEqualTo(HttpStatusCode.OK).Because(allPending.Body);
		var pendingArray = Json(allPending.Body);
		await Assert.That(pendingArray.GetArrayLength()).IsEqualTo(3);

		var adaId = pendingArray.EnumerateArray().Single(r => r.GetProperty("email").GetString() == "ada@corp.example").GetProperty("userId").GetString()!;
		var bobId = pendingArray.EnumerateArray().Single(r => r.GetProperty("email").GetString() == "bob@corp.example").GetProperty("userId").GetString()!;
		var carolId = pendingArray.EnumerateArray().Single(r => r.GetProperty("email").GetString() == "carol@corp.example").GetProperty("userId").GetString()!;
		await Assert.That(pendingArray.EnumerateArray().Single(r => r.GetProperty("userId").GetString() == adaId).GetProperty("requestNote").GetString())
			.IsEqualTo("Joining Team");

		// Approve Ada via Site HTTP route with optional shared tenant and writer role.
		var approvedAda = await PostAsync(
			admin, "/api/tenants/access-requests/approve", $$"""{"userId":"{{adaId}}","tenant":"team","role":"writer"}""");
		await Assert.That(approvedAda.Status).IsEqualTo(HttpStatusCode.OK).Because(approvedAda.Body);
		var adaResult = Json(approvedAda.Body);
		await Assert.That(adaResult.GetProperty("user").GetProperty("approvalStatus").GetString()).IsEqualTo("approved");
		await Assert.That(adaResult.GetProperty("personalTenant").GetProperty("kind").GetString()).IsEqualTo("personal");
		await Assert.That(adaResult.GetProperty("sharedTenant").GetProperty("slug").GetString()).IsEqualTo("team");
		await Assert.That(adaResult.GetProperty("sharedTenant").GetProperty("role").GetString()).IsEqualTo("writer");

		// Ada now has her Personal tenant and writer access to the shared tenant.
		await Assert.That((await ada.CreateProjectAsync("ada-personal")).Error).IsNull();
		await Assert.That((await ada.CreateProjectAsync("ada-team", tenant: "team")).Error).IsNull();

		// Deny Bob via Site HTTP route; Bob appears under ?status=denied and has no Personal tenant.
		var deniedBob = await PostAsync(admin, "/api/tenants/access-requests/deny", $$"""{"userId":"{{bobId}}"}""");
		await Assert.That(deniedBob.Status).IsEqualTo(HttpStatusCode.OK).Because(deniedBob.Body);
		await Assert.That(Json(deniedBob.Body).GetProperty("approvalStatus").GetString()).IsEqualTo("denied");

		var deniedList = await admin.SendAsync(HttpMethod.Get, "/api/tenants/access-requests?status=denied");
		await Assert.That(deniedList.Status).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(Json(deniedList.Body).GetArrayLength()).IsEqualTo(1);
		await Assert.That(Json(deniedList.Body)[0].GetProperty("userId").GetString()).IsEqualTo(bobId);

		// Unfiltered list returns both Pending (Carol) and Denied (Bob).
		var unfilteredRpc = await admin.RpcAsync("listAccessRequests");
		await Assert.That(unfilteredRpc.Error).IsNull();
		await Assert.That(Json(unfilteredRpc.Body).GetProperty("result").GetArrayLength()).IsEqualTo(2);

		// Instance admin can approve Carol (Pending) and Bob (Denied) via RPC without a shared tenant.
		var approvedCarol = await admin.RpcAsync("approveUser", $$"""{"userId":"{{carolId}}"}""");
		await Assert.That(approvedCarol.Error).IsNull();
		await Assert.That((await carol.CreateProjectAsync("carol-personal")).Error).IsNull();

		var approvedBob = await admin.RpcAsync("approveUser", $$"""{"userId":"{{bobId}}"}""");
		await Assert.That(approvedBob.Error).IsNull();
		await Assert.That((await bob.CreateProjectAsync("bob-personal")).Error).IsNull();

		// Non-admin approved user receives HTTP 403 on all Instance-admin access-request HTTP routes and RPC methods.
		foreach (var path in new[] { "/api/tenants/access-requests/approve", "/api/tenants/access-requests/deny" })
		{
			foreach (var body in new[] { $$"""{"userId":"{{bobId}}"}""", "not JSON" })
			{
				var refused = await PostAsync(ada, path, body);
				await Assert.That(refused.Status).IsEqualTo(HttpStatusCode.Forbidden).Because(path);
				await Assert.That(refused.Error).IsEqualTo("This operation requires the instance admin role.");
			}
		}

		await Assert.That((await ada.SendAsync(HttpMethod.Get, "/api/tenants/access-requests")).Status).IsEqualTo(HttpStatusCode.Forbidden);
		foreach (var (method, parameters) in new[]
		{
			("listAccessRequests", "{}"),
			("approveUser", $$"""{"userId":"{{bobId}}"}"""),
			("denyUser", $$"""{"userId":"{{bobId}}"}"""),
		})
		{
			var refused = await ada.RpcAsync(method, parameters);
			await Assert.That(refused.Error).IsEqualTo("This operation requires the instance admin role.").Because(method);
		}
	}

	[Test]
	public async Task Access_request_routes_return_422_for_invalid_status_filter_oversized_note_and_partial_shared_tenant_grant()
	{
		await using var api = await HostedApi.StartAsync(("ACCESS_APPROVAL_MODE", "required"));
		var admin = await api.InstanceAdminAsync(1, email: "admin@corp.example", emailVerified: true);
		await api.SharedTenantAsync("team", admin);
		var pending = api.User(2, email: "pending@corp.example", emailVerified: true);
		await Assert.That((await pending.SendAsync(HttpMethod.Get, "/api/access-request")).Status).IsEqualTo(HttpStatusCode.OK);
		var pendingId = Json((await admin.SendAsync(HttpMethod.Get, "/api/tenants/access-requests")).Body)[0].GetProperty("userId").GetString()!;

		var invalidStatus = await admin.SendAsync(HttpMethod.Get, "/api/tenants/access-requests?status=approved");
		await Assert.That(invalidStatus.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(invalidStatus.Body);
		await Assert.That(invalidStatus.Error).IsEqualTo("The status must be pending or denied.");

		var tooLongNote = await PostAsync(
			pending,
			"/api/access-request/note",
			$$"""{"requestNote":"{{new string('x', ControlUser.MaxRequestNoteLength + 1)}}"}""");
		await Assert.That(tooLongNote.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(tooLongNote.Body);
		await Assert.That(tooLongNote.Error).Contains(ControlUser.MaxRequestNoteLength.ToString(System.Globalization.CultureInfo.InvariantCulture));

		var tenantWithoutRole = await PostAsync(
			admin, "/api/tenants/access-requests/approve", $$"""{"userId":"{{pendingId}}","tenant":"team"}""");
		await Assert.That(tenantWithoutRole.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(tenantWithoutRole.Body);
		await Assert.That(tenantWithoutRole.Error).IsEqualTo("Provide both a shared tenant and a role, or neither.");

		var roleWithoutTenant = await PostAsync(
			admin, "/api/tenants/access-requests/approve", $$"""{"userId":"{{pendingId}}","role":"writer"}""");
		await Assert.That(roleWithoutTenant.Status).IsEqualTo(HttpStatusCode.UnprocessableEntity).Because(roleWithoutTenant.Body);
		await Assert.That(roleWithoutTenant.Error).IsEqualTo("Provide both a shared tenant and a role, or neither.");
	}

	private static Task<Answer> PostAsync(HostedUser user, string path, string body) =>
		user.SendAsync(HttpMethod.Post, path, content: HostedUser.Json(body));

	private static JsonElement Json(string body)
	{
		using var document = JsonDocument.Parse(body);
		return document.RootElement.Clone();
	}
}
