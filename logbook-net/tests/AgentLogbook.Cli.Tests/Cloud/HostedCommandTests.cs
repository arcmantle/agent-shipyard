using System.Text.Json;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using static AgentLogbook.Cli.Tests.CloudMigrateCommandTests;

namespace AgentLogbook.Cli.Tests.Cloud;

/// <summary>The hosted tenant and member commands against a fake hosted service and a saved remote login.</summary>
public class HostedCommandTests
{
	private const string UserId = "01900000-0000-7000-8000-000000000001";

	private static readonly HostedTenantRecord Team = new("id-team", "team", "Team", "shared", "active", null);

	private static readonly KnownUserRecord Ada = new(UserId, "00000000-0000-0000-0000-000000000001", "Ada", "ada@example.com", null);

	private const string PendingUserId = "01900000-0000-7000-8000-000000000002";
	private const string DeniedUserId = "01900000-0000-7000-8000-000000000003";

	private static readonly AccessRequestRecord PendingUser = new(
		PendingUserId, "sub-bob", "Bob", "bob@example.com", null, "pending", "Need access for team project", false);

	private static readonly AccessRequestRecord DeniedUser = new(
		DeniedUserId, "sub-carol", "Carol", "carol@example.com", null, "denied", null, false);

	private static readonly HostedTenantRecord PersonalBob = new("id-personal-bob", "personal-bob", "Bob", "personal", "active", null);

	private static readonly AccessRequestRecord ApprovedBob = PendingUser with { ApprovalStatus = "approved" };

	private static readonly WorkspaceEntity Entity = new("id", "PROJ_0", "PROJ_0", "Project");

	private static FakeRpcService Hosted() => new((method, _) => method switch
	{
		HostedTenantRpc.ListAccessibleMethod => new AccessibleTenantsResult(
			[new("id-personal", "personal-ada", "Ada", "personal", "admin"), new("id-team", "team", "Team", "shared", "writer")],
			"id-personal", "id-personal", UserId, false),
		HostedTenantRpc.ListInstanceMethod => new[] { Team },
		HostedTenantRpc.CreateSharedMethod or HostedTenantRpc.RegisterDedicatedMethod or HostedTenantRpc.ArchiveMethod or HostedTenantRpc.ReenableMethod => Team,
		HostedTenantRpc.ListKnownUsersMethod => new[] { Ada },
		HostedTenantRpc.ListAccessRequestsMethod => new[] { PendingUser, DeniedUser },
		HostedTenantRpc.ApproveUserMethod => new ApproveUserResult(ApprovedBob, PersonalBob),
		HostedTenantRpc.DenyUserMethod => PendingUser with { ApprovalStatus = "denied" },
		WorkspaceRpc.CreateProjectMethod => new InitializedWorkspace("id-team", Entity, Entity, true, Entity, Entity),
		HostedTenantRpc.ListMembersMethod => new TenantMembersResult(
			new("id-team", "team", "Team", "shared", "admin"),
			[new(Ada, "admin")],
			[new("pre-1", "bob@example.com", null, "reader")]),
		HostedTenantRpc.AddMemberMethod => new AddTenantMemberResult(null, new("pre-1", "bob@example.com", null, "reader")),
		HostedTenantRpc.SetMemberRoleMethod => new TenantMemberRoleResult("id-team", UserId, "reader"),
		HostedTenantRpc.RemoveMemberMethod => new TenantRemovalResult(true),
		HostedTenantRpc.RemovePreassignmentMethod => new TenantRemovalResult(false),
		_ => throw new NotSupportedException($"Method not found: {method}"),
	});

