using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Api.Entities;

internal static class SynchronizeRpcHandlers
{
	// The three methods work on the whole tenant of the login, so they do not resolve a project.
	public static RpcMethodRegistry AddSynchronizeMethods(this RpcMethodRegistry registry) => registry
		.Add(SynchronizeRpc.ExportCanonicalChainsMethod, async call => await call.Stores.CanonicalChains.ExportAsync(call.Identity.TenantId, call.CancellationToken))
		.Add(SynchronizeRpc.ImportCanonicalChainsMethod, async call => await call.Stores.CanonicalChains.ImportAsync(call.Identity.TenantId,
			RelationRpcHandlers.Read<ImportCanonicalChainsRequest>(call, SynchronizeRpc.ImportCanonicalChainsMethod).Bundle
				?? throw new SynchronizeException($"Invalid parameters for {SynchronizeRpc.ImportCanonicalChainsMethod}."),
			call.CancellationToken))
		.Add(SynchronizeRpc.GetHistoryDiagnosticsMethod, async call => await call.Stores.CanonicalChains.GetHistoryDiagnosticsAsync(call.Identity.TenantId, call.CancellationToken));
}
