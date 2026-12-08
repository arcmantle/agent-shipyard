using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the graph read commands: next-work and orphans.</summary>
internal static class ReadSpecs
{
	public static CommandSpec NextWork { get; } = new(
		"next-work",
		"List ready and blocked unfinished issues for an initiative scope.",
		["agent-logbook next-work <initiativeOrDescendantId>"],
		Positionals: [new PositionalSpec("initiativeOrDescendantId", "An initiative, PRD, user story, or issue in the initiative.", Required: true)],
		Examples: ["agent-logbook next-work INIT1 --json", "agent-logbook next-work ISS7 --json"],
		Notes:
		[
			"The result resolves an initiative from the supplied entity and includes unfinished issues below it, except deferred issues, including nested decomposed issues.",
			"Available issues have no open blocks source and no unfinished, non-deferred sub-issue. A deferred blocks source still blocks its target until done.",
			"Each issue also lists the unfinished issues it unblocks, including its decomposed parent when applicable.",
		],
		Output: new OutputSpec(
			Human: ["Initiative reference", "Available issues", "Blocked issues with blocker and unblock references"],
			Json: ["{ initiative: CompactEntity, available: CompactNextWorkItem[], blocked: CompactNextWorkItem[] }"]));

	public static CommandSpec Orphans { get; } = new(
		"orphans",
		"List entities not reachable from any initiative.",
		["agent-logbook orphans [kind]"],
		Positionals: [new PositionalSpec("kind", "Optional entity kind filter.", AllowedValues: EntitySpecs.Kinds)],
		Examples: ["agent-logbook orphans", "agent-logbook orphans issue --json"],
		Output: new OutputSpec(
			Human: ["One line per orphaned entity: <id> <kind> <status> <title>"],
			Json: ["Array<EntityRecord>"]));
}
