using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AgentWayfinder.Core.Storage;
using Npgsql;

namespace AgentWayfinder.Storage.Postgres.Infrastructure;

internal static partial class PostgresSchema
{
	internal const int CurrentSchemaVersion = 1;
	internal const int RetainedGraphVersions = 25;
	internal const int MaxVectorDimensions = 8_192;
	internal const string DefaultSchema = "public";

	private const string InitialSchemaResourceName =
		"AgentWayfinder.Storage.Postgres.Infrastructure.Migrations.001_initial_schema.sql";

	private static readonly Lazy<string> InitialSchemaSql = new(ReadInitialSchemaSql);

	internal static readonly string[] ContributionTables =
	[
		"file_contributions",
		"contribution_extensions",
		"contribution_nodes",
		"contribution_edges",
		"contribution_catalog_units",
		"contribution_catalog_unit_coverage",
		"contribution_dependencies",
		"contribution_exported_surfaces",
		"contribution_diagnostics",
		"contribution_unresolved_references",
		"contribution_module_bindings",
		"contribution_symbol_references",
	];

	internal static readonly string[] ReportedStorageWriteTables =
	[
		"workspace_nodes",
		"workspace_edges",
		"file_contributions",
		"contribution_nodes",
		"contribution_edges",
		"contribution_extensions",
		"contribution_dependencies",
		"contribution_exported_surfaces",
		"contribution_diagnostics",
		"contribution_unresolved_references",
		"contribution_module_bindings",
		"contribution_symbol_references",
	];

	internal static string ValidateSchemaName(string? schema)
	{
		if (string.IsNullOrWhiteSpace(schema))
		{
			return DefaultSchema;
		}

		if (!SchemaIdentifierRegex().IsMatch(schema))
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"invalid PostgreSQL schema name \"{schema}\": must match ^[A-Za-z_][A-Za-z0-9_]{{0,62}}$");
		}

		return schema;
	}

	internal static string QuoteIdentifier(string identifier) =>
		$"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

	internal static string CatalogEmbeddingVectorTable(int dimensions)
	{
		if (dimensions <= 0 || dimensions > MaxVectorDimensions)
		{
			throw new StorageException(
				StorageErrorCode.InvalidRequest,
				$"vector dimensions must be between 1 and {MaxVectorDimensions}");
		}

		return string.Create(CultureInfo.InvariantCulture, $"catalog_embedding_vectors_{dimensions}");
	}

	internal static string LoadInitialSchemaSql() => InitialSchemaSql.Value;

	internal static long ComputeAdvisoryLockKey(string scope)
	{
		ArgumentNullException.ThrowIfNull(scope);

		const ulong fnvOffsetBasis = 14695981039346656037UL;
		const ulong fnvPrime = 1099511628211UL;

		var byteCount = Encoding.UTF8.GetByteCount(scope);
		byte[]? rented = null;
		Span<byte> buffer = byteCount <= 512
			? stackalloc byte[byteCount]
			: (rented = new byte[byteCount]);

		var written = Encoding.UTF8.GetBytes(scope, buffer);
		var hash = fnvOffsetBasis;
		for (var i = 0; i < written; i++)
		{
			hash ^= buffer[i];
			hash *= fnvPrime;
		}

		_ = rented;
		return unchecked((long)hash);
	}

	private static string ReadInitialSchemaSql()
	{
		var assembly = typeof(PostgresSchema).Assembly;
		using var stream = assembly.GetManifestResourceStream(InitialSchemaResourceName)
			?? throw new StorageException(
				StorageErrorCode.Unknown,
				$"missing embedded PostgreSQL migration resource \"{InitialSchemaResourceName}\"");

		using var reader = new StreamReader(stream, Encoding.UTF8);
		return reader.ReadToEnd();
	}

	[GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,62}\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture)]
	private static partial Regex SchemaIdentifierRegex();
}

