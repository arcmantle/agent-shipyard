using AgentLogbook.Storage.Postgres.TenantPurge;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.DedicatedDatabases;

/// <summary>What the catalog of a database shows about its use.</summary>
public enum DatabaseContent
{
	/// <summary>No object of its own.</summary>
	Empty,

	/// <summary>The migration ledger of this deployment: a ledger that its owner role owns.</summary>
	Logbook,

	/// <summary>Anything else, as the database of another application.</summary>
	Other,
}

/// <summary>
/// The checks of a database before an operator action or the setup uses it as a dedicated tenant database. A registration names a database,
/// and nothing proves what is in it, so these checks run before the first change. They change nothing.
/// </summary>
public static class PostgresDedicatedDatabase
{
	/// <summary>The tables whose rows belong to the release, not to a tenant.</summary>
	private static readonly string[] ReleaseTables = ["schema_migrations", "instruction_bundles", "instruction_defaults"];

	/// <summary>
	/// The query part <c>content (owner)</c>: one row for each thing in the current database that someone put there, from every catalog of
	/// a database, so that nothing counts as nothing only because no check names it. An object is of a user when its OID is not below 16384,
	/// and it is its own object when it is no part of another one (<c>deptype</c> <c>i</c>) and no extension owns it (<c>e</c>). The owner is
	/// null for a kind of thing that the Logbook setup never makes. Left out, because they hold no data of their own: parts of the listed
	/// objects (columns, constraints, triggers, rules, policies, indexes of an operator family), statistics, comments, labels and the
	/// settings of the database.
	/// </summary>
	private const string ContentQuery = """
		temporary AS (SELECT oid FROM pg_namespace WHERE nspname ~ '^pg_(toast_)?temp_'),
		objects (catalog, id, owner) AS (
			SELECT 'pg_class'::regclass, oid, relowner FROM pg_class WHERE relnamespace NOT IN (SELECT oid FROM temporary)
			UNION ALL SELECT 'pg_type'::regclass, oid, typowner FROM pg_type WHERE typnamespace NOT IN (SELECT oid FROM temporary)
			UNION ALL SELECT 'pg_proc'::regclass, oid, proowner FROM pg_proc
			UNION ALL SELECT 'pg_namespace'::regclass, oid, nspowner FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'public'
			-- pg_upgrade and a restore give an extension to the login that runs them, so the extension of the software counts as the owner's.
			UNION ALL SELECT 'pg_extension'::regclass, oid, CASE WHEN extname = 'pg_trgm' THEN current_user::regrole::oid ELSE extowner END FROM pg_extension
			UNION ALL SELECT 'pg_language'::regclass, oid, lanowner FROM pg_language
			UNION ALL SELECT 'pg_operator'::regclass, oid, oprowner FROM pg_operator
			UNION ALL SELECT 'pg_opclass'::regclass, oid, opcowner FROM pg_opclass
			UNION ALL SELECT 'pg_opfamily'::regclass, oid, opfowner FROM pg_opfamily
			UNION ALL SELECT 'pg_collation'::regclass, oid, collowner FROM pg_collation
			UNION ALL SELECT 'pg_conversion'::regclass, oid, conowner FROM pg_conversion
			UNION ALL SELECT 'pg_ts_config'::regclass, oid, cfgowner FROM pg_ts_config
			UNION ALL SELECT 'pg_ts_dict'::regclass, oid, dictowner FROM pg_ts_dict
			UNION ALL SELECT 'pg_statistic_ext'::regclass, oid, stxowner FROM pg_statistic_ext
			UNION ALL SELECT 'pg_default_acl'::regclass, oid, defaclrole FROM pg_default_acl
			UNION ALL SELECT 'pg_ts_parser'::regclass, oid, NULL FROM pg_ts_parser
			UNION ALL SELECT 'pg_ts_template'::regclass, oid, NULL FROM pg_ts_template
			UNION ALL SELECT 'pg_am'::regclass, oid, NULL FROM pg_am
			UNION ALL SELECT 'pg_cast'::regclass, oid, NULL FROM pg_cast
			UNION ALL SELECT 'pg_transform'::regclass, oid, NULL FROM pg_transform
			UNION ALL SELECT 'pg_event_trigger'::regclass, oid, NULL FROM pg_event_trigger
			UNION ALL SELECT 'pg_publication'::regclass, oid, NULL FROM pg_publication
			UNION ALL SELECT 'pg_subscription'::regclass, oid, NULL FROM pg_subscription
				WHERE subdbid = (SELECT oid FROM pg_database WHERE datname = current_database())
			UNION ALL SELECT 'pg_foreign_data_wrapper'::regclass, oid, NULL FROM pg_foreign_data_wrapper
			UNION ALL SELECT 'pg_foreign_server'::regclass, oid, NULL FROM pg_foreign_server
			-- The view: only a superuser reads the catalog, which holds the passwords.
			UNION ALL SELECT 'pg_user_mapping'::regclass, umid, NULL FROM pg_user_mappings
		),
		content (owner) AS (
			SELECT owner FROM objects
			WHERE id >= 16384
				AND NOT EXISTS (SELECT 1 FROM pg_depend WHERE classid = catalog AND objid = id AND deptype IN ('e', 'i'))
			-- A large object can have any OID. Logical replication slots and prepared transactions belong to one database and have none.
			UNION ALL SELECT NULL FROM pg_largeobject_metadata
			UNION ALL SELECT NULL FROM pg_replication_slots WHERE database = current_database()
			UNION ALL SELECT NULL FROM pg_prepared_xacts WHERE database = current_database()
		)
		""";

