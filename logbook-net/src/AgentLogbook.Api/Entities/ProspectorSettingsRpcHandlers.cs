using System.Text.Json.Nodes;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Storage.Postgres.ProjectSettings;

namespace AgentLogbook.Api.Entities;

internal static class ProspectorSettingsRpcHandlers
{
	// The settings belong to the current project, so both methods resolve the project identity of the request.
	public static RpcMethodRegistry AddProspectorSettingsMethods(this RpcMethodRegistry registry) => registry
		.Add(ProspectorSettingsRpc.GetMethod, async call => await ProspectorSettingsStore.GetAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity, call.CancellationToken))
		.Add(ProspectorSettingsRpc.SetMethod, async call => await ProspectorSettingsStore.SetAsync(
			call.DataSource, call.Identity.TenantId, call.ProjectIdentity,
			call.Params is { } parameters ? JsonNode.Parse(parameters.GetRawText()) : null, call.CancellationToken));
}
