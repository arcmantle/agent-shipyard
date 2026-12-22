using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Catalog;
using AgentWayfinder.Storage.Postgres.Graph;
using AgentWayfinder.Storage.Postgres.Planning;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

public sealed class PostgresStorageProvider : IWayfinderStorageProvider
{
	private readonly bool _enableVectorExtension;

	public PostgresStorageProvider(bool enableVectorExtension = true)
	{
		_enableVectorExtension = enableVectorExtension;
	}

	public string Name => StorageProviderNames.Postgres;

	public static Task DropSchemaIfExistsAsync(
		string connectionString,
		string schema,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(connectionString))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"PostgreSQL storage requires a connection string.");
		}

		return PostgresDatabase.DropSchemaIfExistsAsync(
			new PostgresStoreOptions
			{
				ConnectionString = connectionString,
				Schema = schema,
			},
			cancellationToken);
	}

	public bool Exists(StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var pgOptions = BuildOptions(options);
		var workspace = ResolveWorkspace(options);
		return PostgresDatabase.SchemaAndWorkspaceExist(pgOptions, workspace);
	}

	public IWayfinderStoreBundle Open(StorageOpenOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		var pgOptions = BuildOptions(options);
		var workspace = ResolveWorkspace(options);

		if (options.RequireExisting && !PostgresDatabase.SchemaAndWorkspaceExist(pgOptions, workspace))
		{
			throw new StorageException(
				StorageErrorCode.WorkspaceNotFound,
				$"open graph snapshot: workspace \"{options.WorkspaceRoot}\" not found");
		}

		var database = PostgresDatabase.Open(pgOptions);
		try
		{
			var graph = new PostgresGraphStore(database, ownsDatabase: false);
			var catalog = new PostgresCatalogStore(database);
			var planner = new PostgresPlannerStore(database);
			return new PostgresStoreBundle(database, graph, catalog, planner);
		}
		catch
		{
			database.Dispose();
			throw;
		}
	}

	private PostgresStoreOptions BuildOptions(StorageOpenOptions options)
	{
		if (string.IsNullOrWhiteSpace(options.ConnectionString))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"PostgreSQL storage requires a connection string.");
		}

		return new PostgresStoreOptions
		{
			ConnectionString = options.ConnectionString,
			Schema = options.Schema,
			DisableNodeFts = options.DisableNodeFts,
			Now = options.Now,
			MemoryLimits = options.MemoryLimits,
			MaxResolverProjectionCacheBytes = options.MaxResolverProjectionCacheBytes
				?? StoreMemoryLimits.DefaultMaxResolverProjectionCacheBytes,
			EnableVectorExtension = _enableVectorExtension,
		};
	}

	private static string? ResolveWorkspace(StorageOpenOptions options) =>
		string.IsNullOrWhiteSpace(options.WorkspaceRoot) ? null : options.WorkspaceRoot;
}
