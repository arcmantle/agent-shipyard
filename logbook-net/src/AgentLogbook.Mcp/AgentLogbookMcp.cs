using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The MCP server of agent-logbook. It reads and writes the protocol on a transport and sends its tools to the connected host.</summary>
public static class AgentLogbookMcp
{
	public const string ServerName = "agent-logbook";

	/// <summary>The end of every description of a tool that can return a large result.</summary>
	private const string FileNote = " A result above 2048 bytes is written to a file in .agent-logbook/out/ of the workspace, and the tool returns {file:{path,bytes,lines,format}} instead. Read the file with a file tool; search it before you read all of it.";
	private const string BatchNote = "Set request.requests to an array of 1 to 20 items; each item has the fields that this description names. The result is {results:[...]} with one item for each request in the same order: ok and result (a large result is a file), or ok false and error. A failed item does not fail the others. ";

	/// <summary>Runs the server on the standard input and output until the host closes the input or <paramref name="cancellationToken"/> is cancelled.</summary>
	public static Task RunStdioAsync(AgentLogbookMcpOptions options, CancellationToken cancellationToken) =>
		RunAsync(options, new StdioServerTransport(ServerName), cancellationToken);

	public static async Task RunAsync(AgentLogbookMcpOptions options, ITransport transport, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(options);
		ArgumentNullException.ThrowIfNull(transport);

		var tools = new AgentLogbookTools(options);
		await using var server = McpServer.Create(transport, new McpServerOptions
		{
			ServerInfo = new Implementation { Name = ServerName, Version = options.ToolVersion },
			ToolCollection = options.IncludeCodeModeTools
				? CreateAllTools(tools)
				: options.CodeMode
					? CreateCodeModeTools(tools)
					: CreateClassicTools(tools),
		});
		await server.RunAsync(cancellationToken);
	}

	private static McpServerPrimitiveCollection<McpServerTool> CreateAllTools(AgentLogbookTools tools) =>
		[.. CreateClassicTools(tools), .. CreateCodeModeTools(tools)];

	private static McpServerPrimitiveCollection<McpServerTool> CreateCodeModeTools(AgentLogbookTools tools) =>
		[
			McpSchemas.CreateTool(
				AgentLogbookTools.SearchApiAsync,
				new McpServerToolCreateOptions
				{
					Name = "search_api",
					Description = "Discover domain-grouped logbook.* operations and TypeScript input/output contracts for Code Mode scripts. Filter by optional query, namespace (entities, plans, context, relations, instructions, orchestration), and mode (read, write, all). Call with no filters for a compact overview of all namespaces and methods.",
					ReadOnly = true,
				}),
			McpSchemas.CreateTool(
				tools.RunCodeReadAsync,
				new McpServerToolCreateOptions
				{
					Name = "run_code_read",
					Description = "Execute a read-only async JavaScript script against domain-grouped logbook.* APIs (use search_api to discover methods). Requires project (registered project map alias or folder path resolved against the project map). Supports await and Promise.all, returns full in-memory data to internal logbook.* calls, rejects mutating operations before touching storage, and always includes calls and console diagnostics." + FileNote,
					ReadOnly = true,
				}),
			McpSchemas.CreateTool(
				tools.RunCodeWriteAsync,
				new McpServerToolCreateOptions
				{
					Name = "run_code_write",
					Description = "Execute a read-and-write async JavaScript script against domain-grouped logbook.* APIs (use search_api to discover methods). Requires project (registered project map alias or folder path resolved against the project map). Supports await and Promise.all, returns full in-memory data to internal logbook.* calls, enforces the two-step confirmation flow by rejecting same-run confirmation token redemption for destructive operations, and always includes calls and console diagnostics on both success and partial failure." + FileNote,
					ReadOnly = false,
				}),
		];

