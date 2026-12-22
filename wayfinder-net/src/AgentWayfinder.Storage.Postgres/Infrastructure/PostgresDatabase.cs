using System.Globalization;
using AgentWayfinder.Core.Storage;
using Npgsql;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

internal sealed class PostgresDatabase : IDisposable, IAsyncDisposable
{
	private int _disposed;

	private PostgresDatabase(
		NpgsqlDataSource dataSource,
		PostgresStoreOptions options,
		string schema,
		string safeLocation,
		bool supportsVectorSearch)
	{
		DataSource = dataSource;
		Options = options;
		Schema = schema;
		SafeLocation = safeLocation;
		SupportsVectorSearch = supportsVectorSearch;
		MemoryLimits = options.EffectiveMemoryLimits;
	}

	internal NpgsqlDataSource DataSource { get; }

	internal PostgresStoreOptions Options { get; }

	internal string Schema { get; }

	internal string SafeLocation { get; }

	internal bool SupportsVectorSearch { get; }

	internal StoreMemoryLimits MemoryLimits { get; }

	internal static PostgresDatabase Open(PostgresStoreOptions options) =>
		OpenAsync(options, CancellationToken.None).GetAwaiter().GetResult();

	internal static async Task<PostgresDatabase> OpenAsync(
		PostgresStoreOptions options,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		var effectiveSchema = options.EffectiveSchema;
		var safeLocation = PostgresStoreOptions.FormatSafeLocation(options.ConnectionString, effectiveSchema);
		var builder = PostgresStoreOptions.CreateConnectionStringBuilder(options.ConnectionString, effectiveSchema);
		var dataSource = NpgsqlDataSource.Create(builder);

		try
		{
			var now = (options.Now?.Invoke() ?? DateTimeOffset.UtcNow).ToUniversalTime();
			var supportsVectorSearch = await PostgresSchemaInitializer.InitializeAsync(
				dataSource,
				effectiveSchema,
				options.EnableVectorExtension,
				now,
				cancellationToken).ConfigureAwait(false);

			return new PostgresDatabase(dataSource, options, effectiveSchema, safeLocation, supportsVectorSearch);
		}
		catch
		{
			await dataSource.DisposeAsync().ConfigureAwait(false);
			throw;
		}
	}

	internal static bool SchemaAndWorkspaceExist(PostgresStoreOptions options, string? workspace) =>
		SchemaAndWorkspaceExistAsync(options, workspace, CancellationToken.None).GetAwaiter().GetResult();

	internal static async Task<bool> SchemaAndWorkspaceExistAsync(
		PostgresStoreOptions options,
		string? workspace,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);

		var effectiveSchema = options.EffectiveSchema;
		var quotedSchema = PostgresSchema.QuoteIdentifier(effectiveSchema);
		var builder = PostgresStoreOptions.CreateConnectionStringBuilder(options.ConnectionString, effectiveSchema);
		builder.Pooling = false;

		await using var connection = new NpgsqlConnection(builder.ConnectionString);
		await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

		await using (var schemaCommand = new NpgsqlCommand(
			"SELECT 1 FROM information_schema.schemata WHERE schema_name = @schema LIMIT 1;",
			connection))
		{
			schemaCommand.Parameters.AddWithValue("schema", effectiveSchema);
			if (await schemaCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
			{
				return false;
			}
		}

		await using (var tablesCommand = new NpgsqlCommand(
			"""
			SELECT COUNT(*)
			FROM information_schema.tables
			WHERE table_schema = @schema
				AND table_name IN ('schema_migrations', 'workspaces');
			""",
			connection))
		{
			tablesCommand.Parameters.AddWithValue("schema", effectiveSchema);
			var count = Convert.ToInt32(
				await tablesCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
				CultureInfo.InvariantCulture);
			if (count < 2)
			{
				return false;
			}
		}

		await using (var migrationCommand = new NpgsqlCommand(
			$"SELECT 1 FROM {quotedSchema}.schema_migrations LIMIT 1;",
			connection))
		{
			if (await migrationCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is null)
			{
				return false;
			}
		}

		if (string.IsNullOrWhiteSpace(workspace))
		{
			return true;
		}

		await using var workspaceCommand = new NpgsqlCommand(
			$"SELECT 1 FROM {quotedSchema}.workspaces WHERE workspace = @workspace LIMIT 1;",
			connection);
		workspaceCommand.Parameters.AddWithValue("workspace", workspace);
		return await workspaceCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
	}

