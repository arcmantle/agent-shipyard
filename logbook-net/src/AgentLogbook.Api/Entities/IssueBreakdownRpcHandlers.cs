using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class IssueBreakdownRpcHandlers
{
	public static RpcMethodRegistry AddIssueBreakdownMethods(this RpcMethodRegistry registry) => registry
		.Add(IssueBreakdownRpc.CreateMethod, async call => await EntityStore.CreateIssueBreakdownDraftAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<CreateIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.CreateMethod), call.CancellationToken))
		.Add(IssueBreakdownRpc.GetMethod, async call => await EntityStore.GetIssueBreakdownDraftAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.GetMethod).DraftId, call.CancellationToken))
		.Add(IssueBreakdownRpc.GetLatestMethod, async call => await EntityStore.GetLatestIssueBreakdownDraftAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetLatestIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.GetLatestMethod).TargetId, call.CancellationToken))
		.Add(IssueBreakdownRpc.ApproveMethod, async call => await EntityStore.ApproveIssueBreakdownDraftAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<ApproveIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.ApproveMethod), call.CancellationToken));
}
