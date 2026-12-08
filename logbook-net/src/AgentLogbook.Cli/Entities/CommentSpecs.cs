using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the <c>comment</c> command family. One text describes every subcommand, as the TypeScript help does.</summary>
internal static class CommentSpecs
{
	public static CommandSpec Comment { get; } = new(
		"comment",
		"Add, list, edit, delete, and inspect revision history for issue-owned comment records.",
		[
			"agent-logbook comment",
			"agent-logbook comment add <issueId> --body-file <path|-> [--reference <issueId>]",
			"agent-logbook comment list <issueId> [--before <cursor>] [--all]",
			"agent-logbook comment edit <issueId> <commentId> --body-file <path|-> [--reference <issueId>]",
			"agent-logbook comment delete <issueId> <commentId>",
			"agent-logbook comment history <commentId>",
		],
		Positionals:
		[
			new PositionalSpec("subcommand", "Comment action.", AllowedValues: ["add", "list", "edit", "delete", "history"]),
		],
		Examples:
		[
			"agent-logbook comment list ISS1 --json",
			"agent-logbook comment add ISS1 --body-file - --reference ISS2 --json",
			"agent-logbook comment history COM1 --json",
		],
		Notes:
		[
			"Issue comments are database records owned by an issue. They are not workflow entity kinds.",
			"Use `schema --json` to discover the record fields and commands.",
			"Use `--body-file` for multiline markdown to avoid shell quoting problems.",
		],
		Output: new OutputSpec(
			Human: ["One comment record, a comment page, or revision history"],
			Json: ["id", "reference", "issueId", "body", "referencedIssueIds", "revision", "contentHash", "comments", "total", "nextBefore"]));

	/// <summary>The options of the subcommands. The TypeScript help does not list them.</summary>
	public static IReadOnlyList<OptionSpec> Hidden { get; } =
	[
		new OptionSpec("--body-file <path|->", "Read the comment body from a file, or from stdin when the value is `-`."),
		new OptionSpec("--reference <issueId>", "Reference an issue from the comment. Repeat for each issue."),
		new OptionSpec("--before <cursor>", "Read the comments before a cursor."),
		new OptionSpec("--all", "Read every comment."),
	];
}
