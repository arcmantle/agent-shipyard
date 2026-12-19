using AgentLogbook.Core.ProjectSettings;

namespace AgentLogbook.Storage;

/// <summary>
/// Storage operations for generic per-project non-secret settings.
/// Stores one revisioned JSONB document for each (tenant_id, project_id) pair.
/// </summary>
public interface IProjectSettingsStore
{
	Task<ProjectSettingsRecord> GetAsync(
		string tenantId,
		string? projectIdentity,
		CancellationToken cancellationToken = default);

	Task<ProjectSettingsRecord> UpsertAsync(
		string tenantId,
		string? projectIdentity,
		ProjectSettingsDocument settings,
		CancellationToken cancellationToken = default);

	Task<ProjectSettingsRecord> ClearProviderAsync(
		string tenantId,
		string? projectIdentity,
		string provider,
		CancellationToken cancellationToken = default);
}
