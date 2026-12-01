using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the lifecycle commands: status, edit, move, archive, delete, history and restore.</summary>
internal static class EntityLifecycleSpecs
{
	private static readonly PositionalSpec Id = new("id", "Entity ID.", Required: true);

	public static CommandSpec Status { get; } = new(
		"status",
		"Update an entity status.",
		["agent-logbook status <id> <status>"],
		Positionals: [Id, new PositionalSpec("status", "New status.", Required: true, AllowedValues: EntitySpecs.Statuses)],
		Examples: ["agent-logbook status ISS1 in-progress", "agent-logbook status US1 done", "agent-logbook status DEBT1 resolved"],
		Notes:
		[
			"Each entity kind only accepts its own status flow.",
			"An ADR is current unless it is superseded or archived.",
			"Debt uses open, resolved, and archived states. Its lifecycle changes are manual; a resolves link does not change its state.",
			"Issues cannot move to in-progress or done while blocked by a non-done issue.",
			"Parent issues also cannot move to in-progress or done while any sub-issue remains open.",
		],
		Output: new OutputSpec(Human: ["Updated <id> from <previousStatus> to <status>"], Json: ["entity", "previousStatus"]));

	public static CommandSpec Edit { get; } = new(
		"edit",
		"Update an entity title and/or authored markdown body.",
		["agent-logbook edit <id> [--title <title>] [--body-file <path|->] [--category <category>] [--priority <priority>] [--type <type>]"],
		Positionals: [Id],
		Options:
		[
			new OptionSpec("--title <title>", "Replacement entity title."),
			new OptionSpec("--body-file <path|->", "Read the authored markdown body from a file, or from stdin when the value is `-`."),
			new OptionSpec("--category <category>", "Set a category. Debt creation requires a category.", AllowedValues: EntitySpecs.Categories),
			new OptionSpec("--priority <priority>", "Set a priority. Debt creation requires a priority.", AllowedValues: EntitySpecs.Priorities),
			new OptionSpec("--type <type>", "Set a kind-specific entity type.", AllowedValues: ["pioneer-map", "pioneer-ticket"]),
		],
		Examples:
		[
			"agent-logbook edit ISS1 --body-file /tmp/iss1.md",
			"agent-logbook edit HO1 --title \"Resume export work\" --body-file -",
		],
		Notes:
		[
			"Supply at least one of `--title` or `--body-file`; supplied fields replace their previously stored values.",
			"Use `--body-file` for multiline markdown to avoid shell quoting problems.",
		],
		Output: new OutputSpec(Human: ["Updated <id> <kind> <title>"], Json: ["operation", "reference", "revision"]));

	public static CommandSpec Archive { get; } = new(
		"archive",
		"Move one entity to its archive status.",
		["agent-logbook archive <id>"],
		Positionals: [Id],
		Examples: ["agent-logbook archive ISS1", "agent-logbook archive DEBT1"],
		Notes:
		[
			"Archive status depends on entity kind and is exposed by `agent-logbook schema --json`.",
			"Archiving debt sets its lifecycle to archived. Use `status <debtId> open` to restore it.",
			"For an ADR, archive is refused while a supersedes edge points at it.",
		],
		Output: new OutputSpec(Human: ["Archived <id> from <previousStatus> to <status>"], Json: ["entity", "previousStatus"]));

	public static CommandSpec History { get; } = new(
		"history",
		"Read one entity or context revision.",
		[
			"agent-logbook history <id> --revision <revision>",
			"agent-logbook history --context <scope> --revision <revision>",
			"agent-logbook history --context <scope> --term <term> --revision <revision>",
		],
		Positionals: [new PositionalSpec("id", "Entity ID when --context is not supplied.")],
		Options:
		[
			new OptionSpec("--revision <revision>", "Revision number to materialize.", Required: true),
			new OptionSpec("--context <scope>", "Context scope for context history."),
			new OptionSpec("--term <term>", "Context term for term revision history. Requires --context."),
		],
		Examples: ["agent-logbook history ISS1 --revision 2 --json", "agent-logbook history --context INIT1 --revision 3 --json"],
		Notes: ["History reads complete materialized content at the requested revision."],
		Output: new OutputSpec(
			Human: ["Revision identity, current and requested revision numbers, and materialized content"],
			Json: ["MaterializedEntityRevision | MaterializedContextRevision | MaterializedContextTermRevision"]));

	public static CommandSpec Restore { get; } = new(
		"restore",
		"Restore one entity or context revision after confirmation.",
		[
			"agent-logbook restore <id> --revision <revision>",
			"agent-logbook restore --context <scope> --revision <revision> [--view <compact|full>]",
			"agent-logbook restore --context <scope> --term <term> --revision <revision> [--view <compact|full>]",
		],
		Positionals: [new PositionalSpec("id", "Entity ID when --context is not supplied.")],
		Options:
		[
			new OptionSpec("--revision <revision>", "Revision number to restore.", Required: true),
			new OptionSpec("--context <scope>", "Context scope for context restoration."),
			new OptionSpec("--term <term>", "Context term to restore. Requires --context."),
			new OptionSpec("--view <compact|full>", "Context-only JSON acknowledgement shape.", AllowedValues: ["compact", "full"]),
		],
		Examples: ["agent-logbook restore ISS1 --revision 2 --json", "agent-logbook restore --context INIT1 --revision 3 --view compact --json"],
		Notes: ["Entity restore always returns a compact acknowledgement. Use --view only with --context."],
		Output: new OutputSpec(
			Human: ["Restored record identity, target revision, and new head revision"],
			Json: ["Compact entity acknowledgement, or selected context restore result"]));

	public static CommandSpec Delete { get; } = new(
		"delete",
		"Delete one leaf entity.",
		["agent-logbook delete <id>"],
		Positionals: [Id],
		Examples: ["agent-logbook delete ISS2"],
		Notes: ["Deletion fails when the entity still has outgoing relations."],
		Output: new OutputSpec(Human: ["Deleted <id> <kind> <title>"], Json: ["entity", "removed"]));

	public static CommandSpec Move { get; } = new(
		"move",
		"Move one entity under a new structural parent.",
		["agent-logbook move <id> <newParentId>"],
		Positionals:
		[
			new PositionalSpec("id", "Entity ID to move.", Required: true),
			new PositionalSpec("newParentId", "New structural parent ID.", Required: true),
		],
		Examples: ["agent-logbook move US1 PRD2", "agent-logbook move ISS7 ISS1", "agent-logbook move DEBT1 INIT2"],
		Notes:
		[
			"Move rejects incompatible parent kinds, cycles, and initiatives.",
			"Use move to reparent a sub-issue under a different parent issue without rebuilding its other relations.",
			"Debt can move only to a project, epic, initiative, or issue owner.",
		],
		Output: new OutputSpec(
			Human: ["Moved <id> from <previousParentId|none> to <newParentId> as <relationType>"],
			Json: ["entity", "previousParentId", "newParentId", "relationType"]));
}
