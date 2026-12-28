using AgentLogbook.ProductionApi.Setup;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.DedicatedDatabases;
using AgentLogbook.Storage.Postgres.TenantPurge;

namespace AgentLogbook.ProductionApi.Tenants;

/// <summary>
/// Removes an archived tenant for good: its rows in the shared data database, or its dedicated database, and then its registration. The
/// operator confirms with the slug of the tenant.
/// </summary>
internal static class ArchivedTenantPurge
{
	/// <summary>Returns 0 after the purge, or 2 when the command has no matching confirmation and nothing was changed.</summary>
	/// <exception cref="ControlStoreException">The tenant is unknown or not archived, or its database is not a dedicated one.</exception>
	public static async Task<int> RunAsync(
		PurgeTenantCommand command,
		PostgresControlStore store,
		DatabaseSetupConfiguration setup,
		ProductionHostDependencies dependencies,
		TextWriter stdout,
		CancellationToken cancellationToken)
	{
		var id = Guid.TryParse(command.Tenant, out var parsed) ? parsed : (Guid?)null;
		var tenants = await store.ListTenantsAsync(status: null, cancellationToken);
		var tenant = tenants.FirstOrDefault(candidate => candidate.Id == id || candidate.Slug == command.Tenant)
			?? throw new ControlStoreException($"Tenant '{command.Tenant}' does not exist.");
		if (tenant.Status != TenantStatus.Archived)
		{
			throw new ControlStoreException($"Tenant '{tenant.Slug}' is not archived. Archive it first.");
		}

		if (command.Confirm != tenant.Slug)
		{
			var effect = tenant.DedicatedDatabase is { } database
				? $"drops the database '{database}' and deletes its registration"
				: $"deletes its rows in the database '{setup.Target.Database}' and its registration";
			stdout.WriteLine(
				$"Tenant '{tenant.Slug}' ({tenant.DataTenantId}) is archived. A purge permanently {effect}. Nothing was changed. "
				+ $"To purge, run: {TenantCommand.Verb} purge {tenant.Slug} --confirm {tenant.Slug}");
			return 2;
		}

		await store.PurgeArchivedTenantAsync(
			tenant.Id,
			locked => locked.DedicatedDatabase is { } database
				? DropDatabaseAsync(locked, database, setup, dependencies, cancellationToken)
				: DeleteRowsAsync(locked, setup, dependencies, cancellationToken),
			cancellationToken);
		stdout.WriteLine(tenant.DedicatedDatabase is { } dropped
			? $"Purged the tenant '{tenant.Slug}': dropped the database '{dropped}' and deleted its registration."
			: $"Purged the tenant '{tenant.Slug}': deleted its rows in the database '{setup.Target.Database}' and its registration.");
		return 0;
	}

	private static async Task DeleteRowsAsync(ControlTenant tenant, DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		await using var owner = DatabaseSetup.CreateOwnerSource(setup, setup.Target, dependencies);
		await PostgresTenantDataPurge.DeleteAsync(owner, tenant.DataTenantId, cancellationToken);
	}

	/// <summary>
	/// Drops the dedicated database of <paramref name="tenant"/>. The registration does not prove what is in the database, so it is dropped
	/// only when it is empty or a data database of this deployment with no row of another tenant.
	/// </summary>
	private static async Task DropDatabaseAsync(
		ControlTenant tenant, string database, DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		// The registration refuses these names, but the settings of the deployment can change after it.
		if (database == setup.Target.Database || database == setup.ControlDatabaseName || PostgresDedicatedDatabase.IsServerDatabase(database))
		{
			throw new ControlStoreException($"'{database}' is a database of the deployment or of the server, not a dedicated tenant database. Nothing was changed.");
		}

		await using var server = ProductionDatabase.Create(setup.Target with { Database = "postgres" }, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
		await using (var exists = server.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)"))
		{
			exists.Parameters.AddWithValue(database);
			// The operator dropped it, or an earlier purge did and then could not delete the registration.
			if (!(bool)(await exists.ExecuteScalarAsync(cancellationToken))!)
			{
				return;
			}
		}

		await DedicatedDatabaseDrop.RequireOwnershipAsync(server, database, setup, cancellationToken);
		await RequireOnlyTenantDataAsync(tenant, database, setup, dependencies, cancellationToken);
		await DedicatedDatabaseDrop.RunAsync(server, database, setup, cancellationToken);
	}

	/// <summary>Refuses a database that is of another application or that holds data that is not of the tenant. It changes nothing.</summary>
	private static async Task RequireOnlyTenantDataAsync(
		ControlTenant tenant, string database, DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		var target = setup.Target with { Database = database };
		DatabaseContent content;
		await using (var source = ProductionDatabase.Create(target, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode))
		{
			content = await PostgresDedicatedDatabase.InspectAsync(source, setup.OwnerRole, cancellationToken);
		}

		if (content == DatabaseContent.Empty)
		{
			return;
		}

		var reason = "is not an Agent Logbook database";
		if (content == DatabaseContent.Logbook)
		{
			await using var owner = DatabaseSetup.CreateOwnerSource(setup, target, dependencies);
			if (!await PostgresDedicatedDatabase.HoldsOtherDataAsync(owner, tenant.DataTenantId, cancellationToken))
			{
				return;
			}

			reason = "holds data that is not of the tenant";
		}

		throw new ControlStoreException(
			$"The database '{database}' {reason}. Nothing was changed. To remove only the registration of the tenant, rename or drop the database yourself and run the purge again.");
	}
}
