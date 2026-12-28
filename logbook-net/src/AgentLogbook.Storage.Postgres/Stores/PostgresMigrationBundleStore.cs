using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Synchronize;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IMigrationBundleStore"/> on one data source.</summary>
public sealed class PostgresMigrationBundleStore(NpgsqlDataSource dataSource) : IMigrationBundleStore
{
	public Task<MigrationBundle> ExportAsync(string tenantId, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.ExportAsync(dataSource, tenantId, instructionOwnerId, cancellationToken);

	public Task<MigrationBundle> ExportTenantMigrationAsync(string tenantId, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.ExportTenantMigrationAsync(dataSource, tenantId, instructionOwnerId, cancellationToken);

	public Task<MigrationRecordCounts> CountAsync(string tenantId, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.CountAsync(dataSource, tenantId, instructionOwnerId, cancellationToken);

	public Task<MigrationRecordCounts> ImportAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.ImportAsync(dataSource, tenantId, bundle, instructionOwnerId, cancellationToken);

	public Task<MigrationTargetCheck> CheckTargetAsync(string tenantId, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.CheckTargetAsync(dataSource, tenantId, instructionOwnerId, cancellationToken);

	public Task<MigrationRecordCounts> RestoreProjectAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.RestoreProjectAsync(dataSource, tenantId, bundle, instructionOwnerId, cancellationToken);

	public Task<MigrationRecordCounts> CopyAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId, CancellationToken cancellationToken) =>
		MigrationBundleStore.CopyAsync(dataSource, tenantId, bundle, instructionOwnerId, cancellationToken);

	public Task<TenantArchiveContent> ExportTenantContentAsync(string tenantId, string userName, CancellationToken cancellationToken) =>
		TenantContentStore.ExportAsync(dataSource, tenantId, userName, cancellationToken);

	public Task<TenantContentCounts> CheckTenantContentAsync(string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken) =>
		TenantContentStore.CheckAsync(dataSource, tenantId, userName, tenant, cancellationToken);

	public Task<TenantContentCounts> RestoreTenantContentAsync(string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken) =>
		TenantContentStore.RestoreAsync(dataSource, tenantId, userName, tenant, cancellationToken);
}
