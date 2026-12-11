using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class ContextRpcHandlers
{
	public static RpcMethodRegistry AddContextMethods(this RpcMethodRegistry registry) => registry
		.Add(ContextRpc.ListMethod, async call => await call.Stores.Entities.ListContextsAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ContextRpc.GetDetailsMethod, async call => await call.Stores.Entities.GetContextDetailsAsync(call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<GetContextDetailsRequest>(call, ContextRpc.GetDetailsMethod), call.CancellationToken))
		.Add(ContextRpc.GetDirectoryMethod, async call => await call.Stores.Entities.GetContextDirectoryAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ContextRpc.QueryDirectoryMethod, async call => await call.Stores.Entities.QueryContextDirectoryAsync(call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<QueryContextDirectoryRequest>(call, ContextRpc.QueryDirectoryMethod), call.CancellationToken))
		.Add(ContextRpc.UpsertMethod, async call => await call.Stores.Entities.UpsertContextAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<UpsertContextRequest>(call, ContextRpc.UpsertMethod), call.CancellationToken))
		.Add(ContextRpc.DefineTermMethod, async call => await call.Stores.Entities.DefineContextTermAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<DefineContextTermRequest>(call, ContextRpc.DefineTermMethod), call.CancellationToken))
		.Add(ContextRpc.ForgetTermMethod, async call => await call.Stores.Entities.ForgetContextTermAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<ForgetContextTermRequest>(call, ContextRpc.ForgetTermMethod), call.CancellationToken))
		.Add(ContextRpc.MaterializeMethod, async call => await call.Stores.Entities.MaterializeContextRevisionAsync(call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<MaterializeContextRevisionRequest>(call, ContextRpc.MaterializeMethod), call.CancellationToken))
		.Add(ContextRpc.MaterializeTermMethod, async call => await call.Stores.Entities.MaterializeContextTermRevisionAsync(call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<MaterializeContextTermRevisionRequest>(call, ContextRpc.MaterializeTermMethod), call.CancellationToken))
		.Add(ContextRpc.RestoreMethod, async call => await call.Stores.Entities.RestoreContextRevisionAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<RestoreContextRevisionRequest>(call, ContextRpc.RestoreMethod), call.CancellationToken))
		.Add(ContextRpc.RestoreTermMethod, async call => await call.Stores.Entities.RestoreContextTermRevisionAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<RestoreContextTermRevisionRequest>(call, ContextRpc.RestoreTermMethod), call.CancellationToken));
}
