using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the <c>plan-entry</c> command family. One text describes every subcommand, as the TypeScript help does.</summary>
internal static class PlanEntrySpecs
{
	private static readonly string[] Roles = ["question", "decision", "scope", "constraint", "preference", "consideration"];

	public static CommandSpec PlanEntry { get; } = new(
		"plan-entry",
		"Add, list, edit, delete, and inspect revision history for Plan entries.",
		[
			"agent-logbook plan-entry add <planId> --role <question|decision|scope|constraint|preference|consideration> --body-file <path|-> [--scope-direction <included|excluded>] [--reference <entityId>] [--supersedes <entryId>]",
			"agent-logbook plan-entry list <planId>",
			"agent-logbook plan-entry edit <planId> <entryId> --body-file <path|->",
			"agent-logbook plan-entry delete <planId> <entryId>",
			"agent-logbook plan-entry history <entryId>",
		],
		Positionals:
		[
			new PositionalSpec("subcommand", "Plan-entry action.", AllowedValues: ["add", "list", "edit", "delete", "history"]),
			new PositionalSpec("planId", "Owning Plan ID or reference."),
			new PositionalSpec("entryId", "Plan-entry ID or reference for edit and delete."),
		],
		Options:
		[
			new OptionSpec("--role <question|decision|scope|constraint|preference|consideration>", "Role for a new Plan entry.", AllowedValues: Roles),
			new OptionSpec("--scope-direction <included|excluded>", "Required direction for a scope entry.", AllowedValues: ["included", "excluded"]),
			new OptionSpec("--reference <entityId>", "Reference an entity from a new Plan entry. Repeat for each entity."),
			new OptionSpec("--supersedes <entryId>", "Replace a question or decision entry with a decision entry. Repeat for each entry."),
			new OptionSpec("--body-file <path|->", "Read the entry body from a file, or from stdin when the value is `-`."),
		],
		Examples:
		[
			"agent-logbook plan-entry add PLAN1 --role question --body-file - --reference ISS1",
			"agent-logbook link PLAN_ENTRY1 informs ISS1",
			"agent-logbook plan-entry add PLAN1 --role decision --body-file - --supersedes PLAN_ENTRY1",
			"agent-logbook plan-entry list PLAN1 --json",
		],
		Notes:
		[
			"Plans are initiative-owned entities created with `agent-logbook create plan --parent <initiativeId>`.",
			"Link an existing Plan entry to an entity with `agent-logbook link <planEntryId> informs <targetId>`.",
			"A decision can supersede question or decision entries.",
			"Delete retains the entry in revision history.",
		],
		Output: new OutputSpec(
			Human: ["One Plan entry, a Plan-entry list, or Plan-entry revision history"],
			Json: ["id", "reference", "planId", "role", "body", "referencedEntityIds", "supersededEntryIds", "revision", "contentHash"]));
}
