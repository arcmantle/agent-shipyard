using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>MigrationBundleStore</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IMigrationBundleStore
{
	Task<MigrationBundle> ExportAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> CountAsync(string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> ImportAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> RestoreProjectAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
	Task<MigrationRecordCounts> CopyAsync(string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default);
}
