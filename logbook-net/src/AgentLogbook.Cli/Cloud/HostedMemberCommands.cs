using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Cli.Storage;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Cloud;

internal sealed record MemberListOutput(
	string Command,
	AccessibleTenant Tenant,
	IReadOnlyList<TenantMemberRecord> Members,
	IReadOnlyList<TenantPreassignmentRecord> Preassignments);

internal sealed record MemberAddOutput(string Command, TenantMemberRecord? Member, TenantPreassignmentRecord? Preassignment);

internal sealed record MemberRoleOutput(string Command, string TenantId, string UserId, string Role);

internal sealed record MemberRemoveOutput(string Command, bool Removed);

internal sealed record UserListOutput(string Command, IReadOnlyList<KnownUserRecord> Users);

/// <summary>The help text of the unified member and user commands: member list, add, role and remove, and user list.</summary>
internal static class MemberManagementSpecs
{
	private static readonly string[] Notes =
	[
		"Works on both local and remote logins.",
		"Needs the admin role in the tenant (or the instance admin role on an active shared tenant for list, add, and role).",
		"The tenant is --tenant, else the project binding of the current folder, else your personal tenant.",
	];

	private static readonly string[] UserListNotes =
	[
		"Works on both local and remote logins.",
		"Needs the instance admin role or the admin role in a shared tenant.",
		"The tenant is --tenant, else the project binding of the current folder, else your personal tenant.",
	];

	private static readonly OptionSpec Tenant = new("--tenant <tenant>", "The tenant slug or ID.");

	private static readonly OptionSpec Role = new("--role <role>", "The role in the tenant.", Required: true, AllowedValues: ["reader", "writer", "admin"]);

	public static CommandSpec List { get; } = new(
		"member list",
		"List the members and pre-assignments of a tenant.",
		["alog member list [--tenant <tenant>]"],
		Options: [Tenant],
		Examples: ["alog member list --tenant team"],
		Notes: Notes,
		Output: new OutputSpec(
			Human: ["One line for each member with the role, user ID and name, then one line for each pre-assignment with its ID"],
			Json: ["command", "tenant", "members", "preassignments"]));

	public static CommandSpec Add { get; } = new(
		"member add",
		"Add a user to a tenant. A user who has not signed in yet is pre-assigned.",
		["alog member add (--email <email-or-upn> | --object-id <guid> | --user-id <id>) --role <role> [--tenant <tenant>]"],
		Options:
		[
			new OptionSpec("--email <email-or-upn>", "The email address or user principal name of the user."),
			new OptionSpec("--object-id <guid>", "The object ID of the user."),
			new OptionSpec("--user-id <id>", "The ID of a known user. See 'alog user list'."),
			Role,
			Tenant,
		],
		Examples: ["alog member add --email ada@example.com --role writer --tenant team"],
		Notes: [.. Notes, "Name the user with exactly one of --email, --object-id and --user-id."],
		Output: new OutputSpec(Human: ["The new member or pre-assignment"], Json: ["command", "member", "preassignment"]));

	public static CommandSpec SetRole { get; } = new(
		"member role",
		"Change the role of a member of a tenant.",
		["alog member role <user-id> --role <role> [--tenant <tenant>]"],
		Positionals: [new PositionalSpec("user-id", "The user ID from 'alog member list'.", Required: true)],
		Options: [Role, Tenant],
		Examples: ["alog member role 01900000-0000-7000-8000-000000000000 --role reader --tenant team"],
		Notes: Notes,
		Output: new OutputSpec(Human: ["The user and the new role"], Json: ["command", "tenantId", "userId", "role"]));

	public static CommandSpec Remove { get; } = new(
		"member remove",
		"Remove a member or a pre-assignment from a tenant.",
		[
			"alog member remove <user-id> [--tenant <tenant>]",
			"alog member remove --preassignment <id> [--tenant <tenant>]",
		],
		Positionals: [new PositionalSpec("user-id", "The user ID from 'alog member list'. Omit it with --preassignment.", Required: false)],
		Options: [new OptionSpec("--preassignment <id>", "Remove this pre-assignment instead of a member."), Tenant],
		Examples: ["alog member remove 01900000-0000-7000-8000-000000000000 --tenant team"],
		Notes: [.. Notes, "Access stops on the next request of the user. The records that the user made stay."],
		Output: new OutputSpec(Human: ["What was removed"], Json: ["command", "removed"]));

	public static CommandSpec Users { get; } = new(
		"user list",
		"List the users who have signed in to the service.",
		["alog user list [--tenant <tenant>]"],
		Options: [Tenant],
		Examples: ["alog user list --tenant team"],
		Notes: UserListNotes,
		Output: new OutputSpec(Human: ["One line for each user with the user ID, name, email and object ID"], Json: ["command", "users"]));
}

/// <summary>What the member commands share.</summary>
internal abstract class MemberCommand : HostedCommand
{
	protected string RequireRole(CliInvocation invocation) =>
		Option(invocation, "--role") ?? throw new CommandInputException($"Missing required option --role <role>. Usage: {Spec.Usage[0]}");

	protected static string TenantLabel(string? targetTenant) => targetTenant is { } tenant ? $"tenant {tenant}" : "your personal tenant";

