using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Instructions;

/// <summary>The help text of the <c>instruction</c> command family. One text describes every subcommand, as the TypeScript help does.</summary>
internal static class InstructionSpecs
{
	public static CommandSpec Instruction { get; } = new(
		"instruction",
		"Read and save personal instruction Markdown for the running CLI release.",
		[
			"agent-logbook instruction retrieve <key> [--json]",
			"agent-logbook instruction preview <key> --input-file <path|-> [--json]",
			"agent-logbook instruction list [--json]",
			"agent-logbook instruction read <key> [--json]",
			"agent-logbook instruction compare <key> [--json]",
			"agent-logbook instruction dependencies <key> [--json]",
			"agent-logbook instruction save <key> --body-file <path|-> --expected-revision <revision> [--json]",
			"agent-logbook instruction history <key> [--json]",
			"agent-logbook instruction revision <key> --revision <revision> [--json]",
			"agent-logbook instruction restore <key> --revision <revision> --expected-revision <revision> [--json]",
			"agent-logbook instruction reset-inspect <key> [--json]",
			"agent-logbook instruction reset <key> --expected-revision <revision> --yes [--json]",
			"agent-logbook instruction reset-all-inspect [--json]",
			"agent-logbook instruction reset-all --input-file <path|-> --yes [--json]",
			"agent-logbook instruction commit --input-file <path|-> [--json]",
			"agent-logbook instruction fragment create <key> --body-file <path|-> [--json]",
			"agent-logbook instruction fragment remove <key> --expected-revision <revision> [--json]",
		],
		Examples:
		[
			"agent-logbook instruction retrieve skill/prepare --json",
			"agent-logbook instruction retrieve agent/agent-logbook",
		],
		Notes:
		[
			"Local mode uses one local profile. Cloud mode uses the authenticated tenant and user across projects.",
			"Retrieval fails if storage, the requested release, or the item is unavailable. There is no fallback.",
			"Read returns source Markdown without fragment expansion. Retrieve returns assembled Markdown.",
			"Preview reads a JSON object with a non-empty changes array of key and body pairs. It assembles pending Markdown without saving. Saved source metadata identifies base revisions; pendingKeys identifies unsaved bodies. Human output starts with Pending.",
			"Save changes an existing item's personal override, not official defaults or discovery metadata. It activates the next retrieval.",
			"Stale or invalid saves leave content unchanged. JSON write errors include current source and revision data for comparison and retry.",
			"Commit reads a JSON object with a changes array. Each change has operation (save or remove), key, and expectedRevision. Save also requires body. The final graph is validated before all changes commit together.",
			"Create adds only a personal fragment. Remove requires an unreferenced personal fragment and its current revision; revision history is retained.",
		],
		Output: new OutputSpec(
			Human: ["Complete stored Markdown."],
			Json: ["Markdown, stable item key, kind, requesting release, source revision, and content hash."]));

	/// <summary>The options of the subcommands. The TypeScript help does not list them.</summary>
	public static IReadOnlyList<OptionSpec> Hidden { get; } =
	[
		new OptionSpec("--body-file <path|->", "Read the instruction body from a file, or from stdin when the value is `-`."),
		new OptionSpec("--input-file <path|->", "Read a JSON input object from a file, or from stdin when the value is `-`."),
		new OptionSpec("--expected-revision <revision>", "The revision that the stored source must have."),
		new OptionSpec("--revision <revision>", "The revision to read or restore."),
		new OptionSpec("--yes", "Confirm a reset."),
	];
}
