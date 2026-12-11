using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class TenantAdminRpcHandlers
{
	// Each method acts on the tenant of the login only. A request that names another tenant gets the "own tenant" error.
	public static RpcMethodRegistry AddTenantAdminMethods(this RpcMethodRegistry registry) => registry
		.Add(TenantAdminRpc.ListMethod, async call => await call.Stores.Tenants.ListAsync(call.Identity.TenantId, call.CancellationToken))
		.Add(TenantAdminRpc.DeleteMethod, async call => await call.Stores.Tenants.DeleteAsync(call.Identity.TenantId, RelationRpcHandlers.Read<DeleteTenantRequest>(call, TenantAdminRpc.DeleteMethod).TenantId, call.CancellationToken))
		.Add(TenantAdminRpc.RenameMethod, async call =>
		{
			var request = RelationRpcHandlers.Read<RenameTenantRequest>(call, TenantAdminRpc.RenameMethod);
			return await call.Stores.Tenants.RenameAsync(call.Identity.TenantId, request.PreviousTenantId, request.NewTenantId, call.CancellationToken);
		});
}
