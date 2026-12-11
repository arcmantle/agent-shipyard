using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class ProjectReadRpcHandlers
{
	public static RpcMethodRegistry AddProjectReadMethods(this RpcMethodRegistry registry) => registry
		.Add(ProjectReadRpc.ListAllRelationsMethod, async call => await call.Stores.Entities.ListAllRelationsAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ProjectReadRpc.ApplyRelationsMethod, async call => await call.Stores.Entities.ApplyRelationsAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ApplyRelationsRequest>(call, ProjectReadRpc.ApplyRelationsMethod).Relations
				?? throw new EntityException($"Invalid parameters for {ProjectReadRpc.ApplyRelationsMethod}."),
			call.CancellationToken))
		.Add(ProjectReadRpc.ListProjectAdrsMethod, async call => await call.Stores.Entities.ListProjectAdrsAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ProjectReadRpc.GetProjectDiscoveryMethod, async call => await call.Stores.Entities.GetProjectDiscoveryAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ProjectIdRequest>(call, ProjectReadRpc.GetProjectDiscoveryMethod).ProjectId, call.CancellationToken))
		.Add(ProjectReadRpc.GetProjectSummaryMethod, async call => await call.Stores.Entities.GetProjectSummaryAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ProjectIdRequest>(call, ProjectReadRpc.GetProjectSummaryMethod).ProjectId, call.CancellationToken))
		.Add(ProjectReadRpc.GetInitiativeDetailMethod, async call => await call.Stores.Entities.GetInitiativeDetailAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetInitiativeDetailRequest>(call, ProjectReadRpc.GetInitiativeDetailMethod).InitiativeId, call.CancellationToken))
		.Add(ProjectReadRpc.GetInitiativeTabMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<GetInitiativeTabRequest>(call, ProjectReadRpc.GetInitiativeTabMethod);
			return await call.Stores.Entities.GetInitiativeTabAsync(call.Identity.TenantId, call.ProjectIdentity, request.InitiativeId, request.Tab, call.CancellationToken);
		})
		.Add(ProjectReadRpc.GetSnapshotSignatureMethod, async call => await call.Stores.Entities.GetSnapshotSignatureAsync(call.Identity.TenantId, call.CancellationToken))
		.Add(SnapshotRpc.GetDatabaseSnapshotMethod, async call =>
		{
			// A project ID selects one project. Without it the snapshot is the current project, as in the TypeScript host.
			var projectId = RelationRpcHandlers.Read<ProjectIdRequest>(call, SnapshotRpc.GetDatabaseSnapshotMethod).ProjectId;
			return string.IsNullOrEmpty(projectId)
				? (object)await call.Stores.Entities.GetDatabaseSnapshotAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken)
				: await call.Stores.Entities.GetProjectSnapshotAsync(call.Identity.TenantId, call.ProjectIdentity, projectId, call.CancellationToken);
		})
		.Add(ProjectReadRpc.ListUsersMethod, async call => await call.Stores.Entities.ListUsersAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ProjectReadRpc.UpsertUserMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<UpsertUserRequest>(call, ProjectReadRpc.UpsertUserMethod);
			return await call.Stores.Entities.UpsertUserAsync(call.Identity.TenantId, call.ProjectIdentity,
				request.AuthenticationSubject ?? throw new EntityException($"Invalid parameters for {ProjectReadRpc.UpsertUserMethod}."),
				request.DisplayName, call.CancellationToken);
		});
}
