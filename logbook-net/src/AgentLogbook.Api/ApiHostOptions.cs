using System.Net;
using AgentLogbook.Api.Auth;
using Npgsql;

namespace AgentLogbook.Api;

/// <summary>What <see cref="ApiHost"/> needs. Nothing has a default that opens the host to other machines or removes the login.</summary>
public sealed class ApiHostOptions
{
	public required IAuthProvider AuthProvider { get; init; }

	/// <summary>
	/// The PostgreSQL data source. Without <see cref="Stores"/>, the host builds the PostgreSQL stores from it. It also serves the
	/// default readiness check and the Local API host direct query endpoint, so a host with other stores has neither unless it sets a
	/// <see cref="ReadinessCheck"/>.
	/// </summary>
	public NpgsqlDataSource? DataSource { get; init; }

	/// <summary>
	/// The stores that the handlers and site routes use. Null builds the PostgreSQL stores from <see cref="DataSource"/>. A test sets this
	/// to start the host with other implementations of the store interfaces and no database. Set this or <see cref="DataSource"/>.
	/// </summary>
	public AgentLogbook.Storage.ILogbookStores? Stores { get; init; }

	/// <summary>
	/// The store that the Local API host direct query endpoint uses. Null builds the PostgreSQL store from <see cref="DataSource"/>.
	/// A host with neither has no direct query endpoint.
	/// </summary>
	public AgentLogbook.Storage.IDirectQueryStore? DirectQueryStore { get; init; }

	public required string ToolVersion { get; init; }

	/// <summary>The RPC methods that the host serves. Null serves the methods of this release.</summary>
	public Rpc.RpcMethodRegistry? Rpc { get; init; }

	public required IPAddress ListenAddress { get; init; }

	/// <summary>The port to listen on. 0 lets the OS choose.</summary>
	public int ListenPort { get; init; }

	/// <summary>
	/// Called once when a client asks the host to stop. Only the Local API host sets it, and only with <see cref="Auth.LocalNoAuthProvider"/>:
	/// a deployment has no control path, because the routes do not exist.
	/// </summary>
	public Action? OnStopRequested { get; init; }

	/// <summary>
	/// The check that makes the host ready. It throws when the host is not ready. Null checks the database connection when there is a <see cref="DataSource"/>, and is ready otherwise.
	/// The host is never ready after a stop was requested, whatever the check says.
	/// </summary>
	public Func<CancellationToken, Task>? ReadinessCheck { get; init; }

	/// <summary>The stores that the host uses: <see cref="Stores"/>, or the PostgreSQL stores on <see cref="DataSource"/>.</summary>
	internal AgentLogbook.Storage.ILogbookStores ResolveStores() =>
		Stores ?? new AgentLogbook.Storage.Postgres.PostgresLogbookStores(DataSource!);

	/// <summary>The direct query store of the host: <see cref="DirectQueryStore"/>, or the PostgreSQL store on <see cref="DataSource"/>, or null.</summary>
	internal AgentLogbook.Storage.IDirectQueryStore? ResolveDirectQueryStore() =>
		DirectQueryStore ?? (DataSource is { } source ? new AgentLogbook.Storage.Postgres.PostgresDirectQueryStore(source) : null);

	internal void Validate()
	{
		if (Stores is null && DataSource is null)
		{
			throw new InvalidOperationException("Set Stores or DataSource: the host needs a store to serve.");
		}

		if (AuthProvider.RequiresLoopback && !IPAddress.IsLoopback(ListenAddress))
		{
			throw new InvalidOperationException(
				$"The auth provider accepts requests without a login, so the host can listen on a loopback address only, not on {ListenAddress}.");
		}
	}
}
