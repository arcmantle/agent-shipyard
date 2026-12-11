using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class PlanEntryRpcHandlers
{
	public static RpcMethodRegistry AddPlanEntryMethods(this RpcMethodRegistry registry) => registry
		.Add(PlanEntryRpc.CreateMethod, async call => await call.Stores.Entities.CreatePlanEntryAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<CreatePlanEntryRequest>(call, PlanEntryRpc.CreateMethod), call.CancellationToken))
		.Add(PlanEntryRpc.GetMethod, async call => await call.Stores.Entities.GetPlanEntryAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetPlanEntryRequest>(call, PlanEntryRpc.GetMethod).EntryId ?? "undefined", call.CancellationToken))
		.Add(PlanEntryRpc.UpdateMethod, async call => await call.Stores.Entities.UpdatePlanEntryAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<UpdatePlanEntryRequest>(call, PlanEntryRpc.UpdateMethod), call.CancellationToken))
		.Add(PlanEntryRpc.DeleteMethod, async call => await call.Stores.Entities.DeletePlanEntryAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<DeletePlanEntryRequest>(call, PlanEntryRpc.DeleteMethod), call.CancellationToken))
		.Add(PlanEntryRpc.LinkMethod, async call => await call.Stores.Entities.LinkPlanEntryEntityAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<PlanEntryLinkRequest>(call, PlanEntryRpc.LinkMethod), call.CancellationToken))
		.Add(PlanEntryRpc.UnlinkMethod, async call => await call.Stores.Entities.UnlinkPlanEntryEntityAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<PlanEntryLinkRequest>(call, PlanEntryRpc.UnlinkMethod), call.CancellationToken))
		.Add(PlanEntryRpc.ListMethod, async call => await call.Stores.Entities.ListPlanEntriesAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntriesRequest>(call, PlanEntryRpc.ListMethod).PlanId, call.CancellationToken))
		.Add(PlanEntryRpc.ListPageMethod, async call => await call.Stores.Entities.ListPlanEntryPageAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntryPageRequest>(call, PlanEntryRpc.ListPageMethod), call.CancellationToken))
		.Add(PlanEntryRpc.ListHistoryMethod, async call => await call.Stores.Entities.ListPlanEntryHistoryAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntryHistoryRequest>(call, PlanEntryRpc.ListHistoryMethod).EntryId, call.CancellationToken))
		.Add(PlanEntryRpc.ConfirmPlanMethod, async call => await call.Stores.Entities.ConfirmPlanAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<ConfirmPlanRequest>(call, PlanEntryRpc.ConfirmPlanMethod), call.CancellationToken));
}
