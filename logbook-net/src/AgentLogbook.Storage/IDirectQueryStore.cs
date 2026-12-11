namespace AgentLogbook.Storage;

/// <summary>One row of a direct query result: the column names and values in column order. A value is null, or a .NET value that the database driver returns for the column type.</summary>
public sealed record DirectQueryRow(IReadOnlyList<KeyValuePair<string, object?>> Columns);

/// <summary>
/// Runs one statement for the Local API host direct query endpoint. The statement runs in a read-only transaction. The text must be one statement.
/// An implementation owns its connection to the store.
/// </summary>
public interface IDirectQueryStore
{
	/// <summary>The most rows that one run returns. A larger result throws <see cref="DirectQueryException"/>.</summary>
	const int MaxRows = 10_000;

	/// <exception cref="DirectQueryException">The store refuses the statement, the result has duplicate column names, or the result has more than <see cref="MaxRows"/> rows.</exception>
	/// <exception cref="DirectQueryTimeoutException">The statement does not finish in time. The store can also report a time limit as a <see cref="DirectQueryException"/> with SQL state 57014.</exception>
	/// <exception cref="OperationCanceledException">The caller cancels the token.</exception>
	Task<IReadOnlyList<DirectQueryRow>> RunAsync(string statement, CancellationToken cancellationToken = default);
}

/// <summary>A direct query that fails for a reason of the statement or its result. <see cref="SqlState"/> is the SQL state of the store, or null when the failure has none.</summary>
public sealed class DirectQueryException(string message, string? sqlState = null) : Exception(message)
{
	public string? SqlState { get; } = sqlState;
}

/// <summary>A direct query that does not finish in the time that the store allows.</summary>
public sealed class DirectQueryTimeoutException(string message) : Exception(message);
