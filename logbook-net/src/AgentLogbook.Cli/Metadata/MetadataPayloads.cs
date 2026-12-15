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
		"Use `alog tool --list` to list the MCP tools that read and write tracker records, and `alog tool <tool> --schema` for the input of one tool.",
		"Use `alog tool resource_list '{\"request\":{\"requests\":[{\"resource\":\"context\",\"view\":\"directory\"}]}}'` to read the current project's shared glossary plus initiative-scoped discovery.",
		"Use `alog current-tenant --json` to see which workspace-derived tenant the CLI will use by default.",
		"Use `alog list-tenants --json` to inspect all tenant namespaces present in the selected database before switching or deleting one.",
		"Use `alog tool tenant_rename '{\"previousTenantId\":\"<tenantId>\",\"newTenantId\":\"<newTenantId>\"}'` to normalize a tenant namespace without deleting and recreating it.",
		"Use `alog tool body_backfill_inspect '{}'` to see which bodies a backfill would fill, then `alog tool body_backfill` with the confirmation token to fill missing issue, PRD, and user story bodies from existing tracker metadata.",
		"Use `alog tool resource_show '{\"request\":{\"requests\":[{\"resource\":\"context\"}]}}'` to read only the shared glossary.",
		"Use `alog tool resource_show '{\"request\":{\"requests\":[{\"resource\":\"context\",\"scopeRef\":\"<entityOrProjectOrInitiativeId>\"}]}}'` to read project or initiative context for active work.",
		"Use `alog tool context_search '{\"request\":{\"requests\":[{\"query\":\"<query>\",\"view\":\"initiatives\"}]}}'` to find initiative-local terminology without reading the full project directory.",
		"Use `alog tool context_conflicts '{\"request\":{\"requests\":[{}]}}'` to detect duplicate labels across scopes before you rely on a term.",
		"Use `alog tool context_term_define '{\"term\":\"<term>\",\"definition\":\"<definition>\",\"scopeRef\":\"<entityOrProjectOrInitiativeId>\"}'` to update the scoped glossary when a term is resolved.",
		"Use `alog tool resource_create '{\"request\":{\"resource\":\"entity\",\"kind\":\"plan\",\"parentId\":\"<initiativeId>\",\"title\":\"<title>\"}}'` to create an initiative-owned Plan, then use `alog tool resource_create` with `resource: \"planEntry\"` to record its planning state and `alog tool plan_entry_entity_link` to connect implementation work.",
		"Use `alog help <command> --json` for command-specific guidance.",
		"Use `alog schema --json` for entity kinds, statuses, and relation rules.",
		"Use `alog start` to start the Local API host and the live site in the background. No other command starts it.",
		"Use `alog status` to see whether the host runs, and `alog stop` to stop it.",
		"Use `alog capabilities --json` to fetch help and schema data in one call.",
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
