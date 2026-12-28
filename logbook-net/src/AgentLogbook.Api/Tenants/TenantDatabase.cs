using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres;
using Arcmantle.ThemeStudio;
using Npgsql;

namespace AgentLogbook.Api.Tenants;

/// <summary>The stores of one data database. A host has one instance for each database, so the caches of a store stay with their database.</summary>
internal sealed record TenantDatabase(ILogbookStores Stores, IThemeStore ThemeStore)
{
	/// <summary>Null for stores that are not on PostgreSQL.</summary>
	public NpgsqlDataSource? DataSource { get; init; }

	/// <summary>Null for stores that are not on PostgreSQL.</summary>
	public IDirectQueryStore? DirectQueryStore { get; init; }

	public static TenantDatabase On(NpgsqlDataSource dataSource) =>
		new(new PostgresLogbookStores(dataSource), new PostgresThemeStore(dataSource))
		{
			DataSource = dataSource,
			DirectQueryStore = new PostgresDirectQueryStore(dataSource),
		};
}

/// <summary>
/// The stores that the endpoints use on a routed host. Each call goes to the database of the tenant of the current request
/// (<see cref="TenantRouteContext"/>).
/// </summary>
internal sealed class TenantRoutedStores
{
	/// <param name="resolve">The database of a route key. It throws for a key without a database: there is no fallback.</param>
	public TenantRoutedStores(Func<string, TenantDatabase> resolve)
	{
		Stores = new RoutingLogbookStores(key => resolve(key).Stores);
		DirectQueryStore = new RoutingDirectQueryStore(key => resolve(key).DirectQueryStore
			?? throw new InvalidOperationException("The database of the tenant has no direct query store."));
		ThemeStore = new RoutingThemeStore(key => resolve(key).ThemeStore);
	}

	public RoutingLogbookStores Stores { get; }

	public RoutingDirectQueryStore DirectQueryStore { get; }

	public RoutingThemeStore ThemeStore { get; }
}
