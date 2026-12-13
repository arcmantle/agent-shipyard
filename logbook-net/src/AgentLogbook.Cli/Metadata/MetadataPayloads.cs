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
		"Use `agent-logbook tool --list` to list the MCP tools that read and write tracker records, and `agent-logbook tool <tool> --schema` for the input of one tool.",
		"Use `agent-logbook tool resource_list '{\"request\":{\"resource\":\"context\",\"view\":\"directory\"}}'` to read the current project's shared glossary plus initiative-scoped discovery.",
		"Use `agent-logbook current-tenant --json` to see which workspace-derived tenant the CLI will use by default.",
		"Use `agent-logbook list-tenants --json` to inspect all tenant namespaces present in the selected database before switching or deleting one.",
		"Use `agent-logbook rename-tenant <tenantId> <newTenantId> --force --json` to normalize a tenant namespace without deleting and recreating it.",
		"Use `agent-logbook backfill-bodies --json` to fill missing issue, PRD, and user story bodies from existing tracker metadata.",
		"Use `agent-logbook tool resource_show '{\"request\":{\"resource\":\"context\"}}'` to read only the shared glossary.",
		"Use `agent-logbook tool resource_show '{\"request\":{\"resource\":\"context\",\"scopeRef\":\"<entityOrProjectOrInitiativeId>\"}}'` to read project or initiative context for active work.",
		"Use `agent-logbook tool context_search '{\"query\":\"<query>\",\"view\":\"initiatives\"}'` to find initiative-local terminology without reading the full project directory.",
		"Use `agent-logbook tool context_conflicts '{}'` to detect duplicate labels across scopes before you rely on a term.",
		"Use `agent-logbook tool context_term_define '{\"term\":\"<term>\",\"definition\":\"<definition>\",\"scopeRef\":\"<entityOrProjectOrInitiativeId>\"}'` to update the scoped glossary when a term is resolved.",
		"Use `agent-logbook tool resource_create '{\"request\":{\"resource\":\"entity\",\"kind\":\"plan\",\"parentId\":\"<initiativeId>\",\"title\":\"<title>\"}}'` to create an initiative-owned Plan, then use `agent-logbook tool resource_create` with `resource: \"planEntry\"` to record its planning state and `agent-logbook tool plan_entry_entity_link` to connect implementation work.",
		"Use `agent-logbook help <command> --json` for command-specific guidance.",
		"Use `agent-logbook schema --json` for entity kinds, statuses, and relation rules.",
		"Use `agent-logbook start` to start the Local API host and the live site in the background. No other command starts it.",
		"Use `agent-logbook status` to see whether the host runs, and `agent-logbook stop` to stop it.",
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
