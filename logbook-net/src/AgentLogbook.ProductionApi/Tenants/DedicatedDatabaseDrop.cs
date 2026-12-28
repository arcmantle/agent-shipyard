using AgentLogbook.Api.Setup;
using AgentLogbook.Storage.ControlDatabase;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>
/// Drops a dedicated tenant database, also while the API holds connections to it. A setup login that is no superuser can end the
/// connections of another role only with the rights of that role or of <c>pg_signal_backend</c>. So it gives itself the rights of the
/// runtime and migration roles for the drop, which it can when it administers them, and takes them back after it.
/// </summary>
internal static class DedicatedDatabaseDrop
{
	/// <summary>Refuses a setup login that does not own the database, which PostgreSQL does not let drop it.</summary>
	/// <param name="server">The setup identity on another database of the server.</param>
	/// <param name="database">The database to drop. It exists.</param>
	/// <param name="setup">The configuration of the setup identity.</param>
	/// <param name="cancellationToken">Cancels the operation.</param>
	/// <exception cref="ControlStoreException">The setup login cannot drop the database. The message says what to run.</exception>
	public static async Task RequireOwnershipAsync(NpgsqlDataSource server, string database, DatabaseSetupConfiguration setup, CancellationToken cancellationToken)
	{
		await using var command = server.CreateCommand("SELECT pg_has_role(datdba, 'USAGE') FROM pg_database WHERE datname = $1");
		command.Parameters.AddWithValue(database);
		if (await command.ExecuteScalarAsync(cancellationToken) is not true)
		{
			var login = setup.Setup.Role;
			throw new ControlStoreException(
				$"The setup login '{login}' does not own the database '{database}', so it cannot drop it. Nothing was changed. "
				+ $"As an administrator, run ALTER DATABASE {DatabaseRoleSetup.Quote(database)} OWNER TO {DatabaseRoleSetup.Quote(login)}; then run the purge again.");
		}
	}

	/// <param name="server">The setup identity on another database of the server.</param>
	/// <param name="database">The database to drop. The setup login owns it.</param>
	/// <param name="setup">The configuration of the setup identity and the roles of the API.</param>
	/// <param name="cancellationToken">Cancels the operation.</param>
	/// <exception cref="ControlStoreException">The setup login cannot end an open connection. The message says what to grant. Nothing was changed.</exception>
	public static async Task RunAsync(NpgsqlDataSource server, string database, DatabaseSetupConfiguration setup, CancellationToken cancellationToken)
	{
		var login = setup.Setup.Role;
		await using var connection = await server.OpenConnectionAsync(cancellationToken);
		var granted = new List<string>();
		try
		{
			foreach (var role in new[] { setup.Runtime.Role, setup.Migration.Role })
			{
				if (await IsAsync("SELECT pg_has_role($1, 'USAGE') OR pg_has_role('pg_signal_backend', 'USAGE')", role))
				{
					continue;
				}

				try
				{
					await ExecuteAsync($"GRANT {DatabaseRoleSetup.Quote(role)} TO CURRENT_USER WITH INHERIT TRUE, SET FALSE", cancellationToken);
					granted.Add(role);
				}
				catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
				{
					// The login does not administer the role. That matters only when the role has a connection, and then the drop says so.
				}
			}

			try
			{
				// FORCE ends the connections that are still open. It ends none when it cannot end all of them.
				await ExecuteAsync($"DROP DATABASE IF EXISTS {DatabaseRoleSetup.Quote(database)} WITH (FORCE)", cancellationToken);
			}
			catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
			{
				throw new ControlStoreException(
					$"The setup login '{login}' cannot end the open connections to the database '{database}'. Nothing was changed. "
					+ $"As an administrator, run GRANT pg_signal_backend TO {DatabaseRoleSetup.Quote(login)}; and close every superuser connection, or close all connections. Then run the purge again.");
			}
		}
		finally
		{
			foreach (var role in granted)
			{
				// Also after a cancellation: the login keeps no right that it had not before.
				await ExecuteAsync($"REVOKE {DatabaseRoleSetup.Quote(role)} FROM CURRENT_USER", CancellationToken.None);
			}
		}

		async Task<bool> IsAsync(string sql, string value)
		{
			await using var command = new NpgsqlCommand(sql, connection);
			command.Parameters.AddWithValue(value);
			return await command.ExecuteScalarAsync(cancellationToken) is true;
		}

		async Task ExecuteAsync(string sql, CancellationToken token)
		{
			await using var command = new NpgsqlCommand(sql, connection) { CommandTimeout = 0 };
			await command.ExecuteNonQueryAsync(token);
		}
	}
}
