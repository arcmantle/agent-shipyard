using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>Makes a database login role exist for an identity of the deployment.</summary>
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
internal sealed class AzurePrincipalRegistrar(DatabaseSetupConfiguration setup, IDatabaseTokenProvider tokens, SslMode? sslMode) : IPrincipalRegistrar
{
	public async Task EnsureRoleAsync(DatabaseIdentity identity, CancellationToken cancellationToken)
	{
		await using var registration = ProductionDatabase.Create(setup.Target with { Database = "postgres" }, setup.Setup, tokens, sslMode);
		await using var exists = registration.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)");
		exists.Parameters.AddWithValue(identity.Role);
		if ((bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
		{
			return;
		}

		await using var create = registration.CreateCommand("SELECT * FROM pgaadauth_create_principal_with_oid($1, $2, 'service', false, false)");
		create.Parameters.AddWithValue(identity.Role);
		create.Parameters.AddWithValue(identity.PrincipalId!);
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
/// Registers a password role on a standard PostgreSQL server: it creates the role, or sets the password of an existing role, so a new password
/// in the settings takes effect at the next setup. The statement carries a SCRAM-SHA-256 verifier, not the password, so a server log of the
/// statement shows no password.
/// </summary>
internal sealed class PasswordPrincipalRegistrar(DatabaseSetupConfiguration setup, IDatabaseTokenProvider tokens, SslMode? sslMode) : IPrincipalRegistrar
{
	private const int Iterations = 4096;

	public async Task EnsureRoleAsync(DatabaseIdentity identity, CancellationToken cancellationToken)
	{
		await using var registration = ProductionDatabase.Create(setup.Target, setup.Setup, tokens, sslMode);
		await using var connection = await registration.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		// Replicas that start together run this one after the other, under the lock of the role setup.
		await DatabaseRoleSetup.LockAsync(connection, transaction, cancellationToken);
		await using var exists = new NpgsqlCommand("SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = $1)", connection, transaction);
		exists.Parameters.AddWithValue(identity.Role);
		var verb = (bool)(await exists.ExecuteScalarAsync(cancellationToken))! ? "ALTER" : "CREATE";

		// A role statement accepts no parameters. The role name is checked by the settings and quoted; the verifier is base64 text.
		await using var write = new NpgsqlCommand($"{verb} ROLE {DatabaseRoleSetup.Quote(identity.Role)} LOGIN PASSWORD '{Verifier(identity.Password!.Value)}'", connection, transaction);
		await write.ExecuteNonQueryAsync(cancellationToken);
		await transaction.CommitAsync(cancellationToken);
	}

	/// <summary>The stored form of a password in PostgreSQL. Npgsql normalizes the password in the same way when it signs in.</summary>
	private static string Verifier(string password)
	{
		var salt = RandomNumberGenerator.GetBytes(16);
		var salted = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC)), salt, Iterations, HashAlgorithmName.SHA256, SHA256.HashSizeInBytes);
		var storedKey = SHA256.HashData(HMACSHA256.HashData(salted, "Client Key"u8));
		var serverKey = HMACSHA256.HashData(salted, "Server Key"u8);
		return $"SCRAM-SHA-256${Iterations}:{Convert.ToBase64String(salt)}${Convert.ToBase64String(storedKey)}:{Convert.ToBase64String(serverKey)}";
	}
}

/// <summary>
/// The role contract of one database of the deployment (the control database, the shared data database or a dedicated tenant database), as
/// the setup identity applies it at every setup:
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
		await LockAsync(connection, transaction, cancellationToken);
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

	internal static Task LockAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken) =>
		ExecuteAsync(connection, transaction, "SELECT pg_advisory_xact_lock(hashtext(current_database()), hashtext('agent_logbook_role_setup'))", cancellationToken);

	private static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
	{
		await using var command = new NpgsqlCommand(sql, connection, transaction);
		await command.ExecuteNonQueryAsync(cancellationToken);
	}

	internal static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}
