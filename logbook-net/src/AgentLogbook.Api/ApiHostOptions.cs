using System.Net;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Asana;
using Arcmantle.ThemeStudio;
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

	/// <summary>
	/// The Theme Studio store for <c>/api/themes/*</c>. Null builds <see cref="PostgresThemeStore"/> when <see cref="Stores"/> is null
	/// and <see cref="DataSource"/> is set, or <see cref="InMemoryThemeStore"/> for in-memory and test hosts.
	/// </summary>
	public IThemeStore? ThemeStore { get; init; }

	/// <summary>
	/// The folder where the external canvas script editor bridge writes files. Only the Local API host sets it. The bridge exists only
	/// with <see cref="Auth.LocalNoAuthProvider"/> and a folder: any other host ignores the value and has no bridge route.
	/// </summary>
	public string? CanvasScriptsFolder { get; init; }

	/// <summary>The launcher of the external editor. Null starts the real Zed or VS Code. A test sets a fake one.</summary>
	public ICanvasEditorLauncher? CanvasEditorLauncher { get; init; }

	public required string ToolVersion { get; init; }

	/// <summary>The RPC methods that the host serves. Null serves the methods of this release.</summary>
	public Rpc.RpcMethodRegistry? Rpc { get; init; }

	/// <summary>Optional Asana REST API client override for External-tracker and Project settings operations (used by tests).</summary>
	public AgentLogbook.Core.Asana.IAsanaApiClient? AsanaClient { get; init; }

	/// <summary>
	/// The Asana credential of the host. The Local and Development API hosts set the local user credential. Null takes the local
	/// credential with <see cref="Auth.LocalNoAuthProvider"/>, and the token of each request with every other login.
	/// </summary>
	public AgentLogbook.Core.Asana.IAsanaCredentialProvider? AsanaCredentialProvider { get; init; }

	/// <summary>The client that calls the Asana API when <see cref="AsanaClient"/> is null. Null makes one (used by tests).</summary>
	public HttpClient? AsanaHttpClient { get; init; }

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

	/// <summary>
	/// <see cref="AsanaCredentialProvider"/>, or the default of the login: only a host without a login may use the files and
	/// environment of its own machine.
	/// </summary>
	internal AgentLogbook.Core.Asana.IAsanaCredentialProvider ResolveAsanaCredentialProvider() =>
		AsanaCredentialProvider ?? (AuthProvider is LocalNoAuthProvider
			? ExternalTracker.ExternalTrackerLinkRpcHandlers.CreateLocalCredentialProvider()
			: new ExternalTracker.RequestHeaderAsanaCredentialProvider(new Microsoft.AspNetCore.Http.HttpContextAccessor()));

	/// <summary>The stores that the host uses: <see cref="Stores"/>, or the PostgreSQL stores on <see cref="DataSource"/>.</summary>
	internal AgentLogbook.Storage.ILogbookStores ResolveStores() =>
		Stores ?? new AgentLogbook.Storage.Postgres.PostgresLogbookStores(DataSource!);

	/// <summary>The direct query store of the host: <see cref="DirectQueryStore"/>, or the PostgreSQL store on <see cref="DataSource"/>, or null.</summary>
	internal AgentLogbook.Storage.IDirectQueryStore? ResolveDirectQueryStore() =>
		DirectQueryStore ?? (DataSource is { } source ? new AgentLogbook.Storage.Postgres.PostgresDirectQueryStore(source) : null);

	/// <summary>The Theme Studio store of the host: <see cref="ThemeStore"/>, or <see cref="PostgresThemeStore"/> on <see cref="DataSource"/> when no fake stores override storage, or <see cref="InMemoryThemeStore"/>.</summary>
	internal IThemeStore ResolveThemeStore() =>
		ThemeStore ?? (Stores is null && DataSource is { } source ? new PostgresThemeStore(source) : new InMemoryThemeStore());

	/// <summary>The daily Git mirror. Only <see cref="LocalApiHost"/> sets it, and the host ignores it without <see cref="Auth.LocalNoAuthProvider"/>.</summary>
	internal Mirror.GitMirrorScheduleOptions? GitMirror { get; init; }

	/// <summary>
	/// Decides the tenant of each request. The Local API host sets the local router and the production host the hosted router.
	/// A host without one serves the tenant of the login.
	/// </summary>
	internal Tenants.ITenantRouter? TenantRouter { get; init; }

	/// <summary>
	/// Tenant and membership management. Only the production host, which has a control database, sets it. A host without it
	/// has no management method and no management route.
	/// </summary>
	internal Tenants.HostedTenantAdministration? TenantAdministration { get; init; }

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
