using AgentLogbook.Core.LocalApi;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Opens the selected local PostgreSQL connection. A connection failure is an error; no other database is tried.</summary>
public static class LocalPostgresDataSource
{
	internal const int IdleConnectionLifetimeSeconds = 30;
	internal const int PruningIntervalSeconds = 10;
	internal const int KeepaliveSeconds = 15;
	internal const int TcpKeepAliveTimeSeconds = 15;
	internal const int TcpKeepAliveIntervalSeconds = 5;
	internal const int ConnectTimeoutSeconds = 5;

	public static NpgsqlConnectionStringBuilder ToConnectionStringBuilder(this LocalPostgresConnection connection)
	{
		ArgumentNullException.ThrowIfNull(connection);

		return new NpgsqlConnectionStringBuilder
		{
			Host = connection.Host,
			Port = connection.Port,
			Database = connection.Database,
			Username = connection.Username,
			Password = connection.Password,
			// A pooled connection can go dead while the Mac sleeps or the Docker VM pauses. Without these settings the first call
			// after the pause waits for the command timeout (30 s) or the connect timeout (15 s) on a dead socket.
			// Drop idle connections soon (a new local connection costs about 30 ms), and detect a dead socket early.
			ConnectionIdleLifetime = IdleConnectionLifetimeSeconds,
			ConnectionPruningInterval = PruningIntervalSeconds,
			KeepAlive = KeepaliveSeconds,
			TcpKeepAlive = true,
			TcpKeepAliveTime = TcpKeepAliveTimeSeconds,
			TcpKeepAliveInterval = TcpKeepAliveIntervalSeconds,
			Timeout = ConnectTimeoutSeconds,
		};
	}

	public static NpgsqlDataSource Create(LocalPostgresConnection connection) =>
		NpgsqlDataSource.Create(connection.ToConnectionStringBuilder());
}
