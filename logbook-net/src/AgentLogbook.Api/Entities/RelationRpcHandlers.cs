using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Entities;

internal static class RelationRpcHandlers
{
	public static RpcMethodRegistry AddRelationMethods(this RpcMethodRegistry registry) => registry
		.Add(RelationRpc.LinkMethod, async call => await call.Stores.Entities.LinkAsync(call.Identity.TenantId, call.ProjectIdentity, call.Identity.UserName,
			Read<RelationRequest>(call, RelationRpc.LinkMethod), call.CancellationToken))
		.Add(RelationRpc.UnlinkMethod, async call => await call.Stores.Entities.UnlinkAsync(call.Identity.TenantId, call.ProjectIdentity,
			Read<RelationRequest>(call, RelationRpc.UnlinkMethod), call.CancellationToken))
		.Add(RelationRpc.QueryMethod, async call => await call.Stores.Entities.QueryRelationsAsync(call.Identity.TenantId, call.ProjectIdentity,
			Read<QueryEntityRelationsRequest>(call, RelationRpc.QueryMethod), call.CancellationToken));

	internal static T Read<T>(RpcCall call, string method)
	{
		try
		{
			return (call.Params is { ValueKind: not JsonValueKind.Null } parameters
				? parameters.Deserialize<T>(RpcWire.JsonOptions)
				: JsonSerializer.Deserialize<T>("{}", RpcWire.JsonOptions))
				?? throw new EntityException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new EntityException($"Invalid parameters for {method}.");
		}
	}
}
