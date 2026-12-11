using AgentLogbook.Cli.Commands;
using AgentLogbook.Core.WorkflowSchema;

namespace AgentLogbook.Cli.Metadata;

/// <summary>One command in the general help catalog.</summary>
public sealed record CommandSummary(string Name, string Summary, IReadOnlyList<string> Usage);

/// <summary>The <c>help</c> payload. The member order is the JSON key order.</summary>
public sealed record HelpPayload(
	string Name,
	string Summary,
	IReadOnlyList<OptionSpec> GlobalOptions,
	IReadOnlyList<CommandSummary> Commands,
	IReadOnlyList<string> Discovery,
	CommandSpec? Command);

/// <summary>The <c>capabilities</c> payload: help and schema in one call.</summary>
public sealed record CapabilitiesPayload(HelpPayload Help, WorkflowSchema Schema);

/// <summary>Builds the metadata payloads from the registered commands.</summary>
public static class MetadataPayloads
{
	private static readonly string[] Discovery =
	[
		"Use `agent-logbook context --json` to read the current project's shared glossary plus initiative-scoped discovery.",
		"Use `agent-logbook current-tenant --json` to see which workspace-derived tenant the CLI will use by default.",
		"Use `agent-logbook list-tenants --json` to inspect all tenant namespaces present in the selected database before switching or deleting one.",
		"Use `agent-logbook rename-tenant <tenantId> <newTenantId> --force --json` to normalize a tenant namespace without deleting and recreating it.",
		"Use `agent-logbook backfill-bodies --json` to fill missing issue, PRD, and user story bodies from existing tracker metadata.",
		"Use `agent-logbook context show default --json` to read only the shared glossary.",
		"Use `agent-logbook context show <entityOrProjectOrInitiativeId> --json` to read project or initiative context for active work.",
		"Use `agent-logbook context search <query> --view initiatives --json` to find initiative-local terminology without reading the full project directory.",
		"Use `agent-logbook context conflicts --json` to detect duplicate labels across scopes before you rely on a term.",
		"Use `agent-logbook context define <term> --scope <entityOrProjectOrInitiativeId> --body-file <path|-> [--avoid <comma-separated>] --json` to update the scoped glossary when a term is resolved.",
		"Use `agent-logbook create plan --parent <initiativeId> --title <title> --body-file <path|-> --json` to create an initiative-owned Plan, then use `agent-logbook plan-entry add` to record its planning state and `agent-logbook link <planEntryId> informs <issueId>` to connect implementation work.",
		"Use `agent-logbook help <command> --json` for command-specific guidance.",
		"Use `agent-logbook schema --json` for entity kinds, statuses, and relation rules.",
		"Use `agent-logbook site --json` to launch a detached local server with snapshot and event endpoints.",
		"Use `agent-logbook site --stop --json` to stop the local server on the default or selected port.",
		"Use `agent-logbook capabilities --json` to fetch help and schema data in one call.",
	];

	public static HelpPayload Help(CommandCatalog catalog, CommandSpec? command = null) => new(
		CliApp.CommandName,
		CommandCatalog.Summary,
		CommandCatalog.GlobalOptions,
		[.. catalog.Specs.Select(spec => new CommandSummary(spec.Name, spec.Summary, spec.Usage))],
		Discovery,
		command);

	public static CapabilitiesPayload Capabilities(CommandCatalog catalog) => new(Help(catalog), WorkflowSchema.Current);
}
