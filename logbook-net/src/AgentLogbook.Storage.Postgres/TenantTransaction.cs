using AgentLogbook.Core.Entities;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>
/// One transaction that is scoped to a tenant. Row-level security reads <c>app.tenant_id</c>, which is set for this transaction only,
/// so a statement in it can only see and change the rows of that tenant. The transaction commits when the work returns and rolls back
/// when it throws.
/// </summary>
internal static class TenantTransaction
{
	/// <summary>How long a statement waits for a lock that another transaction holds. A wait that is longer fails with a message, so a slow transaction cannot hold every other call for ever.</summary>
	internal const string LockTimeout = "30s";

	public static async Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> work,
		CancellationToken cancellationToken)
	{
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
		await connection.ExecuteAsync(new CommandDefinition(
			"SELECT set_config('app.tenant_id', @tenantId, true)", new { tenantId }, transaction, cancellationToken: cancellationToken));

		await connection.ExecuteAsync(new CommandDefinition(
			"SELECT set_config('lock_timeout', @lockTimeout, true)", new { lockTimeout = LockTimeout }, transaction, cancellationToken: cancellationToken));

		try
		{
			var result = await work(connection, transaction);
			await transaction.CommitAsync(cancellationToken);
			return result;
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.LockNotAvailable)
		{
			throw new EntityException($"Another operation holds a lock on this data and did not finish in {LockTimeout}. Nothing was changed. Try again in a moment.");
		}
	}
}
