using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class IssueBreakdownRpcHandlers
{
	public static RpcMethodRegistry AddIssueBreakdownMethods(this RpcMethodRegistry registry) => registry
		.Add(IssueBreakdownRpc.CreateMethod, async call => await call.Stores.Entities.CreateIssueBreakdownDraftAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<CreateIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.CreateMethod), call.CancellationToken))
		.Add(IssueBreakdownRpc.GetMethod, async call => await call.Stores.Entities.GetIssueBreakdownDraftAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.GetMethod).DraftId, call.CancellationToken))
		.Add(IssueBreakdownRpc.GetLatestMethod, async call => await call.Stores.Entities.GetLatestIssueBreakdownDraftAsync(call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<GetLatestIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.GetLatestMethod).TargetId, call.CancellationToken))
		.Add(IssueBreakdownRpc.ApproveMethod, async call => await call.Stores.Entities.ApproveIssueBreakdownDraftAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<ApproveIssueBreakdownDraftRequest>(call, IssueBreakdownRpc.ApproveMethod), call.CancellationToken));
}
