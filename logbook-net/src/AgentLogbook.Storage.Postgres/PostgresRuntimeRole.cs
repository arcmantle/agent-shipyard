using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>
/// The check of the effective restrictions of the runtime role of the production database contract: no administrator, owner, migration,
/// role-creation, replication or RLS-bypass right, no schema creation or temporary objects, and table access only as the reviewed grants give it.
/// </summary>
public static class PostgresRuntimeRole
{
	/// <summary>The limits of the runtime role itself, the same on every database. The query selects from <c>pg_roles role</c>.</summary>
	internal const string RoleRestrictions = """
		current_user = session_user
			AND NOT (role.rolsuper OR role.rolcreatedb OR role.rolcreaterole OR role.rolreplication OR role.rolbypassrls OR role.rolinherit)
			AND role.rolcanlogin
			AND NOT EXISTS (SELECT 1 FROM pg_auth_members WHERE member = role.oid)
			AND NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = current_database() AND datdba = role.oid)
			AND NOT has_database_privilege(current_database(), 'CREATE, TEMP')
			AND NOT EXISTS (SELECT 1 FROM pg_namespace WHERE nspname !~ '^pg_' AND nspname <> 'information_schema'
				AND (nspowner = role.oid OR has_schema_privilege(oid, 'CREATE')))
		""";

	private const string RestrictionQuery = $"""
		SELECT {RoleRestrictions}
			AND NOT EXISTS (SELECT 1 FROM pg_class relation JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
				WHERE namespace.nspname !~ '^pg_' AND namespace.nspname <> 'information_schema'
				AND (relowner = role.oid OR (relkind IN ('r', 'p', 'v', 'm', 'f') AND (
					has_table_privilege(relation.oid, 'TRUNCATE, REFERENCES, TRIGGER')
					OR has_any_column_privilege(relation.oid, 'REFERENCES')
					OR CASE
						WHEN relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p') AND relrowsecurity AND relforcerowsecurity THEN false
						WHEN relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p') AND relname IN ('theme_studio_themes', 'theme_studio_backgrounds', 'theme_studio_canvas_scripts') THEN false
						WHEN relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p') AND relname IN ('instruction_bundles', 'instruction_defaults') THEN
							has_table_privilege(relation.oid, 'INSERT, UPDATE, DELETE') OR has_any_column_privilege(relation.oid, 'INSERT, UPDATE')
						ELSE has_table_privilege(relation.oid, 'SELECT, INSERT, UPDATE, DELETE') OR has_any_column_privilege(relation.oid, 'SELECT, INSERT, UPDATE') END)))) AS restricted
		FROM pg_roles role WHERE rolname = current_user
		""";

	/// <summary>True when the login of <paramref name="dataSource"/> has only the restricted access of the runtime role.</summary>
	public static async Task<bool> IsRestrictedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		await using var command = dataSource.CreateCommand(RestrictionQuery);
		return await command.ExecuteScalarAsync(cancellationToken) is true;
	}
}
