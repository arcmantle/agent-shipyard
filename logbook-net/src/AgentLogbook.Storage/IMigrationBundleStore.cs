using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>MigrationBundleStore</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IMigrationBundleStore
{
	Task<MigrationBundle> ExportAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);

	/// <summary><see cref="ExportAsync"/> with the tenant data of a whole-tenant migration: project groups, External-tracker links and the Theme Studio rows of the owner.</summary>
	Task<MigrationBundle> ExportTenantMigrationAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> CountAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> ImportAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);

	/// <summary>Whether <see cref="ImportAsync"/> of a bundle with tenant data would find the tenant empty. It writes nothing.</summary>
	Task<MigrationTargetCheck> CheckTargetAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> RestoreProjectAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> CopyAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);

	/// <summary>The tenant-level data that the Git mirror writes to <c>tenant/</c>: the themes, canvas scripts and background images of the login, and the tenant-level contexts with their terms. A store with no source throws.</summary>
	Task<TenantArchiveContent> ExportTenantContentAsync(string tenantId, string userName, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException("This store cannot export the tenant-level data.");

	/// <summary>A dry run of <see cref="RestoreTenantContentAsync"/>: the same checks and the same writes, rolled back. It gives the counts or throws the error that the restore would throw. Nothing stays in the store.</summary>
	Task<TenantContentCounts> CheckTenantContentAsync(string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException("This store cannot check the tenant-level data.");

	/// <summary>Writes the tenant-level data into a tenant that has none, and returns the counts. A failure writes nothing.</summary>
	Task<TenantContentCounts> RestoreTenantContentAsync(string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken = default) =>
		throw new NotSupportedException("This store cannot restore the tenant-level data.");
}
