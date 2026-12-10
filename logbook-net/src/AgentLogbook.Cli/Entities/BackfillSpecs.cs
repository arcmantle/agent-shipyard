using AgentLogbook.Cli.Commands;

namespace AgentLogbook.Cli.Entities;

/// <summary>The help text of <c>backfill-bodies</c>.</summary>
internal static class BackfillSpecs
{
	public static CommandSpec BackfillBodies { get; } = new(
		"backfill-bodies",
		"Generate metadata-derived bodies for initiatives, issues, PRDs, user stories, and ADRs when authored bodies are missing.",
		[
			"agent-logbook backfill-bodies [--kinds <comma-separated kinds>] [--dry-run] [--force]",
			"agent-logbook backfill-bodies --all-tenants --json",
		],
		Options:
		[
			new OptionSpec("--kinds <initiative,issue,prd,userStory,adr>", "Comma-separated record kinds to backfill. Defaults to initiative,issue,prd,userStory,adr."),
			new OptionSpec("--all-tenants", "Process every tenant already present in the selected database instead of only the current or explicit tenant."),
			new OptionSpec("--dry-run", "Preview what would be updated without writing any bodies to the database."),
			new OptionSpec("--force", "Overwrite existing bodies instead of only filling empty ones."),
		],
		Examples:
		[
			"agent-logbook backfill-bodies",
			"agent-logbook backfill-bodies --kinds initiative,prd,userStory,adr --json",
			"agent-logbook backfill-bodies --dry-run --json",
			"agent-logbook backfill-bodies --all-tenants --force",
		],
		Notes:
		[
			"By default the command only fills empty bodies and leaves authored content unchanged.",
			"Generated bodies are derived from existing tracker metadata such as structural parents, fixing issues, and dependency links.",
			"Use `--all-tenants` to sweep the entire shared database; otherwise the command only touches the current or explicitly selected tenant.",
			"Use `--dry-run` to preview the counts without mutating the database.",
			"The command is idempotent unless `--force` is supplied.",
		],
		Output: new OutputSpec(
			Human:
			[
				"Backfill scope, database path, selected kinds, dry-run mode, and overwrite mode",
				"One section per tenant with considered, updated, and skipped counts by kind",
			],
			Json: ["command", "dbPath", "scope", "kinds", "dryRun", "force", "tenants"]));
}