	protected static string Name(KnownUserRecord user) => user.DisplayName ?? user.Email ?? user.Upn ?? user.ObjectId;

	protected static string Describe(TenantPreassignmentRecord preassignment) =>
		$"{preassignment.Role}  pre-assigned  {preassignment.Id}  {preassignment.EmailOrUpn ?? preassignment.ObjectId}";

	protected static string Describe(TenantMemberRecord member) =>
		$"{member.Role}  {member.User.Id}  {Name(member.User)}{(member.User.Email is { } email ? $"  <{email}>" : string.Empty)}";
}

internal sealed class MemberListCommand : MemberCommand
{
	public override CommandSpec Spec => MemberManagementSpecs.List;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var (store, targetTenant) = await OpenForMemberManagementAsync(invocation, cancellationToken);
		using var _ = store;
		var result = await store.ListTenantMembersAsync(targetTenant, cancellationToken);
		string[] lines =
		[
			$"Members of tenant {result.Tenant.Slug}:",
			.. result.Members.Select(member => $"  {Describe(member)}"),
			.. result.Preassignments.Select(preassignment => $"  {Describe(preassignment)}"),
		];
		Print(invocation, new MemberListOutput("member-list", result.Tenant, result.Members, result.Preassignments), string.Join('\n', lines));
		return 0;
	}
}

internal sealed class MemberAddCommand : MemberCommand
{
	public override CommandSpec Spec => MemberManagementSpecs.Add;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var selector = new TenantMemberSelector(Option(invocation, "--user-id"), Option(invocation, "--email"), Option(invocation, "--object-id"));
		if (new[] { selector.UserId, selector.EmailOrUpn, selector.ObjectId }.Count(value => value is not null) != 1)
		{
			throw new CommandInputException($"Name the user with exactly one of --email, --object-id and --user-id. Usage: {Spec.Usage[0]}");
		}

		var role = RequireRole(invocation);
		var (store, targetTenant) = await OpenForMemberManagementAsync(invocation, cancellationToken);
		using var _ = store;
		var result = await store.AddTenantMemberAsync(new AddTenantMemberRequest(selector, role, targetTenant), cancellationToken);
		var text = result.Member is { } member
			? $"Added to {TenantLabel(targetTenant)}: {Describe(member)}"
			: $"Added to {TenantLabel(targetTenant)}, to start at the first sign-in: {(result.Preassignment is { } waiting ? Describe(waiting) : string.Empty)}";
		PrintInline(invocation, new MemberAddOutput("member-add", result.Member, result.Preassignment), text);
		return 0;
	}
}

internal sealed class MemberRoleCommand : MemberCommand
{
	public override CommandSpec Spec => MemberManagementSpecs.SetRole;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var userId = RequirePositional(invocation, Spec.Usage[0]);
		var role = RequireRole(invocation);
		var (store, targetTenant) = await OpenForMemberManagementAsync(invocation, cancellationToken);
		using var _ = store;
		var result = await store.SetTenantMemberRoleAsync(new SetTenantMemberRoleRequest(userId, role, targetTenant), cancellationToken);
		PrintInline(
			invocation,
			new MemberRoleOutput("member-role", result.TenantId, result.UserId, result.Role),
			$"User {result.UserId} now has the role {result.Role} in {TenantLabel(targetTenant)}.");
		return 0;
	}
}

internal sealed class MemberRemoveCommand : MemberCommand
{
	public override CommandSpec Spec => MemberManagementSpecs.Remove;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var preassignmentId = Option(invocation, "--preassignment");
		var userId = invocation.Positionals.Count > 0 && invocation.Positionals[0].Length > 0 ? invocation.Positionals[0] : null;
		if ((userId is null) == (preassignmentId is null))
		{
			throw new CommandInputException($"Name a user ID or --preassignment <id>, not both. Usage: {Spec.Usage[0]}");
		}

		var (store, targetTenant) = await OpenForMemberManagementAsync(invocation, cancellationToken);
		using var _ = store;
		var result = userId is not null
			? await store.RemoveTenantMemberAsync(userId, targetTenant, cancellationToken)
			: await store.RemoveTenantPreassignmentAsync(preassignmentId!, targetTenant, cancellationToken);
		var what = userId is not null ? $"member {userId}" : $"pre-assignment {preassignmentId}";
		if (!result.Removed)
		{
			return CliStore.Fail(invocation, Spec.Name, $"There is no {what} in {TenantLabel(targetTenant)}.");
		}

		PrintInline(invocation, new MemberRemoveOutput("member-remove", true), $"Removed {what} from {TenantLabel(targetTenant)}.");
		return 0;
	}
}

internal sealed class UserListCommand : MemberCommand
{
	public override CommandSpec Spec => MemberManagementSpecs.Users;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var (store, targetTenant) = await OpenForMemberManagementAsync(invocation, cancellationToken);
		using var _ = store;
		var users = await store.ListKnownUsersAsync(targetTenant, cancellationToken);
		var lines = users.Select(user => $"{user.Id}  {Name(user)}  {user.Email ?? user.Upn}  {user.ObjectId}");
		Print(invocation, new UserListOutput("user-list", users), string.Join('\n', lines));
		return 0;
	}
}
