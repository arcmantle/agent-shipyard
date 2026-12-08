using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of the <c>issue-breakdown</c> command family. One text describes every subcommand, as the TypeScript help does.</summary>
internal static class IssueBreakdownSpecs
{
	public static CommandSpec IssueBreakdown { get; } = new(
		"issue-breakdown",
		"Create, read, and approve issue-breakdown drafts before issue creation.",
		[
			"agent-logbook issue-breakdown",
			"agent-logbook issue-breakdown create <targetId> --input-file <path>",
			"agent-logbook issue-breakdown show <draftId>",
			"agent-logbook issue-breakdown latest <targetId>",
			"agent-logbook issue-breakdown approve <draftId> --snapshot-digest <digest>",
		],
		Positionals:
		[
			new PositionalSpec("subcommand", "Issue-breakdown action.", AllowedValues: ["create", "show", "latest", "approve"]),
			new PositionalSpec("targetId", "Target initiative or user-story ID or reference."),
			new PositionalSpec("draftId", "Issue-breakdown draft ID."),
		],
		Options:
		[
			new OptionSpec("--input-file <path>", "Read a JSON object with an issues array of proposed issue specifications."),
			new OptionSpec("--snapshot-digest <digest>", "Approve only this exact issue-breakdown snapshot."),
		],
		Examples:
		[
			"agent-logbook issue-breakdown create INIT1 --input-file /tmp/issues.json --json",
			"agent-logbook issue-breakdown latest INIT1 --json",
			"agent-logbook issue-breakdown approve <draftId> --snapshot-digest <digest> --json",
		],
		Notes:
		[
			"The JSON input has a non-empty issues array.",
			"Each issue requires key, title, outcome, workMode, scope, acceptanceCriteria, and relationReferences. parentKey is optional.",
			"Each relation reference requires relationType and one of targetId, targetKey, or targetReference.",
			"Creating a draft does not create issue records.",
			"Approval creates the complete graph only when the digest matches the reviewed snapshot.",
		],
		Output: new OutputSpec(
			Human: ["One issue-breakdown draft or approval result."],
			Json: ["id", "status", "targetReference", "issues", "snapshotDigest", "createdIssueReferences"]));
}
