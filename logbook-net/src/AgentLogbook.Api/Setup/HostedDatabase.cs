using Npgsql;

namespace AgentLogbook.Api.Setup;

/// <summary>
/// Opens the database connections of a two-database host (local or production). The only password of a connection is the password setting
/// of its login, or a managed-identity token. The password is never part of the connection string.
/// </summary>
internal static class HostedDatabase
{
	/// <param name="target">The server and database to connect to, and the TLS mode.</param>
	/// <param name="login">The role to connect as, with its password or the identity that gives the token.</param>
	/// <param name="tokens">The token source, required only when <paramref name="login"/> has no password.</param>
	/// <param name="sslMode">Null uses the mode of <paramref name="target"/>.</param>
	/// <param name="actAs">The role that each connection acts as, or null for the login role.</param>
	public static NpgsqlDataSource Create(
		DatabaseTarget target,
		DatabaseIdentity login,
		IDatabaseTokenProvider? tokens = null,
		SslMode? sslMode = null,
		string? actAs = null)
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
			login.Password is { } password
				? ValueTask.FromResult(password.Value)
				: (tokens ?? throw new InvalidOperationException("A database token provider is required when no password is set."))
					.GetTokenAsync(login.ClientId!, cancellationToken);
		return new NpgsqlDataSourceBuilder(connection.ConnectionString)
			.UsePasswordProvider(
				// Npgsql needs both forms. The host opens connections asynchronously only.
				_ => PasswordAsync(CancellationToken.None).AsTask().GetAwaiter().GetResult(),
				(_, cancellationToken) => PasswordAsync(cancellationToken))
			.Build();
	}
}
