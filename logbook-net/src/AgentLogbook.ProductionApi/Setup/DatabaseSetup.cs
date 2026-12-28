using AgentLogbook.Instructions;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.DedicatedDatabases;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.ProductionApi.Setup;

/// <summary>
/// The database setup with the setup and migration identities. It registers the runtime and migration roles and applies the role contract
/// as the setup identity. Then, as the migration identity, it sets up each schema as the owner role (one transaction under the lock; an
/// unrecognized schema is refused), grants the runtime role its reviewed access, and installs the instruction defaults of this release in
/// each data database. It prepares the control database, the shared data database, and every active dedicated tenant database that the
/// control database lists. It creates no database and opens no listener.
/// </summary>
internal static class DatabaseSetup
{
	/// <returns>Null, or the message about the dedicated tenant databases that could not be prepared. Every other database is ready then.</returns>
	/// <exception cref="ProductionStartupException">A step for the roles, the control database or the shared data database failed. The message contains no setting value and no token.</exception>
	public static async Task<string?> RunAsync(DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		var stage = "control database connection";
		try
		{
			await using var control = ProductionDatabase.Create(setup.ControlTarget, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
			await using var setupLock = await LockAsync(control, cancellationToken);

			var roles = Roles(setup);
			IPrincipalRegistrar registrar = dependencies.Registrar
				?? (setup.Setup.Password is null
					? new AzurePrincipalRegistrar(setup, dependencies.Tokens, dependencies.DatabaseSslMode)
					: new PasswordPrincipalRegistrar(setup, dependencies.Tokens, dependencies.DatabaseSslMode));
			stage = "role registration";
			await registrar.EnsureRoleAsync(setup.Runtime, cancellationToken);
			await registrar.EnsureRoleAsync(setup.Migration, cancellationToken);

			stage = "control database role setup";
			await DatabaseRoleSetup.ConfigureAsync(control, setup with { Target = setup.ControlTarget }, cancellationToken);
			stage = "role setup";
			await ConfigureRolesAsync(setup, dependencies, cancellationToken);

			stage = "control database schema setup";
			await using (var controlMigration = ProductionDatabase.Create(setup.ControlTarget, setup.Migration, dependencies.Tokens, dependencies.DatabaseSslMode))
			{
				await PostgresControlSchemaInitializer.InitializeAsync(controlMigration, roles, cancellationToken);
			}

			stage = "schema setup";
			await using var migration = ProductionDatabase.Create(setup.Target, setup.Migration, dependencies.Tokens, dependencies.DatabaseSslMode);
			await PostgresSchemaInitializer.InitializeAsync(migration, roles, cancellationToken);
			stage = "instruction defaults";
			await ImportInstructionDefaultsAsync(migration, setup, dependencies, cancellationToken);

			stage = "dedicated tenant list";
			return await PrepareDedicatedDatabasesAsync(setup, dependencies, cancellationToken);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			throw new ProductionStartupException($"Database setup failed at stage '{stage}': {Describe(exception)}", exception);
		}
	}

	/// <summary>
	/// Applies the role contract and the data schema to a dedicated tenant database. The database must be empty or a data database of this
	/// deployment: the role contract changes its rights, so the check comes first.
	/// </summary>
	/// <exception cref="ControlStoreException">The database is of another application. Nothing was changed.</exception>
	public static async Task PrepareDataDatabaseAsync(
		DatabaseSetupConfiguration setup, string database, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		var target = setup with { Target = setup.Target with { Database = database } };
		await RequireEmptyOrLogbookAsync(target, dependencies, cancellationToken);
		await ConfigureRolesAsync(target, dependencies, cancellationToken);
		await using var migration = ProductionDatabase.Create(target.Target, target.Migration, dependencies.Tokens, dependencies.DatabaseSslMode);
		await PostgresSchemaInitializer.InitializeAsync(migration, Roles(target), cancellationToken);
		await ImportInstructionDefaultsAsync(migration, target, dependencies, cancellationToken);
	}

	/// <summary>Refuses a database of the server or of another application: one with objects and no ledger of this deployment. It changes nothing.</summary>
	/// <param name="setup">The configuration with the database to check as its target.</param>
	/// <returns><see cref="DatabaseContent.Empty"/> or <see cref="DatabaseContent.Logbook"/>.</returns>
	/// <exception cref="ControlStoreException">The database cannot be a dedicated tenant database.</exception>
	public static async Task<DatabaseContent> RequireEmptyOrLogbookAsync(DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		if (PostgresDedicatedDatabase.IsServerDatabase(setup.Target.Database))
		{
			throw new ControlStoreException($"The database '{setup.Target.Database}' belongs to the PostgreSQL server. Nothing was changed.");
		}

		await using var source = ProductionDatabase.Create(setup.Target, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
		var content = await PostgresDedicatedDatabase.InspectAsync(source, setup.OwnerRole, cancellationToken);
		return content != DatabaseContent.Other
			? content
			: throw new ControlStoreException($"The database '{setup.Target.Database}' exists and is not an Agent Logbook database. Nothing was changed.");
	}

	/// <summary>
	/// Waits until no other setup or operator command of this deployment runs, and holds that right until the connection closes. The roles
	/// belong to the server, so two runs must not change them at the same time, not even from different databases.
	/// </summary>
	public static async Task<NpgsqlConnection> LockAsync(NpgsqlDataSource control, CancellationToken cancellationToken)
	{
		var connection = await control.OpenConnectionAsync(cancellationToken);
		try
		{
			// The other run can take long, so the wait has no timeout. The caller can cancel it.
			await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtext('agent_logbook_setup'), 0)", connection) { CommandTimeout = 0 };
			await command.ExecuteNonQueryAsync(cancellationToken);
			return connection;
		}
		catch
		{
			await connection.DisposeAsync();
			throw;
		}
	}

	/// <summary>The control database as the migration identity that acts as the schema owner. Only setup and operator commands use it.</summary>
	public static NpgsqlDataSource CreateOwnerSource(DatabaseSetupConfiguration setup, DatabaseTarget target, ProductionHostDependencies dependencies) =>
		ProductionDatabase.Create(target, setup.Migration, dependencies.Tokens, dependencies.DatabaseSslMode, setup.OwnerRole);

	/// <summary>The error of a failed step without a setting value: the type and the SQLSTATE, or a message that is made for the operator.</summary>
	public static string Describe(Exception exception) => exception switch
	{
		// These messages name the schema or the tenant problem only.
		UnrecognizedSchemaException or ControlStoreException => exception.Message,
		PostgresException postgres => $"{nameof(PostgresException)} (SQLSTATE {postgres.SqlState}).",
		_ => $"{exception.GetType().Name}.",
	};

	/// <summary>Prepares every database, also after one failed, so one bad database does not keep the others on the old schema.</summary>
	private static async Task<string?> PrepareDedicatedDatabasesAsync(DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		IReadOnlyList<ControlTenant> tenants;
		await using (var owner = CreateOwnerSource(setup, setup.ControlTarget, dependencies))
		{
			tenants = await new PostgresControlStore(owner, setup.Target.Database).ListTenantsAsync(TenantStatus.Active, cancellationToken);
		}

		var failures = new List<string>();
		foreach (var database in tenants.Select(tenant => tenant.DedicatedDatabase).OfType<string>())
		{
			try
			{
				await PrepareDataDatabaseAsync(setup, database, dependencies, cancellationToken);
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				failures.Add($"'{database}': {Describe(exception)}");
			}
		}

		return failures.Count > 0 ? $"Database setup failed at stage 'dedicated tenant databases': {string.Join(" ", failures)}" : null;
	}

	private static async Task ConfigureRolesAsync(DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		await using var source = ProductionDatabase.Create(setup.Target, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode);
		await DatabaseRoleSetup.ConfigureAsync(source, setup, cancellationToken);
	}

	private static Task ImportInstructionDefaultsAsync(
		NpgsqlDataSource migration, DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken) =>
		InstructionDefaultsStore.ImportAsync(migration, EmbeddedInstructions.CreateBundle(dependencies.ToolVersion), setup.OwnerRole, cancellationToken);

	private static PostgresSchemaRoles Roles(DatabaseSetupConfiguration setup) => new(setup.OwnerRole, setup.Runtime.Role, setup.Migration.Role);
}
