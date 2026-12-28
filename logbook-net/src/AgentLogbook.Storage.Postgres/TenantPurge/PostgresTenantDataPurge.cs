using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.TenantPurge;

/// <summary>
/// Deletes every row of one tenant from a shared data database, in one transaction. The data source must act as the schema owner. This is
/// the data part of an operator purge; the running API has no path to it.
/// </summary>
public static class PostgresTenantDataPurge
{
	/// <summary>The Theme Studio tables. Their owner ID is <c>&lt;tenant ID&gt;:&lt;user&gt;</c>, and they have no row-level security.</summary>
	internal static readonly string[] ThemeTables = ["theme_studio_themes", "theme_studio_backgrounds", "theme_studio_canvas_scripts"];

	public static async Task DeleteAsync(NpgsqlDataSource owner, string tenantId, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(owner);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		await using var connection = await owner.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		await ExecuteAsync("SELECT set_config('lock_timeout', @timeout, true)", new { timeout = TenantTransaction.LockTimeout });
		await ExecuteAsync("SELECT set_config('app.tenant_id', @tenantId, true)", new { tenantId });

		// The tables come from the catalog, so a table that a later migration adds is purged too. A policy that also names a user hides
		// the rows of other users, even from the owner. Those tables come last, because lifting the force locks them until the commit.
		var tables = (await connection.QueryAsync<(string Name, bool UserScoped)>(new CommandDefinition(
			"""
			SELECT format('%I', relation.relname), EXISTS (SELECT 1 FROM pg_policy policy
				WHERE policy.polrelid = relation.oid AND pg_get_expr(policy.polqual, policy.polrelid) LIKE '%app.instruction_user_id%') AS user_scoped
			FROM pg_class relation JOIN pg_attribute tenant ON tenant.attrelid = relation.oid AND tenant.attname = 'tenant_id' AND NOT tenant.attisdropped
			WHERE relation.relnamespace = current_schema()::regnamespace AND relation.relkind IN ('r', 'p')
			ORDER BY user_scoped, relation.relname
			""",
			transaction: transaction, cancellationToken: cancellationToken))).AsList();

		foreach (var (table, userScoped) in tables)
		{
			if (userScoped)
			{
				// Transactional: other sessions never see the table without the force.
				await ExecuteAsync($"ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY");
			}

			await ExecuteAsync($"DELETE FROM {table} WHERE tenant_id = @tenantId", new { tenantId });
			if (userScoped)
			{
				await ExecuteAsync($"ALTER TABLE {table} FORCE ROW LEVEL SECURITY");
			}
		}

		foreach (var table in ThemeTables)
		{
			await ExecuteAsync($"DELETE FROM {table} WHERE starts_with(owner_id, @prefix)", new { prefix = tenantId + ":" });
		}

		await transaction.CommitAsync(cancellationToken);

		// Large tenants take longer than the default command timeout. The caller can cancel, and lock_timeout still limits a wait for a lock.
		Task<int> ExecuteAsync(string sql, object? parameters = null) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, commandTimeout: 0, cancellationToken: cancellationToken));
	}
}
