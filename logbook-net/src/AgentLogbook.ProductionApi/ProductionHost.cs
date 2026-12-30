using AgentLogbook.Api;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Setup;
using AgentLogbook.Api.Tenants;
using AgentLogbook.ProductionApi.Auth;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Npgsql;

namespace AgentLogbook.ProductionApi;

/// <summary>The production host did not start. The message says which step failed and never contains a setting value or a token.</summary>
public sealed class ProductionStartupException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>What the production host takes from outside. A test replaces a part; the deployment uses the defaults.</summary>
internal sealed class ProductionHostDependencies
{
	public IDatabaseTokenProvider Tokens { get; init; } = new ManagedIdentityTokenProvider();

	/// <summary>Null uses the <c>sslmode</c> of the database URL, which a managed identity fixes to verify-full. Only a test against a local PostgreSQL without TLS sets it.</summary>
	public SslMode? DatabaseSslMode { get; init; }

	/// <summary>The signing keys of the tenant. Null reads them from the discovery document of the tenant.</summary>
	public IConfigurationManager<OpenIdConnectConfiguration>? SigningKeys { get; init; }

	/// <summary>Makes the runtime and migration login roles exist. Null registers the managed identities with Azure, or the password roles with PostgreSQL.</summary>
	public IPrincipalRegistrar? Registrar { get; init; }

	public string ToolVersion { get; init; } = ProductionHost.ReleaseVersion;

	/// <summary>The stores that the handlers use. Null builds the PostgreSQL stores on the runtime database. Only a test sets it.</summary>
	public AgentLogbook.Storage.ILogbookStores? Stores { get; init; }

	/// <summary>The Theme Studio store. Null builds the PostgreSQL store when <see cref="Stores"/> is null, or an in-memory store for fake-store tests.</summary>
	public Arcmantle.ThemeStudio.IThemeStore? ThemeStore { get; init; }

	/// <summary>The control database. Null opens the PostgreSQL store on <c>CONTROL_DATABASE_URL</c>. Only a test sets it.</summary>
	public AgentLogbook.Storage.ControlDatabase.IControlStore? ControlStore { get; init; }

	/// <summary>The readiness check. Null checks that the database role of the API is restricted. Only a test sets it.</summary>
	public Func<CancellationToken, Task>? ReadinessCheck { get; init; }

	/// <summary>The client that calls the Asana API. Null makes one. Only a test sets it.</summary>
	public HttpClient? AsanaHttpClient { get; init; }

	internal DatabaseSetupOptions ToSetupOptions() => new()
	{
		Tokens = Tokens,
		DatabaseSslMode = DatabaseSslMode,
		Registrar = Registrar,
		ToolVersion = ToolVersion,
	};
}

/// <summary>
/// The production API host: the shared <see cref="ApiHost"/> with generic OIDC bearer login, a database login with a managed-identity token or a password, startup setup,
/// and a deadline for the shutdown. Local no-auth and direct SQL are not part of this executable, because only the Local API host and the
/// Development API host give the shared host the provider that turns them on.
/// </summary>
internal sealed class ProductionHost : IAsyncDisposable
{
	private readonly RunningApiHost host;
	private readonly HostedTenantRouter router;
	private readonly NpgsqlDataSource dataSource;
	private readonly NpgsqlDataSource controlDataSource;
	private readonly TimeSpan shutdownTimeout;

	private ProductionHost(
		RunningApiHost host, HostedTenantRouter router, NpgsqlDataSource dataSource, NpgsqlDataSource controlDataSource, TimeSpan shutdownTimeout)
	{
		this.host = host;
		this.router = router;
		this.dataSource = dataSource;
		this.controlDataSource = controlDataSource;
		this.shutdownTimeout = shutdownTimeout;
	}

	/// <summary>The release version of this build, used as the release of the instruction defaults.</summary>
	public static string ReleaseVersion { get; } = typeof(ProductionHost).Assembly
		.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
		.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
		.Select(attribute => attribute.InformationalVersion.Split('+')[0])
		.FirstOrDefault() ?? "0.0.0";

	public Uri Url => host.Url;

	/// <summary>The services of the host. A test reads them to see what the host registered.</summary>
	internal IServiceProvider Services => host.Services;

	/// <summary>The dedicated tenant databases that the startup setup could not prepare, or null. The API serves the other tenants.</summary>
	public string? SetupWarning { get; private init; }

