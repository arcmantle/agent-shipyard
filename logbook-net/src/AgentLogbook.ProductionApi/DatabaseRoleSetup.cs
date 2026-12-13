using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>Makes a database login role exist for a managed identity of the deployment.</summary>
internal interface IPrincipalRegistrar
{
	/// <summary>Creates the login role <see cref="DatabaseIdentity.Role"/> for the identity when it does not exist. An existing role is accepted.</summary>
	Task EnsureRoleAsync(DatabaseIdentity identity, CancellationToken cancellationToken);
}

/// <summary>
/// Registers a managed identity as a PostgreSQL role with the <c>pgaadauth</c> functions of Azure Database for PostgreSQL. Azure installs the
/// functions in the <c>postgres</c> database only, so this uses a separate connection to it as the setup identity. Nothing in this repository
/// runs against Azure: the statement follows the Azure documentation, and a live deployment must confirm it.
/// </summary>
internal sealed class AzurePrincipalRegistrar(DatabaseSetupConfiguration setup, IDatabaseTokenProvider tokens, SslMode sslMode) : IPrincipalRegistrar
{
	public async Task EnsureRoleAsync(DatabaseIdentity identity, CancellationToken cancellationToken)
	{
		await using var registration = ProductionDatabase.Create(
			setup.Target with { Database = "postgres", Username = setup.Setup.Role },
			setup.Setup.ClientId,
			tokens,
			sslMode);
		await using var exists = registration.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)");
		exists.Parameters.AddWithValue(identity.Role);
		if ((bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
		{
			return;
		}

		await using var create = registration.CreateCommand("SELECT * FROM pgaadauth_create_principal_with_oid($1, $2, 'service', false, false)");
		create.Parameters.AddWithValue(identity.Role);
		create.Parameters.AddWithValue(identity.PrincipalId);
		try
		{
			await create.ExecuteNonQueryAsync(cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DuplicateObject)
		{
			// Another replica registered the same identity first.
		}
	}
}

/// <summary>
/// The role and database contract of the isolated <c>agent_logbook</c> database, as the setup identity applies it at every start:
/// the schema-owner role without login, the runtime and migration login roles without any special right, the migration role allowed to act
/// as the owner and not to pass that on, connection to this database for the runtime and migration roles only, and the <c>public</c> schema
/// owned by the owner role with no creation right for others. The grants on the tables belong to <see cref="AgentLogbook.Storage.Postgres.PostgresSchemaInitializer"/>,
/// which runs afterwards as the migration role.
/// </summary>
internal static class DatabaseRoleSetup
{
	private const string Attributes = "NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS";

	public static async Task ConfigureAsync(NpgsqlDataSource setupDataSource, DatabaseSetupConfiguration setup, CancellationToken cancellationToken)
	{
		await using var connection = await setupDataSource.OpenConnectionAsync(cancellationToken);

		// The login is the setup identity of the configuration. A changed identity is refused before any change.
		await using (var session = new NpgsqlCommand("SELECT current_user", connection))
		{
			if ((string?)await session.ExecuteScalarAsync(cancellationToken) != setup.Setup.Role)
			{
				throw new InvalidOperationException("The database login is not the setup identity.");
			}
		}

		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		// Replicas that start together run this one after the other.
		await ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock(hashtext(current_database()), hashtext('agent_logbook_role_setup'))", cancellationToken);
		var owner = Quote(setup.OwnerRole);
		var runtime = Quote(setup.Runtime.Role);
		var migration = Quote(setup.Migration.Role);

		await using (var existing = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)", connection, transaction))
		{
			existing.Parameters.AddWithValue(setup.OwnerRole);
			if (!(bool)(await existing.ExecuteScalarAsync(cancellationToken))!)
			{
				await ExecuteAsync(connection, transaction, $"CREATE ROLE {owner} NOLOGIN {Attributes}", cancellationToken);
			}
		}

		var database = Quote(setup.Target.Database);
		foreach (var statement in new[]
		{
			$"ALTER ROLE {owner} NOLOGIN {Attributes}",
			$"ALTER ROLE {runtime} LOGIN {Attributes}",
			$"ALTER ROLE {migration} LOGIN {Attributes}",
			$"GRANT {owner} TO {migration} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE",
			$"REVOKE ALL ON DATABASE {database} FROM PUBLIC",
			$"GRANT CONNECT ON DATABASE {database} TO {runtime}, {migration}",
			// The search migration installs the trusted extension pg_trgm. A trusted extension needs the CREATE right on the database for the role that installs it, here the owner role.
			$"GRANT CREATE ON DATABASE {database} TO {owner}",
			$"ALTER SCHEMA public OWNER TO {owner}",
			"REVOKE CREATE ON SCHEMA public FROM PUBLIC",
		})
		{
			await ExecuteAsync(connection, transaction, statement, cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
	}

	private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
	{
		await using var command = new NpgsqlCommand(sql, connection, transaction);
		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
