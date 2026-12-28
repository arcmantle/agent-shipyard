using System.Globalization;
using System.Net;
using System.Text.Json;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.ControlDatabase;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>How a tenant admin manages the members of a tenant.</summary>
public class TenantMembershipTests
{
	[Test]
	public async Task A_tenant_admin_adds_and_pre_assigns_members_changes_a_role_and_removes_them()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2, email: "bob@corp.example", xmsEdov: "1");
		await api.SharedTenantAsync("team", ada);
		await bob.ListProjectsAsync();

		var users = Result(await ada.RpcAsync("listKnownUsers", tenant: "team"));
		var bobId = users.EnumerateArray().Single(user => user.GetProperty("objectId").GetString() == bob.ObjectId).GetProperty("id").GetString();
		var added = Result(await ada.RpcAsync("addTenantMember", $$$"""{"member":{"userId":"{{{bobId}}}"},"role":"reader"}""", tenant: "team"));
		var byEmail = Result(await ada.RpcAsync("addTenantMember", """{"tenant":"team","member":{"emailOrUpn":"Carol@corp.example"},"role":"writer"}"""));
		var byObjectId = Result(await ada.RpcAsync(
			"addTenantMember", """{"tenant":"team","member":{"objectId":"00000000-0000-4000-8000-000000000009"},"role":"reader"}"""));
		var members = Result(await ada.RpcAsync("listTenantMembers", """{"tenant":"team"}"""));
		var readerWrite = await bob.CreateProjectAsync("alpha", tenant: "team");
		Result(await ada.RpcAsync("setTenantMemberRole", $$"""{"tenant":"team","userId":"{{bobId}}","role":"writer"}"""));
		var writerWrite = await bob.CreateProjectAsync("alpha", tenant: "team");
		var removed = Result(await ada.RpcAsync("removeTenantMember", $$"""{"tenant":"team","userId":"{{bobId}}"}"""));
		var afterRemoval = await bob.ListProjectsAsync(tenant: "team");
		var preassignmentId = byObjectId.GetProperty("preassignment").GetProperty("id").GetString();
		var removedPreassignment = Result(await ada.RpcAsync(
			"removeTenantPreassignment", $$"""{"tenant":"team","preassignmentId":"{{preassignmentId}}"}"""));
		var carol = api.User(3, preferredUsername: "carol@corp.example");
		var carolWrite = await carol.CreateProjectAsync("beta", tenant: "team");

		await Assert.That(added.GetProperty("member").GetProperty("user").GetProperty("email").GetString()).IsEqualTo("bob@corp.example");
		await Assert.That(byEmail.GetProperty("member").ValueKind).IsEqualTo(JsonValueKind.Null);
		await Assert.That(members.GetProperty("tenant").GetProperty("slug").GetString()).IsEqualTo("team");
		await Assert.That(string.Join(",", members.GetProperty("members").EnumerateArray()
				.Select(member => $"{member.GetProperty("user").GetProperty("objectId").GetString()}:{member.GetProperty("role").GetString()}").Order()))
			.IsEqualTo($"{ada.ObjectId}:admin,{bob.ObjectId}:reader");
		await Assert.That(string.Join(",", members.GetProperty("preassignments").EnumerateArray()
				.Select(pending => $"{pending.GetProperty("emailOrUpn").GetString()}|{pending.GetProperty("objectId").GetString()}:{pending.GetProperty("role").GetString()}").Order()))
			.IsEqualTo("|00000000-0000-4000-8000-000000000009:reader,carol@corp.example|:writer");
		await Assert.That(readerWrite.Error).IsEqualTo("This change requires the writer role in this tenant.");
		await Assert.That(writerWrite.Error).IsNull();
		await Assert.That(removed.GetProperty("removed").GetBoolean()).IsTrue();
		await Assert.That(afterRemoval.Status).IsEqualTo(HttpStatusCode.Forbidden);
		await Assert.That(removedPreassignment.GetProperty("removed").GetBoolean()).IsTrue();
		await Assert.That(carolWrite.Error).IsNull();
	}

	[Test]
	public async Task Only_an_admin_of_the_target_tenant_manages_its_members_whatever_tenant_the_request_uses()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var reader = api.User(2);
		var writer = api.User(3);
		var outsider = api.User(4);
		var team = await api.SharedTenantAsync("team", ada);
		var other = await api.SharedTenantAsync("other", ada);
		await api.AddMemberAsync(team, reader, TenantRole.Reader);
		await api.AddMemberAsync(team, writer, TenantRole.Writer);
		await api.AddMemberAsync(other, reader, TenantRole.Admin);
		await ada.ListProjectsAsync();
		await reader.ListProjectsAsync();
		var adaId = (await api.Control.ListUsersAsync()).Single(user => user.ObjectId == ada.ObjectId).Id;

		foreach (var (method, parameters) in new[]
		{
			("listKnownUsers", """{"tenant":"team"}"""),
			("listTenantMembers", """{"tenant":"team"}"""),
			("addTenantMember", """{"tenant":"team","member":{"emailOrUpn":"eve@corp.example"},"role":"admin"}"""),
			("setTenantMemberRole", $$"""{"tenant":"team","userId":"{{adaId}}","role":"reader"}"""),
			("removeTenantMember", $$"""{"tenant":"team","userId":"{{adaId}}"}"""),
			("removeTenantPreassignment", $$"""{"tenant":"team","preassignmentId":"{{Guid.NewGuid()}}"}"""),
		})
		{
			// Every user is the admin of the own personal tenant, which the request uses. That gives nothing in the target.
			foreach (var user in new[] { reader, writer })
			{
				await Assert.That((await user.RpcAsync(method, parameters)).Error).IsEqualTo("This operation requires the admin role in this tenant.").Because(method);
			}

			await Assert.That((await outsider.RpcAsync(method, parameters)).Error)
				.IsEqualTo("The tenant does not exist, or you do not have access to it.").Because(method);
		}

		// An admin of the target manages it from a request in a tenant where the role is lower.
		var fromLowerTenant = await reader.RpcAsync("listTenantMembers", """{"tenant":"other"}""", tenant: "team");

		await Assert.That(fromLowerTenant.Error).IsNull();
		await Assert.That((await api.Control.ListMembersAsync(team.Id)).Members.Count).IsEqualTo(3);
		await Assert.That((await api.Control.ListMembersAsync(team.Id)).Preassignments).IsEmpty();
	}

	[Test]
	public async Task An_instance_admin_can_repair_admins_on_a_shared_tenant_without_being_a_member_but_not_on_another_users_personal_tenant()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2);
		var operatorUser = api.User(3, roles: ["Logbook.Admin"]);
		var team = await api.SharedTenantAsync("team", ada);
		await api.AddMemberAsync(team, bob, TenantRole.Writer);
		await ada.ListProjectsAsync();
		await bob.ListProjectsAsync();
		var personal = await api.PersonalTenantAsync(ada);
		var users = await api.Control.ListUsersAsync();
		var adaId = users.Single(user => user.ObjectId == ada.ObjectId).Id;
		var bobId = users.Single(user => user.ObjectId == bob.ObjectId).Id;

		var listed = await operatorUser.RpcAsync("listTenantMembers", """{"tenant":"team"}""");
		var added = await operatorUser.RpcAsync("addTenantMember", """{"tenant":"team","member":{"emailOrUpn":"carol@corp.example"},"role":"admin"}""");
		var promoted = await operatorUser.RpcAsync("setTenantMemberRole", $$"""{"tenant":"team","userId":"{{bobId}}","role":"admin"}""");
		var removeMember = await operatorUser.RpcAsync("removeTenantMember", $$"""{"tenant":"team","userId":"{{bobId}}"}""");
		var removePreassignment = await operatorUser.RpcAsync("removeTenantPreassignment", $$"""{"tenant":"team","preassignmentId":"{{Guid.NewGuid()}}"}""");

		// Verify the same repair path through HttpStore (no tenant header, target tenant in the RPC body), as used by CLI commands.
		using var clientStore = new HttpStore(new HttpStoreOptions
		{
			BaseUrl = api.Host.Url,
			BearerToken = operatorUser.Token,
			ProjectIdentity = string.Empty,
			WorkspaceRoot = Path.GetTempPath(),
			Tenant = null,
		});
		var clientMembers = await clientStore.ListTenantMembersAsync("team");
		var clientAdded = await clientStore.AddTenantMemberAsync(new AddTenantMemberRequest(new TenantMemberSelector(EmailOrUpn: "dave@corp.example"), "admin", "team"));
		var clientRole = await clientStore.SetTenantMemberRoleAsync(new SetTenantMemberRoleRequest(bobId.ToString("D"), "admin", "team"));

		await Assert.That(listed.Error).IsNull();
		await Assert.That(Result(listed).GetProperty("members").GetArrayLength()).IsEqualTo(2);
		await Assert.That(added.Error).IsNull();
		await Assert.That(promoted.Error).IsNull();
		await Assert.That(clientMembers.Members.Count).IsEqualTo(2);
		await Assert.That(clientAdded.Preassignment?.EmailOrUpn).IsEqualTo("dave@corp.example");
		await Assert.That(clientRole.Role).IsEqualTo("admin");
		await Assert.That(removeMember.Error).IsEqualTo("The tenant does not exist, or you do not have access to it.");
		await Assert.That(removePreassignment.Error).IsEqualTo("The tenant does not exist, or you do not have access to it.");

		foreach (var (method, parameters) in new[]
		{
			("listTenantMembers", $$"""{"tenant":"{{personal.Slug}}"}"""),
			("addTenantMember", $$"""{"tenant":"{{personal.Slug}}","member":{"emailOrUpn":"eve@corp.example"},"role":"admin"}"""),
			("setTenantMemberRole", $$"""{"tenant":"{{personal.Slug}}","userId":"{{adaId}}","role":"writer"}"""),
			("removeTenantMember", $$"""{"tenant":"{{personal.Slug}}","userId":"{{adaId}}"}"""),
			("removeTenantPreassignment", $$"""{"tenant":"{{personal.Slug}}","preassignmentId":"{{Guid.NewGuid()}}"}"""),
		})
		{
			await Assert.That((await operatorUser.RpcAsync(method, parameters)).Error)
				.IsEqualTo("The tenant does not exist, or you do not have access to it.").Because(method);
		}
	}

	[Test]
	public async Task The_last_admin_of_a_shared_tenant_and_the_owner_of_a_personal_tenant_stay()
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1);
		var bob = api.User(2);
		var team = await api.SharedTenantAsync("team", ada);
		await api.AddMemberAsync(team, bob, TenantRole.Writer);
		await ada.ListProjectsAsync();
		await bob.ListProjectsAsync();
		var users = await api.Control.ListUsersAsync();
		var adaId = users.Single(user => user.ObjectId == ada.ObjectId).Id;
		var bobId = users.Single(user => user.ObjectId == bob.ObjectId).Id;
		var personal = await api.PersonalTenantAsync(ada);
		await api.AddMemberAsync(personal, bob, TenantRole.Admin);

		var removeLast = await ada.RpcAsync("removeTenantMember", $$"""{"tenant":"team","userId":"{{adaId}}"}""");
		var demoteLast = await ada.RpcAsync("setTenantMemberRole", $$"""{"tenant":"team","userId":"{{adaId}}","role":"writer"}""");
		var removeOwner = await bob.RpcAsync("removeTenantMember", $$"""{"tenant":"{{personal.Slug}}","userId":"{{adaId}}"}""");
		var removeOther = await ada.RpcAsync("removeTenantMember", $$"""{"userId":"{{bobId}}"}""");

		await Assert.That(removeLast.Error).IsEqualTo("A tenant needs at least one admin. Give another member the admin role first.");
		await Assert.That(demoteLast.Error).IsEqualTo(removeLast.Error);
		await Assert.That(removeOwner.Error).IsEqualTo("The owner of a personal tenant stays its admin.");
		await Assert.That(removeOther.Error).IsNull();
		await Assert.That((await ada.ListProjectsAsync()).Status).IsEqualTo(HttpStatusCode.OK);
	}

	/// <summary>
	/// The tenant row stays locked while the revocation and then the changes of the other admin wait for it, so each of these
	/// changes passes its first role check before the revocation commits.
	/// </summary>
	[Test]
	[Arguments("removeTenantMember", "The tenant does not exist, or you do not have access to it.")]
	[Arguments("setTenantMemberRole", "This operation requires the admin role in this tenant.")]
	[Arguments("archiveTenant", "The tenant does not exist, or you do not have access to it.")]
	public async Task A_member_change_that_waits_behind_a_revocation_of_its_admin_changes_nothing(string revocation, string refusal)
	{
		await using var api = await HostedApi.StartAsync();
		var ada = api.User(1, roles: ["Logbook.Admin"]);
		var bob = api.User(2);
		var team = await api.SharedTenantAsync("team", ada);
		await api.AddMemberAsync(team, bob, TenantRole.Admin);
		var pending = (await api.Control.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "eve@corp.example"), TenantRole.Reader))
			.Preassignment!;
		await ada.ListProjectsAsync();
		await bob.ListProjectsAsync();
		var users = await api.Control.ListUsersAsync();
		var adaId = users.Single(user => user.ObjectId == ada.ObjectId).Id;
		var bobId = users.Single(user => user.ObjectId == bob.ObjectId).Id;

		// The lock that every member change and every status change of the tenant takes.
		await using var holder = await api.Deployment.ControlAdmin.OpenConnectionAsync();
		await using var transaction = await holder.BeginTransactionAsync();
		await using (var hold = new NpgsqlCommand($"SELECT 1 FROM control_tenants WHERE id = '{team.Id}' FOR NO KEY UPDATE", holder, transaction))
		{
			await hold.ExecuteNonQueryAsync();
		}

		var revoked = ada.RpcAsync(revocation, $$"""{"tenant":"team","userId":"{{bobId}}","role":"writer"}""");
		await WaitForLockWaitersAsync(api, 1);
		var changes = new[]
		{
			bob.RpcAsync("addTenantMember", $$$"""{"tenant":"team","member":{"userId":"{{{bobId}}}"},"role":"admin"}"""),
			bob.RpcAsync("setTenantMemberRole", $$"""{"tenant":"team","userId":"{{adaId}}","role":"reader"}"""),
			bob.RpcAsync("removeTenantMember", $$"""{"tenant":"team","userId":"{{adaId}}"}"""),
			bob.RpcAsync("removeTenantPreassignment", $$"""{"tenant":"team","preassignmentId":"{{pending.Id}}"}"""),
		};
		await WaitForLockWaitersAsync(api, 1 + changes.Length);
		await transaction.CommitAsync();

		await Assert.That((await revoked).Error).IsNull();
		foreach (var change in changes)
		{
			await Assert.That((await change).Error).IsEqualTo(refusal);
		}

		var after = await api.Control.ListMembersAsync(team.Id);
		await Assert.That(after.Members.Single(member => member.User.Id == adaId).Role).IsEqualTo(TenantRole.Admin);
		await Assert.That(after.Members.Where(member => member.User.Id == bobId).Select(member => member.Role))
			.IsEquivalentTo(revocation switch
			{
				"removeTenantMember" => Array.Empty<TenantRole>(),
				"setTenantMemberRole" => [TenantRole.Writer],
				_ => [TenantRole.Admin],
			});
		await Assert.That(after.Preassignments.Select(preassignment => preassignment.Id)).Contains(pending.Id);
	}

	/// <summary>Waits until <paramref name="count"/> operations wait for a tenant row of the control database.</summary>
	private static async Task WaitForLockWaitersAsync(HostedApi api, int count)
	{
		using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
		while (await Sql.ScalarAsync(
			api.Deployment.ControlAdmin,
			"SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND query LIKE '%control_tenants%'")
			!= count.ToString(CultureInfo.InvariantCulture))
		{
			await Task.Delay(TimeSpan.FromMilliseconds(20), deadline.Token);
		}
	}

	private static JsonElement Result(Answer answer)
	{
		using var document = JsonDocument.Parse(answer.Body);
		return document.RootElement.TryGetProperty("result", out var result)
			? result.Clone()
			: throw new InvalidOperationException($"The call did not succeed: {answer.Body}");
	}
}