	internal DateTimeOffset UtcNow() =>
		(Options.Now?.Invoke() ?? DateTimeOffset.UtcNow).ToUniversalTime();

	internal NpgsqlConnection OpenConnection()
	{
		ObjectDisposedException.ThrowIf(_disposed != 0, this);
		return DataSource.OpenConnection();
	}

	internal ValueTask<NpgsqlConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed != 0, this);
		return DataSource.OpenConnectionAsync(cancellationToken);
	}

	internal async Task<T> ExecuteInTransactionAsync<T>(
		Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task<T>> action,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(action);
		ObjectDisposedException.ThrowIf(_disposed != 0, this);

		await using var connection = await DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
		try
		{
			var result = await action(connection, transaction, cancellationToken).ConfigureAwait(false);
			await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
			return result;
		}
		catch
		{
			try
			{
				await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
			}
			catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
			{
				// Ignore rollback failure while surfacing the root error.
			}
			throw;
		}
	}

	internal async Task<long> GetStorageSizeBytesAsync(CancellationToken cancellationToken = default)
	{
		ObjectDisposedException.ThrowIf(_disposed != 0, this);
		await using var connection = await DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using var command = new NpgsqlCommand(
			"""
			SELECT COALESCE(SUM(pg_total_relation_size(c.oid)), 0)::BIGINT
			FROM pg_class AS c
			JOIN pg_namespace AS n ON n.oid = c.relnamespace
			WHERE n.nspname = @schema
				AND c.relkind IN ('r', 'm', 'p');
			""",
			connection);
		command.Parameters.AddWithValue("schema", Schema);
		var scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
		return scalar is null or DBNull ? 0L : Convert.ToInt64(scalar, CultureInfo.InvariantCulture);
	}

	internal static async Task DropSchemaIfExistsAsync(
		PostgresStoreOptions options,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(options);
		var effectiveSchema = options.EffectiveSchema;
		if (string.Equals(effectiveSchema, PostgresSchema.DefaultSchema, StringComparison.Ordinal))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				"refusing to drop the default public schema");
		}

		var builder = PostgresStoreOptions.CreateConnectionStringBuilder(
			options.ConnectionString,
			PostgresSchema.DefaultSchema);
		await using var connection = new NpgsqlConnection(builder.ConnectionString);
		await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
		var quotedSchema = PostgresSchema.QuoteIdentifier(effectiveSchema);
		await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {quotedSchema} CASCADE;", connection);
		_ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}

	internal Task ExecuteInTransactionAsync(
		Func<NpgsqlConnection, NpgsqlTransaction, CancellationToken, Task> action,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(action);
		return ExecuteInTransactionAsync<int>(
			async (connection, transaction, ct) =>
			{
				await action(connection, transaction, ct).ConfigureAwait(false);
				return 0;
			},
			cancellationToken);
	}

	internal async Task AcquireWorkspaceWriteLockAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string workspace,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(transaction);
		ArgumentException.ThrowIfNullOrWhiteSpace(workspace);

		var lockKey = PostgresSchema.ComputeAdvisoryLockKey($"{Schema}:{workspace}");
		await AcquireAdvisoryTransactionLockAsync(connection, transaction, lockKey, cancellationToken).ConfigureAwait(false);
	}

	internal async Task AcquireSpendLockAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string provider,
		string unit,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(transaction);
		ArgumentException.ThrowIfNullOrWhiteSpace(provider);
		ArgumentException.ThrowIfNullOrWhiteSpace(unit);

		var lockKey = PostgresSchema.ComputeAdvisoryLockKey($"{Schema}:spend:{provider}:{unit}");
		await AcquireAdvisoryTransactionLockAsync(connection, transaction, lockKey, cancellationToken).ConfigureAwait(false);
	}

	internal static NpgsqlCommand CreateCommand(
		NpgsqlConnection connection,
		NpgsqlTransaction? transaction,
		string sql)
	{
		ArgumentNullException.ThrowIfNull(connection);
		ArgumentNullException.ThrowIfNull(sql);
		return new NpgsqlCommand(sql, connection, transaction);
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0)
		{
			DataSource.Dispose();
		}
	}

	public ValueTask DisposeAsync()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0)
		{
			return DataSource.DisposeAsync();
		}

		return ValueTask.CompletedTask;
	}

	private static async Task AcquireAdvisoryTransactionLockAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		long lockKey,
		CancellationToken cancellationToken)
	{
		await using var command = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(@lockKey);",
			connection,
			transaction);
		command.Parameters.AddWithValue("lockKey", lockKey);
		_ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
	}
}
