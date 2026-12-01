using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AgentLogbook.Client;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.ProjectIdentity;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tools of this release. Each one is registered in <see cref="AgentLogbookMcp"/>; there is no stub for a tool that is not ported.</summary>
internal sealed class AgentLogbookTools(AgentLogbookMcpOptions options)
{
	private readonly ConfirmationTokens confirmations = new(() => DateTimeOffset.UtcNow);

	/// <summary>The most bytes of one tool result, as in the TypeScript server.</summary>
	private const int ResponseBudgetBytes = 65536;

	private static readonly JsonSerializerOptions Json = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		DefaultIgnoreCondition = JsonIgnoreCondition.Never,
		Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	public async Task<CallToolResult> ProjectIdentityAsync(McpServer server, CancellationToken cancellationToken)
	{
		var scope = await ResolveScopeAsync(server, cancellationToken);
		return Result(new ProjectIdentityResult(scope.ProjectIdentity, scope.WorkspaceRoot));
	}

	public async Task<CallToolResult> ResourceShowAsync(McpServer server, ResourceShowRequest request, CancellationToken cancellationToken)
	{
		if (request.Resource != "entity")
		{
			return Failure($"Unsupported resource: {request.Resource}. This release reads the entity resource only.", string.Empty, string.Empty);
		}

		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			var details = await store.GetEntityDetailsAsync(request.Reference, cancellationToken);
			var entity = details.Entity;
			var reference = entity.Reference;
			var reads = new EntityReads(
				new ToolRead("resource_body", new { request = new { resource = "entity", entityId = reference } }),
				new ToolRead("relation_query", new { entityId = reference }),
				new CommandRead("agent-logbook", ["show", reference, "--json"]));
			var result = Result(new EntityShown(entity.ToSummary(), reads));
			if (Size(result) <= ResponseBudgetBytes)
			{
				return result;
			}

			var oversized = Result(new { error = "Entity metadata exceeds the 65536-byte response budget. No metadata was returned. Use the complete CLI detail read.", reference, reads });
			oversized.IsError = true;
			return oversized;
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, "Resource metadata read failed.", "Resource metadata read failed. Error details exceed the response budget. No metadata was returned. Check the resource identifiers or use the complete CLI detail read.");
		}
	}


	// ---- lifecycle tools ----

	public Task<CallToolResult> ResourceEditAsync(McpServer server, ResourceEditRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource edit failed.", async store =>
		{
			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release edits the entity resource only.");
			}

			var entity = await store.UpdateEntityAsync(
				new UpdateEntityRequest
				{
					EntityId = request.EntityId,
					Title = request.Title,
					Body = request.Body,
					Category = request.Category,
					Priority = request.Priority,
					Type = request.Type,
					TypeIsSet = request.Type is not null,
					ExpectedRevision = request.ExpectedRevision,
					ExpectedContentHash = request.ExpectedContentHash,
				},
				cancellationToken);
			return new { entity };
		}, cancellationToken);

	public Task<CallToolResult> EntityArchiveAsync(McpServer server, string entityId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity archive failed.", store => store.ArchiveEntityAsync(entityId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityMoveAsync(McpServer server, string entityId, string newParentId, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity move failed.", store => store.MoveEntityAsync(entityId, newParentId, cancellationToken), cancellationToken);

	public Task<CallToolResult> EntityStatusAsync(McpServer server, string entityId, string status, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity status update failed.", async store =>
		{
			await store.GetEntityDetailsAsync(entityId, cancellationToken);
			return await store.UpdateEntityStatusAsync(entityId, status, cancellationToken);
		}, cancellationToken);

	public Task<CallToolResult> ResourceDeleteAsync(McpServer server, ResourceDeleteRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource delete failed.", async store =>
		{
			if (request.Resource != "entity")
			{
				throw new ToolInputException($"Unsupported resource: {request.Resource}. This release deletes the entity resource only.");
			}

			if (request.Action == "inspect")
			{
				var impact = await store.GetEntityDetailsAsync(request.EntityId, cancellationToken);
				var confirmation = confirmations.Issue("entity_delete", ("entityId", request.EntityId));
				return (object)new { impact, confirmationToken = confirmation.Token, expiresAt = confirmation.ExpiresAt };
			}

			if (request.Action != "delete" || string.IsNullOrEmpty(request.ConfirmationToken))
			{
				throw new ToolInputException("The delete action needs the confirmationToken of an inspect call.");
			}

			confirmations.Consume(request.ConfirmationToken, "entity_delete", ("entityId", request.EntityId));
			return await store.DeleteEntityAsync(request.EntityId, cancellationToken);
		}, cancellationToken);

	public Task<CallToolResult> ResourceHistoryAsync(McpServer server, ResourceHistoryRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource history read failed.", async store =>
		{
			if (request.Resource != "entity" || request.Action != "revision")
			{
				throw new ToolInputException($"Unsupported history request: {request.Resource} {request.Action}. This release reads entity revisions only.");
			}

			var entity = (await store.GetEntityDetailsAsync(request.EntityId, cancellationToken)).Entity;
			var selected = await store.MaterializeEntityRevisionAsync(request.EntityId, request.Revision, cancellationToken);
			return new EntityRevisionRead(
				selected.EntityId, selected.TargetRevision, selected.HeadRevision, selected.Title, selected.BodySource, selected.Category, selected.Priority, selected.Type,
				selected.Status, selected.ParentId, selected.Tombstone, selected.Author, selected.CreatedAt, selected.RestoredFromRevision, entity.Reference,
				new RevisionReads(new ToolRead("resource_body", new { request = new { resource = "entity", entityId = entity.Reference, revision = request.Revision } })));
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreInspectAsync(McpServer server, string entityId, int revision, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity restore inspection failed.", async store =>
		{
			var impact = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
			var confirmation = confirmations.Issue("entity_restore", ("entityId", entityId), ("revision", revision));
			return new { impact, confirmationToken = confirmation.Token, expiresAt = confirmation.ExpiresAt };
		}, cancellationToken);

	public Task<CallToolResult> EntityRestoreAsync(McpServer server, string entityId, int revision, string confirmationToken, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Entity restore failed.", async store =>
		{
			confirmations.Consume(confirmationToken, "entity_restore", ("entityId", entityId), ("revision", revision));
			var target = await store.MaterializeEntityRevisionAsync(entityId, revision, cancellationToken);
			var head = await store.MaterializeEntityRevisionAsync(entityId, target.HeadRevision, cancellationToken);
			return await store.RestoreEntityRevisionAsync(
				new RestoreEntityRevisionRequest(entityId, revision, head.HeadRevision, ContentHash.ForEntity(head.Title, head.Body)),
				cancellationToken);
		}, cancellationToken);

	/// <summary>Opens the store of the workspace, runs one entity operation, and returns its result as the tool result. A failure is a tool error with its message.</summary>
	private async Task<CallToolResult> RunEntityToolAsync(McpServer server, string fallback, Func<HttpStore, Task<object?>> operation, CancellationToken cancellationToken)
	{
		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var store = await WorkspaceStore.OpenAsync(scope.WorkspaceRoot, options.GetEnvironmentVariable, scope.ProjectIdentity, options.LocalApiLaunch, cancellationToken);
			return Result((await operation(store)) ?? throw new InvalidOperationException("A tool result cannot be null."));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	private Task<CallToolResult> RunEntityToolAsync<T>(McpServer server, string fallback, Func<HttpStore, Task<T>> operation, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, fallback, async store => (object?)await operation(store), cancellationToken);

	private async Task<Scope> ResolveScopeAsync(McpServer server, CancellationToken cancellationToken)
	{
		var workspaceRoot = await ClientWorkspaceRootAsync(server, cancellationToken) ?? options.WorkspaceRoot;
		var identity = options.ProjectIdentity
			?? ProjectIdentityResolver.Resolve(workspaceRoot, options.GetEnvironmentVariable).Identity;
		return new Scope(identity, workspaceRoot);
	}

	// MCP clients still send workspace roots; the TypeScript server reads them, so parity needs them. The SDK marks roots as deprecated.
#pragma warning disable MCP9005
	/// <summary>The first file root of the client. A client without the roots capability, and a failed roots request, give the fallback.</summary>
	private static async Task<string?> ClientWorkspaceRootAsync(McpServer server, CancellationToken cancellationToken)
	{
		if (server.ClientCapabilities?.Roots is null)
		{
			return null;
		}

		try
		{
			var roots = await server.RequestRootsAsync(new ListRootsRequestParams(), cancellationToken);
			return WorkspaceRoots.Select(roots.Roots.Select(root => root.Uri));
		}
		catch (Exception exception) when (exception is McpException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
		{
			return null;
		}
	}
#pragma warning restore MCP9005

	private static CallToolResult Result(object value)
	{
		var node = JsonSerializer.SerializeToNode(value, Json) ?? throw new InvalidOperationException("A tool result cannot be null.");
		return new CallToolResult
		{
			Content = [new TextContentBlock { Text = node.ToJsonString(Json) }],
			StructuredContent = JsonSerializer.SerializeToElement(node, Json),
		};
	}

	/// <summary>An error result. The text of the message is bounded: when it is larger than the budget, the fixed text replaces it.</summary>
	private static CallToolResult Failure(string message, string fallback, string oversized)
	{
		var text = string.IsNullOrEmpty(message) ? fallback : message;
		var result = new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = text }] };
		if (Size(result) > ResponseBudgetBytes)
		{
			result.Content = [new TextContentBlock { Text = oversized }];
		}

		return result;
	}

	private static int Size(CallToolResult result) => System.Text.Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions));

	private sealed record Scope(string ProjectIdentity, string WorkspaceRoot);

	private sealed record ProjectIdentityResult(string ProjectIdentity, string WorkspaceRoot);

	private sealed record EntityShown(EntitySummary Entity, EntityReads Reads);

	private sealed record EntityReads(ToolRead Body, ToolRead Relations, CommandRead Details);

	private sealed record ToolRead(string Tool, object Arguments);

	private sealed record CommandRead(string Command, string[] Arguments);

	private sealed record RevisionReads(ToolRead Body);

	private sealed record EntityRevisionRead(
		string EntityId,
		int TargetRevision,
		int HeadRevision,
		string Title,
		string BodySource,
		string? Category,
		string? Priority,
		string? Type,
		string Status,
		string? ParentId,
		bool? Tombstone,
		string Author,
		string CreatedAt,
		int? RestoredFromRevision,
		string Reference,
		RevisionReads Reads);

	/// <summary>A request that a tool refuses before it calls the API host. The message is safe to show.</summary>
	private sealed class ToolInputException(string message) : Exception(message);
}

