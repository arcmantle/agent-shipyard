using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ControlDatabase;

/// <summary>
/// Creates, upgrades, or validates the control database schema, with the same rules as
/// <see cref="PostgresSchemaInitializer"/>: one transaction under one advisory lock, a migration ledger and a
/// schema signature before and after each migration.
/// </summary>
public static class PostgresControlSchemaInitializer
{
	/// <summary>The ledger entry of the first control schema.</summary>
	public const string BaselineId = "agent-logbook-control-baseline-1";

	/// <summary>The ledger entry of the migration that shortens legacy personal tenant slugs.</summary>
	public const string ShortPersonalSlugsId = "agent-logbook-control-002-short-personal-slugs";

	/// <summary>The signature of the schema that the control baseline script creates.</summary>
	internal const string BaselineSignature = "9638de21cf0615d391893f71964d0763d3f0802e1f78d70963a30e2b64f1fd21";

	private const string LedgerTable = "control_schema_migrations";

	/// <summary>The migrations of the control database in the order that the initializer applies them. A later change adds one entry here.</summary>
	internal static readonly PostgresMigrationChain Chain = new(
	[
		new PostgresMigration(
			BaselineId,
			PostgresSchemaInitializer.ReadEmbeddedScript("AgentLogbook.Storage.Postgres.ControlDatabase.control-baseline.sql"),
			BaselineSignature),
		new PostgresMigration(
			ShortPersonalSlugsId,
			PostgresSchemaInitializer.ReadEmbeddedScript("AgentLogbook.Storage.Postgres.ControlDatabase.002-short-personal-slugs.sql"),
			BaselineSignature),
	]);

	/// <summary>
	/// Initializes the control database that <paramref name="dataSource"/> connects to. With <paramref name="roles"/>,
	/// the transaction acts as the schema owner and the runtime role gets only the access that the control store needs.
	/// </summary>
	/// <exception cref="UnrecognizedSchemaException">The schema is not empty and is not a control schema.</exception>
	public static Task<PostgresSchemaInitialization> InitializeAsync(
		NpgsqlDataSource dataSource,
		PostgresSchemaRoles? roles = null,
		CancellationToken cancellationToken = default) =>
		InitializeAsync(dataSource, Chain, roles, cancellationToken);

	internal static Task<PostgresSchemaInitialization> InitializeAsync(
		NpgsqlDataSource dataSource,
		PostgresMigrationChain chain,
		PostgresSchemaRoles? roles = null,
		CancellationToken cancellationToken = default) =>
		PostgresSchemaInitializer.InitializeAsync(dataSource, chain, LedgerTable, GrantControlAccessAsync, roles, cancellationToken);

	/// <summary>
	/// The reviewed access of the runtime role: <c>SELECT</c> and <c>INSERT</c> on each table, <c>UPDATE</c> of the listed columns only, and
	/// <c>DELETE</c> where it is set. The runtime role never deletes a user or a tenant: a tenant is archived, and a purge is an operator
	/// action with other credentials. It updates only the columns that the control store changes, so it cannot change the database of a
	/// tenant or the Entra identity of a user.
	/// </summary>
	internal static readonly IReadOnlyList<(string Table, string[] UpdateColumns, bool Delete)> RuntimeAccess =
	[
		("control_users", ["display_name", "email", "upn", "updated_at"], false),
		("control_tenants", ["slug", "display_name", "status", "updated_at"], false),
		("control_tenant_memberships", ["role", "updated_at"], true),
		("control_tenant_preassignments", ["role", "updated_at"], true),
	];

	private static async Task GrantControlAccessAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string schema, string runtime)
	{
		foreach (var (table, updateColumns, delete) in RuntimeAccess)
		{
			await connection.ExecuteAsync(
				$"GRANT SELECT, INSERT{(delete ? ", DELETE" : "")}, UPDATE ({string.Join(", ", updateColumns)}) ON {schema}.{table} TO {runtime}",
				transaction: transaction);
		}
	}
}
