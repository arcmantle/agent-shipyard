using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class IssueCommentRpcHandlers
{
	public static RpcMethodRegistry AddIssueCommentMethods(this RpcMethodRegistry registry) => registry
		.Add(IssueCommentRpc.CreateMethod, async call => await EntityStore.CreateIssueCommentAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<CreateIssueCommentRequest>(call, IssueCommentRpc.CreateMethod), call.CancellationToken))
		.Add(IssueCommentRpc.UpdateMethod, async call => await EntityStore.UpdateIssueCommentAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<UpdateIssueCommentRequest>(call, IssueCommentRpc.UpdateMethod), call.CancellationToken))
		.Add(IssueCommentRpc.DeleteMethod, async call => await EntityStore.DeleteIssueCommentAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			RelationRpcHandlers.Read<DeleteIssueCommentRequest>(call, IssueCommentRpc.DeleteMethod), call.CancellationToken))
		.Add(IssueCommentRpc.ListMethod, async call => await EntityStore.ListIssueCommentsAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListIssueCommentsRequest>(call, IssueCommentRpc.ListMethod), call.CancellationToken))
		.Add(IssueCommentRpc.ListHistoryMethod, async call => await EntityStore.ListIssueCommentHistoryAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			RelationRpcHandlers.Read<ListIssueCommentHistoryRequest>(call, IssueCommentRpc.ListHistoryMethod).CommentId, call.CancellationToken));
}
