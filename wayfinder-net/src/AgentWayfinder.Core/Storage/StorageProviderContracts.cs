using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Planning;

namespace AgentWayfinder.Core.Storage;

public static class StorageProviderNames
{
	public const string Sqlite = "sqlite";
	public const string Postgres = "postgres";
}

public sealed class StorageOpenOptions
{
	public string WorkspaceRoot { get; init; } = string.Empty;

	public string? DatabasePath { get; init; }

	public string? ConnectionString { get; init; }

	public string? Schema { get; init; }

	public bool DisableNodeFts { get; init; }

	public bool RequireExisting { get; init; }

	public Func<DateTimeOffset>? Now { get; init; }

	public StoreMemoryLimits? MemoryLimits { get; init; }

	public long? MaxResolverProjectionCacheBytes { get; init; }
}

public interface IWayfinderStoreBundle : IDisposable, IAsyncDisposable
{
	string ProviderName { get; }

	string Location { get; }

	IGraphStore Graph { get; }

	ICatalogStore Catalog { get; }

	ISpendStore Spend { get; }

	IPlannerMetricsStore PlannerMetrics { get; }

	ValueTask<long> GetStorageSizeBytesAsync(CancellationToken cancellationToken = default);
}

public interface IWayfinderStorageProvider
{
	string Name { get; }

	IWayfinderStoreBundle Open(StorageOpenOptions options);

	bool Exists(StorageOpenOptions options);
}

public sealed class StorageProviderRegistry
{
	private readonly Dictionary<string, IWayfinderStorageProvider> _providers;

	public StorageProviderRegistry(IEnumerable<IWayfinderStorageProvider> providers)
	{
		ArgumentNullException.ThrowIfNull(providers);

		_providers = new Dictionary<string, IWayfinderStorageProvider>(StringComparer.OrdinalIgnoreCase);
		foreach (var provider in providers)
		{
			ArgumentNullException.ThrowIfNull(provider);
			if (string.IsNullOrWhiteSpace(provider.Name))
			{
				throw new ArgumentException("Storage provider name must be non-empty.", nameof(providers));
			}

			var name = provider.Name.Trim();
			if (!_providers.TryAdd(name, provider))
			{
				throw new ArgumentException($"Duplicate storage provider \"{name}\".", nameof(providers));
			}
		}
	}

	public static StorageProviderRegistry Create(params IWayfinderStorageProvider[] providers) =>
		new(providers);

	public IReadOnlyCollection<string> ProviderNames => _providers.Keys;

	public bool TryGet(string providerName, out IWayfinderStorageProvider? provider)
	{
		if (string.IsNullOrWhiteSpace(providerName))
		{
			provider = null;
			return false;
		}
		return _providers.TryGetValue(providerName.Trim(), out provider);
	}

	public IWayfinderStorageProvider GetRequired(string providerName)
	{
		if (TryGet(providerName, out var provider) && provider is not null)
		{
			return provider;
		}

		var supported = _providers.Count == 0
			? "none registered"
			: string.Join(", ", _providers.Keys.Order(StringComparer.OrdinalIgnoreCase));
		throw new StorageException(
			StorageErrorCode.InvalidRequest,
			$"unsupported storage provider \"{providerName}\"; supported providers: {supported}");
	}

	public IWayfinderStoreBundle Open(string providerName, StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		return GetRequired(providerName).Open(options);
	}

	public bool Exists(string providerName, StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		return GetRequired(providerName).Exists(options);
	}
}
