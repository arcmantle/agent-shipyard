using System.Text.Json.Nodes;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IProspectorSettingsStore"/> on one data source.</summary>
public sealed class PostgresProspectorSettingsStore(NpgsqlDataSource dataSource) : IProspectorSettingsStore
{
	public Task<JsonObject> GetAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		ProspectorSettingsStore.GetAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<JsonObject> SetAsync(string tenantId, string? projectIdentity, JsonNode? settings, CancellationToken cancellationToken) =>
		ProspectorSettingsStore.SetAsync(dataSource, tenantId, projectIdentity, settings, cancellationToken);
}
