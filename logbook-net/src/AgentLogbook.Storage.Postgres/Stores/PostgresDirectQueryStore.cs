using AgentLogbook.Storage;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IDirectQueryStore"/> on one data source.</summary>
public sealed class PostgresDirectQueryStore(NpgsqlDataSource dataSource) : IDirectQueryStore
{
	private static readonly TimeSpan StatementTimeout = TimeSpan.FromSeconds(30);

	public async Task<IReadOnlyList<DirectQueryRow>> RunAsync(string statement, CancellationToken cancellationToken = default)
	{
		try
		{
			using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			timeout.CancelAfter(StatementTimeout);

			await using var connection = await dataSource.OpenConnectionAsync(timeout.Token);
			await using var transaction = await connection.BeginTransactionAsync(timeout.Token);
			await using (var readOnly = new NpgsqlCommand($"SET TRANSACTION READ ONLY; SET LOCAL statement_timeout = {(int)StatementTimeout.TotalMilliseconds}", connection, transaction))
			{
				await readOnly.ExecuteNonQueryAsync(timeout.Token);
			}

			if (TenantRouteContext.ActiveTenant is { Length: > 0 } tenantId)
			{
				await using var setTenant = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true)", connection, transaction);
				setTenant.Parameters.AddWithValue(tenantId);
				await setTenant.ExecuteNonQueryAsync(timeout.Token);
			}

			// One batch command is one statement. Text with a second statement, such as COMMIT, would end the read-only
			// transaction and let the next statement write, so PostgreSQL must refuse it.
			await using var batch = new NpgsqlBatch(connection, transaction) { BatchCommands = { new NpgsqlBatchCommand(statement) } };
			await using var reader = await batch.ExecuteReaderAsync(timeout.Token);

			var names = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
			if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
			{
				throw new DirectQueryException("The result has duplicate column names. Give each column a distinct alias.");
			}

			var rows = new List<DirectQueryRow>();
			while (await reader.ReadAsync(timeout.Token))
			{
				if (rows.Count == IDirectQueryStore.MaxRows)
				{
					throw new DirectQueryException($"The result has more than {IDirectQueryStore.MaxRows} rows. Add a LIMIT clause.");
				}

				var columns = new KeyValuePair<string, object?>[names.Length];
				for (var i = 0; i < names.Length; i++)
				{
					columns[i] = new(names[i], reader.IsDBNull(i) ? null : reader.GetValue(i));
				}

				rows.Add(new DirectQueryRow(columns));
			}

			return rows;
		}
		catch (PostgresException exception)
		{
			throw new DirectQueryException(exception.MessageText, exception.SqlState);
		}
		catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
		{
			throw new DirectQueryTimeoutException($"The statement did not finish within {StatementTimeout.TotalSeconds:0} seconds.");
		}
	}
}
