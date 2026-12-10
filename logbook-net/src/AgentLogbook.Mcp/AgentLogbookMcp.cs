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
				McpServerTool.Create(
					tools.ProjectIdentityAsync,
					new McpServerToolCreateOptions
					{
						Name = "project_identity",
						Description = "Get the resolved project identity for this MCP server.",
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
					tools.ResourceListAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_list",
						Description = "List resources without changes. Set request.resource to orphanEntity (optional kind), planEntry (required planId), context (view list or directory), or comment (required issueId). Keep each request unchanged during traversal. Paged routes return nextContinuation; copy it into request.continuation until null. Comments keep newest-page order: copy nextBefore into request.before and prepend older pages; all cannot disable paging. Pages are live reads, not snapshots. Use returned read references for complete details.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceCreateAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_create",
						Description = "Create or update tracker context text. Set request.resource to context with title and summary, an optional scopeRef, and expectedRevision with expectedContentHash to update an existing glossary.",
					}),
				McpServerTool.Create(
					tools.ResourceBodyAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_body",
						Description = "Read complete current or historical resource text in parts within 65536 UTF-8 JSON bytes. Set request.resource to context or contextTerm and supply its identifiers. The first text block is metadata; the second is Markdown. Copy nextOffset into request.offset with the same resource, revision, and documentHash until null. Read all parts before use. On a changed document, discard all parts and restart without offset and documentHash.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceEditAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_edit",
						Description = "Edit an entity or an issue comment. Set request.resource to entity or comment and provide its typed fields with the expected revision and content hash.",
					}),
				McpServerTool.Create(
					tools.EntityArchiveAsync,
					new McpServerToolCreateOptions { Name = "entity_archive", Description = "Archive a tracker entity." }),
				McpServerTool.Create(
					tools.ResourceDeleteAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_delete",
						Description = "Delete an entity, an issue comment or a context term. Set request.resource to entity (request.action inspect, then delete with the confirmation token), comment (request.action delete with the expected revision and content hash) or contextTerm (request.action delete with term, optional scopeRef, and optional expected revision and content hash; the term stays as a tombstone).",
					}),
				McpServerTool.Create(
					tools.EntityMoveAsync,
					new McpServerToolCreateOptions { Name = "entity_move", Description = "Move a tracker entity to a new parent." }),
				McpServerTool.Create(
					tools.RelationLinkAsync,
					new McpServerToolCreateOptions { Name = "relation_link", Description = "Link two tracker entities with a relation." }),
				McpServerTool.Create(
					tools.RelationUnlinkAsync,
					new McpServerToolCreateOptions { Name = "relation_unlink", Description = "Remove a relation between two tracker entities." }),
				McpServerTool.Create(
					tools.RelationQueryAsync,
					new McpServerToolCreateOptions
					{
						Name = "relation_query",
						Description = "Read relation and linked Plan provenance summaries within 65536 serialized UTF-8 JSON bytes. Keys sort by JSON tuples of section, relation type, and immutable item ID. Plan provenance is independent of entity-relation filters. Copy nextContinuation into continuation with the same request until null; join all sections across pages. Continuation is bound to the entity, tenant, workspace/project, direction, type filters, and server process. Pages are live reads, not a snapshot: later keys use current metadata; removed links disappear; keys at or before the cursor are not revisited. Invalid continuation or oversized metadata returns a bounded error with no page. Bodies use separate detail reads.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.EntityNextWorkAsync,
					new McpServerToolCreateOptions
					{
						Name = "entity_next_work",
						Description = "Read next-in-line available issue candidates within 65536 UTF-8 JSON bytes. Resolves the scope to its initiative. Returns up to five candidates by default; limit accepts one to 20. Candidates sort by descending unfinishedUnblockCount, then ascending immutable issue ID. counts gives total available and blocked issues; hasMore indicates available issues outside the returned list. The skill selects the recommendation and reads finalist outcomes through resource_body only when needed. Do not fetch every available issue. No recommendation, blocked collection, dependency links, or continuation is returned. Availability and parent-child blocker rules are unchanged. Read again after work-state changes. Oversized responses return a bounded error with a complete CLI detail reference.",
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
				McpServerTool.Create(
					tools.PlanConfirmAsync,
					new McpServerToolCreateOptions { Name = "plan_confirm", Description = "Confirm the exact Proposed Plan snapshot as ready." }),
				McpServerTool.Create(
					tools.IssueBreakdownCreateAsync,
					new McpServerToolCreateOptions { Name = "issue_breakdown_create", Description = "Create an issue-breakdown draft without creating issue records." }),
				McpServerTool.Create(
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
				McpServerTool.Create(
					tools.IssueBreakdownApproveAsync,
					new McpServerToolCreateOptions { Name = "issue_breakdown_approve", Description = "Approve the exact proposed issue breakdown and create its issue graph." }),
				McpServerTool.Create(
					tools.PlanEntryEntityLinkAsync,
					new McpServerToolCreateOptions { Name = "plan_entry_entity_link", Description = "Link a Plan entry to an entity." }),
				McpServerTool.Create(
					tools.PlanEntryEntityUnlinkAsync,
					new McpServerToolCreateOptions { Name = "plan_entry_entity_unlink", Description = "Remove a Plan entry entity link." }),
				McpServerTool.Create(
					tools.ContextSearchAsync,
					new McpServerToolCreateOptions
					{
						Name = "context_search",
						Description = "Search context summary sections within 65536 UTF-8 JSON bytes. Copy nextContinuation with the same query and view until null and join all sections. Order is the JSON tuple of section and immutable context key or normalized term, with term spelling as a tie-breaker. Definitions and bodies use returned resource_body references. Continuation is bound to the operation, tenant, workspace/project, trimmed query, view, order, and server process. Pages are live reads: earlier keys are not revisited and later matches use current data. Invalid continuation or oversized summaries return an error with no page.",
					}),
				McpServerTool.Create(
					tools.ContextConflictsAsync,
					new McpServerToolCreateOptions { Name = "context_conflicts", Description = "Find conflicting tracker context terms." }),
				McpServerTool.Create(
					tools.ContextTermDefineAsync,
					new McpServerToolCreateOptions { Name = "context_term_define", Description = "Create or edit a tracker context term." }),
				McpServerTool.Create(
					tools.EntityStatusAsync,
					new McpServerToolCreateOptions { Name = "entity_status", Description = "Update a tracker entity status." }),
				McpServerTool.Create(
					tools.ResourceHistoryAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_history",
						Description = "Read resource revision metadata without historical text. Use action revision with entity, context (optional scopeRef), or contextTerm (term and optional scopeRef) and a positive revision, or action list with comment and commentId, or with planEntry and entryId (pages: copy nextContinuation into request.continuation until null). Follow the returned resource_body reference for the text.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.EntityRestoreInspectAsync,
					new McpServerToolCreateOptions { Name = "entity_restore_inspect", Description = "Inspect an entity revision restore and get a confirmation token." }),
				McpServerTool.Create(
					tools.TenantRenameAsync,
					new McpServerToolCreateOptions { Name = "tenant_rename", Description = "Rename a tracker tenant." }),
				McpServerTool.Create(
					tools.EntityRestoreAsync,
					new McpServerToolCreateOptions { Name = "entity_restore", Description = "Restore an entity revision after inspection confirmation." }),
				McpServerTool.Create(
					tools.BodyBackfillInspectAsync,
					new McpServerToolCreateOptions { Name = "body_backfill_inspect", Description = "Inspect body backfill impact and get a confirmation token." }),
				McpServerTool.Create(
					tools.BodyBackfillAsync,
					new McpServerToolCreateOptions { Name = "body_backfill", Description = "Backfill tracker bodies after inspection confirmation." }),
			],
		});
		await server.RunAsync(cancellationToken);
	}
}
