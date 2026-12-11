using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>Opens the database connections of the production host. Every connection uses a managed-identity token as its only password.</summary>
internal static class ProductionDatabase
{
	/// <param name="target">The server, database, and role to connect as.</param>
	/// <param name="managedIdentityClientId">The identity that gives the token for the role.</param>
	/// <param name="tokens">The token source.</param>
	/// <param name="sslMode">The deployment always uses <see cref="SslMode.VerifyFull"/>. Only a test of the host changes it.</param>
	public static NpgsqlDataSource Create(DatabaseTarget target, string managedIdentityClientId, IDatabaseTokenProvider tokens, SslMode sslMode)
	{
		var connection = new NpgsqlConnectionStringBuilder
		{
			Host = target.Host,
			Port = target.Port,
			Database = target.Database,
			Username = target.Username,
			SslMode = sslMode,
			Timeout = 5,
		};
		return new NpgsqlDataSourceBuilder(connection.ConnectionString)
			.UsePasswordProvider(
				// Npgsql needs both forms. The host opens connections asynchronously only.
				_ => tokens.GetTokenAsync(managedIdentityClientId, CancellationToken.None).AsTask().GetAwaiter().GetResult(),
				async (_, cancellationToken) => await tokens.GetTokenAsync(managedIdentityClientId, cancellationToken))
			.Build();
	}
}