internal static class PostgresSchemaInitializer
{
	internal static async Task<bool> InitializeAsync(
		NpgsqlDataSource dataSource,
		string schema,
		bool enableVectorExtension,
		DateTimeOffset now,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		var effectiveSchema = PostgresSchema.ValidateSchemaName(schema);
		var quotedSchema = PostgresSchema.QuoteIdentifier(effectiveSchema);
		var lockKey = PostgresSchema.ComputeAdvisoryLockKey($"schema-init:{effectiveSchema}");

		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
		await using (var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
		{
			try
			{
				await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@lockKey);", connection, transaction))
				{
					lockCommand.Parameters.AddWithValue("lockKey", lockKey);
					_ = await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
				}

				if (!string.Equals(effectiveSchema, PostgresSchema.DefaultSchema, StringComparison.Ordinal))
				{
					await using var createSchemaCommand = new NpgsqlCommand(
						$"CREATE SCHEMA IF NOT EXISTS {quotedSchema};",
						connection,
						transaction);
					_ = await createSchemaCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

					await using var setSearchPathCommand = new NpgsqlCommand(
						$"SET LOCAL search_path TO {quotedSchema}, public;",
						connection,
						transaction);
					_ = await setSearchPathCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
				}
				else
				{
					await using var setSearchPathCommand = new NpgsqlCommand(
						"SET LOCAL search_path TO public;",
						connection,
						transaction);
					_ = await setSearchPathCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
				}

				await using (var ensureMigrationsCommand = new NpgsqlCommand(
					"""
					CREATE TABLE IF NOT EXISTS schema_migrations (
						version INTEGER PRIMARY KEY,
						applied_at TIMESTAMPTZ NOT NULL
					);
					""",
					connection,
					transaction))
				{
					_ = await ensureMigrationsCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
				}

				int version;
				await using (var versionCommand = new NpgsqlCommand(
					"SELECT COALESCE(MAX(version), 0) FROM schema_migrations;",
					connection,
					transaction))
				{
					var scalar = await versionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
					version = Convert.ToInt32(scalar, CultureInfo.InvariantCulture);
				}

				if (version == 0)
				{
					await using (var ddlCommand = new NpgsqlCommand(
						PostgresSchema.LoadInitialSchemaSql(),
						connection,
						transaction))
					{
						_ = await ddlCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
					}

					await using var recordVersionCommand = new NpgsqlCommand(
						"INSERT INTO schema_migrations (version, applied_at) VALUES (@version, @appliedAt);",
						connection,
						transaction);
					recordVersionCommand.Parameters.AddWithValue("version", PostgresSchema.CurrentSchemaVersion);
					recordVersionCommand.Parameters.AddWithValue("appliedAt", now.ToUniversalTime());
					_ = await recordVersionCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
				}
				else if (version != PostgresSchema.CurrentSchemaVersion)
				{
					throw new StorageException(
						StorageErrorCode.Unknown,
						$"PostgreSQL schema mismatch: found version {version}, expected {PostgresSchema.CurrentSchemaVersion}");
				}

				await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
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

		if (!enableVectorExtension)
		{
			return false;
		}

		return await TryEnableVectorExtensionAsync(connection, cancellationToken).ConfigureAwait(false);
	}

	internal static async Task EnsureCatalogEmbeddingVectorTableAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction? tx,
		string schema,
		int dimensions,
		CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(conn);
		var effectiveSchema = PostgresSchema.ValidateSchemaName(schema);
		var table = PostgresSchema.CatalogEmbeddingVectorTable(dimensions);

		if (tx is not null)
		{
			var lockKey = PostgresSchema.ComputeAdvisoryLockKey($"vector-table:{effectiveSchema}:{dimensions}");
			await using var lockCommand = new NpgsqlCommand("SELECT pg_advisory_xact_lock(@lockKey);", conn, tx);
			lockCommand.Parameters.AddWithValue("lockKey", lockKey);
			_ = await lockCommand.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
		}

		var sql = string.Create(
			CultureInfo.InvariantCulture,
			$"""
			CREATE TABLE IF NOT EXISTS {table} (
				embedding_id BIGINT PRIMARY KEY REFERENCES catalog_embeddings(embedding_id) ON DELETE CASCADE,
				embedding vector({dimensions}) NOT NULL
			);
			""");

		await using var command = new NpgsqlCommand(sql, conn, tx);
		_ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
	}

	internal static async Task<bool> TableExistsAsync(
		NpgsqlConnection conn,
		NpgsqlTransaction? tx,
		string schema,
		string tableName,
		CancellationToken ct = default)
	{
		ArgumentNullException.ThrowIfNull(conn);
		ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

		var effectiveSchema = PostgresSchema.ValidateSchemaName(schema);
		await using var command = new NpgsqlCommand(
			"""
			SELECT 1
			FROM information_schema.tables
			WHERE table_schema = @schema
				AND table_name = @tableName
			LIMIT 1;
			""",
			conn,
			tx);
		command.Parameters.AddWithValue("schema", effectiveSchema);
		command.Parameters.AddWithValue("tableName", tableName);
		return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
	}

	private static async Task<bool> TryEnableVectorExtensionAsync(
		NpgsqlConnection connection,
		CancellationToken cancellationToken)
	{
		if (await IsVectorExtensionInstalledAsync(connection, cancellationToken).ConfigureAwait(false))
		{
			return await IsVectorTypeUsableAsync(connection, cancellationToken).ConfigureAwait(false);
		}

		if (!await IsVectorExtensionAvailableAsync(connection, cancellationToken).ConfigureAwait(false))
		{
			return false;
		}

		var created = await TryExecuteCreateVectorExtensionAsync(
			connection,
			"CREATE EXTENSION IF NOT EXISTS vector SCHEMA public;",
			cancellationToken).ConfigureAwait(false);

		if (!created)
		{
			_ = await TryExecuteCreateVectorExtensionAsync(
				connection,
				"CREATE EXTENSION IF NOT EXISTS vector;",
				cancellationToken).ConfigureAwait(false);
		}

		return await IsVectorExtensionInstalledAsync(connection, cancellationToken).ConfigureAwait(false) &&
			await IsVectorTypeUsableAsync(connection, cancellationToken).ConfigureAwait(false);
	}

	private static async Task<bool> IsVectorExtensionInstalledAsync(
		NpgsqlConnection connection,
		CancellationToken cancellationToken)
	{
		await using var command = new NpgsqlCommand(
			"SELECT 1 FROM pg_extension WHERE extname = 'vector' LIMIT 1;",
			connection);
		return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
	}

	private static async Task<bool> IsVectorExtensionAvailableAsync(
		NpgsqlConnection connection,
		CancellationToken cancellationToken)
	{
		try
		{
			await using var command = new NpgsqlCommand(
				"SELECT 1 FROM pg_available_extensions WHERE name = 'vector' LIMIT 1;",
				connection);
			return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
		}
		catch (PostgresException)
		{
			return false;
		}
	}

	private static async Task<bool> TryExecuteCreateVectorExtensionAsync(
		NpgsqlConnection connection,
		string sql,
		CancellationToken cancellationToken)
	{
		try
		{
			await using var command = new NpgsqlCommand(sql, connection);
			_ = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
			return true;
		}
		catch (PostgresException)
		{
			return false;
		}
	}

	private static async Task<bool> IsVectorTypeUsableAsync(
		NpgsqlConnection connection,
		CancellationToken cancellationToken)
	{
		try
		{
			await using var command = new NpgsqlCommand("SELECT '[1]'::vector(1)::text;", connection);
			return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
		}
		catch (PostgresException)
		{
			return false;
		}
	}
}