	private static McpServerPrimitiveCollection<McpServerTool> CreateClassicTools(AgentLogbookTools tools) =>
		[
				McpSchemas.CreateTool(
					tools.InstructionRetrieveAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_retrieve",
						Description = BatchNote + "Retrieve the complete instructions for a skill or agent by key. Use this tool when a loader requires instruction_retrieve, such as key skill/start-work. Returns database Markdown with all required fragments included; when several keys are retrieved in one batch, shared fragments are expanded once and referenced in later items. The first text block is JSON metadata; the second is Markdown. A large document is written to a file: the metadata names it, and there is no second block. Read the whole file before use. On failure, stop." + FileNote,
					}),
				McpSchemas.CreateTool(
					tools.InstructionInspectAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_inspect",
						Description = BatchNote + "Inspect instruction sources without saving changes. Set request.action to compare, dependencies, or preview. Compare returns complete JSON: the first text block is metadata with format json; the second is the JSON text, or a file that holds it. Dependencies returns dependencies, affectedInstructions, and modifiedFragments in key order. Preview expands pending changes without activation. Use resource_list for catalog summaries, resource_history for revision summaries, resource_body for unexpanded Markdown, and instruction_retrieve for runtime instructions." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.CreateTool(
					tools.InstructionUpdateAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_update",
						Description = "Update personal instruction sources. Set request.action to save, commit, restore, create_fragment, or remove_fragment. Save, restore, and removal require expected revisions. Commit validates all changes and saves all or none. Validate fragment dependencies before activation on the next retrieval. Keep official defaults unchanged.",
						ReadOnly = false,
						Destructive = true,
					}),
				McpSchemas.CreateTool(
					tools.InstructionResetAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_reset",
						Description = "Reset personal instruction sources to release defaults. Set request.scope to one or all and request.phase to inspect or apply. Inspect returns impact and a confirmation token without saving. Review the impact before apply. Apply requires that token and expected revisions. Scope one retains fragment overrides. Scope all clears owner overrides and personal fragments together. Retain official defaults and other owners.",
						ReadOnly = false,
						Destructive = true,
					}),
				McpSchemas.Create(
					tools.ProjectIdentityAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_identity",
						Description = "Get the resolved project identity for this MCP server.",
					}),
				McpSchemas.Create(
					tools.ResourceCreateAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_create",
						Description = "Create an entity, issue comment, or Plan entry, or create or update tracker context text. Set request.resource to select the resource and provide its typed fields.",
					}),
				McpSchemas.Create(
					tools.ResourceEditAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_edit",
						Description = "Edit an entity or an issue comment. Set request.resource to entity or comment and provide its typed fields with the expected revision and content hash.",
					}),
				McpSchemas.CreateTool(
					tools.EntityArchiveAsync,
					new McpServerToolCreateOptions { Name = "entity_archive", Description = "Archive a tracker entity." }),
				McpSchemas.Create(
					tools.ResourceDeleteAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_delete",
						Description = "Delete an entity, an issue comment or a context term. Set request.resource to entity (request.action inspect, then delete with the confirmation token), comment (request.action delete with the expected revision and content hash) or contextTerm (request.action delete with term, optional scopeRef, and optional expected revision and content hash; the term stays as a tombstone).",
					}),
				McpSchemas.CreateTool(
					tools.EntityMoveAsync,
					new McpServerToolCreateOptions { Name = "entity_move", Description = "Move a tracker entity to a new parent." }),
				McpSchemas.CreateTool(
					tools.EntityStatusAsync,
					new McpServerToolCreateOptions { Name = "entity_status", Description = "Update a tracker entity status. Valid values by kind: issue (todo, in-progress, blocked, deferred, done); project/epic/version/initiative (draft, active, paused, done); prd (draft, in-progress, approved, superseded); userStory (draft, ready, in-progress, done, superseded); adr (current, superseded, archived); debt (open, resolved, archived); handoff (active, done); plan (draft, in-progress, ready, superseded)." }),
				McpSchemas.Create(
					tools.ResourceListAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_list",
						Description = BatchNote + "List resources without changes. Set request.resource to entity (required kind; optional statuses, parentId, limit), orphanEntity (optional kind), planEntry (required planId), context (view list or directory), comment (required issueId), tenant, or instructionSource. Every route returns the complete list in one result. Use returned read references for complete details." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.Create(
					tools.ResourceBodyReadAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_body",
						Description = "Read complete current or historical resource text of one or more resources. Set request.requests to an array of 1 to 20 items; each item sets resource to entity, planEntry, context, contextTerm, comment, or instructionSource and supplies its identifiers. Instruction source is unexpanded Markdown; use instruction_retrieve for runtime instructions. Small texts (up to 2048 bytes) return inline in body; larger texts are written to their own file. The result is {results:[...]}, one item for each request in the same order: ok, resource, reference, revision, and body or file (path, bytes, lines, format), or ok false and error. A failed item does not fail the others." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.Create(
					tools.ResourceHistoryAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_history",
						Description = BatchNote + "Read resource revision metadata without historical text. Use action revision with entity, context (optional scopeRef), or contextTerm (term and optional scopeRef) and a positive revision, or action list with comment and commentId, or with planEntry and entryId, or action list or revision with instructionSource and key (revision also needs a positive revision). Follow the returned resource_body reference for the text." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.Create(
					tools.ResourceShowAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_show",
						Description = "Read resource metadata without authored bodies. Set request.requests to an array of 1 to 20 items; the result is {results:[...]}, one item for each request in the same order: ok, resource and result (the metadata; a large one is a file), or ok false and error. A failed item does not fail the others. In each item set resource to entity with reference, planEntry with entryId, context with optional scopeRef, or contextTerm with term and optional scopeRef. Plan-entry view summary is the default; view details returns complete metadata as JSON. Bodies use resource_body. Follow returned read references." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.Create(
					tools.PlanPreviewAsync,
					new McpServerToolCreateOptions
					{
						Name = "plan_preview",
						Description = "Get a Proposed Plan for review.",
					}),
				McpSchemas.CreateTool(
					tools.IssueBreakdownCreateAsync,
					new McpServerToolCreateOptions { Name = "issue_breakdown_create", Description = "Create an issue-breakdown draft without creating issue records." }),
				McpSchemas.CreateTool(
					tools.IssueBreakdownPreviewAsync,
					new McpServerToolCreateOptions
					{
						Name = "issue_breakdown_preview",
						Description = "Get a proposed issue breakdown for review.",
					}),
				McpSchemas.CreateTool(
					tools.IssueBreakdownApproveAsync,
					new McpServerToolCreateOptions { Name = "issue_breakdown_approve", Description = "Approve the exact proposed issue breakdown and create its issue graph." }),
				McpSchemas.Create(
					tools.PlanConfirmAsync,
					new McpServerToolCreateOptions { Name = "plan_confirm", Description = "Confirm the exact Proposed Plan snapshot as ready." }),
				McpSchemas.CreateTool(
					tools.ContextSearchAsync,
					new McpServerToolCreateOptions
					{
						Name = "context_search",
						Description = BatchNote + "Search context summary sections. Returns shared, initiatives, terms, and duplicateTerms. Set termsOnly to true to get only query, view, conflictsOnly, terms, and duplicateTerms. Order is the JSON tuple of section and immutable context key or normalized term, with term spelling as a tie-breaker. Definitions and bodies use returned resource_body references." + FileNote,
					}),
				McpSchemas.CreateTool(
					tools.ContextConflictsAsync,
					new McpServerToolCreateOptions { Name = "context_conflicts", Description = BatchNote + "Find conflicting tracker context terms." }),
				McpSchemas.CreateTool(
					tools.ContextTermDefineAsync,
					new McpServerToolCreateOptions { Name = "context_term_define", Description = "Create or edit a tracker context term." }),
				McpSchemas.Create(
					tools.PlanEntryEntityLinkAsync,
					new McpServerToolCreateOptions { Name = "plan_entry_entity_link", Description = "Link a Plan entry to an entity." }),
				McpSchemas.Create(
					tools.PlanEntryEntityUnlinkAsync,
					new McpServerToolCreateOptions { Name = "plan_entry_entity_unlink", Description = "Remove a Plan entry entity link." }),
				McpSchemas.CreateTool(
					tools.TenantRenameAsync,
					new McpServerToolCreateOptions { Name = "tenant_rename", Description = "Rename a tracker tenant." }),
				McpSchemas.CreateTool(
					tools.EntityRestoreInspectAsync,
					new McpServerToolCreateOptions { Name = "entity_restore_inspect", Description = "Inspect an entity revision restore and get a confirmation token." }),
				McpSchemas.CreateTool(
					tools.EntityRestoreAsync,
					new McpServerToolCreateOptions { Name = "entity_restore", Description = "Restore an entity revision after inspection confirmation." }),
				McpSchemas.Create(
					tools.BodyBackfillInspectAsync,
					new McpServerToolCreateOptions { Name = "body_backfill_inspect", Description = "Inspect body backfill impact and get a confirmation token." }),
				McpSchemas.Create(
					tools.BodyBackfillAsync,
					new McpServerToolCreateOptions { Name = "body_backfill", Description = "Backfill tracker bodies after inspection confirmation." }),
				McpSchemas.CreateTool(
					tools.RelationLinkAsync,
					new McpServerToolCreateOptions { Name = "relation_link", Description = "Link two tracker entities with a relation." }),
				McpSchemas.CreateTool(
					tools.RelationUnlinkAsync,
					new McpServerToolCreateOptions { Name = "relation_unlink", Description = "Remove a relation between two tracker entities." }),
				McpSchemas.CreateTool(
					tools.RelationQueryAsync,
					new McpServerToolCreateOptions
					{
						Name = "relation_query",
						Description = BatchNote + "Read relation and linked Plan provenance summaries. Keys sort by JSON tuples of section, relation type, and immutable item ID. Plan provenance is independent of entity-relation filters. Bodies use separate detail reads." + FileNote,
					}),
				McpSchemas.CreateTool(
					tools.InitiativeBundleAsync,
					new McpServerToolCreateOptions
					{
						Name = "initiative_bundle",
						Description = BatchNote + "Explicitly read initiative summary sections. Keys sort by section and immutable IDs. Bodies use resource_body." + FileNote,
					}),
				McpSchemas.CreateTool(
					tools.EntityNextWorkAsync,
					new McpServerToolCreateOptions
					{
						Name = "entity_next_work",
						Description = BatchNote + "Read next-in-line available issue candidates and the blocked issues. Resolves the scope to its initiative. Returns up to five available candidates by default; limit accepts one to 20 and applies to available only. blocked holds every unfinished issue that has open blockers. Each item has issue, unfinishedUnblockCount, blockers (the references of its open blockers and open sub-issues) and unblocks (the references of the unfinished issues that wait for it). Both lists sort by descending unfinishedUnblockCount, then ascending immutable issue ID. counts gives total available and blocked issues; hasMore indicates available issues outside the returned list. The skill selects the recommendation and reads finalist outcomes through resource_body only when needed. Do not fetch every available issue. No recommendation is returned. Availability and parent-child blocker rules are unchanged. Read again after work-state changes. Set waves to true to also get waves (the order of work: wave 1 is every available issue; a later wave holds the issues whose open blockers are all in earlier waves) and unplaced; the limit does not apply to waves." + FileNote,
					}),
				McpSchemas.CreateTool(
					tools.OrchestrationRunAsync,
					new McpServerToolCreateOptions
					{
						Name = "orchestration_run",
						Description = "Create or update live orchestration runs and sub-runs. Set request.action to start, update, finish, subrun_start, or subrun_finish.",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.OrchestrationReadAsync,
					new McpServerToolCreateOptions
					{
						Name = "orchestration_read",
						Description = BatchNote + "Read live and recent orchestration runs without changes. Set action to list (optional initiativeId, statuses, limit) for project or initiative run lists, or show (required runId) for one run with its sub-runs." + FileNote,
						ReadOnly = true,
					}),
				McpSchemas.CreateTool(
					tools.AsanaLinkAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_link",
						Description = "Link a Logbook initiative to a verified parent Asana task by URL or raw GID without modifying the parent task.",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.AsanaRelinkAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_relink",
						Description = "Explicitly relink an already linked Logbook initiative to a new verified parent Asana task by URL or raw GID.",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.AsanaShowAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_show",
						Description = "Inspect the current Asana External-tracker link for an initiative without calling Asana.",
						ReadOnly = true,
					}),
				McpSchemas.CreateTool(
					tools.AsanaUnlinkAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_unlink",
						Description = "Remove only the Asana External-tracker link record in Logbook without modifying or deleting anything in Asana.",
						ReadOnly = false,
						Destructive = true,
					}),
				McpSchemas.CreateTool(
					tools.AsanaPreviewAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_preview",
						Description = "Preview the rendered Asana Progress summary and html_notes for an initiative in dry-run mode without sending any requests to Asana.",
						ReadOnly = true,
					}),
				McpSchemas.CreateTool(
					tools.AsanaPushAsync,
					new McpServerToolCreateOptions
					{
						Name = "asana_push",
						Description = "Push an initiative's Progress summary on demand to its Managed tracker subtask in Asana with 404 recreation and completion-state sync.",
						ReadOnly = false,
						Destructive = false,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupListAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_list",
						Description = "List all tenant-scoped project groups with their ordered member project IDs.",
						ReadOnly = true,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupCreateAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_create",
						Description = "Create a tenant-scoped project group with a unique name, optional description, curated color, curated icon, and sort order.",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupEditAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_edit",
						Description = "Edit an existing tenant-scoped project group's name, description, curated color, curated icon, or sort order.",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupDeleteAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_delete",
						Description = "Delete a tenant-scoped project group and unassign its member projects without modifying any project.",
						ReadOnly = false,
						Destructive = true,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupAssignAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_assign",
						Description = "Assign a project to a tenant-scoped project group (defaults to the current project when projectId is omitted).",
						ReadOnly = false,
					}),
				McpSchemas.CreateTool(
					tools.ProjectGroupUnassignAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_group_unassign",
						Description = "Unassign a project from its project group (defaults to the current project when projectId is omitted).",
						ReadOnly = false,
					}),
		];
}
