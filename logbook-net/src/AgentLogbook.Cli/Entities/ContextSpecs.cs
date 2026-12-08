using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the <c>context</c> command.</summary>
internal static class ContextSpecs
{
	public static CommandSpec Context { get; } = new(
		"context",
		"Read and update shared, project-scoped, and initiative-scoped database-backed context.",
		[
			"agent-logbook context",
			"agent-logbook context list",
			"agent-logbook context show",
			"agent-logbook context show --view initiatives --query <text>",
			"agent-logbook context show default",
			"agent-logbook context show <entityOrProjectOrInitiativeId>",
			"agent-logbook context search <query> [--view <all|global|initiatives>]",
			"agent-logbook context conflicts [<query>] [--view <all|initiatives>]",
			"agent-logbook context set [--scope <entityOrProjectOrInitiativeId|default>] --title <title> --body-file <path|-> [--view <compact|full>]",
			"agent-logbook context define <term> [--scope <entityOrProjectOrInitiativeId|default>] --body-file <path|-> [--avoid <comma-separated terms>] [--view <compact|full>]",
			"agent-logbook context forget <term> [--scope <entityOrProjectOrInitiativeId|default>] [--view <compact|full>]",
		],
		Positionals:
		[
			new PositionalSpec("subcommand", "Context action. Defaults to show.", AllowedValues: ["list", "show", "search", "conflicts", "set", "define", "forget"]),
			new PositionalSpec("scopeOrTerm", "Context scope for show, or term name for define and forget."),
		],
		Options:
		[
			new OptionSpec("--scope <entityOrProjectOrInitiativeId|default>", "Resolve context from a project, an initiative, or an entity inside an initiative."),
			new OptionSpec("--title <title>", "Context title for `context set`."),
			new OptionSpec("--body-file <path|->", "Read the authored markdown body from a file, or from stdin when the value is `-`: the context summary for `context set`, or the canonical term definition for `context define`."),
			new OptionSpec("--query <text>", "Filter project-wide context discovery for `context show`, `context search`, or `context conflicts`."),
			new OptionSpec("--avoid <comma-separated terms>", "Alternative terms to avoid for `context define`."),
			new OptionSpec("--view <all|global|initiatives|compact|full>", "For show, search, and conflicts: all/global/initiatives. For set, define, and forget: compact/full JSON acknowledgements."),
			new OptionSpec("--terms-only", "For `context search`, return only the matching term entries instead of the full project directory summary."),
		],
		Examples:
		[
			"agent-logbook context --json",
			"agent-logbook context show --view initiatives --query review --json",
			"agent-logbook context list --json",
			"agent-logbook context show default --json",
			"agent-logbook context show PROJ1 --json",
			"agent-logbook context show INIT1 --json",
			"agent-logbook context show ISS3 --json",
			"agent-logbook context search review --view initiatives --json",
			"agent-logbook context search review --view initiatives --terms-only --json",
			"agent-logbook context conflicts --json",
			"agent-logbook context set --scope PROJ1 --title \"Payments Context\" --body-file /tmp/summary.md",
			"agent-logbook context define \"Order\" --scope INIT1 --body-file /tmp/order-definition.md --avoid \"purchase, transaction\" --json",
			"agent-logbook context forget \"Legacy order\" --scope INIT1 --json",
		],
		Notes:
		[
			"Context is stored in the agent-logbook database, not in a raw CONTEXT.md file.",
			"`context show` without a scope returns the current project's shared context plus initiative-scoped discovery.",
			"Use `context show default` to read only the shared project glossary.",
			"Use `context search <query>` or `context show --query <text>` to narrow project-wide discovery before reading a specific project or initiative scope.",
			"Use `context search <query> --terms-only --json` when you only need matching definitions and do not want the surrounding project directory summary.",
			"Use `context conflicts` to list duplicate labels across scopes so agents can resolve terminology collisions early.",
			"Use project context for project-wide terms and initiative context for workstream-specific terms.",
			"Read the context before using project-specific vocabulary, and update it immediately when a term is resolved.",
			"Use `--body-file` for multiline markdown to avoid shell quoting problems.",
		],
		Output: new OutputSpec(
			Human:
			[
				"Context metadata block, project-wide context directory, or context list",
				"One line per term with definition and optional avoid list, plus duplicate-scope warnings in the project directory",
			],
			Json: ["contexts", "context", "terms", "shared", "initiatives", "duplicateTerms", "view", "query", "conflictsOnly"]));
}
