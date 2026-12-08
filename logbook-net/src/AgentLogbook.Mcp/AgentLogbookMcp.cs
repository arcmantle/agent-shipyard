using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The MCP server of agent-logbook. It reads and writes the protocol on a transport and sends its tools to the connected host.</summary>
public static class AgentLogbookMcp
{
	public const string ServerName = "agent-logbook";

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
						Description = "Read resource metadata without authored bodies. Set request.resource to entity with reference. Bodies use resource_body. Follow returned read references.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.ResourceEditAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_edit",
						Description = "Edit an entity. Set request.resource to entity and provide its typed fields with the expected revision and content hash.",
					}),
				McpServerTool.Create(
					tools.EntityArchiveAsync,
					new McpServerToolCreateOptions { Name = "entity_archive", Description = "Archive a tracker entity." }),
				McpServerTool.Create(
					tools.ResourceDeleteAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_delete",
						Description = "Delete an entity. Set request.resource to entity and request.action to inspect or delete.",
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
					tools.EntityStatusAsync,
					new McpServerToolCreateOptions { Name = "entity_status", Description = "Update a tracker entity status." }),
				McpServerTool.Create(
					tools.ResourceHistoryAsync,
					new McpServerToolCreateOptions
					{
						Name = "resource_history",
						Description = "Read entity revision metadata without historical text. Use action revision with entity and a positive revision. Follow the returned resource_body reference for the text.",
						ReadOnly = true,
					}),
				McpServerTool.Create(
					tools.EntityRestoreInspectAsync,
					new McpServerToolCreateOptions { Name = "entity_restore_inspect", Description = "Inspect an entity revision restore and get a confirmation token." }),
				McpServerTool.Create(
					tools.EntityRestoreAsync,
					new McpServerToolCreateOptions { Name = "entity_restore", Description = "Restore an entity revision after inspection confirmation." }),
			],
		});
		await server.RunAsync(cancellationToken);
	}
}
