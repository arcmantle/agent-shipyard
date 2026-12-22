using AgentWayfinder.Core.Catalog;
using AgentWayfinder.Core.Planning;
using AgentWayfinder.Core.Storage;
using AgentWayfinder.Storage.Postgres.Infrastructure;
using AgentWayfinder.Tests.Storage.Contracts;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentWayfinder.Storage.Postgres.Tests.Infrastructure;

public sealed class PostgresContainerFixture
{
	private const string PgVectorImage = "pgvector/pgvector:pg17";
	private const string PlainPostgresImage = "postgres:17-alpine";

	private static readonly SemaphoreSlim PgVectorGate = new(1, 1);
	private static readonly SemaphoreSlim PlainPostgresGate = new(1, 1);

	private static PostgreSqlContainer? _pgVectorContainer;
	private static PostgreSqlContainer? _plainPostgresContainer;

	[Before(Assembly)]
	public static async Task StartPrimaryContainerAsync()
	{
		_ = await GetPgVectorConnectionStringAsync().ConfigureAwait(false);
	}

	[After(Assembly)]
	public static async Task StopContainersAsync()
	{
		if (_pgVectorContainer is not null)
		{
			await _pgVectorContainer.DisposeAsync().ConfigureAwait(false);
			_pgVectorContainer = null;
		}

		if (_plainPostgresContainer is not null)
		{
			await _plainPostgresContainer.DisposeAsync().ConfigureAwait(false);
			_plainPostgresContainer = null;
		}
	}

	public static async Task<string> GetPgVectorConnectionStringAsync(CancellationToken cancellationToken = default)
	{
		if (_pgVectorContainer is not null)
		{
			return _pgVectorContainer.GetConnectionString();
		}

		await PgVectorGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			if (_pgVectorContainer is null)
			{
				var container = new PostgreSqlBuilder(PgVectorImage)
					.WithDatabase("wayfinder_test")
					.WithUsername("wayfinder")
					.WithPassword("wayfinder_test_pw")
					.WithCommand("-c", "max_connections=300")
					.Build();
				await container.StartAsync(cancellationToken).ConfigureAwait(false);
				_pgVectorContainer = container;
			}

			return _pgVectorContainer.GetConnectionString();
		}
		finally
		{
			PgVectorGate.Release();
		}
	}

	public static async Task<string> GetPlainPostgresConnectionStringAsync(CancellationToken cancellationToken = default)
	{
		if (_plainPostgresContainer is not null)
		{
			return _plainPostgresContainer.GetConnectionString();
		}

		await PlainPostgresGate.WaitAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			if (_plainPostgresContainer is null)
			{
				var container = new PostgreSqlBuilder(PlainPostgresImage)
					.WithDatabase("wayfinder_plain_test")
					.WithUsername("wayfinder")
					.WithPassword("wayfinder_plain_pw")
					.WithCommand("-c", "max_connections=200")
					.Build();
				await container.StartAsync(cancellationToken).ConfigureAwait(false);
				_plainPostgresContainer = container;
			}

			return _plainPostgresContainer.GetConnectionString();
		}
		finally
		{
			PlainPostgresGate.Release();
		}
	}

	public static string CreateSchemaName(string prefix = "t") =>
		$"{prefix}_{Guid.NewGuid():N}";

	public static async ValueTask<IWayfinderStoreBundle> OpenIsolatedBundleAsync(
		StorageContractOptions? options = null,
		bool enableVectorExtension = true,
		bool usePlainPostgres = false)
	{
		var connectionString = usePlainPostgres
			? await GetPlainPostgresConnectionStringAsync().ConfigureAwait(false)
			: await GetPgVectorConnectionStringAsync().ConfigureAwait(false);
		var schema = CreateSchemaName();
		return OpenBundle(connectionString, schema, options, enableVectorExtension, dropSchemaOnDispose: true);
	}

	public static ScopedPostgresStoreBundle OpenBundle(
		string connectionString,
		string schema,
		StorageContractOptions? options = null,
		bool enableVectorExtension = true,
		bool dropSchemaOnDispose = false)
	{
		var provider = new PostgresStorageProvider(enableVectorExtension);
		var openOptions = new StorageOpenOptions
		{
			WorkspaceRoot = options?.WorkspaceName ?? string.Empty,
			ConnectionString = connectionString,
			Schema = schema,
			DisableNodeFts = options?.DisableNodeFts ?? false,
			Now = options?.Now,
			MemoryLimits = options?.MemoryLimits,
			MaxResolverProjectionCacheBytes = options?.MaxResolverProjectionCacheBytes,
		};

		var inner = provider.Open(openOptions);
		return new ScopedPostgresStoreBundle(inner, connectionString, schema, dropSchemaOnDispose);
	}

	public static async Task DropSchemaBestEffortAsync(string connectionString, string schema)
	{
		try
		{
			var builder = new NpgsqlConnectionStringBuilder(connectionString)
			{
				Pooling = false,
			};
			await using var connection = new NpgsqlConnection(builder.ConnectionString);
			await connection.OpenAsync().ConfigureAwait(false);
			var quotedSchema = PostgresSchema.QuoteIdentifier(PostgresSchema.ValidateSchemaName(schema));
			await using var command = new NpgsqlCommand(
				$"DROP SCHEMA IF EXISTS {quotedSchema} CASCADE;",
				connection);
			_ = await command.ExecuteNonQueryAsync().ConfigureAwait(false);
		}
		catch (NpgsqlException)
		{
			// Best-effort cleanup on test teardown.
		}
	}
}

public sealed class ScopedPostgresStoreBundle(
	IWayfinderStoreBundle inner,
	string connectionString,
	string schema,
	bool dropSchemaOnDispose) : IWayfinderStoreBundle
{
	private int _disposed;

	public string ConnectionString { get; } = connectionString;

	public string Schema { get; } = schema;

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
		if (dropSchemaOnDispose)
		{
			PostgresContainerFixture.DropSchemaBestEffortAsync(ConnectionString, Schema).GetAwaiter().GetResult();
		}
	}

	public async ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) != 0)
		{
			return;
		}

		await inner.DisposeAsync().ConfigureAwait(false);
		if (dropSchemaOnDispose)
		{
			await PostgresContainerFixture.DropSchemaBestEffortAsync(ConnectionString, Schema).ConfigureAwait(false);
		}
	}
}
