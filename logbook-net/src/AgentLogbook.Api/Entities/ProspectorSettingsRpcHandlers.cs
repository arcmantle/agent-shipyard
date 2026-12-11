using System.Text.Json.Nodes;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.ProjectSettings;

namespace AgentLogbook.Api.Entities;

internal static class ProspectorSettingsRpcHandlers
{
	// The settings belong to the current project, so both methods resolve the project identity of the request.
	public static RpcMethodRegistry AddProspectorSettingsMethods(this RpcMethodRegistry registry) => registry
		.Add(ProspectorSettingsRpc.GetMethod, async call => await call.Stores.ProspectorSettings.GetAsync(call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ProspectorSettingsRpc.SetMethod, async call => await call.Stores.ProspectorSettings.SetAsync(call.Identity.TenantId, call.ProjectIdentity,
			call.Params is { } parameters ? JsonNode.Parse(parameters.GetRawText()) : null, call.CancellationToken));
}
