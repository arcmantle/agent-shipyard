using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class SearchRpcHandlers
{
	// Search is always available on this host. This host keeps no search diagnostics, so a call always reads an empty list.
	private static readonly SearchCapability Available = new("available");

	public static RpcMethodRegistry AddSearchMethods(this RpcMethodRegistry registry) => registry
		.Add(SearchRpc.CapabilityMethod, _ => Task.FromResult<object?>(Available))
		.Add(SearchRpc.DiagnosticsMethod, _ => Task.FromResult<object?>(Array.Empty<object>()))
		.Add(SearchRpc.SearchMethod, async call => await call.Stores.Entities.SearchAsync(call.Identity.TenantId, call.ProjectIdentity, SearchRequest.TryRead(call.Params), call.CancellationToken));
}
