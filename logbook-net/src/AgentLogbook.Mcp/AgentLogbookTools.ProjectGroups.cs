using System.ComponentModel;
using System.Text.Json.Nodes;
using AgentLogbook.Client;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace AgentLogbook.Mcp;

internal sealed partial class AgentLogbookTools
{
	public Task<CallToolResult> ProjectGroupListAsync(
		McpServer server,
		CancellationToken cancellationToken) =>
		RunEntityToolAsync(
			server,
			"Project group list failed.",
			store => ListProjectGroupsCoreAsync(store, cancellationToken),
			cancellationToken);

	public Task<CallToolResult> ProjectGroupCreateAsync(
		McpServer server,
		[NonEmpty, Description("Required project group name (unique case-insensitively per tenant).")] string name,
		[Description("Optional project group description.")] string? description = null,
		[Description("Optional curated theme-safe accent color token (defaults to slate).")] string? color = null,
		[Description("Optional curated Lucide icon key (defaults to layers).")] string? icon = null,
		[Description("Optional sort order integer (defaults to 0).")] int? sortOrder = null,
		[Description("Optional parent project group UUID for nesting under an existing group in the same tenant.")] string? parentGroupId = null,
		CancellationToken cancellationToken = default) =>
		RunEntityToolAsync(
			server,
			"Project group create failed.",
			store => CreateProjectGroupCoreAsync(store, name, description, color, icon, sortOrder, parentGroupId, cancellationToken),
			cancellationToken);

	public Task<CallToolResult> ProjectGroupEditAsync(
		McpServer server,
		[NonEmpty, Description("ID of the project group to edit.")] string groupId,
		[Description("Optional replacement project group name.")] string? name = null,
		[Description("Optional replacement project group description.")] string? description = null,
		[Description("Set to true to clear the existing description.")] bool clearDescription = false,
		[Description("Optional replacement curated accent color token.")] string? color = null,
		[Description("Optional replacement curated Lucide icon key.")] string? icon = null,
		[Description("Optional replacement sort order integer.")] int? sortOrder = null,
		[Description("Optional replacement parent project group UUID in the same tenant.")] string? parentGroupId = null,
		[Description("Set to true to move the project group to root (clear parentGroupId).")] bool clearParentGroup = false,
		CancellationToken cancellationToken = default) =>
		RunEntityToolAsync(
			server,
			"Project group edit failed.",
			store => EditProjectGroupCoreAsync(store, groupId, name, description, clearDescription, color, icon, sortOrder, parentGroupId, clearParentGroup, cancellationToken),
			cancellationToken);

	public Task<CallToolResult> ProjectGroupDeleteAsync(
		McpServer server,
		[NonEmpty, Description("ID of the project group to delete. Member projects are unassigned without modifying the projects.")] string groupId,
		CancellationToken cancellationToken = default) =>
		RunEntityToolAsync(
			server,
			"Project group delete failed.",
			store => DeleteProjectGroupCoreAsync(store, groupId, cancellationToken),
			cancellationToken);

	public Task<CallToolResult> ProjectGroupAssignAsync(
		McpServer server,
		[NonEmpty, Description("ID of the target project group.")] string groupId,
		[Description("Optional project ID or project identity to assign. Defaults to the current project when omitted.")] string? projectId = null,
		CancellationToken cancellationToken = default) =>
		RunScopedProjectGroupToolAsync(
			server,
			"Project group assign failed.",
			(store, scope) => AssignProjectGroupCoreAsync(store, scope, groupId, projectId, cancellationToken),
			cancellationToken);

	public Task<CallToolResult> ProjectGroupUnassignAsync(
		McpServer server,
		[Description("Optional project ID or project identity to unassign. Defaults to the current project when omitted.")] string? projectId = null,
		CancellationToken cancellationToken = default) =>
		RunScopedProjectGroupToolAsync(
			server,
			"Project group unassign failed.",
			(store, scope) => UnassignProjectGroupCoreAsync(store, scope, projectId, cancellationToken),
			cancellationToken);

	private async Task<CallToolResult> RunScopedProjectGroupToolAsync(
		McpServer server,
		string fallback,
		Func<HttpStore, Scope, Task<JsonObject>> operation,
		CancellationToken cancellationToken)
	{
		try
		{
			var scope = await ResolveScopeAsync(server, cancellationToken);
			using var lease = await OpenStoreAsync(scope, cancellationToken);
			return Result(await operation(lease.Store, scope));
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			return Failure(exception.Message, fallback, fallback);
		}
	}

