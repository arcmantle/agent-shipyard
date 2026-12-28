using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>
/// Opens the database connections of the production host. The only password of a connection is the password setting of its login, or a
/// managed-identity token. The password is never part of the connection string.
/// </summary>
internal static class ProductionDatabase
{
	/// <param name="target">The server and database to connect to, and the TLS mode.</param>
	/// <param name="login">The role to connect as, with its password or the identity that gives the token.</param>
	/// <param name="tokens">The token source.</param>
	/// <param name="sslMode">Null uses the mode of <paramref name="target"/>. Only a test of the host sets it.</param>
	/// <param name="actAs">The role that each connection acts as, or null for the login role. The settings check the role name.</param>
	public static NpgsqlDataSource Create(DatabaseTarget target, DatabaseIdentity login, IDatabaseTokenProvider tokens, SslMode? sslMode, string? actAs = null)
	{
		var connection = new NpgsqlConnectionStringBuilder
		{
			Host = target.Host,
			Port = target.Port,
			Database = target.Database,
			Username = login.Role,
			SslMode = sslMode ?? target.SslMode,
			Timeout = 5,
		};
		if (actAs is not null)
		{
			connection.Options = $"-c role={actAs}";
		}

		ValueTask<string> PasswordAsync(CancellationToken cancellationToken) =>
			login.Password is { } password ? ValueTask.FromResult(password.Value) : tokens.GetTokenAsync(login.ClientId!, cancellationToken);
		return new NpgsqlDataSourceBuilder(connection.ConnectionString)
			.UsePasswordProvider(
				// Npgsql needs both forms. The host opens connections asynchronously only.
				_ => PasswordAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
				(_, cancellationToken) => PasswordAsync(cancellationToken))
			.Build();
	}
}
