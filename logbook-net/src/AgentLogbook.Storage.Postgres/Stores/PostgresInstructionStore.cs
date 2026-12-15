using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IInstructionStore"/> on one data source.</summary>
public sealed class PostgresInstructionStore(NpgsqlDataSource dataSource) : IInstructionStore
{
	public Task<InstructionSourceDocument> SaveAsync(string tenantId, string owner, SaveInstructionSourceRequest request, CancellationToken cancellationToken) =>
		InstructionStore.SaveAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionComparison> CompareAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.CompareAsync(dataSource, tenantId, owner, version, key, cancellationToken);

	public Task<InstructionDependencyInspection> InspectDependenciesAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.InspectDependenciesAsync(dataSource, tenantId, owner, version, key, cancellationToken);

	public Task<InstructionSourceDocument> CreateFragmentAsync(string tenantId, string owner, CreateInstructionFragmentRequest request, CancellationToken cancellationToken) =>
		InstructionStore.CreateFragmentAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionSourceDocument> RemoveFragmentAsync(string tenantId, string owner, RemoveInstructionFragmentRequest request, CancellationToken cancellationToken) =>
		InstructionStore.RemoveFragmentAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionChangesResult> CommitChangesAsync(string tenantId, string owner, CommitInstructionChangesRequest request, CancellationToken cancellationToken) =>
		InstructionStore.CommitChangesAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionHistory> ListHistoryAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.ListHistoryAsync(dataSource, tenantId, owner, version, key, cancellationToken);

	public Task<InstructionSourceDocument> ReadRevisionAsync(string tenantId, string owner, string version, string key, long? revision, CancellationToken cancellationToken) =>
		InstructionStore.ReadRevisionAsync(dataSource, tenantId, owner, version, key, revision, cancellationToken);

	public Task<InstructionSourceDocument> RestoreRevisionAsync(string tenantId, string owner, RestoreInstructionRevisionRequest request, CancellationToken cancellationToken) =>
		InstructionStore.RestoreRevisionAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionSourceDocument> ResetSourceAsync(string tenantId, string owner, ResetInstructionSourceRequest request, CancellationToken cancellationToken) =>
		InstructionStore.ResetSourceAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<InstructionResetInspection> InspectResetAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.InspectResetAsync(dataSource, tenantId, owner, version, key, cancellationToken);

	public Task<InstructionResetAllInspection> InspectResetAllAsync(string tenantId, string owner, string version, CancellationToken cancellationToken) =>
		InstructionStore.InspectResetAllAsync(dataSource, tenantId, owner, version, cancellationToken);

	public Task<InstructionResetAllInspection> ResetAllAsync(string tenantId, string owner, ResetInstructionAllRequest request, CancellationToken cancellationToken) =>
		InstructionStore.ResetAllAsync(dataSource, tenantId, owner, request, cancellationToken);

	public Task<RetrievedInstruction> RetrieveAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.RetrieveAsync(dataSource, tenantId, owner, version, key, cancellationToken);

	public Task<RetrievedInstruction> RetrieveAsync(string tenantId, string owner, string version, string key, IReadOnlyList<string>? omitFragments, CancellationToken cancellationToken) =>
		InstructionStore.RetrieveAsync(dataSource, tenantId, owner, version, key, omitFragments, cancellationToken);

	public Task<InstructionPreview> PreviewAsync(string tenantId, string owner, string version, string key, IReadOnlyList<PreviewInstructionChange?>? changes, CancellationToken cancellationToken) =>
		InstructionStore.PreviewAsync(dataSource, tenantId, owner, version, key, changes, cancellationToken);

	public Task<InstructionCatalog> ListAsync(string tenantId, string owner, string version, CancellationToken cancellationToken) =>
		InstructionStore.ListAsync(dataSource, tenantId, owner, version, cancellationToken);

	public Task<InstructionSourceDocument> ReadSourceAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken) =>
		InstructionStore.ReadSourceAsync(dataSource, tenantId, owner, version, key, cancellationToken);
}
