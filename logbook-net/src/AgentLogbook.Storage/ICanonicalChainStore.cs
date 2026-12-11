using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>CanonicalChainStore</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface ICanonicalChainStore
{
	Task<CanonicalChainBundle> ExportAsync(string tenantId, CancellationToken cancellationToken = default);
	Task<CanonicalChainImportResult> ImportAsync(string tenantId, CanonicalChainBundle bundle, CancellationToken cancellationToken = default);
	Task<HistoryDiagnostics> GetHistoryDiagnosticsAsync(string tenantId, CancellationToken cancellationToken = default);
}
