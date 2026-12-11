using System.Text.Json.Nodes;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>ProspectorSettingsStore</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IProspectorSettingsStore
{
	Task<JsonObject> GetAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken = default);
	Task<JsonObject> SetAsync(string tenantId, string? projectIdentity, JsonNode? settings, CancellationToken cancellationToken = default);
}
