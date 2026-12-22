using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Infrastructure;
using AgentWayfinder.Tests.Storage.Contracts;

namespace AgentWayfinder.Tests.Storage.Sqlite;

internal static class SqliteContractTestSupport
{
	private static readonly SqliteStorageProvider Provider = new();

	internal static ValueTask<IWayfinderStoreBundle> OpenStoreBundleAsync(StorageContractOptions? options)
	{
		var directory = Path.Combine(
			AppContext.BaseDirectory,
			"sqlite-contract-test-runs",
			Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(directory);
		var dbPath = Path.Combine(directory, "wayfinder.db");

		try
		{
			var openOptions = new StorageOpenOptions
			{
				DatabasePath = dbPath,
				DisableNodeFts = options?.DisableNodeFts ?? false,
				Now = options?.Now,
				MemoryLimits = options?.MemoryLimits,
				MaxResolverProjectionCacheBytes = options?.MaxResolverProjectionCacheBytes,
			};

			var inner = Provider.Open(openOptions);
			return ValueTask.FromResult<IWayfinderStoreBundle>(new ScopedStoreBundle(inner, directory));
		}
		catch
		{
			TryDeleteDirectory(directory);
			throw;
		}
	}

	private static void TryDeleteDirectory(string directory)
	{
		try
		{
			if (Directory.Exists(directory))
			{
				Directory.Delete(directory, recursive: true);
			}
		}
		catch
		{
			// Ignore cleanup races on test teardown.
		}
	}

	private sealed class ScopedStoreBundle(IWayfinderStoreBundle inner, string directory) : IWayfinderStoreBundle
	{
		private int _disposed;

		public string ProviderName => inner.ProviderName;

		public string Location => inner.Location;

		public IGraphStore Graph => inner.Graph;

		public ICatalogStore Catalog => inner.Catalog;

		public ISpendStore Spend => inner.Spend;

		public IPlannerMetricsStore PlannerMetrics => inner.PlannerMetrics;

		public ValueTask<long> GetStorageSizeBytesAsync(CancellationToken cancellationToken = default) =>
			inner.GetStorageSizeBytesAsync(cancellationToken);

		public void Dispose()
		{
			if (Interlocked.Exchange(ref _disposed, 1) != 0)
			{
				return;
			}

			inner.Dispose();
			TryDeleteDirectory(directory);
		}

		public async ValueTask DisposeAsync()
		{
			if (Interlocked.Exchange(ref _disposed, 1) != 0)
			{
				return;
			}

			await inner.DisposeAsync().ConfigureAwait(false);
			TryDeleteDirectory(directory);
		}
	}
}
