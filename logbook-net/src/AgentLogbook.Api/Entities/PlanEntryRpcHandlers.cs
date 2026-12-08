using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class PlanEntryRpcHandlers
{
	public static RpcMethodRegistry AddPlanEntryMethods(this RpcMethodRegistry registry) => registry
		.Add(PlanEntryRpc.CreateMethod, async call => await EntityStore.CreatePlanEntryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<CreatePlanEntryRequest>(call, PlanEntryRpc.CreateMethod), call.CancellationToken))
		.Add(PlanEntryRpc.GetMethod, async call => await EntityStore.GetPlanEntryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetPlanEntryRequest>(call, PlanEntryRpc.GetMethod).EntryId ?? "undefined", call.CancellationToken))
		.Add(PlanEntryRpc.UpdateMethod, async call => await EntityStore.UpdatePlanEntryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<UpdatePlanEntryRequest>(call, PlanEntryRpc.UpdateMethod), call.CancellationToken))
		.Add(PlanEntryRpc.DeleteMethod, async call => await EntityStore.DeletePlanEntryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<DeletePlanEntryRequest>(call, PlanEntryRpc.DeleteMethod), call.CancellationToken))
		.Add(PlanEntryRpc.LinkMethod, async call => await EntityStore.LinkPlanEntryEntityAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<PlanEntryLinkRequest>(call, PlanEntryRpc.LinkMethod), call.CancellationToken))
		.Add(PlanEntryRpc.UnlinkMethod, async call => await EntityStore.UnlinkPlanEntryEntityAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<PlanEntryLinkRequest>(call, PlanEntryRpc.UnlinkMethod), call.CancellationToken))
		.Add(PlanEntryRpc.ListMethod, async call => await EntityStore.ListPlanEntriesAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntriesRequest>(call, PlanEntryRpc.ListMethod).PlanId, call.CancellationToken))
		.Add(PlanEntryRpc.ListPageMethod, async call => await EntityStore.ListPlanEntryPageAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntryPageRequest>(call, PlanEntryRpc.ListPageMethod), call.CancellationToken))
		.Add(PlanEntryRpc.ListHistoryMethod, async call => await EntityStore.ListPlanEntryHistoryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListPlanEntryHistoryRequest>(call, PlanEntryRpc.ListHistoryMethod).EntryId, call.CancellationToken))
		.Add(PlanEntryRpc.ConfirmPlanMethod, async call => await EntityStore.ConfirmPlanAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<ConfirmPlanRequest>(call, PlanEntryRpc.ConfirmPlanMethod), call.CancellationToken));
}
