using System.Text.Json.Serialization;
using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Cloud;

internal sealed record UserRequestsOutput(string Command, IReadOnlyList<AccessRequestRecord> Requests);

internal sealed record UserApproveOutput(
	string Command,
	AccessRequestRecord User,
	HostedTenantRecord PersonalTenant,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AccessibleTenant? SharedTenant = null);

internal sealed record UserDenyOutput(string Command, AccessRequestRecord User);

/// <summary>The help text of the Instance admin access-request commands.</summary>
internal static class AccessRequestSpecs
{
	private const string InstanceAdminNote = "Needs the instance admin role.";

	private static readonly PositionalSpec UserId = new("user-id", "The user ID from 'alog user requests'.", Required: true);

	public static CommandSpec Requests { get; } = new(
		"user requests",
		"List pending and denied access requests.",
		["alog user requests [--status <status>]"],
		Options:
		[
			new OptionSpec("--status <status>", "Filter access requests by status.", AllowedValues: ["pending", "denied"]),
		],
		Examples: ["alog user requests", "alog user requests --status pending", "alog user requests --json"],
		Notes: ["Works on both local and remote logins.", InstanceAdminNote],
		Output: new OutputSpec(
			Human: ["One line for each access request with status, user ID, name, email, and optional request note"],
			Json: ["command", "requests"]));

	public static CommandSpec Approve { get; } = new(
		"user approve",
		"Approve a pending or denied access request, creating the user's personal tenant and optional shared-tenant role.",
		["alog user approve <user-id> [--tenant <slug> --role <role>]"],
		Positionals: [UserId],
		Options:
		[
			new OptionSpec("--tenant <slug>", "Optional shared tenant slug or ID to grant membership in."),
			new OptionSpec("--role <role>", "The role in the shared tenant when --tenant is provided.", AllowedValues: ["reader", "writer", "admin"]),
		],
		Examples:
		[
			"alog user approve 01900000-0000-7000-8000-000000000002",
			"alog user approve 01900000-0000-7000-8000-000000000002 --tenant team --role writer",
		],
		Notes:
		[
			"Works on both local and remote logins.",
			InstanceAdminNote,
			"Provide both --tenant and --role to grant shared-tenant access, or neither.",
		],
		Output: new OutputSpec(
			Human: ["The approved user, created personal tenant, and optional shared-tenant grant"],
			Json: ["command", "user", "personalTenant", "sharedTenant"]));

	public static CommandSpec Deny { get; } = new(
		"user deny",
		"Deny a pending access request without creating a personal tenant.",
		["alog user deny <user-id>"],
		Positionals: [UserId],
		Examples: ["alog user deny 01900000-0000-7000-8000-000000000002"],
		Notes: ["Works on both local and remote logins.", InstanceAdminNote, "A denied user can still be approved later with 'alog user approve'."],
		Output: new OutputSpec(
			Human: ["The denied user"],
			Json: ["command", "user"]));
}

internal sealed class UserRequestsCommand : HostedCommand
{
	public override CommandSpec Spec => AccessRequestSpecs.Requests;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var status = Option(invocation, "--status");
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var requests = await store.ListAccessRequestsAsync(status, cancellationToken);
		var text = requests.Count == 0
			? "No access requests."
			: string.Join('\n', requests.Select(Describe));
		Print(invocation, new UserRequestsOutput("user-requests", requests), text);
		return 0;
	}

	internal static string Name(AccessRequestRecord user) => user.DisplayName ?? user.Email ?? user.Upn ?? user.Subject;

	internal static string Describe(AccessRequestRecord request)
	{
		var email = request.Email is { } address ? $"  <{address}>" : string.Empty;
		var note = string.IsNullOrWhiteSpace(request.RequestNote) ? string.Empty : $"  \"{request.RequestNote}\"";
		return $"{request.ApprovalStatus}  {request.UserId}  {Name(request)}{email}{note}";
	}
}

internal sealed class UserApproveCommand : HostedCommand
{
	public override CommandSpec Spec => AccessRequestSpecs.Approve;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var userId = RequirePositional(invocation, Spec.Usage[0]);
		var tenant = TenantOption(invocation);
		if (tenant is not null)
		{
			WorkspaceStore.RequireTenantName(tenant);
		}

		var role = Option(invocation, "--role");
		if ((tenant is null) != (role is null))
		{
			throw new CommandInputException($"Provide both --tenant <slug> and --role <role>, or neither. Usage: {Spec.Usage[0]}");
		}

		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var result = await store.ApproveUserAsync(new ApproveUserRequest(userId, tenant, role), cancellationToken);
		var text = $"Approved {UserRequestsCommand.Name(result.User)} ({result.User.UserId}). Personal tenant: {result.PersonalTenant.Slug} ({result.PersonalTenant.Id}).";
		if (result.SharedTenant is { } shared)
		{
			text = $"{text} Shared tenant: {shared.Slug} ({shared.Role}).";
		}

		PrintInline(invocation, new UserApproveOutput("user-approve", result.User, result.PersonalTenant, result.SharedTenant), text);
		return 0;
	}
}

internal sealed class UserDenyCommand : HostedCommand
{
	public override CommandSpec Spec => AccessRequestSpecs.Deny;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var userId = RequirePositional(invocation, Spec.Usage[0]);
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var user = await store.DenyUserAsync(userId, cancellationToken);
		PrintInline(
			invocation,
			new UserDenyOutput("user-deny", user),
			$"Denied access request for {UserRequestsCommand.Name(user)} ({user.UserId}).");
		return 0;
	}
}
