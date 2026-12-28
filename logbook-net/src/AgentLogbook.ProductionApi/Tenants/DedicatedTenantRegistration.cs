using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.DedicatedDatabases;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>
/// Registers a dedicated tenant database for the running API. An operator creates the database first: the API creates, changes and
/// drops no database. The database must be empty, so the next setup prepares it, or an Agent Logbook database.
/// </summary>
/// <param name="control">The control database.</param>
/// <param name="sharedData">The shared data database, as the runtime role.</param>
/// <param name="controlDatabase">The name of the control database.</param>
/// <param name="sharedDataDatabase">The name of the shared data database.</param>
/// <param name="open">Connections to a database of the same server, as the runtime role.</param>
internal sealed class DedicatedTenantRegistration(
	IControlStore control,
	NpgsqlDataSource sharedData,
	string controlDatabase,
	string sharedDataDatabase,
	Func<string, NpgsqlDataSource> open)
{
	/// <exception cref="ControlStoreException">The tenant or the database cannot be used. Nothing was changed.</exception>
	public async Task<ControlTenant> RegisterAsync(NewTenant tenant, string? databaseName, CancellationToken cancellationToken)
	{
		var database = PostgresControlStore.DedicatedDatabaseName(tenant, databaseName, sharedDataDatabase);
		if (database == controlDatabase)
		{
			throw new ControlStoreException($"'{database}' is the control database.");
		}

		await RequireEmptyOrLogbookAsync(database, cancellationToken);
		return await control.RegisterDedicatedTenantAsync(tenant, database, cancellationToken);
	}

	private async Task RequireEmptyOrLogbookAsync(string database, CancellationToken cancellationToken)
	{
		await using (var exists = sharedData.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)"))
		{
			exists.Parameters.AddWithValue(database);
			if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
			{
				throw new ControlStoreException($"The database '{database}' does not exist. An operator creates it first.");
			}
		}

		var owner = await PostgresDedicatedDatabase.LedgerOwnerAsync(sharedData, cancellationToken);
		DatabaseContent content;
		try
		{
			await using var candidate = open(database);
			content = await PostgresDedicatedDatabase.InspectAsync(candidate, owner, cancellationToken);
		}
		catch (NpgsqlException exception)
		{
			var state = exception is PostgresException postgres ? $" (SQLSTATE {postgres.SqlState})" : "";
			throw new ControlStoreException($"The API cannot check the database '{database}'{state}. Nothing was changed.");
		}

		if (content == DatabaseContent.Other)
		{
			throw new ControlStoreException($"The database '{database}' is not an Agent Logbook database. Nothing was changed.");
		}
	}
}
