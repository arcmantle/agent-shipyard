using AgentLogbook.Cli.Commands;
using AgentLogbook.Core.WorkflowSchema;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the relation commands: link, unlink and relations.</summary>
internal static class RelationSpecs
{
	/// <summary>Every relation type of the workflow, sorted and without duplicates.</summary>
	internal static IReadOnlyList<string> RelationTypes { get; } =
		[.. WorkflowSchema.Current.AllowedRelations.Select(relation => relation.Type).Distinct().Order(StringComparer.Ordinal)];

	private static readonly PositionalSpec[] LinkPositionals =
	[
		new PositionalSpec("fromId", "Source entity or Plan-entry ID.", Required: true),
		new PositionalSpec("relationType", "Relation type.", Required: true, AllowedValues: RelationTypes),
		new PositionalSpec("toId", "Target entity ID.", Required: true),
	];

	public static CommandSpec Link { get; } = new(
		"link",
		"Create a relation between entities, or from a Plan entry to an issue.",
		["agent-logbook link <fromId> <relationType> <toId>"],
		Positionals: LinkPositionals,
		Examples:
		[
			"agent-logbook link ISS1 fixes US1",
			"agent-logbook link ADR1 constrains ISS1",
			"agent-logbook link ISS2 blocks ISS1",
			"agent-logbook link ISS1 decomposes ISS7",
			"agent-logbook link ISS1 resolves DEBT1",
			"agent-logbook link DEBT1 relatesTo ADR1",
			"agent-logbook link PLAN_ENTRY1 informs ISS1",
		],
		Notes:
		[
			"Allowed relation pairs are exposed by `agent-logbook schema --json`.",
			"A Plan entry can link only to an entity in the current project and only as `informs`.",
			"For structural parent-child work, prefer `create --parent` or `move` over `link` so the intent stays explicit.",
			"Only epics, initiatives, and issues can resolve debt. A resolves link does not change debt lifecycle state.",
			"The CLI rejects self-links and cycle-forming `blocks` or `supersedes` links.",
		],
		Output: new OutputSpec(
			Human: ["Linked <fromId> -> <toId> as <relationType>", "or Relation already existed: <fromId> -> <toId> as <relationType>"],
			Json: ["relation", "created"]));

	public static CommandSpec Unlink { get; } = new(
		"unlink",
		"Remove one relation between entities, or from a Plan entry to an issue.",
		["agent-logbook unlink <fromId> <relationType> <toId>"],
		Positionals: LinkPositionals,
		Examples: ["agent-logbook unlink ISS1 fixes US1", "agent-logbook unlink PLAN_ENTRY1 informs ISS1"],
		Notes:
		[
			"A Plan entry can unlink only from an issue and only as `informs`.",
			"Unlink rejects structural removals that would orphan a subtree.",
		],
		Output: new OutputSpec(
			Human: ["Unlinked <fromId> -> <toId> as <relationType>", "or Relation did not exist: <fromId> -> <toId> as <relationType>"],
			Json: ["relation", "removed"]));

	public static CommandSpec Relations { get; } = new(
		"relations",
		"Show incoming and outgoing relations for one entity.",
		["agent-logbook relations <id> [--direction <incoming|outgoing|both>] [--type <comma-separated types>]"],
		Positionals: [new PositionalSpec("id", "Entity ID.", Required: true)],
		Options:
		[
			new OptionSpec("--direction <incoming|outgoing|both>", "Select incoming, outgoing, or both relation directions. Defaults to both.", AllowedValues: ["incoming", "outgoing", "both"]),
			new OptionSpec("--type <comma-separated types>", "Include only the selected relation types.", AllowedValues: RelationTypes),
		],
		Examples:
		[
			"agent-logbook relations <id>",
			"agent-logbook relations <id> --direction incoming --type blocks,decomposes --json",
			"agent-logbook relations DEBT1 --direction incoming --type records,resolves --json",
		],
		Notes:
		[
			"JSON returns the focused entity and selected edges with id, kind, status, and title only.",
			"Use --direction and --type to select edges before serialization.",
		],
		Output: new OutputSpec(
			Human: ["<id> <kind> <status> <title>", "Incoming section", "Outgoing section"],
			Json: ["{ entity: CompactEntity, incoming: CompactRelation[], outgoing: CompactRelation[], planEntries: PlanEntryRecord[] }"]));
}
