using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Workspaces;

internal static class WorkspaceRpcHandlers
{
	public static RpcMethodRegistry AddWorkspaceMethods(this RpcMethodRegistry registry) =>
		registry.Add(WorkspaceRpc.InitializeMethod, async call =>
			await call.Stores.Workspaces.InitializeAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken));
}
