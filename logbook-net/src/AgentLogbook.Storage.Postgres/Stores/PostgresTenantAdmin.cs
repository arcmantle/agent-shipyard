using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="ITenantAdmin"/> on one data source.</summary>
public sealed class PostgresTenantAdmin(NpgsqlDataSource dataSource) : ITenantAdmin
{
	public Task<IReadOnlyList<TenantSummary>> ListAsync(string tenantId, CancellationToken cancellationToken) =>
		TenantAdmin.ListAsync(dataSource, tenantId, cancellationToken);

	public Task<DeleteTenantResult> DeleteAsync(string ownTenantId, string? tenantId, CancellationToken cancellationToken) =>
		TenantAdmin.DeleteAsync(dataSource, ownTenantId, tenantId, cancellationToken);

	public Task<RenameTenantResult> RenameAsync(string ownTenantId, string? previousTenantId, string? newTenantId, CancellationToken cancellationToken) =>
		TenantAdmin.RenameAsync(dataSource, ownTenantId, previousTenantId, newTenantId, cancellationToken);

	public Task<ProjectDeletePreview> InspectProjectDeleteAsync(string ownTenantId, string? project, CancellationToken cancellationToken) =>
		TenantAdmin.InspectProjectDeleteAsync(dataSource, ownTenantId, project, cancellationToken);

	public Task<DeleteProjectResult> DeleteProjectAsync(string ownTenantId, string? project, CancellationToken cancellationToken) =>
		TenantAdmin.DeleteProjectAsync(dataSource, ownTenantId, project, cancellationToken);

	public Task<InspectInitiativeMoveResult> InspectInitiativeMoveAsync(string ownTenantId, InspectInitiativeMoveRequest request, CancellationToken cancellationToken) =>
		TenantAdmin.InspectInitiativeMoveAsync(dataSource, ownTenantId, request, cancellationToken);

	public Task<MoveInitiativesResult> MoveInitiativesAsync(string ownTenantId, string actorSubject, MoveInitiativesRequest request, CancellationToken cancellationToken) =>
		TenantAdmin.MoveInitiativesAsync(dataSource, ownTenantId, actorSubject, request, cancellationToken);
}
