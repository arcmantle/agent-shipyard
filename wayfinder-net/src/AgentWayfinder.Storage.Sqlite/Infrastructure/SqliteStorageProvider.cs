using AgentWayfinder.Core.Configuration;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Sqlite.Catalog;
using AgentWayfinder.Storage.Sqlite.Graph;
using AgentWayfinder.Storage.Sqlite.Planning;

namespace AgentWayfinder.Storage.Sqlite.Infrastructure;

public sealed class SqliteStorageProvider : IWayfinderStorageProvider
{
	public string Name => StorageProviderNames.Sqlite;

	public bool Exists(StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var resolvedPath = ResolveDatabasePath(options, ensureDirectory: false);
		return string.Equals(resolvedPath, ":memory:", StringComparison.Ordinal) || File.Exists(resolvedPath);
	}

	public IWayfinderStoreBundle Open(StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		if (options.RequireExisting && !Exists(options))
		{
			throw new StorageException(
				StorageErrorCode.WorkspaceNotFound,
				$"open graph snapshot: workspace \"{options.WorkspaceRoot}\" not found");
		}

		var resolvedPath = ResolveDatabasePath(options, ensureDirectory: true);
		var storeOptions = new SqliteStoreOptions
		{
			DisableNodeFts = options.DisableNodeFts,
			Now = options.Now,
			MemoryLimits = options.MemoryLimits,
			MaxResolverProjectionCacheBytes = options.MaxResolverProjectionCacheBytes
				?? StoreMemoryLimits.DefaultMaxResolverProjectionCacheBytes,
		};

		var store = new SqliteContributionSessionStore(resolvedPath, storeOptions);
		try
		{
			var catalog = new SqliteCatalogStore(store);
			var planner = new SqlitePlannerStore(store);
			return new SqliteStoreBundle(Name, resolvedPath, store, catalog, planner);
		}
		catch
		{
			store.Dispose();
			throw;
		}
	}

	private static string ResolveDatabasePath(StorageOpenOptions options, bool ensureDirectory)
	{
		if (!string.IsNullOrWhiteSpace(options.DatabasePath))
		{
			if (string.Equals(options.DatabasePath, ":memory:", StringComparison.Ordinal))
			{
				return ":memory:";
			}

			var fullPath = Path.GetFullPath(options.DatabasePath);
			if (ensureDirectory)
			{
				var directory = Path.GetDirectoryName(fullPath);
				if (!string.IsNullOrEmpty(directory))
				{
					Directory.CreateDirectory(directory);
				}
			}
			return fullPath;
		}

		if (!string.IsNullOrWhiteSpace(options.WorkspaceRoot))
		{
			var fullWorkspace = Path.GetFullPath(options.WorkspaceRoot);
			if (ensureDirectory)
			{
				_ = WayfinderPaths.EnsureDirectory(fullWorkspace);
			}
			return WayfinderPaths.DatabasePath(fullWorkspace);
		}

		throw new StorageException(
			StorageErrorCode.InvalidRequest,
			"open SQLite storage: workspace root or database path is required");
	}
}
