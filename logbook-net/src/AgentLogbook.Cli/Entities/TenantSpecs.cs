using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the tenant commands: current-tenant, list-tenants and delete-tenant.</summary>
internal static class TenantSpecs
{
	public static CommandSpec CurrentTenant { get; } = new(
		"current-tenant",
		"Show which tenant the CLI would use from the current workspace.",
		["alog current-tenant"],
		Examples: ["alog current-tenant", "alog current-tenant --json"],
		Notes:
		[
			"The CLI always derives the tenant automatically - there is exactly one tenant per OS user.",
			"Workspace root discovery walks upward from the current directory and prefers pnpm-workspace.yaml, then .git, then package.json.",
		],
		Output: new OutputSpec(
			Human: ["Current tenant, workspace root, and database path"],
			Json: ["command", "tenantId", "workspaceRoot", "dbPath"]));

	public static CommandSpec ListTenants { get; } = new(
		"list-tenants",
		"List the tenants currently present in the selected database.",
		["alog list-tenants"],
		Examples: ["alog list-tenants", "alog list-tenants --json"],
		Notes:
		[
			"The command lists tenants with any stored entities, relations, context, terms, or handoffs.",
			"Use this before `delete-tenant` to avoid deleting the wrong tenant.",
		],
		Output: new OutputSpec(
			Human: ["Database path followed by one line per tenant with per-table counts"],
			Json: ["command", "dbPath", "currentTenantId", "tenants"]));

	public static CommandSpec DeleteTenant { get; } = new(
		"delete-tenant",
		"Delete one tenant and all of its rows from the selected database.",
		["alog delete-tenant <tenantId> --force"],
		Positionals: [new PositionalSpec("tenantId", "Tenant ID to delete.", Required: true)],
		Options: [new OptionSpec("--force", "Required safety flag for whole-tenant deletion.")],
		Examples: ["alog delete-tenant payments --force", "alog delete-tenant agent-issues-de3fbe614e21 --force --json"],
		Notes:
		[
			"This removes the tenant's counters, entities, relations, context, context terms, and handoffs.",
			"Tenant IDs are sanitized (display-style input like `Payments Sandbox` resolves to `payments-sandbox`).",
			"The command is irreversible. Run `list-tenants` first if you are not sure which tenant to delete.",
		],
		Output: new OutputSpec(
			Human: ["Deleted tenant summary with per-table removal counts, or a not-found message"],
			Json: ["command", "dbPath", "tenantId", "displayName", "removed", "counts", "counters"]));

}
