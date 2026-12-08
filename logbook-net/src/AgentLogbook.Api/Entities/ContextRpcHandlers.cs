using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class ContextRpcHandlers
{
	public static RpcMethodRegistry AddContextMethods(this RpcMethodRegistry registry) => registry
		.Add(ContextRpc.ListMethod, async call => await EntityStore.ListContextsAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ContextRpc.GetDetailsMethod, async call => await EntityStore.GetContextDetailsAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<GetContextDetailsRequest>(call, ContextRpc.GetDetailsMethod), call.CancellationToken))
		.Add(ContextRpc.GetDirectoryMethod, async call => await EntityStore.GetContextDirectoryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ContextRpc.QueryDirectoryMethod, async call => await EntityStore.QueryContextDirectoryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<QueryContextDirectoryRequest>(call, ContextRpc.QueryDirectoryMethod), call.CancellationToken))
		.Add(ContextRpc.UpsertMethod, async call => await EntityStore.UpsertContextAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<UpsertContextRequest>(call, ContextRpc.UpsertMethod), call.CancellationToken))
		.Add(ContextRpc.DefineTermMethod, async call => await EntityStore.DefineContextTermAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<DefineContextTermRequest>(call, ContextRpc.DefineTermMethod), call.CancellationToken))
		.Add(ContextRpc.ForgetTermMethod, async call => await EntityStore.ForgetContextTermAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<ForgetContextTermRequest>(call, ContextRpc.ForgetTermMethod), call.CancellationToken))
		.Add(ContextRpc.MaterializeMethod, async call => await EntityStore.MaterializeContextRevisionAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<MaterializeContextRevisionRequest>(call, ContextRpc.MaterializeMethod), call.CancellationToken))
		.Add(ContextRpc.MaterializeTermMethod, async call => await EntityStore.MaterializeContextTermRevisionAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, RelationRpcHandlers.Read<MaterializeContextTermRevisionRequest>(call, ContextRpc.MaterializeTermMethod), call.CancellationToken))
		.Add(ContextRpc.RestoreMethod, async call => await EntityStore.RestoreContextRevisionAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<RestoreContextRevisionRequest>(call, ContextRpc.RestoreMethod), call.CancellationToken))
		.Add(ContextRpc.RestoreTermMethod, async call => await EntityStore.RestoreContextTermRevisionAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName, RelationRpcHandlers.Read<RestoreContextTermRevisionRequest>(call, ContextRpc.RestoreTermMethod), call.CancellationToken));
}
