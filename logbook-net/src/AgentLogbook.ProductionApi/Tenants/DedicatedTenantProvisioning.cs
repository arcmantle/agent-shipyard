using AgentLogbook.ProductionApi.Setup;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.DedicatedDatabases;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>
/// Creates a dedicated tenant database with the setup identity, prepares it like the shared data database, and then registers the tenant.
/// The registration is last, so the API never sees a tenant whose database is not ready. A run that failed can run again: it takes the
/// database that the earlier run created.
/// </summary>
internal static class DedicatedTenantProvisioning
{
	/// <exception cref="ControlStoreException">The tenant or the database name cannot be used. Nothing was changed.</exception>
	public static async Task<ControlTenant> RunAsync(
		CreateDedicatedTenantCommand command,
		PostgresControlStore store,
		DatabaseSetupConfiguration setup,
		ProductionHostDependencies dependencies,
		CancellationToken cancellationToken)
	{
		var database = PostgresControlStore.DedicatedDatabaseName(command.Tenant, command.Database, setup.Target.Database);
		var tenants = await store.ListTenantsAsync(status: null, cancellationToken);
		if (tenants.Any(tenant => tenant.Slug == command.Tenant.Slug))
		{
			throw new ControlStoreException($"A tenant with the slug '{command.Tenant.Slug}' already exists.");
		}

		if (database == setup.ControlDatabaseName || tenants.Any(tenant => tenant.DedicatedDatabase == database))
		{
			throw new ControlStoreException($"The database '{database}' is already in use.");
		}

		await CreateDatabaseAsync(database, setup, dependencies, cancellationToken);
		await DatabaseSetup.PrepareDataDatabaseAsync(setup, database, dependencies, cancellationToken);
		return await store.RegisterDedicatedTenantAsync(command.Tenant, database, cancellationToken);
	}

	/// <summary>
	/// Creates the database. An existing one must be empty or an Agent Logbook data database with no tenant data: the tenant gets the whole
	/// database, and a purge of the tenant drops it.
	/// </summary>
	private static async Task CreateDatabaseAsync(string database, DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		await using var server = ProductionDatabase.Create(setup.Target with { Database = "postgres" }, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
		await using var exists = server.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)");
		exists.Parameters.AddWithValue(database);
		if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
		{
			// template0 is always empty. template1 has what an administrator put in it.
			await using var create = server.CreateCommand($"CREATE DATABASE {DatabaseRoleSetup.Quote(database)} TEMPLATE template0");
			await create.ExecuteNonQueryAsync(cancellationToken);
			return;
		}

		var target = setup.Target with { Database = database };
		// An empty database has no row to check, and the migration identity may not be able to connect to it before the setup.
		if (await DatabaseSetup.RequireEmptyOrLogbookAsync(setup with { Target = target }, dependencies, cancellationToken) == DatabaseContent.Empty)
		{
			return;
		}

		await using var owner = DatabaseSetup.CreateOwnerSource(setup, target, dependencies);
		if (await PostgresDedicatedDatabase.HoldsOtherDataAsync(owner, tenantId: null, cancellationToken))
		{
			throw new ControlStoreException($"The database '{database}' already holds data. A dedicated tenant needs a new or empty database. Nothing was changed.");
		}
	}
}
