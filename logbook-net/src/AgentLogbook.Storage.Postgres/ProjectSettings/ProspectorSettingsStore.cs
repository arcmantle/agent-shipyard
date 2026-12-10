using System.Text.Json.Nodes;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ProjectSettings;

/// <summary>
/// The Prospector settings of the current project. Port of the TypeScript <c>pgProjectSettingsStore</c>: one row of <c>project_settings</c>
/// for each project, stored as JSON text. A project without a row has empty settings.
/// </summary>
public static class ProspectorSettingsStore
{
	public static Task<JsonObject> GetAsync(NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, async (connection, transaction, projectId) =>
		{
			var stored = await connection.QuerySingleOrDefaultAsync<string>(new CommandDefinition(
				"SELECT prospector_settings FROM project_settings WHERE tenant_id = @tenantId AND project_id = @projectId::uuid",
				new { tenantId, projectId }, transaction, cancellationToken: cancellationToken));
			return stored is null ? new JsonObject() : ProspectorSettingsRpc.ParseStored(stored);
		}, cancellationToken);

	/// <summary>Replaces the settings of the project and returns what was stored.</summary>
	public static Task<JsonObject> SetAsync(NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, JsonNode? settings, CancellationToken cancellationToken = default)
	{
		var normalized = ProspectorSettingsRpc.Normalize(settings, ProspectorSettingsRpc.SetMethod);
		var serialized = ProspectorSettingsRpc.Serialize(normalized);
		return RunAsync(dataSource, tenantId, projectIdentity, async (connection, transaction, projectId) =>
		{
			await connection.ExecuteAsync(new CommandDefinition(
				"""
				INSERT INTO project_settings (tenant_id, project_id, prospector_settings)
				VALUES (@tenantId, @projectId::uuid, @serialized)
				ON CONFLICT (tenant_id, project_id) DO UPDATE SET prospector_settings = EXCLUDED.prospector_settings
				""",
				new { tenantId, projectId, serialized }, transaction, cancellationToken: cancellationToken));
			return normalized;
		}, cancellationToken);
	}

	private static Task<JsonObject> RunAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		Func<NpgsqlConnection, NpgsqlTransaction, string, Task<JsonObject>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		return TenantTransaction.RunAsync(dataSource, tenantId, async (connection, transaction) =>
		{
			var projectId = await new TenantWorkspace(connection, transaction, tenantId, cancellationToken).ResolveCurrentProjectIdAsync(projectIdentity);
			return await work(connection, transaction, projectId);
		}, cancellationToken);
	}
}
