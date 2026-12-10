using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.Synchronize;

namespace AgentLogbook.Api.Entities;

internal static class SynchronizeRpcHandlers
{
	// The three methods work on the whole tenant of the login, so they do not resolve a project.
	public static RpcMethodRegistry AddSynchronizeMethods(this RpcMethodRegistry registry) => registry
		.Add(SynchronizeRpc.ExportCanonicalChainsMethod, async call => await CanonicalChainStore.ExportAsync(call.DataSource, call.Identity.TenantId, call.CancellationToken))
		.Add(SynchronizeRpc.ImportCanonicalChainsMethod, async call => await CanonicalChainStore.ImportAsync(
			call.DataSource, call.Identity.TenantId,
			RelationRpcHandlers.Read<ImportCanonicalChainsRequest>(call, SynchronizeRpc.ImportCanonicalChainsMethod).Bundle
				?? throw new SynchronizeException($"Invalid parameters for {SynchronizeRpc.ImportCanonicalChainsMethod}."),
			call.CancellationToken))
		.Add(SynchronizeRpc.GetHistoryDiagnosticsMethod, async call => await CanonicalChainStore.GetHistoryDiagnosticsAsync(call.DataSource, call.Identity.TenantId, call.CancellationToken));
}
