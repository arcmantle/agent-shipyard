using AgentLogbook.Client;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

/// <summary>The tool <c>resource_create</c>: an entity, an issue comment, a Plan entry, or the text of a glossary.</summary>
internal sealed partial class AgentLogbookTools
{
	private static readonly string[] PlanEntryRoles = ["question", "decision", "scope", "constraint", "preference", "consideration"];
	private static readonly string[] PlanEntryScopeDirections = ["included", "excluded"];

	/// <summary>Creates an entity, an issue comment or a Plan entry, or creates or updates the title and the summary text of a glossary.</summary>
	public Task<CallToolResult> ResourceCreateAsync(McpServer server, ResourceCreateRequest request, CancellationToken cancellationToken) =>
		RunEntityToolAsync(server, "Resource create failed.", async store => request.Resource switch
		{
			"entity" => await CreateEntityResourceAsync(store, request, cancellationToken),
			"comment" => await CreateCommentResourceAsync(store, request, cancellationToken),
			"planEntry" => await CreatePlanEntryResourceAsync(store, request, cancellationToken),
			"context" => await CreateContextResourceAsync(store, request, cancellationToken),
			_ => throw new ToolInputException($"Unsupported resource: {request.Resource}. resource_create creates the entity, comment, planEntry and context resources."),
		}, cancellationToken);

	private static async Task<object> CreateEntityResourceAsync(HttpStore store, ResourceCreateRequest request, CancellationToken cancellationToken)
	{
		RejectFields(request, "entity", request.IssueId, request.ReferencedIssueIds, request.PlanId, request.Role, request.ScopeDirection, request.ReferencedEntityIds, request.SupersededEntryIds, request.ScopeRef, request.Summary, request.ExpectedRevision, request.ExpectedContentHash);
		var kind = RequireField(request.Kind, "kind");
		var title = RequireField(request.Title, "title");
		CheckText(request.ParentId, "parentId");
		CheckText(request.Status, "status");
		CheckText(request.Category, "category");
		CheckText(request.Priority, "priority");
		CheckText(request.Type, "type");
		for (var index = 0; index < request.Links?.Count; index++)
		{
			RequireField(request.Links[index].RelationType, $"links.{index}.relationType");
			RequireField(request.Links[index].TargetId, $"links.{index}.targetId");
		}

		var entity = await store.CreateEntityAsync(
			new CreateEntityRequest
			{
				Kind = kind,
				Title = title,
				Body = request.Body,
				ParentId = request.ParentId,
				Status = request.Status,
				Category = request.Category,
				Priority = request.Priority,
				Type = request.Type,
				Links = request.Links,
			},
			cancellationToken);
		return McpJson.Object(("entity", entity));
	}

	private static async Task<object> CreateCommentResourceAsync(HttpStore store, ResourceCreateRequest request, CancellationToken cancellationToken)
	{
		RejectFields(request, "comment", request.Kind, request.Title, request.ParentId, request.Status, request.Category, request.Priority, request.Type, request.Links, request.PlanId, request.Role, request.ScopeDirection, request.ReferencedEntityIds, request.SupersededEntryIds, request.ScopeRef, request.Summary, request.ExpectedRevision, request.ExpectedContentHash);
		var issueId = RequireField(request.IssueId, "issueId");
		var body = RequireField(request.Body, "body");
		CheckTextList(request.ReferencedIssueIds, "referencedIssueIds");
		var referencedIssueIds = request.ReferencedIssueIds is null ? null : await ResolveIssueIdsAsync(store, request.ReferencedIssueIds, cancellationToken);
		var comment = await store.CreateIssueCommentAsync(new CreateIssueCommentRequest { IssueId = issueId, Body = body, ReferencedIssueIds = referencedIssueIds }, cancellationToken);
		return McpJson.Object(("comment", comment));
	}

