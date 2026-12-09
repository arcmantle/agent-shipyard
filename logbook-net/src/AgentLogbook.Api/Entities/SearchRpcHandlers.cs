using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Api.Entities;

internal static class SearchRpcHandlers
{
	// Search is always available on this host. The TypeScript host keeps its search diagnostics in the store of one request, so a call
	// from another request always reads an empty list; this host keeps none.
	private static readonly SearchCapability Available = new("available");

	public static RpcMethodRegistry AddSearchMethods(this RpcMethodRegistry registry) => registry
		.Add(SearchRpc.CapabilityMethod, _ => Task.FromResult<object?>(Available))
		.Add(SearchRpc.DiagnosticsMethod, _ => Task.FromResult<object?>(Array.Empty<object>()))
		.Add(SearchRpc.SearchMethod, async call => await EntityStore.SearchAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, SearchRequest.TryRead(call.Params), call.CancellationToken));
}
