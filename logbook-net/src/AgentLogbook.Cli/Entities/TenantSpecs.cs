using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of tenant copy and current-tenant.</summary>
internal static class TenantSpecs
{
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
			new OptionSpec("--from <tenant>", "The source local tenant slug, ID, or 'default' for your personal tenant."),
			new OptionSpec("--to <tenant>", "The target local tenant slug, ID, or 'default' for your personal tenant."),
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
			"Loopback-only local command operating on tenants in the local control database.",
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
		"Show which login, tenant, and project coordinates the CLI would use from the current workspace.",
		["alog current-tenant [--tenant <slug|personal>]"],
		Options: [new OptionSpec("--tenant <slug|personal>", "Target this tenant instead of the tenant of the project binding: a tenant slug or ID, or 'personal' for your personal tenant.")],
		Examples: ["alog current-tenant", "alog current-tenant --json"],
		Notes:
		[
			"On both local and remote logins, unset or 'personal' selects your personal tenant.",
			"Workspace root discovery walks upward from the current directory and prefers pnpm-workspace.yaml, then .git, then package.json.",
		],
		Output: new OutputSpec(
			Human: ["Current tenant, alias, target project identity (when different), login, tenant, folders, workspace root, and database path"],
			Json: ["command", "tenantId", "alias", "project", "login", "tenant", "folders", "workspaceRoot", "dbPath"]));
}
