using AgentLogbook.Core.LocalApi;

namespace AgentLogbook.Storage;

/// <summary>
/// Routes each store access behind <see cref="ILogbookStores"/> to the store set of the active local tenant.
/// An unregistered tenant name throws <see cref="UnknownLocalTenantException"/> and never falls back to <c>default</c>.
/// </summary>
public sealed class RoutingLogbookStores : ILogbookStores
{
	private readonly Func<string, ILogbookStores> resolveByTenantName;
	private readonly Func<string> currentTenantName;

	public RoutingLogbookStores(IReadOnlyDictionary<string, ILogbookStores> storesByTenant, Func<string>? currentTenantName = null)
	{
		ArgumentNullException.ThrowIfNull(storesByTenant);
		resolveByTenantName = name => storesByTenant.TryGetValue(name, out var found)
			? found
			: throw new UnknownLocalTenantException(name);
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public RoutingLogbookStores(Func<string, ILogbookStores> resolveByTenantName, Func<string>? currentTenantName = null)
	{
		this.resolveByTenantName = resolveByTenantName ?? throw new ArgumentNullException(nameof(resolveByTenantName));
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public ILogbookStores Resolve(string tenantName) => resolveByTenantName(tenantName);

	private ILogbookStores Current() => resolveByTenantName(currentTenantName());

	public IEntityStore Entities => Current().Entities;
	public ICanonicalChainStore CanonicalChains => Current().CanonicalChains;
	public IMigrationBundleStore Migrations => Current().Migrations;
	public IWorkspaceInitializer Workspaces => Current().Workspaces;
	public IProspectorSettingsStore ProspectorSettings => Current().ProspectorSettings;
	public IProjectSettingsStore ProjectSettings => Current().ProjectSettings;
	public IProjectGroupStore ProjectGroups => Current().ProjectGroups;
	public IInstructionStore Instructions => Current().Instructions;
	public ITenantAdmin Tenants => Current().Tenants;
	public IOrchestrationStore Orchestrations => Current().Orchestrations;
	public IExternalTrackerLinkStore ExternalTrackerLinks => Current().ExternalTrackerLinks;
}
