using AgentLogbook.Core.LocalApi;

namespace AgentLogbook.Storage;

/// <summary>Routes each direct SQL query to the <see cref="IDirectQueryStore"/> of the active local tenant.</summary>
public sealed class RoutingDirectQueryStore : IDirectQueryStore
{
	private readonly Func<string, IDirectQueryStore> resolveByTenantName;
	private readonly Func<string> currentTenantName;

	public RoutingDirectQueryStore(IReadOnlyDictionary<string, IDirectQueryStore> storesByTenant, Func<string>? currentTenantName = null)
	{
		ArgumentNullException.ThrowIfNull(storesByTenant);
		resolveByTenantName = name => storesByTenant.TryGetValue(name, out var found)
			? found
			: throw new UnknownLocalTenantException(name);
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public RoutingDirectQueryStore(Func<string, IDirectQueryStore> resolveByTenantName, Func<string>? currentTenantName = null)
	{
		this.resolveByTenantName = resolveByTenantName ?? throw new ArgumentNullException(nameof(resolveByTenantName));
		this.currentTenantName = currentTenantName ?? (() => TenantRouteContext.Current);
	}

	public Task<IReadOnlyList<DirectQueryRow>> RunAsync(string statement, CancellationToken cancellationToken = default) =>
		resolveByTenantName(currentTenantName()).RunAsync(statement, cancellationToken);
}
