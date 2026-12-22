using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Catalog;
using AgentWayfinder.Storage.Postgres.Graph;
using AgentWayfinder.Storage.Postgres.Planning;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

public sealed class PostgresStoreBundle : IWayfinderStoreBundle
{
	private readonly PostgresDatabase _database;
	private readonly PostgresGraphStore _graph;

	internal PostgresStoreBundle(
		PostgresDatabase database,
		PostgresGraphStore graph,
		PostgresCatalogStore catalog,
		PostgresPlannerStore planner)
	{
		ArgumentNullException.ThrowIfNull(database);
		ArgumentNullException.ThrowIfNull(graph);
		ArgumentNullException.ThrowIfNull(catalog);
		ArgumentNullException.ThrowIfNull(planner);

		_database = database;
		_graph = graph;
		Catalog = catalog;
		Spend = planner;
		PlannerMetrics = planner;
	}

	public string ProviderName => StorageProviderNames.Postgres;

	public string Location => _database.SafeLocation;

	public IGraphStore Graph => _graph;

	public ICatalogStore Catalog { get; }

	public ISpendStore Spend { get; }

	public IPlannerMetricsStore PlannerMetrics { get; }

	public PostgresGraphStore PostgresGraph => _graph;

	public ValueTask<long> GetStorageSizeBytesAsync(CancellationToken cancellationToken = default) =>
		new(_database.GetStorageSizeBytesAsync(cancellationToken));

	public void Dispose()
	{
		_graph.Dispose();
		_database.Dispose();
	}

	public ValueTask DisposeAsync()
	{
		_graph.Dispose();
		return _database.DisposeAsync();
	}
}
