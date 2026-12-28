using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Cloud;

internal sealed record TenantListOutput(
	string Command,
	IReadOnlyList<AccessibleTenant> Tenants,
	string PersonalTenantId,
	string UserId,
	bool IsInstanceAdmin);

internal sealed record InstanceTenantListOutput(string Command, IReadOnlyList<HostedTenantRecord> Tenants);

internal sealed record TenantOutput(string Command, HostedTenantRecord Tenant);

/// <summary>The help text of the unified tenant commands: tenant list, create, register, archive and reenable.</summary>
internal static class TenantManagementSpecs
{
	private const string LoginNote = "Works on both local and remote logins.";
	private const string InstanceAdminNote = "Needs the instance admin role.";

	private static readonly OptionSpec DisplayName = new("--name <display name>", "The display name. Defaults to the slug.");

	private static readonly OptionSpec[] FirstAdmin =
	[
		new("--admin-email <email-or-upn>", "Make this user the first admin instead of you. Use at most one --admin option."),
		new("--admin-object-id <guid>", "Make the user with this object ID the first admin."),
		new("--admin-user-id <id>", "Make this known user the first admin."),
	];

	private static readonly PositionalSpec Slug = new("slug", "The unique slug of the new tenant (lowercase letters, digits and hyphens).", Required: true);

	private static readonly PositionalSpec Tenant = new("tenant", "The tenant slug or ID.", Required: true);

	public static CommandSpec List { get; } = new(
		"tenant list",
		"List your tenants, or every tenant of the instance with --all.",
		["alog tenant list [--all] [--status <status>]"],
		Options:
		[
			new OptionSpec("--all", "List every tenant of the instance. Needs the instance admin role."),
			new OptionSpec("--status <status>", "List every tenant of the instance with this status.", AllowedValues: ["active", "archived"]),
		],
		Examples: ["alog tenant list", "alog tenant list --status archived"],
		Notes: [LoginNote, "Without options, the list has your active tenants with your role in each one."],
		Output: new OutputSpec(
			Human: ["One line for each tenant with its slug, kind, role or status, ID and display name"],
			Json: ["command", "tenants", "personalTenantId", "userId", "isInstanceAdmin"]));

