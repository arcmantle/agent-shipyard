using System.Text.Json;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Orchestration;

internal static class OrchestrationRpcHandlers
{
	public static RpcMethodRegistry AddOrchestrationMethods(this RpcMethodRegistry registry) => registry
		.Add(OrchestrationRpc.StartRunMethod, async call => await call.Stores.Orchestrations.StartRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<StartOrchestrationRunRequest>(call, OrchestrationRpc.StartRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.UpdateRunMethod, async call => await call.Stores.Orchestrations.UpdateRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<UpdateOrchestrationRunRequest>(call, OrchestrationRpc.UpdateRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.FinishRunMethod, async call => await call.Stores.Orchestrations.FinishRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<FinishOrchestrationRunRequest>(call, OrchestrationRpc.FinishRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.StopRunMethod, async call => await call.Stores.Orchestrations.StopRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<StopOrchestrationRunRequest>(call, OrchestrationRpc.StopRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.StartSubRunMethod, async call => await call.Stores.Orchestrations.StartSubRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<StartOrchestrationSubRunRequest>(call, OrchestrationRpc.StartSubRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.FinishSubRunMethod, async call => await call.Stores.Orchestrations.FinishSubRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			call.Identity.UserName,
			Read<FinishOrchestrationSubRunRequest>(call, OrchestrationRpc.FinishSubRunMethod),
			call.CancellationToken))
		.Add(OrchestrationRpc.GetRunMethod, async call => await call.Stores.Orchestrations.GetRunAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			Read<OrchestrationRunIdRequest>(call, OrchestrationRpc.GetRunMethod).RunId ?? string.Empty,
			call.CancellationToken))
		.Add(OrchestrationRpc.ListRunsMethod, async call => await call.Stores.Orchestrations.ListRunsAsync(
			call.Identity.TenantId,
			call.ProjectIdentity,
			Read<ListOrchestrationRunsRequest>(call, OrchestrationRpc.ListRunsMethod),
			call.CancellationToken));

	private static T Read<T>(RpcCall call, string method)
	{
		try
		{
			return (call.Params is { ValueKind: not JsonValueKind.Null } parameters
				? parameters.Deserialize<T>(RpcWire.JsonOptions)
				: JsonSerializer.Deserialize<T>("{}", RpcWire.JsonOptions))
				?? throw new OrchestrationException($"Invalid parameters for {method}.");
		}
		catch (JsonException)
		{
			throw new OrchestrationException($"Invalid parameters for {method}.");
		}
	}
}
