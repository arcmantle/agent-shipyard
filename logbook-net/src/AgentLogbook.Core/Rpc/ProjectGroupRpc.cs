using System.Text.Json.Serialization;

namespace AgentLogbook.Core.Rpc;

/// <summary>The JSON-RPC method names for tenant-scoped project group CRUD and project membership operations.</summary>
public static class ProjectGroupRpc
{
	public const string ListMethod = "listProjectGroups";
	public const string CreateMethod = "createProjectGroup";
	public const string EditMethod = "editProjectGroup";
	public const string DeleteMethod = "deleteProjectGroup";
	public const string AssignMethod = "assignProjectGroup";
	public const string UnassignMethod = "unassignProjectGroup";
}

/// <summary>Wire request for <see cref="ProjectGroupRpc.CreateMethod"/>.</summary>
public sealed record CreateProjectGroupRpcRequest
{
	public string? Name { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Description { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Color { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Icon { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? SortOrder { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ParentGroupId { get; init; }
}

/// <summary>Wire request for <see cref="ProjectGroupRpc.EditMethod"/>.</summary>
public sealed record EditProjectGroupRpcRequest
{
	public string? GroupId { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Name { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Description { get; init; }

	public bool ClearDescription { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Color { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? Icon { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? SortOrder { get; init; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public string? ParentGroupId { get; init; }

	public bool ClearParentGroup { get; init; }
}

/// <summary>Wire request for <see cref="ProjectGroupRpc.DeleteMethod"/>.</summary>
public sealed record DeleteProjectGroupRpcRequest(string? GroupId);

/// <summary>Wire result for <see cref="ProjectGroupRpc.DeleteMethod"/>.</summary>
public sealed record DeleteProjectGroupResult(string GroupId, bool Removed);

/// <summary>Wire request for <see cref="ProjectGroupRpc.AssignMethod"/>.</summary>
public sealed record AssignProjectGroupRpcRequest(string? GroupId, string? ProjectId);

/// <summary>Wire request for <see cref="ProjectGroupRpc.UnassignMethod"/>.</summary>
public sealed record UnassignProjectGroupRpcRequest(string? ProjectId);

/// <summary>Wire result for <see cref="ProjectGroupRpc.UnassignMethod"/>.</summary>
public sealed record UnassignProjectGroupResult(string ProjectId, bool Removed);
