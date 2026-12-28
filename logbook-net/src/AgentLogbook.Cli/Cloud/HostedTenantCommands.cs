using AgentLogbook.Cli.Commands;
using AgentLogbook.Cli.Entities;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Cli.Cloud;

internal sealed record CloudTenantListOutput(
	string Command,
	IReadOnlyList<AccessibleTenant> Tenants,
	string PersonalTenantId,
	string UserId,
	bool IsInstanceAdmin);

internal sealed record CloudInstanceTenantListOutput(string Command, IReadOnlyList<HostedTenantRecord> Tenants);

internal sealed record CloudTenantOutput(string Command, HostedTenantRecord Tenant);

/// <summary>The help text of the hosted tenant commands: cloud tenant list, create, register, archive and reenable.</summary>
internal static class CloudTenantSpecs
{
	private const string LoginNote = "Needs an active remote saved login to a hosted service; run auth login or auth switch first.";
	private const string InstanceAdminNote = "Needs the instance admin role.";

	private static readonly OptionSpec DisplayName = new("--name <display name>", "The display name. Defaults to the slug.");

	private static readonly OptionSpec[] FirstAdmin =
	[
		new("--admin-email <email-or-upn>", "Make this user the first admin instead of you. Use at most one --admin option."),
		new("--admin-object-id <guid>", "Make the user with this Entra object ID the first admin."),
		new("--admin-user-id <id>", "Make this known user the first admin."),
	];

	private static readonly PositionalSpec Slug = new("slug", "The unique slug of the new tenant (lowercase letters, digits and hyphens).", Required: true);

	private static readonly PositionalSpec Tenant = new("tenant", "The tenant slug or ID.", Required: true);

	public static CommandSpec List { get; } = new(
		"cloud tenant list",
		"List your hosted tenants, or every tenant of the instance with --all.",
		["alog cloud tenant list [--all] [--status <status>]"],
		Options:
		[
			new OptionSpec("--all", "List every tenant of the instance. Needs the instance admin role."),
			new OptionSpec("--status <status>", "List every tenant of the instance with this status.", AllowedValues: ["active", "archived"]),
		],
		Examples: ["alog cloud tenant list", "alog cloud tenant list --status archived"],
		Notes: [LoginNote, "Without options, the list has your active tenants with your role in each one."],
		Output: new OutputSpec(
			Human: ["One line for each tenant with its slug, kind, role or status, ID and display name"],
			Json: ["command", "tenants", "personalTenantId", "userId", "isInstanceAdmin"]));