	private static async Task<object> CreatePlanEntryResourceAsync(HttpStore store, ResourceCreateRequest request, CancellationToken cancellationToken)
	{
		RejectFields(request, "planEntry", request.Kind, request.Title, request.ParentId, request.Status, request.Category, request.Priority, request.Type, request.Links, request.IssueId, request.ReferencedIssueIds, request.ScopeRef, request.Summary, request.ExpectedRevision, request.ExpectedContentHash);
		var planId = RequireField(request.PlanId, "planId");
		var role = RequireOption(request.Role, "role", PlanEntryRoles);
		var body = RequireField(request.Body, "body");
		if (request.ScopeDirection is not null)
		{
			RequireOption(request.ScopeDirection, "scopeDirection", PlanEntryScopeDirections);
		}

		CheckTextList(request.ReferencedEntityIds, "referencedEntityIds");
		CheckTextList(request.SupersededEntryIds, "supersededEntryIds");
		var referencedEntityIds = request.ReferencedEntityIds is null ? null : await ResolveIssueIdsAsync(store, request.ReferencedEntityIds, cancellationToken);
		IReadOnlyList<string>? supersededEntryIds = null;
		if (request.SupersededEntryIds is not null)
		{
			var ids = new List<string>();
			foreach (var reference in request.SupersededEntryIds)
			{
				ids.Add((await store.GetPlanEntryAsync(reference, cancellationToken)).Id);
			}

			supersededEntryIds = ids;
		}

		var entry = await store.CreatePlanEntryAsync(
			new CreatePlanEntryRequest
			{
				PlanId = planId,
				Role = role,
				Body = body,
				ScopeDirection = request.ScopeDirection,
				ReferencedEntityIds = referencedEntityIds,
				SupersededEntryIds = supersededEntryIds,
			},
			cancellationToken);
		return McpJson.Object(("entry", entry));
	}

	private static async Task<object> CreateContextResourceAsync(HttpStore store, ResourceCreateRequest request, CancellationToken cancellationToken)
	{
		if (string.IsNullOrEmpty(request.Title) || string.IsNullOrEmpty(request.Summary) || request.ScopeRef is "" || request.ExpectedRevision is <= 0 || request.ExpectedContentHash is ""
			|| request.Body is not null || request.Kind is not null || request.ParentId is not null || request.Status is not null || request.Category is not null || request.Priority is not null || request.Type is not null || request.Links is not null
			|| request.IssueId is not null || request.ReferencedIssueIds is not null || request.PlanId is not null || request.Role is not null || request.ScopeDirection is not null || request.ReferencedEntityIds is not null || request.SupersededEntryIds is not null)
		{
			throw new ToolInputException("Invalid resource_create input: a context needs title and summary, and takes an optional scopeRef, a positive expectedRevision and an expectedContentHash.");
		}

		return await store.UpsertContextAsync(new UpsertContextRequest(request.ScopeRef, request.Title, request.Summary, null, request.ExpectedRevision, request.ExpectedContentHash), cancellationToken);
	}

	/// <summary>Refuses a field of another resource, as the strict schema does. The text differs from the schema library text.</summary>
	private static void RejectFields(ResourceCreateRequest request, string resource, params object?[] otherFields)
	{
		if (otherFields.Any(field => field is not null))
		{
			throw new ToolInputException($"{ResourceCreateValidationPrefix}Invalid input: a {request.Resource} takes the fields of its own resource only ({resource}).");
		}
	}

	private const string ResourceCreateValidationPrefix = "MCP error -32602: Input validation error: Invalid arguments for tool resource_create: ";

	private static string RequireField(string? value, string field)
	{
		if (value is null)
		{
			throw new ToolInputException($"{ResourceCreateValidationPrefix}Invalid input: expected string, received undefined at request.{field}");
		}

		CheckText(value, field);
		return value;
	}

