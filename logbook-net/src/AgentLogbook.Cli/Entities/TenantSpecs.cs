using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the tenant commands: tenant add, tenant list, tenant remove, and current-tenant.</summary>
internal static class TenantSpecs
{
	public static CommandSpec TenantAdd { get; } = new(
		"tenant add",
		"Create and register a new local tenant with its own PostgreSQL database.",
		["alog tenant add <name>"],
		Positionals: [new PositionalSpec("name", "Tenant name (lowercase letters, digits, and hyphens, at most 32 characters; 'default' is reserved).", Required: true)],
		Examples: ["alog tenant add work", "alog tenant add team-2 --json"],
		Notes:
		[
			"Requires a running Local API host (start it with 'alog start') and a PostgreSQL role with the CREATEDB right.",
			"Creates database agent_logbook_<name>, applies the schema, copies themes and instruction overrides from 'default', and registers the tenant in local-api.settings.json.",
		],
		Output: new OutputSpec(
			Human: ["The added tenant name, database, and state"],
			Json: ["command", "tenant"]));

	public static CommandSpec TenantList { get; } = new(
		"tenant list",
		"List all registered local tenants, their databases, and their state.",
		["alog tenant list"],
		Examples: ["alog tenant list", "alog tenant list --json"],
		Notes:
		[
			"Requires a running Local API host (start it with 'alog start').",
			"State is open, unopened, or failed (with the failure reason).",
		],
		Output: new OutputSpec(
			Human: ["One line for each registered tenant with its name, database, and state"],
			Json: ["command", "tenants"]));

	public static CommandSpec TenantRemove { get; } = new(
		"tenant remove",
		"Unregister a local tenant, or also drop its PostgreSQL database with --drop --yes.",
		["alog tenant remove <name> [--drop --yes]"],
		Positionals: [new PositionalSpec("name", "Registered local tenant name to remove. 'default' cannot be removed.", Required: true)],
		Options:
		[
			new OptionSpec("--drop", "Also drop the tenant's PostgreSQL database. Requires --yes to confirm."),
			new OptionSpec("--yes", "Confirm dropping the tenant's PostgreSQL database when used with --drop."),
		],
		Examples: ["alog tenant remove work", "alog tenant remove work --drop --yes", "alog tenant remove work --json"],
		Notes:
		[
			"Requires a running Local API host (start it with 'alog start').",
			"Without --drop, removes the tenant from local-api.settings.json and the live host while keeping its PostgreSQL database.",
			"With --drop --yes, also drops the PostgreSQL database. This is irreversible.",
			"The 'default' tenant can never be removed.",
		],
		Output: new OutputSpec(
			Human: ["Confirmation that the tenant was unregistered, and whether its database was kept or dropped"],
			Json: ["command", "name", "database", "dropped"]));

	public static CommandSpec TenantCopy { get; } = new(
		"tenant copy",
		"Copy a project, or a whole tenant, from one local tenant to another.",
		[
			"alog tenant copy <project> --from <tenant> --to <tenant> [--dry-run] [--include-instructions] [--bind]",
			"alog tenant copy --all --from <tenant> --to <tenant> [--dry-run] [--include-instructions] [--bind]",
		],
		Positionals:
		[
			new PositionalSpec("project", "The project name, reference, or ID to copy. Omit when using --all.", Required: false),
		],
		Options:
		[
			new OptionSpec("--from <tenant>", "The source registered local tenant."),
			new OptionSpec("--to <tenant>", "The target registered local tenant."),
			new OptionSpec("--all", "Copy the whole source tenant instead of one project."),
			new OptionSpec("--dry-run", "Report counts and conflicts without changing the target tenant or project bindings."),
			new OptionSpec("--include-instructions", "Also copy personal instruction overrides, personal fragments, and history."),
			new OptionSpec("--bind", "Move the project binding in the project map to the target tenant after a verified copy."),
		],
		Examples:
		[
			"alog tenant copy agent-issues --from default --to work --dry-run",
			"alog tenant copy agent-issues --from default --to work --bind",
			"alog tenant copy --all --from default --to staging --include-instructions",
		],
		Notes:
		[
			"Never modifies or deletes records in the source tenant.",
			"Refuses when the target project already exists in the target tenant.",
			"Carries entities, relations, context, and revision history. Personal instructions are copied only with --include-instructions.",
			"Compares source and target record counts after a real copy and exits with 1 if any count differs.",
		],
		Output: new OutputSpec(
			Human: ["Summary of copied counts, conflict report on dry run, count verification verdict, and rebound projects"],
			Json: ["command", "dryRun", "sourceTenant", "targetTenant", "scope", "project", "includeInstructions", "bind", "boundProjects", "source", "target", "mismatched", "conflicts"]));

	public static CommandSpec CurrentTenant { get; } = new(
		"current-tenant",
		"Show which tenant the CLI would use from the current workspace.",
		["alog current-tenant [--tenant <name>]"],
		Options: [new OptionSpec("--tenant <name>", "Target this tenant instead of the tenant of the project binding or the default tenant: a registered local tenant, or with a remote saved login a hosted tenant slug or ID.")],
		Examples: ["alog current-tenant", "alog current-tenant --json"],
		Notes:
		[
			"With the local login, the default tenant is the local tenant 'default'. With a remote saved login, it is your personal tenant.",
			"Workspace root discovery walks upward from the current directory and prefers pnpm-workspace.yaml, then .git, then package.json.",
		],
		Output: new OutputSpec(
			Human: ["Current tenant, workspace root, and database path"],
			Json: ["command", "tenantId", "workspaceRoot", "dbPath"]));
}