	/// <summary>Runs the startup setup when <c>DATABASE_SETUP_CONFIG</c> is set, then starts to listen. Any failure leaves nothing running, except a failure of a dedicated tenant database: see <see cref="SetupWarning"/>.</summary>
	/// <exception cref="ProductionStartupException">The setup or the listener failed.</exception>
	public static async Task<ProductionHost> StartAsync(ProductionSettings settings, ProductionHostDependencies dependencies, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(dependencies);

		string? setupWarning = null;
		if (settings.Setup is { } setup)
		{
			try
			{
				setupWarning = await DatabaseSetup.RunAsync(setup, dependencies.ToSetupOptions(), cancellationToken);
			}
			catch (DatabaseSetupException exception)
			{
				throw new ProductionStartupException(exception.Message, exception.InnerException);
			}
		}

		var dataSource = HostedDatabase.Create(settings.Database, settings.RuntimeLogin, dependencies.Tokens, dependencies.DatabaseSslMode);
		var controlDataSource = HostedDatabase.Create(settings.ControlDatabase, settings.RuntimeLogin, dependencies.Tokens, dependencies.DatabaseSslMode);
		var shared = dependencies.Stores is null
			? TenantDatabase.On(dataSource)
			: new TenantDatabase(dependencies.Stores, new Arcmantle.ThemeStudio.InMemoryThemeStore());
		var control = dependencies.ControlStore ?? new PostgresControlStore(controlDataSource, settings.Database.Database, settings.ControlStoreOptions);
		NpgsqlDataSource OpenData(string database) => HostedDatabase.Create(
			settings.Database with { Database = database }, settings.RuntimeLogin, dependencies.Tokens, dependencies.DatabaseSslMode);
		var registration = new DedicatedTenantRegistration(control, dataSource, settings.ControlDatabase.Database, settings.Database.Database, OpenData);
		var router = new HostedTenantRouter(
			control,
			dependencies.ThemeStore is { } themeStore ? shared with { ThemeStore = themeStore } : shared,
			database => TenantDatabase.On(OpenData(database)));
		try
		{
			var host = await ApiHost.StartAsync(
				new ApiHostOptions
				{
					AuthProvider = new OidcAuthProvider(settings.Oidc, dependencies.SigningKeys),
					TenantRouter = router,
					TenantAdministration = new HostedTenantAdministration(control, registration.RegisterAsync),
					DataSource = dataSource,
					Stores = router.Routed.Stores,
					ThemeStore = router.Routed.ThemeStore,
					AsanaHttpClient = dependencies.AsanaHttpClient,
					ToolVersion = dependencies.ToolVersion,
					ListenAddress = settings.Host,
					ListenPort = settings.Port,
					// Ready means: the control database and the shared data database answer, with a restricted role. A dedicated tenant database
					// that fails affects its own tenant only, so it is not part of this check.
					ReadinessCheck = dependencies.ReadinessCheck ?? (async check =>
					{
						if (!await PostgresRuntimeRole.IsRestrictedAsync(dataSource, check)
							|| !await PostgresControlRuntimeRole.IsRestrictedAsync(controlDataSource, check))
						{
							throw new InvalidOperationException("The database role of the API is not restricted.");
						}
					}),
				},
				cancellationToken);
			return new ProductionHost(host, router, dataSource, controlDataSource, settings.ShutdownTimeout) { SetupWarning = setupWarning };
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			await dataSource.DisposeAsync();
			await controlDataSource.DisposeAsync();
			throw new ProductionStartupException($"The API could not listen on {settings.Host}:{settings.Port}: {exception.GetType().Name}.", exception);
		}
		catch
		{
			await dataSource.DisposeAsync();
			await controlDataSource.DisposeAsync();
			throw;
		}
	}

	/// <summary>
	/// Stops accepting requests, reports not ready, and waits for active requests until the shutdown deadline. Returns false when the deadline
	/// ended the wait, so the caller exits with a failure. The database connections close after the drain.
	/// </summary>
	public async Task<bool> StopAsync()
	{
		using var deadline = new CancellationTokenSource(shutdownTimeout);
		try
		{
			await host.StopAsync(deadline.Token);
			// Kestrel aborts the remaining connections at the deadline and may return without an error.
			return !deadline.IsCancellationRequested;
		}
		catch (OperationCanceledException)
		{
			return false;
		}
	}

	public async ValueTask DisposeAsync()
	{
		await host.DisposeAsync();
		await router.DisposeAsync();
		await dataSource.DisposeAsync();
		await controlDataSource.DisposeAsync();
	}
}