	/// <summary>True for a database of the PostgreSQL server itself. It is never a tenant database, also when it is empty.</summary>
	public static bool IsServerDatabase(string database) => database is "postgres" or "template0" or "template1";

	/// <summary>
	/// The owner role of the deployment of <paramref name="dataDatabase"/>, a data database that the setup prepared: the owner of its
	/// migration ledger. A login without the setup configuration, as the running API, learns the role here.
	/// </summary>
	public static async Task<string> LedgerOwnerAsync(NpgsqlDataSource dataDatabase, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataDatabase);
		await using var command = dataDatabase.CreateCommand(
			"SELECT pg_get_userbyid(relowner) FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname = 'schema_migrations'");
		return await command.ExecuteScalarAsync(cancellationToken) as string
			?? throw new InvalidOperationException("The data database has no migration ledger. Run the database setup.");
	}

	/// <summary>
	/// What the database holds, for the deployment with <paramref name="ownerRole"/>. It reads the catalog only, so any login that can
	/// connect can run it.
	/// </summary>
	public static async Task<DatabaseContent> InspectAsync(NpgsqlDataSource source, string ownerRole, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(source);
		await using var connection = await source.OpenConnectionAsync(cancellationToken);
		var content = await connection.ExecuteScalarAsync<string>(new CommandDefinition(
			$"""
			WITH {ContentQuery}
			SELECT CASE
				WHEN EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname = 'schema_migrations' AND relowner = to_regrole(@ownerRole))
					THEN 'Logbook'
				WHEN NOT EXISTS (SELECT 1 FROM content) THEN 'Empty'
				ELSE 'Other'
			END
			""",
			new { ownerRole }, cancellationToken: cancellationToken));
		return Enum.Parse<DatabaseContent>(content!);
	}

	/// <summary>
	/// True when the database holds anything of someone other than the schema owner (see <see cref="ContentQuery"/>), or a table holds a
	/// row that is not of <paramref name="tenantId"/>, or any row of a tenant when it is null. The data source must act as the schema owner.
	/// </summary>
	public static async Task<bool> HoldsOtherDataAsync(NpgsqlDataSource owner, string? tenantId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(owner);
		await using var connection = await owner.OpenConnectionAsync(cancellationToken);
		// This transaction never commits, so no other session ever sees the lifted force of row-level security.
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		await connection.ExecuteAsync(Command("SELECT set_config('lock_timeout', @timeout, true)", new { timeout = TenantTransaction.LockTimeout }));
		if (await connection.ExecuteScalarAsync<bool>(Command(
			$"WITH {ContentQuery} SELECT EXISTS (SELECT 1 FROM content WHERE owner IS DISTINCT FROM current_user::regrole)", null)))
		{
			return true;
		}

		var tables = (await connection.QueryAsync<(string Name, string Schema, string Table, bool Owned, bool Forced, bool TenantColumn)>(Command(
			"""
			SELECT format('%I.%I', namespace.nspname, relation.relname), namespace.nspname::text, relation.relname::text,
				pg_get_userbyid(relation.relowner) = current_user, relation.relforcerowsecurity,
				EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = relation.oid AND attname = 'tenant_id' AND NOT attisdropped)
			FROM pg_class relation JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
			WHERE namespace.nspname !~ '^pg_' AND namespace.nspname <> 'information_schema' AND relation.relkind IN ('r', 'p', 'm', 'f')
			""",
			null))).AsList();

		foreach (var (name, schema, table, owned, forced, tenantColumn) in tables)
		{
			if (!owned)
			{
				return true;
			}

			if (schema == "public" && ReleaseTables.Contains(table, StringComparer.Ordinal))
			{
				continue;
			}

			if (forced)
			{
				// The owner sees the rows of every tenant without the force.
				await connection.ExecuteAsync(Command($"ALTER TABLE {name} NO FORCE ROW LEVEL SECURITY", null));
			}

			var filter = tenantId is null ? ""
				: schema == "public" && PostgresTenantDataPurge.ThemeTables.Contains(table, StringComparer.Ordinal) ? "WHERE NOT starts_with(owner_id, @prefix)"
				: tenantColumn ? "WHERE tenant_id IS DISTINCT FROM @tenantId"
				: "";
			if (await connection.ExecuteScalarAsync<bool>(Command($"SELECT EXISTS (SELECT 1 FROM {name} {filter})", new { tenantId, prefix = tenantId + ":" })))
			{
				return true;
			}
		}

		return false;

		CommandDefinition Command(string sql, object? parameters) => new(sql, parameters, transaction, cancellationToken: cancellationToken);
	}
}