	private static async Task<JsonObject> ListProjectGroupsCoreAsync(HttpStore store, CancellationToken cancellationToken)
	{
		var groups = await store.ListProjectGroupsAsync(cancellationToken);
		return McpJson.Object(("groups", groups));
	}

	private static async Task<JsonObject> CreateProjectGroupCoreAsync(
		HttpStore store,
		string? name,
		string? description,
		string? color,
		string? icon,
		int? sortOrder,
		string? parentGroupId,
		CancellationToken cancellationToken)
	{
		CreateProjectGroupRpcRequest request;
		try
		{
			request = new CreateProjectGroupRpcRequest
			{
				Name = ProjectGroupContract.NormalizeName(name),
				Description = ProjectGroupContract.NormalizeDescription(description),
				Color = ProjectGroupContract.NormalizeColor(color),
				Icon = ProjectGroupContract.NormalizeIcon(icon),
				SortOrder = sortOrder ?? 0,
				ParentGroupId = ProjectGroupContract.NormalizeParentGroupId(parentGroupId),
			};
		}
		catch (ProjectGroupException exception)
		{
			throw new ToolInputException(exception.Message);
		}

		var group = await store.CreateProjectGroupAsync(request, cancellationToken);
		return McpJson.Object(("group", group));
	}

	private static async Task<JsonObject> EditProjectGroupCoreAsync(
		HttpStore store,
		string? groupId,
		string? name,
		string? description,
		bool clearDescription,
		string? color,
		string? icon,
		int? sortOrder,
		string? parentGroupId,
		bool clearParentGroup,
		CancellationToken cancellationToken)
	{
		var normalizedGroupId = RequireProjectGroupId(groupId);
		if (clearParentGroup && parentGroupId is not null)
		{
			throw new ToolInputException("Cannot set both parentGroupId and clearParentGroup.");
		}

		EditProjectGroupRpcRequest request;
		try
		{
			request = new EditProjectGroupRpcRequest
			{
				GroupId = normalizedGroupId,
				Name = name is null ? null : ProjectGroupContract.NormalizeName(name),
				Description = description,
				ClearDescription = clearDescription,
				Color = color is null ? null : ProjectGroupContract.NormalizeColor(color),
				Icon = icon is null ? null : ProjectGroupContract.NormalizeIcon(icon),
				SortOrder = sortOrder,
				ParentGroupId = ProjectGroupContract.NormalizeParentGroupId(parentGroupId),
				ClearParentGroup = clearParentGroup,
			};
		}
		catch (ProjectGroupException exception)
		{
			throw new ToolInputException(exception.Message);
		}

		var group = await store.EditProjectGroupAsync(request, cancellationToken);
		return McpJson.Object(("group", group));
	}

	private static async Task<JsonObject> DeleteProjectGroupCoreAsync(
		HttpStore store,
		string? groupId,
		CancellationToken cancellationToken)
	{
		var normalizedGroupId = RequireProjectGroupId(groupId);
		var result = await store.DeleteProjectGroupAsync(normalizedGroupId, cancellationToken);
		return McpJson.Object(("groupId", result.GroupId), ("removed", result.Removed));
	}

	private static async Task<JsonObject> AssignProjectGroupCoreAsync(
		HttpStore store,
		Scope scope,
		string? groupId,
		string? projectId,
		CancellationToken cancellationToken)
	{
		var normalizedGroupId = RequireProjectGroupId(groupId);
		var targetProject = ResolveProjectGroupTargetProject(projectId, scope);
		var group = await store.AssignProjectGroupAsync(normalizedGroupId, targetProject, cancellationToken);
		return McpJson.Object(("group", group));
	}

	private static async Task<JsonObject> UnassignProjectGroupCoreAsync(
		HttpStore store,
		Scope scope,
		string? projectId,
		CancellationToken cancellationToken)
	{
		var targetProject = ResolveProjectGroupTargetProject(projectId, scope);
		var result = await store.UnassignProjectGroupAsync(targetProject, cancellationToken);
		return McpJson.Object(("projectId", result.ProjectId), ("removed", result.Removed));
	}

	private static string RequireProjectGroupId(string? groupId)
	{
		if (string.IsNullOrWhiteSpace(groupId))
		{
			throw new ToolInputException("Project group ID is required.");
		}

		return groupId.Trim();
	}

	private static string ResolveProjectGroupTargetProject(string? projectId, Scope scope)
	{
		if (projectId is null)
		{
			return scope.ProjectIdentity;
		}

		if (string.IsNullOrWhiteSpace(projectId))
		{
			throw new ToolInputException("Project identity must be a non-empty string when provided.");
		}

		return projectId.Trim();
	}
}