	private static void CheckText(string? value, string field)
	{
		if (value is "")
		{
			throw new ToolInputException($"{ResourceCreateValidationPrefix}Too small: expected string to have >=1 characters at request.{field}");
		}
	}

	private static void CheckTextList(IReadOnlyList<string>? values, string field)
	{
		for (var index = 0; index < values?.Count; index++)
		{
			CheckText(values[index], $"{field}.{index}");
		}
	}

	private static string RequireOption(string? value, string field, string[] options)
	{
		return value is not null && options.Contains(value)
			? value
			: throw new ToolInputException($"{ResourceCreateValidationPrefix}Invalid option: expected one of {string.Join("|", options.Select(option => $"\"{option}\""))} at request.{field}");
	}
}

/// <summary>The input of <c>resource_create</c>. Each resource takes its own fields; the other fields make the request invalid.</summary>
public sealed record ResourceCreateRequest
{
	[System.ComponentModel.Description("The resource kind: entity, comment, planEntry or context.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("entity", "comment", "planEntry", "context")]
	public required string Resource { get; init; }

	[System.ComponentModel.Description("entity only: the entity kind. Required for entity.")]
	public string? Kind { get; init; }

	[System.ComponentModel.Description("entity and context: the title. Required for both.")]
	public string? Title { get; init; }

	[System.ComponentModel.Description("entity, comment and planEntry: the body text. Required for comment and planEntry.")]
	public string? Body { get; init; }

	[System.ComponentModel.Description("entity only: the ID, reference, or short reference of the parent entity.")]
	public string? ParentId { get; init; }

	[System.ComponentModel.Description("entity only: the first status.")]
	public string? Status { get; init; }

	[System.ComponentModel.Description("entity only: the category.")]
	public string? Category { get; init; }

	[System.ComponentModel.Description("entity only: the priority.")]
	public string? Priority { get; init; }

	[System.ComponentModel.Description("entity only: the type.")]
	public string? Type { get; init; }

	[System.ComponentModel.Description("entity only: the relations to create with the entity.")]
	public IReadOnlyList<EntityLinkRequest>? Links { get; init; }

	[System.ComponentModel.Description("comment only: the ID, reference, or short reference of the issue. Required for comment.")]
	public string? IssueId { get; init; }

	[System.ComponentModel.Description("comment only: the IDs, references, or short references of the issues that the comment mentions.")]
	public IReadOnlyList<string>? ReferencedIssueIds { get; init; }

	[System.ComponentModel.Description("planEntry only: the ID, reference, or short reference of the plan. Required for planEntry.")]
	public string? PlanId { get; init; }

	[System.ComponentModel.Description("planEntry only: the role of the entry. Required for planEntry.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("question", "decision", "scope", "constraint", "preference", "consideration")]
	public string? Role { get; init; }

	[System.ComponentModel.Description("planEntry only: the scope direction of a scope entry.")]
	[System.ComponentModel.DataAnnotations.AllowedValues("included", "excluded")]
	public string? ScopeDirection { get; init; }

	[System.ComponentModel.Description("planEntry only: the IDs, references, or short references of the entities that the entry mentions.")]
	public IReadOnlyList<string>? ReferencedEntityIds { get; init; }

	[System.ComponentModel.Description("planEntry only: the IDs or references of the entries that this entry replaces.")]
	public IReadOnlyList<string>? SupersededEntryIds { get; init; }

	[System.ComponentModel.Description("context only: the ID, reference, or short reference of the scope entity. Default: the shared glossary.")]
	public string? ScopeRef { get; init; }

	[System.ComponentModel.Description("context only: the summary text of the glossary. Required for context.")]
	public string? Summary { get; init; }

	[System.ComponentModel.Description("context only: the revision that the update starts from. Omit to create the glossary.")]
	public int? ExpectedRevision { get; init; }

	[System.ComponentModel.Description("context only: the content hash that the update starts from.")]
	public string? ExpectedContentHash { get; init; }
}
