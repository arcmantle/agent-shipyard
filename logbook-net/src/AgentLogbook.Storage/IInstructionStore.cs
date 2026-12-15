using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>InstructionStore</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface IInstructionStore
{
	Task<InstructionSourceDocument> SaveAsync(string tenantId, string owner, SaveInstructionSourceRequest request, CancellationToken cancellationToken = default);
	Task<InstructionComparison> CompareAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
	Task<InstructionDependencyInspection> InspectDependenciesAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> CreateFragmentAsync(string tenantId, string owner, CreateInstructionFragmentRequest request, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> RemoveFragmentAsync(string tenantId, string owner, RemoveInstructionFragmentRequest request, CancellationToken cancellationToken = default);
	Task<InstructionChangesResult> CommitChangesAsync(string tenantId, string owner, CommitInstructionChangesRequest request, CancellationToken cancellationToken = default);
	Task<InstructionHistory> ListHistoryAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> ReadRevisionAsync(string tenantId, string owner, string version, string key, long? revision, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> RestoreRevisionAsync(string tenantId, string owner, RestoreInstructionRevisionRequest request, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> ResetSourceAsync(string tenantId, string owner, ResetInstructionSourceRequest request, CancellationToken cancellationToken = default);
	Task<InstructionResetInspection> InspectResetAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
	Task<InstructionResetAllInspection> InspectResetAllAsync(string tenantId, string owner, string version, CancellationToken cancellationToken = default);
	Task<InstructionResetAllInspection> ResetAllAsync(string tenantId, string owner, ResetInstructionAllRequest request, CancellationToken cancellationToken = default);
	Task<RetrievedInstruction> RetrieveAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
	Task<RetrievedInstruction> RetrieveAsync(string tenantId, string owner, string version, string key, IReadOnlyList<string>? omitFragments, CancellationToken cancellationToken = default) =>
		RetrieveAsync(tenantId, owner, version, key, cancellationToken);
	Task<InstructionPreview> PreviewAsync(string tenantId, string owner, string version, string key, IReadOnlyList<PreviewInstructionChange?>? changes, CancellationToken cancellationToken = default);
	Task<InstructionCatalog> ListAsync(string tenantId, string owner, string version, CancellationToken cancellationToken = default);
	Task<InstructionSourceDocument> ReadSourceAsync(string tenantId, string owner, string version, string key, CancellationToken cancellationToken = default);
}