	// The working folder is in a project that the project map binds to the tenant "bound" on the saved remote login "work".
	private static async Task<Session> SignedInAsync(FakeRpcService cloud)
	{
		var session = new Session(localUrl: null);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home).EnsureExists();
		new ProjectMap(folder).Add("test-project", session.Home, "bound", login: "work");
		await session.SaveRemoteLoginAsync(cloud.Url);
		return session;
	}

	[Test]
	[Arguments("tenant list", HostedTenantRpc.ListAccessibleMethod, "")]
	[Arguments("tenant list --all", HostedTenantRpc.ListInstanceMethod, "{}")]
	[Arguments("tenant list --status archived", HostedTenantRpc.ListInstanceMethod, """{"status":"archived"}""")]
	[Arguments("tenant create team", HostedTenantRpc.CreateSharedMethod, """{"slug":"team","displayName":"team"}""")]
	[Arguments("tenant create team --name Team --admin-email ada@example.com", HostedTenantRpc.CreateSharedMethod, """{"slug":"team","displayName":"Team","firstAdmin":{"emailOrUpn":"ada@example.com"}}""")]
	[Arguments("tenant register acme --database acme_db --admin-object-id 00000000-0000-0000-0000-000000000001", HostedTenantRpc.RegisterDedicatedMethod, """{"slug":"acme","displayName":"acme","database":"acme_db","firstAdmin":{"objectId":"00000000-0000-0000-0000-000000000001"}}""")]
	[Arguments("tenant archive team", HostedTenantRpc.ArchiveMethod, """{"tenant":"team"}""")]
	[Arguments("tenant reenable team", HostedTenantRpc.ReenableMethod, """{"tenant":"team"}""")]
	public async Task A_tenant_command_calls_the_instance_without_a_tenant_header(string command, string method, string parameters)
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var (exit, output, error) = session.Run([.. command.Split(' '), "--json"]);

		await Assert.That(error).IsEmpty();
		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(output).Contains("\"team\"");
		await Assert.That(cloud.Calls.Single().Method).IsEqualTo(method);
		await Assert.That(cloud.Calls.Single().Tenant).IsNull();
		await Assert.That(cloud.Parameters.Single()).IsEqualTo(parameters);
	}

	[Test]
	[Arguments("member list", HostedTenantRpc.ListMembersMethod, """{"tenant":"bound"}""")]
	[Arguments("member list --tenant team", HostedTenantRpc.ListMembersMethod, """{"tenant":"team"}""")]
	[Arguments("user list --tenant personal", HostedTenantRpc.ListKnownUsersMethod, "")]
	[Arguments("user list --tenant team", HostedTenantRpc.ListKnownUsersMethod, """{"tenant":"team"}""")]
	[Arguments("member add --email bob@example.com --role reader --tenant team", HostedTenantRpc.AddMemberMethod, """{"member":{"emailOrUpn":"bob@example.com"},"role":"reader","tenant":"team"}""")]
	[Arguments("member role " + UserId + " --role reader", HostedTenantRpc.SetMemberRoleMethod, """{"userId":"01900000-0000-7000-8000-000000000001","role":"reader","tenant":"bound"}""")]
	[Arguments("member remove " + UserId + " --tenant team", HostedTenantRpc.RemoveMemberMethod, """{"userId":"01900000-0000-7000-8000-000000000001","tenant":"team"}""")]
	public async Task A_member_command_sends_no_tenant_header_and_passes_the_target_tenant_in_the_rpc_body(string command, string method, string parameters)
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var (exit, _, error) = session.Run([.. command.Split(' '), "--json"]);

		await Assert.That(error).IsEmpty();
		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(cloud.Calls.Single().Method).IsEqualTo(method);
		await Assert.That(cloud.Calls.Single().Tenant).IsNull();
		await Assert.That(cloud.Parameters.Single()).IsEqualTo(parameters);
	}

	[Test]
	public async Task A_member_command_resolves_the_bound_tenant_by_alias_when_alias_differs_from_project_identity()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = new Session(localUrl: null, projectIdentity: null);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home).EnsureExists();
		var map = new ProjectMap(folder);
		map.Add("work-alias", session.Home, tenant: "bound", tenantChecked: true, project: "shared-project", login: "work");
		map.Add("shared-project", path: null, tenant: "other", tenantChecked: true, project: "shared-project", login: "work");
		await session.SaveRemoteLoginAsync(cloud.Url);

		var bound = session.Run("member", "list", "--json");
		var overridden = session.Run("member", "list", "--tenant", "team", "--json");
		var personalOverride = session.Run("user", "list", "--tenant", "personal", "--json");

		map.SetTenant("work-alias", ProjectMap.PersonalTenantName, tenantChecked: true);
		var personalEntry = session.Run("user", "list", "--json");

		await Assert.That(bound.Exit).IsEqualTo(0);
		await Assert.That(bound.Err).IsEmpty();
		await Assert.That(overridden.Exit).IsEqualTo(0);
		await Assert.That(overridden.Err).IsEmpty();
		await Assert.That(personalOverride.Exit).IsEqualTo(0);
		await Assert.That(personalOverride.Err).IsEmpty();
		await Assert.That(personalEntry.Exit).IsEqualTo(0);
		await Assert.That(personalEntry.Err).IsEmpty();
		await Assert.That(cloud.Parameters).IsEquivalentTo([
			"""{"tenant":"bound"}""",
			"""{"tenant":"team"}""",
			"",
			"",
		]);
	}

	[Test]
	public async Task The_member_list_shows_the_ids_that_the_other_commands_take_and_a_removal_of_nothing_fails()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var list = session.Run("member", "list", "--tenant", "team");
		var removal = session.Run("member", "remove", "--preassignment", "pre-9", "--tenant", "team");

		await Assert.That(list.Out).IsEqualTo($"Members of tenant team:\n  admin  {UserId}  Ada  <ada@example.com>\n  reader  pre-assigned  pre-1  bob@example.com\n");
		await Assert.That(removal.Exit).IsEqualTo(1);
		await Assert.That(removal.Err).Contains("There is no pre-assignment pre-9 in tenant team.");
		await Assert.That(JsonElement.Parse(cloud.Parameters[^1]).GetProperty("preassignmentId").GetString()).IsEqualTo("pre-9");
	}

	[Test]
	[Arguments("member add --role reader", "exactly one of")]
	[Arguments("member add --email a@b.c --user-id 1 --role reader", "exactly one of")]
	[Arguments("member add --email a@b.c", "--role")]
	[Arguments("member remove", "--preassignment")]
	[Arguments("tenant create default", "reserved")]
	[Arguments("tenant create team --admin-email a@b.c --admin-user-id 1", "at most one")]
	[Arguments("user approve " + PendingUserId + " --tenant team", "Provide both --tenant")]
	[Arguments("user approve " + PendingUserId + " --role writer", "Provide both --tenant")]
	public async Task Unusable_input_stops_the_command_before_any_call(string command, string message)
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var (exit, _, error) = session.Run(command.Split(' '));

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(error).Contains(message);
		await Assert.That(cloud.Calls).IsEmpty();
	}

	[Test]
	public async Task A_project_can_be_bound_to_a_hosted_tenant_of_the_login_and_to_no_unknown_one()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home);

		var bound = session.Run("project", "bind", "test-project", "--tenant", "team");
		var unknown = session.Run("project", "bind", "test-project", "--tenant", "nowhere");

		await Assert.That(bound.Exit).IsEqualTo(0);
		await Assert.That(unknown.Exit).IsEqualTo(1);
		await Assert.That(unknown.Err).Contains("Your hosted login has no tenant with this slug or ID either.");
		await Assert.That(new ProjectMap(folder).TenantOf("test-project")).IsEqualTo("team");

		var added = session.Run("project", "add", "other-project", Directory.CreateDirectory(Path.Combine(session.Home, "other")).FullName, "--tenant", "team");

		await Assert.That(added.Exit).IsEqualTo(0);
		await Assert.That(cloud.Calls[^1]).IsEqualTo((WorkspaceRpc.CreateProjectMethod, $"Bearer {Token}", "team"));
		await Assert.That(new ProjectMap(folder).TenantOf("other-project")).IsEqualTo("team");
	}

	// An unset variable in a script gives a blank value. It must not select the project binding, the personal tenant or any other tenant.
	[Test]
	[Arguments("member list")]
	[Arguments("member add --email bob@example.com --role reader")]
	[Arguments("member role " + UserId + " --role reader")]
	[Arguments("member remove " + UserId)]
	[Arguments("user list")]
	[Arguments("current-tenant")]
	[Arguments("sql SELECT")]
	[Arguments("export project")]
	[Arguments("project add test-project")]
	[Arguments("project bind test-project")]
	[Arguments("project delete test-project")]
	[Arguments("project move-initiative INIT_1 --to other")]
	public async Task A_blank_tenant_option_stops_the_command_before_any_call(string command)
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home);

		foreach (var value in new[] { "", "  " })
		{
			var (exit, output, error) = session.Run([.. command.Split(' '), "--tenant", value]);

			await Assert.That(exit).IsEqualTo(1);
			await Assert.That(output).IsEmpty();
			await Assert.That(error).Contains("Tenant name must not be empty");
		}

		await Assert.That(cloud.Calls).IsEmpty();
		await Assert.That(new ProjectMap(folder).TenantOf("test-project")).IsEqualTo("bound");
	}

	// The process override counts as a local loopback service for these commands, so a blank value cannot select the project binding there either.
	[Test]
	public async Task A_blank_tenant_option_stops_a_member_command_that_uses_the_process_override()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = new Session(cloud.Url);

		var (exit, _, error) = session.Run("member", "list", "--tenant", "");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(error).Contains("Tenant name must not be empty");
		await Assert.That(cloud.Calls).IsEmpty();
	}

	[Test]
	[Arguments("tenant list", HostedTenantRpc.ListAccessibleMethod)]
	[Arguments("tenant create team", HostedTenantRpc.CreateSharedMethod)]
	[Arguments("member list --tenant team", HostedTenantRpc.ListMembersMethod)]
	[Arguments("user list --tenant team", HostedTenantRpc.ListKnownUsersMethod)]
	public async Task Unified_commands_work_on_local_logins_and_forward_as_user_header(string command, string method)
	{
		RequireFakeTools();
		using var local = Hosted();
		using var session = new Session(local.Url);

		var (exit, _, error) = session.Run([.. command.Split(' '), "--as-user", "alice", "--json"]);

		await Assert.That(exit).IsEqualTo(0);
		await Assert.That(error).IsEmpty();
		await Assert.That(local.Calls.Single().Method).IsEqualTo(method);
		await Assert.That(local.Calls.Single().Authorization).IsNull();
		await Assert.That(local.DevUsers.Single()).IsEqualTo("alice");
	}

	[Test]
	public async Task As_user_is_refused_on_remote_entra_logins_before_any_call()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var (exit, output, error) = session.Run("tenant", "list", "--as-user", "alice");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).Contains("--as-user").And.Contains("remote");
		await Assert.That(cloud.Calls).IsEmpty();
	}

	[Test]
	[Arguments("cloud tenant list")]
	[Arguments("cloud member list")]
	[Arguments("cloud user list")]
	public async Task Removed_cloud_prefixed_aliases_fail_as_unknown_commands(string command)
	{
		RequireFakeTools();
		using var session = new Session(localUrl: null);

		var (exit, output, error) = session.Run(command.Split(' '));

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).Contains("unexpected argument");
	}

	[Test]
	public async Task A_tenant_command_without_a_running_local_host_says_how_to_start_it()
	{
		RequireFakeTools();
		using var session = new Session(localUrl: null);

		var (exit, _, error) = session.Run("tenant", "list");

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(error).Contains("alog start");
	}

	[Test]
	public async Task Project_add_and_bind_validate_non_personal_tenant_against_target_login_host_and_skip_lookup_for_personal()
	{
		RequireFakeTools();
		using var cloudA = HostedWithTenant("alpha");
		using var cloudB = HostedWithTenant("beta");
		using var session = new Session(localUrl: null);
		await session.SaveRemoteLoginAsync(cloudB.Url, name: "other");
		await session.SaveRemoteLoginAsync(cloudA.Url, name: "work"); // active login is "work" (cloudA)

		var wrongHostTenant = session.Run("project", "add", "alias-bad", "--login", "other", "--tenant", "alpha");
		await Assert.That(wrongHostTenant.Exit).IsEqualTo(1);
		await Assert.That(wrongHostTenant.Err).Contains("Tenant 'alpha' is not registered on login 'other'");

		var addOnOther = session.Run("project", "add", "alias-b", "--login", "other", "--tenant", "beta", "--project-name", "real-b", "--json");
		await Assert.That(addOnOther.Exit).IsEqualTo(0);
		var added = JsonElement.Parse(addOnOther.Out).GetProperty("project");
		await Assert.That(added.GetProperty("alias").GetString()).IsEqualTo("alias-b");
		await Assert.That(added.GetProperty("project").GetString()).IsEqualTo("real-b");
		await Assert.That(added.GetProperty("login").GetString()).IsEqualTo("other");
		await Assert.That(added.GetProperty("tenant").GetString()).IsEqualTo("beta");
		await Assert.That(added.GetProperty("folders").GetArrayLength()).IsEqualTo(0);
		await Assert.That(cloudB.Calls.Any(call => call.Method == HostedTenantRpc.ListAccessibleMethod)).IsTrue();
		await Assert.That(cloudB.Calls.Any(call => call.Method == WorkspaceRpc.CreateProjectMethod && call.Tenant == "beta")).IsTrue();
		await Assert.That(cloudA.Calls).IsEmpty();

		var listCallsBeforePersonal = cloudB.Calls.Count(call => call.Method == HostedTenantRpc.ListAccessibleMethod);
		var bindPersonal = session.Run("project", "bind", "alias-b", "--tenant", "personal", "--json");
		await Assert.That(bindPersonal.Exit).IsEqualTo(0);
		await Assert.That(JsonElement.Parse(bindPersonal.Out).GetProperty("project").GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(cloudB.Calls.Count(call => call.Method == HostedTenantRpc.ListAccessibleMethod)).IsEqualTo(listCallsBeforePersonal);

		var bindToWork = session.Run("project", "bind", "alias-b", "--login", "work", "--tenant", "alpha", "--json");
		await Assert.That(bindToWork.Exit).IsEqualTo(0);
		var rebound = JsonElement.Parse(bindToWork.Out).GetProperty("project");
		await Assert.That(rebound.GetProperty("login").GetString()).IsEqualTo("work");
		await Assert.That(rebound.GetProperty("tenant").GetString()).IsEqualTo("alpha");
		await Assert.That(rebound.GetProperty("project").GetString()).IsEqualTo("real-b");
		await Assert.That(cloudA.Calls.Any(call => call.Method == HostedTenantRpc.ListAccessibleMethod)).IsTrue();
	}

	[Test]
	public async Task Global_login_overrides_entry_login_for_one_command_while_non_project_commands_default_to_active_login()
	{
		RequireFakeTools();
		using var cloudA = HostedWithTenant("alpha");
		using var cloudB = HostedWithTenant("beta");
		using var session = new Session(localUrl: null);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home).EnsureExists();
		new ProjectMap(folder).Add("test-project", session.Home, tenant: "alpha", tenantChecked: true, project: "real-project", login: "work");
		await session.SaveRemoteLoginAsync(cloudB.Url, name: "other");
		await session.SaveRemoteLoginAsync(cloudA.Url, name: "work"); // active login is "work" (cloudA)

		var current = session.Run("current-tenant");
		await Assert.That(current.Exit).IsEqualTo(0);
		await Assert.That(current.Out).Contains("Alias: test-project").And.Contains("Project: real-project").And.Contains("Login: work").And.Contains("Tenant: alpha").And.Contains(session.Home);
		await Assert.That(cloudA.Calls.Count(call => call.Method == WorkspaceRpc.InitializeMethod)).IsEqualTo(1);
		await Assert.That(cloudB.Calls).IsEmpty();

		var overridden = session.Run("current-tenant", "--login", "other", "--tenant", "personal", "--json");
		await Assert.That(overridden.Exit).IsEqualTo(0);
		var json = JsonElement.Parse(overridden.Out);
		await Assert.That(json.GetProperty("login").GetString()).IsEqualTo("other");
		await Assert.That(json.GetProperty("tenant").GetString()).IsEqualTo("personal");
		await Assert.That(json.GetProperty("alias").GetString()).IsEqualTo("test-project");
		await Assert.That(json.GetProperty("project").GetString()).IsEqualTo("real-project");
		await Assert.That(cloudB.Calls.Count(call => call.Method == WorkspaceRpc.InitializeMethod)).IsEqualTo(1);

		var defaultNonProject = session.Run("tenant", "list", "--json");
		var overrideNonProject = session.Run("tenant", "list", "--login", "other", "--json");
		await Assert.That(defaultNonProject.Exit).IsEqualTo(0);
		await Assert.That(overrideNonProject.Exit).IsEqualTo(0);
		await Assert.That(cloudA.Calls.Count(call => call.Method == HostedTenantRpc.ListAccessibleMethod)).IsEqualTo(1);
		await Assert.That(cloudB.Calls.Count(call => call.Method == HostedTenantRpc.ListAccessibleMethod)).IsEqualTo(1);
	}

	[Test]
	[Arguments("current-tenant")]
	[Arguments("member list")]
	[Arguments("user list")]
	[Arguments("project add alias-x")]
	[Arguments("project bind test-project")]
	public async Task Legacy_default_tenant_flag_is_rejected_pointing_to_personal(string command)
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var (exit, output, error) = session.Run([.. command.Split(' '), "--tenant", "default"]);

		await Assert.That(exit).IsEqualTo(1);
		await Assert.That(output).IsEmpty();
		await Assert.That(error).Contains("--tenant personal");
		await Assert.That(cloud.Calls).IsEmpty();
	}

	[Test]
	public async Task User_requests_lists_pending_and_denied_requests_in_human_and_json_formats()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var human = session.Run("user", "requests");
		var json = session.Run("user", "requests", "--status", "pending", "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Err).IsEmpty();
		await Assert.That(human.Out).Contains($"pending  {PendingUserId}  Bob  <bob@example.com>  \"Need access for team project\"");
		await Assert.That(human.Out).Contains($"denied  {DeniedUserId}  Carol  <carol@example.com>");

		await Assert.That(json.Exit).IsEqualTo(0);
		await Assert.That(json.Err).IsEmpty();
		var root = JsonElement.Parse(json.Out);
		await Assert.That(root.GetProperty("command").GetString()).IsEqualTo("user-requests");
		await Assert.That(root.GetProperty("requests").GetArrayLength()).IsEqualTo(2);
		await Assert.That(root.GetProperty("requests")[0].GetProperty("userId").GetString()).IsEqualTo(PendingUserId);
		await Assert.That(root.GetProperty("requests")[0].GetProperty("approvalStatus").GetString()).IsEqualTo("pending");
		await Assert.That(cloud.Calls.Select(call => call.Method)).IsEquivalentTo([HostedTenantRpc.ListAccessRequestsMethod, HostedTenantRpc.ListAccessRequestsMethod]);
		await Assert.That(cloud.Calls.All(call => call.Tenant is null)).IsTrue();
		await Assert.That(cloud.Parameters).IsEquivalentTo(["{}", """{"status":"pending"}"""]);
	}

	[Test]
	public async Task User_approve_approves_user_with_and_without_shared_tenant_assignment()
	{
		RequireFakeTools();
		var withShared = false;
		using var cloud = new FakeRpcService((method, _) => method switch
		{
			HostedTenantRpc.ApproveUserMethod => new ApproveUserResult(
				ApprovedBob,
				PersonalBob,
				withShared ? new AccessibleTenant("id-team", "team", "Team", "shared", "writer") : null),
			_ => throw new NotSupportedException($"Method not found: {method}"),
		});
		using var session = await SignedInAsync(cloud);

		var personalOnly = session.Run("user", "approve", PendingUserId);
		withShared = true;
		var sharedHuman = session.Run("user", "approve", PendingUserId, "--tenant", "team", "--role", "writer");
		var sharedJson = session.Run("user", "approve", PendingUserId, "--tenant", "team", "--role", "writer", "--json");

		await Assert.That(personalOnly.Exit).IsEqualTo(0);
		await Assert.That(personalOnly.Err).IsEmpty();
		await Assert.That(personalOnly.Out).Contains(PendingUserId).And.Contains("personal-bob");

		await Assert.That(sharedHuman.Exit).IsEqualTo(0);
		await Assert.That(sharedHuman.Err).IsEmpty();
		await Assert.That(sharedHuman.Out).Contains("personal-bob").And.Contains("team").And.Contains("writer");

		await Assert.That(sharedJson.Exit).IsEqualTo(0);
		await Assert.That(sharedJson.Err).IsEmpty();
		var root = JsonElement.Parse(sharedJson.Out);
		await Assert.That(root.GetProperty("command").GetString()).IsEqualTo("user-approve");
		await Assert.That(root.GetProperty("user").GetProperty("approvalStatus").GetString()).IsEqualTo("approved");
		await Assert.That(root.GetProperty("personalTenant").GetProperty("slug").GetString()).IsEqualTo("personal-bob");
		await Assert.That(root.GetProperty("sharedTenant").GetProperty("slug").GetString()).IsEqualTo("team");
		await Assert.That(root.GetProperty("sharedTenant").GetProperty("role").GetString()).IsEqualTo("writer");

		await Assert.That(cloud.Calls.All(call => call.Method == HostedTenantRpc.ApproveUserMethod && call.Tenant is null)).IsTrue();
		await Assert.That(cloud.Parameters).IsEquivalentTo([
			$$$"""{"userId":"{{{PendingUserId}}}"}""",
			$$$"""{"userId":"{{{PendingUserId}}}","tenant":"team","role":"writer"}""",
			$$$"""{"userId":"{{{PendingUserId}}}","tenant":"team","role":"writer"}""",
		]);
	}

	[Test]
	public async Task User_deny_denies_a_pending_request_in_human_and_json_formats()
	{
		RequireFakeTools();
		using var cloud = Hosted();
		using var session = await SignedInAsync(cloud);

		var human = session.Run("user", "deny", PendingUserId);
		var json = session.Run("user", "deny", PendingUserId, "--json");

		await Assert.That(human.Exit).IsEqualTo(0);
		await Assert.That(human.Err).IsEmpty();
		await Assert.That(human.Out).Contains("Denied").And.Contains(PendingUserId).And.Contains("Bob");

		await Assert.That(json.Exit).IsEqualTo(0);
		await Assert.That(json.Err).IsEmpty();
		var root = JsonElement.Parse(json.Out);
		await Assert.That(root.GetProperty("command").GetString()).IsEqualTo("user-deny");
		await Assert.That(root.GetProperty("user").GetProperty("userId").GetString()).IsEqualTo(PendingUserId);
		await Assert.That(root.GetProperty("user").GetProperty("approvalStatus").GetString()).IsEqualTo("denied");
		await Assert.That(cloud.Calls.All(call => call.Method == HostedTenantRpc.DenyUserMethod && call.Tenant is null)).IsTrue();
		await Assert.That(cloud.Parameters).IsEquivalentTo([
			$$$"""{"userId":"{{{PendingUserId}}}"}""",
			$$$"""{"userId":"{{{PendingUserId}}}"}""",
		]);
	}

	[Test]
	[Arguments("user requests", HostedTenantRpc.ListAccessRequestsMethod)]
	[Arguments("user approve " + PendingUserId, HostedTenantRpc.ApproveUserMethod)]
	[Arguments("user deny " + PendingUserId, HostedTenantRpc.DenyUserMethod)]
	public async Task Access_request_commands_report_403_forbidden_for_non_admins(string command, string method)
	{
		RequireFakeTools();
		using var cloud = new FakeRpcService((_, _) => throw new FakeHttpStatusException(403, "This operation requires the instance admin role."));
		using var session = await SignedInAsync(cloud);

		var human = session.Run(command.Split(' '));
		var json = session.Run([.. command.Split(' '), "--json"]);

		await Assert.That(human.Exit).IsEqualTo(1);
		await Assert.That(human.Out).IsEmpty();
		await Assert.That(human.Err).Contains("HTTP 403").And.Contains("instance admin role");

		await Assert.That(json.Exit).IsEqualTo(1);
		await Assert.That(json.Out).IsEmpty();
		var errorMessage = JsonElement.Parse(json.Err).GetProperty("error").GetString();
		await Assert.That(errorMessage).Contains("HTTP 403").And.Contains("instance admin role");
		await Assert.That(cloud.Calls.All(call => call.Method == method && call.Tenant is null)).IsTrue();
	}

	private static FakeRpcService HostedWithTenant(string slug) => new((method, _) => method switch
	{
		HostedTenantRpc.ListAccessibleMethod => new AccessibleTenantsResult(
			[new($"id-personal-{slug}", $"personal-{slug}", "Ada", "personal", "admin"), new($"id-{slug}", slug, slug, "shared", "writer")],
			$"id-personal-{slug}", $"id-personal-{slug}", UserId, false),
		WorkspaceRpc.CreateProjectMethod => new InitializedWorkspace($"id-{slug}", Entity, Entity, true, Entity, Entity),
		WorkspaceRpc.InitializeMethod => new InitializedWorkspace($"id-{slug}", Entity, Entity, false, Entity, Entity),
		_ => throw new NotSupportedException($"Method not found: {method}"),
	});
}