	public static CommandSpec Create { get; } = new(
		"tenant create",
		"Create a shared tenant in the shared data database.",
		["alog tenant create <slug> [--name <display name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]"],
		Positionals: [Slug],
		Options: [DisplayName, .. FirstAdmin],
		Examples: ["alog tenant create team --name \"Team\"", "alog tenant create team --admin-email ada@example.com"],
		Notes: [LoginNote, InstanceAdminNote],
		Output: new OutputSpec(Human: ["The created tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Register { get; } = new(
		"tenant register",
		"Register a tenant on a dedicated database that an operator created.",
		["alog tenant register <slug> [--name <display name>] [--database <name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]"],
		Positionals: [Slug],
		Options:
		[
			DisplayName,
			new OptionSpec("--database <name>", "The dedicated database. Defaults to agent_logbook_tenant_<slug>."),
			.. FirstAdmin,
		],
		Examples: ["alog tenant register acme --name \"Acme\""],
		Notes: [LoginNote, InstanceAdminNote, "The command does not create a database. An operator creates and migrates it first."],
		Output: new OutputSpec(Human: ["The registered tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Archive { get; } = new(
		"tenant archive",
		"Archive a tenant. It blocks all access and keeps the data.",
		["alog tenant archive <tenant>"],
		Positionals: [Tenant],
		Examples: ["alog tenant archive team"],
		Notes: [LoginNote, InstanceAdminNote, "No data is deleted. Use 'alog tenant reenable' to give access again."],
		Output: new OutputSpec(Human: ["The archived tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Reenable { get; } = new(
		"tenant reenable",
		"Re-enable an archived tenant.",
		["alog tenant reenable <tenant>"],
		Positionals: [Tenant],
		Examples: ["alog tenant reenable team"],
		Notes: [LoginNote, InstanceAdminNote],
		Output: new OutputSpec(Human: ["The re-enabled tenant"], Json: ["command", "tenant"]));
}

internal sealed class TenantListCommand : HostedCommand
{
	public override CommandSpec Spec => TenantManagementSpecs.List;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var status = Option(invocation, "--status");
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		if (status is not null || invocation.Parse.GetValue<bool>("--all"))
		{
			var all = await store.ListInstanceTenantsAsync(status, cancellationToken);
			Print(
				invocation,
				new InstanceTenantListOutput("tenant-list", all),
				all.Count == 0 ? "No tenants." : string.Join('\n', all.Select(Describe)));
			return 0;
		}

		var own = await store.ListAccessibleTenantsAsync(cancellationToken);
		var lines = own.Tenants.Select(tenant =>
			$"{tenant.Slug}  {tenant.Kind}  {tenant.Role}  {tenant.Id}  {tenant.DisplayName}{(tenant.Id == own.PersonalTenantId ? "  (your personal tenant)" : string.Empty)}");
		Print(
			invocation,
			new TenantListOutput("tenant-list", own.Tenants, own.PersonalTenantId, own.UserId, own.IsInstanceAdmin),
			string.Join('\n', lines));
		return 0;
	}

	internal static string Describe(HostedTenantRecord tenant) =>
		$"{tenant.Slug}  {tenant.Kind}  {tenant.Status}  {tenant.Id}  {tenant.DisplayName}{(tenant.DedicatedDatabase is { } database ? $"  (database {database})" : string.Empty)}";
}

/// <summary>The two commands that make a new tenant: create in the shared database, register on a dedicated one.</summary>
internal abstract class NewTenantCommand : HostedCommand
{
	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var slug = RequirePositional(invocation, Spec.Usage[0]);
		// The reserved name always chooses the personal tenant, so no command could select a tenant with this slug.
		if (slug == RpcWire.DefaultTenantName)
		{
			throw new CommandInputException($"The name '{RpcWire.DefaultTenantName}' is reserved: --tenant {RpcWire.DefaultTenantName} selects your personal tenant.");
		}

		var admins = new[]
		{
			(Option: "--admin-email", Selector: Option(invocation, "--admin-email") is { } email ? new TenantMemberSelector(EmailOrUpn: email) : null),
			(Option: "--admin-object-id", Selector: Option(invocation, "--admin-object-id") is { } objectId ? new TenantMemberSelector(ObjectId: objectId) : null),
			(Option: "--admin-user-id", Selector: Option(invocation, "--admin-user-id") is { } userId ? new TenantMemberSelector(UserId: userId) : null),
		}.Where(admin => admin.Selector is not null).ToList();
		if (admins.Count > 1)
		{
			throw new CommandInputException($"Use at most one of {string.Join(" and ", admins.Select(admin => admin.Option))}.");
		}

		var tenant = await SendAsync(invocation, slug, Option(invocation, "--name") ?? slug, admins.FirstOrDefault().Selector, cancellationToken);
		PrintInline(
			invocation,
			new TenantOutput(Spec.Name.Replace(' ', '-'), tenant),
			TenantListCommand.Describe(tenant));
		return 0;
	}

	protected abstract Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken);
}

internal sealed class TenantCreateCommand : NewTenantCommand
{
	public override CommandSpec Spec => TenantManagementSpecs.Create;

	protected override async Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken)
	{
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		return await store.CreateSharedTenantAsync(new CreateSharedTenantRequest(slug, displayName, firstAdmin), cancellationToken);
	}
}

internal sealed class TenantRegisterCommand : NewTenantCommand
{
	public override CommandSpec Spec => TenantManagementSpecs.Register;

	protected override async Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken)
	{
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		return await store.RegisterDedicatedTenantAsync(
			new RegisterDedicatedTenantRequest(slug, displayName, Option(invocation, "--database"), firstAdmin), cancellationToken);
	}
}

internal sealed class TenantArchiveCommand : HostedCommand
{
	public override CommandSpec Spec => TenantManagementSpecs.Archive;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, Spec.Usage[0]);
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var tenant = await store.ArchiveHostedTenantAsync(name, cancellationToken);
		PrintInline(invocation, new TenantOutput("tenant-archive", tenant), $"Archived tenant {tenant.Slug}. Its data is kept.");
		return 0;
	}
}

internal sealed class TenantReenableCommand : HostedCommand
{
	public override CommandSpec Spec => TenantManagementSpecs.Reenable;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, Spec.Usage[0]);
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var tenant = await store.ReenableHostedTenantAsync(name, cancellationToken);
		PrintInline(invocation, new TenantOutput("tenant-reenable", tenant), $"Re-enabled tenant {tenant.Slug}.");
		return 0;
	}
}
