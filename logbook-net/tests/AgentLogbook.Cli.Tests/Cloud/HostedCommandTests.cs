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

	private static readonly WorkspaceEntity Entity = new("id", "PROJ_0", "PROJ_0", "Project");

	private static FakeRpcService Hosted() => new((method, _) => method switch
	{
		HostedTenantRpc.ListAccessibleMethod => new AccessibleTenantsResult(
			[new("id-personal", "personal-ada", "Ada", "personal", "admin"), new("id-team", "team", "Team", "shared", "writer")],
			"id-personal", "id-personal", UserId, false),
		HostedTenantRpc.ListInstanceMethod => new[] { Team },
		HostedTenantRpc.CreateSharedMethod or HostedTenantRpc.RegisterDedicatedMethod or HostedTenantRpc.ArchiveMethod or HostedTenantRpc.ReenableMethod => Team,
		HostedTenantRpc.ListKnownUsersMethod => new[] { Ada },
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

	// The working folder is in a project that the project map binds to the tenant "bound".
	private static async Task<Session> SignedInAsync(FakeRpcService cloud)
	{
		var session = new Session(localUrl: null);
		var folder = ShipyardLogbookFolder.Resolve(name => name == ShipyardLogbookFolder.HomeVariable ? session.Home : null, session.Home).EnsureExists();
		new ProjectMap(folder).Add("test-project", session.Home, "bound");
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
	[Arguments("user list --tenant default", HostedTenantRpc.ListKnownUsersMethod, "")]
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
}