/// <summary>The input of <c>resource_show</c>: the entity resource. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceShowRequest
{
	[System.ComponentModel.Description("The resource kind. Only entity is available.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the entity.")]
	public required string Reference { get; init; }
}

/// <summary>The input of <c>resource_edit</c>: an entity edit. The other resources of the TypeScript tool are not ported yet.</summary>
public sealed record ResourceEditRequest
{
	[System.ComponentModel.Description("The resource kind. Only entity is available.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("The ID, reference, or short reference of the entity.")]
	public required string EntityId { get; init; }

	public string? Title { get; init; }

	public string? Body { get; init; }

	public string? Category { get; init; }

	public string? Priority { get; init; }

	public string? Type { get; init; }

	[System.ComponentModel.Description("The revision that the edit starts from.")]
	public required int ExpectedRevision { get; init; }

	[System.ComponentModel.Description("The content hash that the edit starts from.")]
	public required string ExpectedContentHash { get; init; }
}

/// <summary>The input of <c>resource_delete</c>: inspect an entity, then delete it with the token of the inspection.</summary>
public sealed record ResourceDeleteRequest
{
	[System.ComponentModel.Description("The resource kind. Only entity is available.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("inspect returns the impact and a confirmation token; delete needs that token.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("inspect", "delete")]
	public required string Action { get; init; }

	public required string EntityId { get; init; }

	[System.ComponentModel.Description("The token of an inspect call. Required for delete.")]
	public string? ConfirmationToken { get; init; }
}

/// <summary>The input of <c>resource_history</c>: one revision of an entity. The other histories are not ported yet.</summary>
public sealed record ResourceHistoryRequest
{
	[System.ComponentModel.Description("The resource kind. Only entity is available.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("Only revision is available.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("revision")]
	public required string Action { get; init; }

	public required string EntityId { get; init; }

	[System.ComponentModel.Description("The revision to read, from 1.")]
	public required int Revision { get; init; }
}
