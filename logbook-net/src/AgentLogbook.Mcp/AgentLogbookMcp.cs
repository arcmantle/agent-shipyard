using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The MCP server of agent-logbook. It reads and writes the protocol on a transport and sends its tools to the connected host.</summary>
public static class AgentLogbookMcp
{
	public const string ServerName = "agent-logbook";

	/// <summary>The UI resource that the Plan preview tool names. The address keeps the name of the TypeScript release, so hosts that know it keep working.</summary>
	public const string PlanPreviewResourceUri = UiResources.PlanPreviewUri;
	public const string IssuePreviewResourceUri = UiResources.IssuePreviewUri;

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
			ResourceCollection = [.. UiResources.Create()],
			ToolCollection =
			[
				McpSchemas.CreateTool(
					tools.InstructionRetrieveAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_retrieve",
						Description = "Retrieve the complete instructions for a skill or agent by key. Use this tool when a loader requires instruction_retrieve, such as key skill/start-work. Returns database Markdown with all required fragments included, in parts within 65536 UTF-8 JSON bytes. The first text block is JSON metadata; the second is Markdown. Call again with the same key, documentHash, and nextOffset as offset until nextOffset is null. Copy the returned offset; do not calculate it. Read all parts before use. On failure, stop; on a changed document, discard all parts and restart with key only.",
					}),
				McpSchemas.CreateTool(
					tools.InstructionInspectAsync,
					new McpServerToolCreateOptions
					{
						Name = "instruction_inspect",
						Description = "Inspect instruction sources without saving changes. Set request.action to compare, dependencies, or preview. Compare returns complete JSON in parts within 65536 UTF-8 JSON bytes: the first text block is metadata with format json; the second is a JSON text part. Copy nextOffset into request.offset with the same key and documentHash until null, join text parts without separators, then parse JSON. The hash binds the owner, scope, release, and selected source snapshots; changed sources require restart without offset and documentHash. Dependencies returns bounded dependencies, affectedInstructions, and modifiedFragments sections in section/key order. Copy nextContinuation into request.continuation with the same key until null and join each section. Dependency pages are live reads, not snapshots; earlier keys are not revisited. Invalid continuation or oversized summaries returns an error without a page. Preview expands pending changes without activation. Use resource_list for catalog summaries, resource_history for revision summaries, resource_body for unexpanded Markdown, and instruction_retrieve for runtime instructions.",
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
				McpServerTool.Create(
					tools.ProjectIdentityAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_identity",
						Description = "Get the resolved project identity for this MCP server.",
					}),
				McpServerTool.Create(
					tools.ResourceCreateAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_create",
						Description = "Create or update tracker context text. Set request.resource to context with title and summary, an optional scopeRef, and expectedRevision with expectedContentHash to update an existing glossary.",
					}),
				McpServerTool.Create(
					tools.ResourceEditAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_edit",
						Description = "Edit an entity or an issue comment. Set request.resource to entity or comment and provide its typed fields with the expected revision and content hash.",
					}),
				McpSchemas.CreateTool(
					tools.EntityArchiveAsync,
					new McpServerToolCreateOptions { Name = "entity_archive", Description = "Archive a tracker entity." }),
				McpServerTool.Create(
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
					new McpServerToolCreateOptions { Name = "entity_status", Description = "Update a tracker entity status." }),
				McpServerTool.Create(
					tools.ResourceListAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_list",
						Description = "List resources without changes. Set request.resource to orphanEntity (optional kind), planEntry (required planId), context (view list or directory), or comment (required issueId). Keep each request unchanged during traversal. Paged routes return nextContinuation; copy it into request.continuation until null. Comments keep newest-page order: copy nextBefore into request.before and prepend older pages; all cannot disable paging. Pages are live reads, not snapshots. Use returned read references for complete details.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceBodyReadAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_body",
						Description = "Read complete current or historical resource text in parts within 65536 UTF-8 JSON bytes. Set request.resource to entity, planEntry, context, contextTerm, comment, or instructionSource and supply its identifiers. Instruction source is unexpanded Markdown; use instruction_retrieve for runtime instructions. The first text block is metadata; the second is Markdown. Copy nextOffset into request.offset with the same resource, revision, and documentHash until null. Read all parts before use. On a changed document, discard all parts and restart without offset and documentHash.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceHistoryAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_history",
						Description = "Read resource revision metadata without historical text. Use action revision with entity, context (optional scopeRef), or contextTerm (term and optional scopeRef) and a positive revision, or action list with comment and commentId, or with planEntry and entryId (pages: copy nextContinuation into request.continuation until null). Follow the returned resource_body reference for the text.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceShowAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_show",
						Description = "Read resource metadata without authored bodies. Set request.resource to entity with reference, planEntry with entryId, context with optional scopeRef, or contextTerm with term and optional scopeRef. Plan-entry view summary is the default; view details returns complete metadata in bounded JSON parts: copy nextOffset into request.offset with the same entry, revision, view, and documentHash until null, join the second text blocks without separators, then parse JSON. Bodies use resource_body. Follow returned read references.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.PlanPreviewAsync,
					new McpServerToolCreateOptions
					{
						Name = "plan_preview",
						Description = "Get a Proposed Plan for review.",
						Meta = new System.Text.Json.Nodes.JsonObject
						{
							["ui"] = new System.Text.Json.Nodes.JsonObject { ["resourceUri"] = PlanPreviewResourceUri },
							["ui/resourceUri"] = PlanPreviewResourceUri,
						},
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
						Meta = new System.Text.Json.Nodes.JsonObject
						{
							["ui"] = new System.Text.Json.Nodes.JsonObject { ["resourceUri"] = IssuePreviewResourceUri },
							["ui/resourceUri"] = IssuePreviewResourceUri,
						},
					}),
				McpSchemas.CreateTool(
					tools.IssueBreakdownApproveAsync,
					new McpServerToolCreateOptions { Name = "issue_breakdown_approve", Description = "Approve the exact proposed issue breakdown and create its issue graph." }),
				McpServerTool.Create(
					tools.PlanConfirmAsync,
					new McpServerToolCreateOptions { Name = "plan_confirm", Description = "Confirm the exact Proposed Plan snapshot as ready." }),
				McpSchemas.CreateTool(
					tools.ContextSearchAsync,
					new McpServerToolCreateOptions
					{
						Name = "context_search",
						Description = "Search context summary sections within 65536 UTF-8 JSON bytes. Copy nextContinuation with the same query and view until null and join all sections. Order is the JSON tuple of section and immutable context key or normalized term, with term spelling as a tie-breaker. Definitions and bodies use returned resource_body references. Continuation is bound to the operation, tenant, workspace/project, trimmed query, view, order, and server process. Pages are live reads: earlier keys are not revisited and later matches use current data. Invalid continuation or oversized summaries return an error with no page.",
					}),
				McpSchemas.CreateTool(
					tools.ContextConflictsAsync,
					new McpServerToolCreateOptions { Name = "context_conflicts", Description = "Find conflicting tracker context terms." }),
				McpSchemas.CreateTool(
					tools.ContextTermDefineAsync,
					new McpServerToolCreateOptions { Name = "context_term_define", Description = "Create or edit a tracker context term." }),
				McpServerTool.Create(
					tools.PlanEntryEntityLinkAsync,
					new McpServerToolCreateOptions { Name = "plan_entry_entity_link", Description = "Link a Plan entry to an entity." }),
				McpServerTool.Create(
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
				McpServerTool.Create(
					tools.BodyBackfillInspectAsync,
					new McpServerToolCreateOptions { Name = "body_backfill_inspect", Description = "Inspect body backfill impact and get a confirmation token." }),
				McpServerTool.Create(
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
						Description = "Read relation and linked Plan provenance summaries within 65536 serialized UTF-8 JSON bytes. Keys sort by JSON tuples of section, relation type, and immutable item ID. Plan provenance is independent of entity-relation filters. Copy nextContinuation into continuation with the same request until null; join all sections across pages. Continuation is bound to the entity, tenant, workspace/project, direction, type filters, and server process. Pages are live reads, not a snapshot: later keys use current metadata; removed links disappear; keys at or before the cursor are not revisited. Invalid continuation or oversized metadata returns a bounded error with no page. Bodies use separate detail reads.",
					}),
				McpSchemas.CreateTool(
					tools.InitiativeBundleAsync,
					new McpServerToolCreateOptions
					{
						Name = "initiative_bundle",
						Description = "Explicitly read initiative summary sections within 65536 UTF-8 JSON bytes. Copy nextContinuation into continuation with the same initiative until null and join every section across pages. Keys sort by section and immutable IDs. Bodies use resource_body. Continuation is bound to the initiative, tenant, workspace/project, operation, order, and server process. Pages read current data, not a snapshot: earlier keys are not revisited and later keys use current records. Invalid continuation or oversized metadata returns an error with a complete CLI detail reference.",
					}),
				McpSchemas.CreateTool(
					tools.EntityNextWorkAsync,
					new McpServerToolCreateOptions
					{
						Name = "entity_next_work",
						Description = "Read next-in-line available issue candidates within 65536 UTF-8 JSON bytes. Resolves the scope to its initiative. Returns up to five candidates by default; limit accepts one to 20. Candidates sort by descending unfinishedUnblockCount, then ascending immutable issue ID. counts gives total available and blocked issues; hasMore indicates available issues outside the returned list. The skill selects the recommendation and reads finalist outcomes through resource_body only when needed. Do not fetch every available issue. No recommendation, blocked collection, dependency links, or continuation is returned. Availability and parent-child blocker rules are unchanged. Read again after work-state changes. Oversized responses return a bounded error with a complete CLI detail reference.",
					}),
			],
		});
		await server.RunAsync(cancellationToken);
	}
}
