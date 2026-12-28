using Npgsql;

namespace AgentLogbook.Storage.Postgres.ControlDatabase;

/// <summary>
/// The check of the effective restrictions of the runtime role on the control database. The role has the same limits as on a data database
/// (<see cref="PostgresRuntimeRole"/>), and exactly the table access that <see cref="PostgresControlSchemaInitializer"/> grants. The control
/// tables have no row-level security, so the data database rule does not apply to them.
/// </summary>
public static class PostgresControlRuntimeRole
{
	private const string RestrictionQuery = $$"""
		WITH expected AS (
			SELECT * FROM unnest($1::text[], $2::text[], $3::boolean[]) AS access(table_name, update_columns, can_delete)
		)
		SELECT {{PostgresRuntimeRole.RoleRestrictions}}
			-- A database that the setup did not prepare has no grant yet.
			AND (SELECT count(*) FROM expected JOIN pg_class relation ON relation.relname = expected.table_name AND relation.relnamespace = 'public'::regnamespace
				WHERE has_table_privilege(relation.oid, 'SELECT')) = cardinality($1)
			AND NOT EXISTS (SELECT 1 FROM pg_class relation JOIN pg_namespace namespace ON namespace.oid = relation.relnamespace
				LEFT JOIN expected ON namespace.nspname = 'public' AND expected.table_name = relation.relname
				WHERE namespace.nspname !~ '^pg_' AND namespace.nspname <> 'information_schema'
				AND (relowner = role.oid OR (relkind IN ('r', 'p', 'v', 'm', 'f') AND (
					has_table_privilege(relation.oid, 'UPDATE, TRUNCATE, REFERENCES, TRIGGER')
					OR has_any_column_privilege(relation.oid, 'REFERENCES')
					OR (expected.table_name IS NULL AND (has_table_privilege(relation.oid, 'DELETE') OR has_any_column_privilege(relation.oid, 'SELECT, INSERT, UPDATE')))
					OR (NOT expected.can_delete AND has_table_privilege(relation.oid, 'DELETE'))
					OR EXISTS (SELECT 1 FROM pg_attribute attribute WHERE attribute.attrelid = relation.oid AND attribute.attnum > 0 AND NOT attribute.attisdropped
						AND has_column_privilege(relation.oid, attribute.attnum, 'UPDATE') AND attribute.attname <> ALL(string_to_array(expected.update_columns, ',')))))))
			AS restricted
		FROM pg_roles role WHERE rolname = current_user
		""";

	/// <summary>True when the login of <paramref name="dataSource"/> has only the restricted access of the runtime role on an initialized control database.</summary>
	public static async Task<bool> IsRestrictedAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		var access = PostgresControlSchemaInitializer.RuntimeAccess;
		await using var command = dataSource.CreateCommand(RestrictionQuery);
		command.Parameters.AddWithValue(access.Select(table => table.Table).ToArray());
		command.Parameters.AddWithValue(access.Select(table => string.Join(",", table.UpdateColumns)).ToArray());
		command.Parameters.AddWithValue(access.Select(table => table.Delete).ToArray());
		return await command.ExecuteScalarAsync(cancellationToken) is true;
	}
}
