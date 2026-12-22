using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Planning;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

public sealed class SqliteStoreBundle : IWayfinderStoreBundle
{
	private readonly SqliteContributionSessionStore _graph;

	public SqliteStoreBundle(
		string providerName,
		string location,
		SqliteContributionSessionStore graph,
		SqliteCatalogStore catalog,
		SqlitePlannerStore planner)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(providerName);
		ArgumentException.ThrowIfNullOrWhiteSpace(location);
		ArgumentNullException.ThrowIfNull(graph);
		ArgumentNullException.ThrowIfNull(catalog);
		ArgumentNullException.ThrowIfNull(planner);

		_graph = graph;
		ProviderName = providerName;
		Location = location;
		Catalog = catalog;
		Spend = planner;
		PlannerMetrics = planner;
	}

	public string ProviderName { get; }

	public string Location { get; }

	public IGraphStore Graph => _graph;

	public ICatalogStore Catalog { get; }

	public ISpendStore Spend { get; }

	public IPlannerMetricsStore PlannerMetrics { get; }

	public SqliteContributionSessionStore SqliteGraph => _graph;

	public ValueTask<long> GetStorageSizeBytesAsync(CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var bytes = !string.Equals(Location, ":memory:", StringComparison.Ordinal) && File.Exists(Location)
			? new FileInfo(Location).Length
			: 0L;
		return ValueTask.FromResult(bytes);
	}

	public void Dispose() => _graph.Dispose();

	public ValueTask DisposeAsync()
	{
		_graph.Dispose();
		return ValueTask.CompletedTask;
	}
}
