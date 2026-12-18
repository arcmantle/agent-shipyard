using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage;

/// <summary>The storage operations of <c>TenantAdmin</c>. Each operation acts for the tenant (and project identity, where the operation takes one) that the caller names. An implementation owns its connection to the store.</summary>
public interface ITenantAdmin
{
	Task<IReadOnlyList<TenantSummary>> ListAsync(string tenantId, CancellationToken cancellationToken = default);
	Task<DeleteTenantResult> DeleteAsync(string ownTenantId, string? tenantId, CancellationToken cancellationToken = default);
	Task<RenameTenantResult> RenameAsync(string ownTenantId, string? previousTenantId, string? newTenantId, CancellationToken cancellationToken = default);
	Task<ProjectDeletePreview> InspectProjectDeleteAsync(string ownTenantId, string? project, CancellationToken cancellationToken = default);
	Task<DeleteProjectResult> DeleteProjectAsync(string ownTenantId, string? project, CancellationToken cancellationToken = default);
	Task<InspectInitiativeMoveResult> InspectInitiativeMoveAsync(string ownTenantId, InspectInitiativeMoveRequest request, CancellationToken cancellationToken = default);
	Task<MoveInitiativesResult> MoveInitiativesAsync(string ownTenantId, string actorSubject, MoveInitiativesRequest request, CancellationToken cancellationToken = default);
}
