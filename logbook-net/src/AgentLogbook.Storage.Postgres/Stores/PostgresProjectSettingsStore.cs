using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>The PostgreSQL implementation of <see cref="IProjectSettingsStore"/>.</summary>
public sealed class PostgresProjectSettingsStore(
	NpgsqlDataSource dataSource,
	TimeProvider? timeProvider = null) : IProjectSettingsStore
{
	public Task<ProjectSettingsRecord> GetAsync(
		string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		ProjectSettingsStore.GetAsync(dataSource, tenantId, projectIdentity, timeProvider, cancellationToken);

	public Task<ProjectSettingsRecord> UpsertAsync(
		string tenantId, string? projectIdentity, ProjectSettingsDocument settings, CancellationToken cancellationToken = default) =>
		ProjectSettingsStore.UpsertAsync(dataSource, tenantId, projectIdentity, settings, timeProvider, cancellationToken);

	public Task<ProjectSettingsRecord> ClearProviderAsync(
		string tenantId, string? projectIdentity, string provider, CancellationToken cancellationToken = default) =>
		ProjectSettingsStore.ClearProviderAsync(dataSource, tenantId, projectIdentity, provider, timeProvider, cancellationToken);
}
