using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Synchronize;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="ICanonicalChainStore"/> on one data source.</summary>
public sealed class PostgresCanonicalChainStore(NpgsqlDataSource dataSource) : ICanonicalChainStore
{
	public Task<CanonicalChainBundle> ExportAsync(string tenantId, CancellationToken cancellationToken) =>
		CanonicalChainStore.ExportAsync(dataSource, tenantId, cancellationToken);

	public Task<CanonicalChainImportResult> ImportAsync(string tenantId, CanonicalChainBundle bundle, CancellationToken cancellationToken) =>
		CanonicalChainStore.ImportAsync(dataSource, tenantId, bundle, cancellationToken);

	public Task<HistoryDiagnostics> GetHistoryDiagnosticsAsync(string tenantId, CancellationToken cancellationToken) =>
		CanonicalChainStore.GetHistoryDiagnosticsAsync(dataSource, tenantId, cancellationToken);
}