	public static CommandSpec Create { get; } = new(
		"cloud tenant create",
		"Create a shared hosted tenant in the shared data database.",
		["alog cloud tenant create <slug> [--name <display name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]"],
		Positionals: [Slug],
		Options: [DisplayName, .. FirstAdmin],
		Examples: ["alog cloud tenant create team --name \"Team\"", "alog cloud tenant create team --admin-email ada@example.com"],
		Notes: [LoginNote, InstanceAdminNote],
		Output: new OutputSpec(Human: ["The created tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Register { get; } = new(
		"cloud tenant register",
		"Register a hosted tenant on a dedicated database that an operator created.",
		["alog cloud tenant register <slug> [--name <display name>] [--database <name>] [--admin-email <email-or-upn> | --admin-object-id <guid> | --admin-user-id <id>]"],
		Positionals: [Slug],
		Options:
		[
			DisplayName,
			new OptionSpec("--database <name>", "The dedicated database. Defaults to agent_logbook_tenant_<slug>."),
			.. FirstAdmin,
		],
		Examples: ["alog cloud tenant register acme --name \"Acme\""],
		Notes: [LoginNote, InstanceAdminNote, "The command does not create a database. An operator creates and migrates it first."],
		Output: new OutputSpec(Human: ["The registered tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Archive { get; } = new(
		"cloud tenant archive",
		"Archive a hosted tenant. It blocks all access and keeps the data.",
		["alog cloud tenant archive <tenant>"],
		Positionals: [Tenant],
		Examples: ["alog cloud tenant archive team"],
		Notes: [LoginNote, InstanceAdminNote, "No data is deleted. Use 'alog cloud tenant reenable' to give access again."],
		Output: new OutputSpec(Human: ["The archived tenant"], Json: ["command", "tenant"]));

	public static CommandSpec Reenable { get; } = new(
		"cloud tenant reenable",
		"Re-enable an archived hosted tenant.",
		["alog cloud tenant reenable <tenant>"],
		Positionals: [Tenant],
		Examples: ["alog cloud tenant reenable team"],
		Notes: [LoginNote, InstanceAdminNote],
		Output: new OutputSpec(Human: ["The re-enabled tenant"], Json: ["command", "tenant"]));
}

internal sealed class CloudTenantListCommand : HostedCommand
{
	public override CommandSpec Spec => CloudTenantSpecs.List;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var status = Option(invocation, "--status");
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		if (status is not null || invocation.Parse.GetValue<bool>("--all"))
		{
			var all = await store.ListInstanceTenantsAsync(status, cancellationToken);
			Print(
				invocation,
				new CloudInstanceTenantListOutput("cloud-tenant-list", all),
				all.Count == 0 ? "No tenants." : string.Join('\n', all.Select(Describe)));
			return 0;
		}

		var own = await store.ListAccessibleTenantsAsync(cancellationToken);
		var lines = own.Tenants.Select(tenant =>
			$"{tenant.Slug}  {tenant.Kind}  {tenant.Role}  {tenant.Id}  {tenant.DisplayName}{(tenant.Id == own.PersonalTenantId ? "  (your personal tenant)" : string.Empty)}");
		Print(
			invocation,
			new CloudTenantListOutput("cloud-tenant-list", own.Tenants, own.PersonalTenantId, own.UserId, own.IsInstanceAdmin),
			string.Join('\n', lines));
		return 0;
	}

	internal static string Describe(HostedTenantRecord tenant) =>
		$"{tenant.Slug}  {tenant.Kind}  {tenant.Status}  {tenant.Id}  {tenant.DisplayName}{(tenant.DedicatedDatabase is { } database ? $"  (database {database})" : string.Empty)}";
}

/// <summary>The two commands that make a new tenant: create in the shared database, register on a dedicated one.</summary>
internal abstract class CloudNewTenantCommand : HostedCommand
{
	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var slug = RequirePositional(invocation, Spec.Usage[0]);
		// The reserved name always chooses the personal tenant, so no command could select a tenant with this slug.
		if (slug == LocalTenantRegistry.DefaultTenantName)
		{
			throw new CommandInputException($"The name '{LocalTenantRegistry.DefaultTenantName}' is reserved: --tenant {LocalTenantRegistry.DefaultTenantName} selects your personal tenant.");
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
			new CloudTenantOutput(Spec.Name.Replace(' ', '-'), tenant),
			CloudTenantListCommand.Describe(tenant));
		return 0;
	}

	protected abstract Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken);
}

internal sealed class CloudTenantCreateCommand : CloudNewTenantCommand
{
	public override CommandSpec Spec => CloudTenantSpecs.Create;

	protected override async Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken)
	{
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		return await store.CreateSharedTenantAsync(new CreateSharedTenantRequest(slug, displayName, firstAdmin), cancellationToken);
	}
}

internal sealed class CloudTenantRegisterCommand : CloudNewTenantCommand
{
	public override CommandSpec Spec => CloudTenantSpecs.Register;

	protected override async Task<HostedTenantRecord> SendAsync(
		CliInvocation invocation, string slug, string displayName, TenantMemberSelector? firstAdmin, CancellationToken cancellationToken)
	{
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		return await store.RegisterDedicatedTenantAsync(
			new RegisterDedicatedTenantRequest(slug, displayName, Option(invocation, "--database"), firstAdmin), cancellationToken);
	}
}

internal sealed class CloudTenantArchiveCommand : HostedCommand
{
	public override CommandSpec Spec => CloudTenantSpecs.Archive;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, Spec.Usage[0]);
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var tenant = await store.ArchiveHostedTenantAsync(name, cancellationToken);
		PrintInline(invocation, new CloudTenantOutput("cloud-tenant-archive", tenant), $"Archived tenant {tenant.Slug}. Its data is kept.");
		return 0;
	}
}

internal sealed class CloudTenantReenableCommand : HostedCommand
{
	public override CommandSpec Spec => CloudTenantSpecs.Reenable;

	protected override async Task<int> ExecuteAsync(CliInvocation invocation, CancellationToken cancellationToken)
	{
		var name = RequirePositional(invocation, Spec.Usage[0]);
		using var store = await OpenForInstanceAsync(invocation, cancellationToken);
		var tenant = await store.ReenableHostedTenantAsync(name, cancellationToken);
		PrintInline(invocation, new CloudTenantOutput("cloud-tenant-reenable", tenant), $"Re-enabled tenant {tenant.Slug}.");
		return 0;
	}
}
