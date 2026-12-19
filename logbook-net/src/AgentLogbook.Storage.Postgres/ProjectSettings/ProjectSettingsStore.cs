using System.Globalization;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ProjectSettings;

/// <summary>
/// Generic per-project non-secret settings stored as one JSONB row per (tenant_id, project_id)
/// with revision and updated_at metadata.
/// </summary>
public static class ProjectSettingsStore
{
	public static Task<ProjectSettingsRecord> GetAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.GetAsync(), cancellationToken);

	public static Task<ProjectSettingsRecord> UpsertAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		ProjectSettingsDocument settings,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(settings);
		var normalized = ProjectSettingsContract.Normalize(settings);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.UpsertAsync(normalized), cancellationToken);
	}

	public static Task<ProjectSettingsRecord> ClearProviderAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string provider,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		var normalizedProvider = ProjectSettingsContract.NormalizeProvider(provider);
		return RunAsync(dataSource, tenantId, projectIdentity, timeProvider, session => session.ClearProviderAsync(normalizedProvider), cancellationToken);
	}

	private static Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		TimeProvider? timeProvider,
		Func<Session, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		var clock = timeProvider ?? TimeProvider.System;
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) =>
			{
				var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
				var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);
				return await work(new Session(connection, transaction, tenantId, projectId, clock, cancellationToken));
			},
			cancellationToken);
	}

	private sealed class SettingsRow
	{
		public string SettingsJson { get; init; } = "{}";
		public int Revision { get; init; }
		public string? UpdatedAt { get; init; }
	}

	private sealed class ClearLookupRow
	{
		public string SettingsJson { get; init; } = "{}";
		public int Revision { get; init; }
		public string? UpdatedAt { get; init; }
		public bool HasProvider { get; init; }
	}

	private sealed class Session(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		string projectId,
		TimeProvider clock,
		CancellationToken cancellationToken)
	{
		public async Task<ProjectSettingsRecord> GetAsync()
		{
			var row = await QuerySingleOrDefault<SettingsRow>(
				"""
				SELECT settings::text AS SettingsJson, revision AS Revision, updated_at AS UpdatedAt
				FROM project_settings
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid
				""",
				new { tenantId, projectId });

			return row is null
				? new ProjectSettingsRecord(projectId, ProjectSettingsDocument.Empty, 0, null)
				: new ProjectSettingsRecord(projectId, ProjectSettingsContract.ParseStored(row.SettingsJson), row.Revision, row.UpdatedAt);
		}

		public async Task<ProjectSettingsRecord> UpsertAsync(ProjectSettingsDocument normalized)
		{
			await LockProjectAsync();
			var serialized = ProjectSettingsContract.Serialize(normalized);
			var nowText = FormatTimestamp(clock.GetUtcNow());

			var row = await QuerySingle<SettingsRow>(
				"""
				INSERT INTO project_settings (tenant_id, project_id, settings, revision, updated_at)
				VALUES (@tenantId, @projectId::uuid, @serialized::jsonb, 1, @nowText)
				ON CONFLICT (tenant_id, project_id) DO UPDATE
				SET settings = EXCLUDED.settings,
					revision = project_settings.revision + 1,
					updated_at = EXCLUDED.updated_at
				RETURNING settings::text AS SettingsJson, revision AS Revision, updated_at AS UpdatedAt
				""",
				new { tenantId, projectId, serialized, nowText });

			return new ProjectSettingsRecord(projectId, normalized, row.Revision, row.UpdatedAt);
		}

		public async Task<ProjectSettingsRecord> ClearProviderAsync(string provider)
		{
			await LockProjectAsync();

			var existing = await QuerySingleOrDefault<ClearLookupRow>(
				"""
				SELECT settings::text AS SettingsJson,
					revision AS Revision,
					updated_at AS UpdatedAt,
					COALESCE((settings -> 'externalTrackers') ? @provider, false) AS HasProvider
				FROM project_settings
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid
				""",
				new { tenantId, projectId, provider });

			if (existing is null)
			{
				return new ProjectSettingsRecord(projectId, ProjectSettingsDocument.Empty, 0, null);
			}

			if (!existing.HasProvider)
			{
				return new ProjectSettingsRecord(
					projectId,
					ProjectSettingsContract.ParseStored(existing.SettingsJson),
					existing.Revision,
					existing.UpdatedAt);
			}

			var nowText = FormatTimestamp(clock.GetUtcNow());
			var updated = await QuerySingle<SettingsRow>(
				"""
				UPDATE project_settings
				SET settings = settings #- ARRAY['externalTrackers', @provider],
					revision = revision + 1,
					updated_at = @nowText
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid
				RETURNING settings::text AS SettingsJson, revision AS Revision, updated_at AS UpdatedAt
				""",
				new { tenantId, projectId, provider, nowText });

			return new ProjectSettingsRecord(
				projectId,
				ProjectSettingsContract.ParseStored(updated.SettingsJson),
				updated.Revision,
				updated.UpdatedAt);
		}

		private Task<int> LockProjectAsync() =>
			connection.ExecuteAsync(new CommandDefinition(
				"SELECT pg_advisory_xact_lock(hashtext(@tenantId), hashtext(@projectId))",
				new { tenantId, projectId },
				transaction,
				cancellationToken: cancellationToken));

		private Task<T?> QuerySingleOrDefault<T>(string sql, object parameters) =>
			connection.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private Task<T> QuerySingle<T>(string sql, object parameters) =>
			connection.QuerySingleAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private static string FormatTimestamp(DateTimeOffset value) =>
			value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
	}
}
