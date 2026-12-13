using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Workspaces;

namespace AgentLogbook.Api.Workspaces;

internal static class WorkspaceRpcHandlers
{
	public static RpcMethodRegistry AddWorkspaceMethods(this RpcMethodRegistry registry) =>
		registry.Add(WorkspaceRpc.InitializeMethod, async call =>
			await call.Stores.Workspaces.InitializeAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
			.Add(WorkspaceRpc.CreateProjectMethod, async call =>
				await call.Stores.Workspaces.CreateProjectAsync(
					call.Identity.TenantId,
					string.IsNullOrWhiteSpace(call.ProjectIdentity) ? throw new WorkspaceException("createProject needs a project name.") : call.ProjectIdentity,
					call.CancellationToken));
}
