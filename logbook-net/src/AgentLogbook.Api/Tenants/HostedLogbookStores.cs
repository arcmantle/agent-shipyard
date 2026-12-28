using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The stores of a control-database-managed data database. The control database owns the tenant ID of the rows and the life of a tenant,
/// so the API does not delete or rename a tenant: a rename would move rows to another tenant, and a delete would purge them.
/// </summary>
internal sealed class HostedLogbookStores(ILogbookStores stores) : ILogbookStores
{
	public IEntityStore Entities => stores.Entities;
	public ICanonicalChainStore CanonicalChains => stores.CanonicalChains;
	public IMigrationBundleStore Migrations => stores.Migrations;
	public IWorkspaceInitializer Workspaces => stores.Workspaces;
	public IProspectorSettingsStore ProspectorSettings => stores.ProspectorSettings;
	public IProjectSettingsStore ProjectSettings => stores.ProjectSettings;
	public IProjectGroupStore ProjectGroups => stores.ProjectGroups;
	public IInstructionStore Instructions => stores.Instructions;
	public ITenantAdmin Tenants => new HostedTenantAdmin(stores.Tenants);
	public IOrchestrationStore Orchestrations => stores.Orchestrations;
	public IExternalTrackerLinkStore ExternalTrackerLinks => stores.ExternalTrackerLinks;

	private sealed class HostedTenantAdmin(ITenantAdmin tenants) : ITenantAdmin
	{
		public Task<IReadOnlyList<TenantSummary>> ListAsync(string tenantId, CancellationToken cancellationToken) =>
			tenants.ListAsync(tenantId, cancellationToken);

		public Task<DeleteTenantResult> DeleteAsync(string ownTenantId, string? tenantId, CancellationToken cancellationToken) =>
			throw new TenantAdminException("The hosted service does not delete a tenant. An instance admin archives it.");

		public Task<RenameTenantResult> RenameAsync(string ownTenantId, string? previousTenantId, string? newTenantId, CancellationToken cancellationToken) =>
			throw new TenantAdminException("The hosted service does not rename a tenant.");

		public Task<ProjectDeletePreview> InspectProjectDeleteAsync(string ownTenantId, string? project, CancellationToken cancellationToken) =>
			tenants.InspectProjectDeleteAsync(ownTenantId, project, cancellationToken);

		public Task<DeleteProjectResult> DeleteProjectAsync(string ownTenantId, string? project, CancellationToken cancellationToken) =>
			tenants.DeleteProjectAsync(ownTenantId, project, cancellationToken);

		public Task<InspectInitiativeMoveResult> InspectInitiativeMoveAsync(string ownTenantId, InspectInitiativeMoveRequest request, CancellationToken cancellationToken) =>
			tenants.InspectInitiativeMoveAsync(ownTenantId, request, cancellationToken);

		public Task<MoveInitiativesResult> MoveInitiativesAsync(string ownTenantId, string actorSubject, MoveInitiativesRequest request, CancellationToken cancellationToken) =>
			tenants.MoveInitiativesAsync(ownTenantId, actorSubject, request, cancellationToken);
	}
}
