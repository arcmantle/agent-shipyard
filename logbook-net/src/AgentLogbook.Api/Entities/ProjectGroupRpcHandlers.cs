using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Json;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class ProjectGroupRpcHandlers
{
	public static RpcMethodRegistry AddProjectGroupMethods(this RpcMethodRegistry registry) => registry
		.Add(ProjectGroupRpc.ListMethod, async call =>
			await call.Stores.ProjectGroups.ListAsync(call.Identity.TenantId, call.CancellationToken))
		.Add(ProjectGroupRpc.CreateMethod, async call =>
		{
			var request = ReadRequired<CreateProjectGroupRpcRequest>(call, ProjectGroupRpc.CreateMethod);
			var normalized = new CreateProjectGroupRequest
			{
				Name = ProjectGroupContract.NormalizeName(request.Name),
				Description = ProjectGroupContract.NormalizeDescription(request.Description),
				Color = ProjectGroupContract.NormalizeColor(request.Color),
				Icon = ProjectGroupContract.NormalizeIcon(request.Icon),
				SortOrder = request.SortOrder ?? 0,
				ParentGroupId = ProjectGroupContract.NormalizeParentGroupId(request.ParentGroupId),
			};
			return await call.Stores.ProjectGroups.CreateAsync(call.Identity.TenantId, normalized, call.CancellationToken);
		})
		.Add(ProjectGroupRpc.EditMethod, async call =>
		{
			var request = ReadRequired<EditProjectGroupRpcRequest>(call, ProjectGroupRpc.EditMethod);
			var groupId = RequireGroupId(request.GroupId);
			if (request.ClearParentGroup && request.ParentGroupId is not null)
			{
				throw new ProjectGroupException("Cannot set both parentGroupId and clearParentGroup.");
			}

			var normalized = new EditProjectGroupRequest
			{
				Name = request.Name is null ? null : ProjectGroupContract.NormalizeName(request.Name),
				Description = request.Description,
				ClearDescription = request.ClearDescription,
				Color = request.Color is null ? null : ProjectGroupContract.NormalizeColor(request.Color),
				Icon = request.Icon is null ? null : ProjectGroupContract.NormalizeIcon(request.Icon),
				SortOrder = request.SortOrder,
				ParentGroupId = ProjectGroupContract.NormalizeParentGroupId(request.ParentGroupId),
				ClearParentGroup = request.ClearParentGroup,
			};
			return await call.Stores.ProjectGroups.EditAsync(call.Identity.TenantId, groupId, normalized, call.CancellationToken);
		})
		.Add(ProjectGroupRpc.DeleteMethod, async call =>
		{
			var request = ReadRequired<DeleteProjectGroupRpcRequest>(call, ProjectGroupRpc.DeleteMethod);
			var groupId = RequireGroupId(request.GroupId);
			var removed = await call.Stores.ProjectGroups.DeleteAsync(call.Identity.TenantId, groupId, call.CancellationToken);
			return new DeleteProjectGroupResult(groupId, removed);
		})
		.Add(ProjectGroupRpc.AssignMethod, async call =>
		{
			var request = ReadRequired<AssignProjectGroupRpcRequest>(call, ProjectGroupRpc.AssignMethod);
			var groupId = RequireGroupId(request.GroupId);
			var projectIdentity = RequireProjectIdentity(request.ProjectId, call.ProjectIdentity);
			return await call.Stores.ProjectGroups.AssignProjectAsync(call.Identity.TenantId, groupId, projectIdentity, call.CancellationToken);
		})
		.Add(ProjectGroupRpc.UnassignMethod, async call =>
		{
			var request = ReadRequired<UnassignProjectGroupRpcRequest>(call, ProjectGroupRpc.UnassignMethod);
			var projectIdentity = RequireProjectIdentity(request.ProjectId, call.ProjectIdentity);
			var removed = await call.Stores.ProjectGroups.UnassignProjectAsync(call.Identity.TenantId, projectIdentity, call.CancellationToken);
			return new UnassignProjectGroupResult(projectIdentity, removed);
		});

	private static T ReadRequired<T>(RpcCall call, string method)
	{
		if (call.Params is not { ValueKind: JsonValueKind.Object } parameters)
		{
			throw new ProjectGroupException($"Invalid parameters for {method}.");
		}

		try
		{
			return JsonTypes.Deserialize<T>(parameters, RpcWire.JsonOptions)
				?? throw new ProjectGroupException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new ProjectGroupException($"Invalid parameters for {method}.");
		}
	}

	private static string RequireGroupId(string? groupId)
	{
		if (string.IsNullOrWhiteSpace(groupId))
		{
			throw new ProjectGroupException("Project group ID is required.");
		}

		return groupId.Trim();
	}

	private static string RequireProjectIdentity(string? requestedProjectId, string? headerProjectIdentity)
	{
		var candidate = !string.IsNullOrWhiteSpace(requestedProjectId)
			? requestedProjectId.Trim()
			: headerProjectIdentity?.Trim();
		if (string.IsNullOrWhiteSpace(candidate))
		{
			throw new ProjectGroupException("Project identity is required.");
		}

		return candidate;
	}
}
