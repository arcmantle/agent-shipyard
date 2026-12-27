using AgentLogbook.Api;
using AgentLogbook.Api.Auth;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;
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

	/// <summary>The readiness check. Null checks that the database role of the API is restricted. Only a test sets it.</summary>
	public Func<CancellationToken, Task>? ReadinessCheck { get; init; }

	/// <summary>The client that calls the Asana API. Null makes one. Only a test sets it.</summary>
	public HttpClient? AsanaHttpClient { get; init; }
}

/// <summary>
/// The production API host: the shared <see cref="ApiHost"/> with Entra v2 login, a database login with a managed-identity token or a password, startup setup,
/// and a deadline for the shutdown. Local no-auth and direct SQL are not part of this executable, because only the Local API host and the
/// Development API host give the shared host the provider that turns them on.
/// </summary>
internal sealed class ProductionHost : IAsyncDisposable
{
	private readonly RunningApiHost host;
	private readonly NpgsqlDataSource dataSource;
	private readonly TimeSpan shutdownTimeout;

	private ProductionHost(RunningApiHost host, NpgsqlDataSource dataSource, TimeSpan shutdownTimeout)
	{
		this.host = host;
		this.dataSource = dataSource;
		this.shutdownTimeout = shutdownTimeout;
	}

	/// <summary>The release version of this build, used as the release of the instruction defaults.</summary>
	public static string ReleaseVersion { get; } = typeof(ProductionHost).Assembly
		.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
		.OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
		.Select(attribute => attribute.InformationalVersion.Split('+')[0])
		.FirstOrDefault() ?? "0.0.0";

	public Uri Url => host.Url;

	/// <summary>Runs the startup setup when <c>DATABASE_SETUP_CONFIG</c> is set, then starts to listen. Any failure leaves nothing running.</summary>
	/// <exception cref="ProductionStartupException">The setup or the listener failed.</exception>
	public static async Task<ProductionHost> StartAsync(ProductionSettings settings, ProductionHostDependencies dependencies, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(settings);
		ArgumentNullException.ThrowIfNull(dependencies);

		if (settings.Setup is { } setup)
		{
			await RunSetupAsync(setup, dependencies, cancellationToken);
		}

		var dataSource = ProductionDatabase.Create(settings.Database, settings.RuntimeLogin, dependencies.Tokens, dependencies.DatabaseSslMode);
		try
		{
			var host = await ApiHost.StartAsync(
				new ApiHostOptions
				{
					AuthProvider = new EntraAuthProvider(settings.EntraTenantId, settings.EntraClientId, dependencies.SigningKeys),
					DataSource = dataSource,
					Stores = dependencies.Stores,
					ThemeStore = dependencies.ThemeStore,
					AsanaHttpClient = dependencies.AsanaHttpClient,
					ToolVersion = dependencies.ToolVersion,
					ListenAddress = settings.Host,
					ListenPort = settings.Port,
					ReadinessCheck = dependencies.ReadinessCheck ?? (async check =>
					{
						if (!await PostgresRuntimeRole.IsRestrictedAsync(dataSource, check))
						{
							throw new InvalidOperationException("The database role of the API is not restricted.");
						}
					}),
				},
				cancellationToken);
			return new ProductionHost(host, dataSource, settings.ShutdownTimeout);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			await dataSource.DisposeAsync();
			throw new ProductionStartupException($"The API could not listen on {settings.Host}:{settings.Port}: {exception.GetType().Name}.", exception);
		}
		catch
		{
			await dataSource.DisposeAsync();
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
		await dataSource.DisposeAsync();
	}

	/// <summary>
	/// The startup setup: register the runtime and migration roles and apply the role contract as the setup identity, then, as the migration identity, set up the schema as the owner role (one transaction under the lock; an unrecognized
	/// schema is refused), grant the runtime role its reviewed access, and install the instruction defaults of this release. It opens no listener.
	/// </summary>
	/// <exception cref="ProductionStartupException">A step failed.</exception>
	public static async Task RunSetupAsync(DatabaseSetupConfiguration setup, ProductionHostDependencies dependencies, CancellationToken cancellationToken)
	{
		var stage = "schema setup";
		try
		{
			var roles = new PostgresSchemaRoles(setup.OwnerRole, setup.Runtime.Role, setup.Migration.Role);
			IPrincipalRegistrar registrar = dependencies.Registrar
				?? (setup.Setup.Password is null
					? new AzurePrincipalRegistrar(setup, dependencies.Tokens, dependencies.DatabaseSslMode)
					: new PasswordPrincipalRegistrar(setup, dependencies.Tokens, dependencies.DatabaseSslMode));
			stage = "role registration";
			await registrar.EnsureRoleAsync(setup.Runtime, cancellationToken);
			await registrar.EnsureRoleAsync(setup.Migration, cancellationToken);

			stage = "role setup";
			await using (var setupSource = ProductionDatabase.Create(setup.Target, setup.Setup, dependencies.Tokens, dependencies.DatabaseSslMode))
			{
				await DatabaseRoleSetup.ConfigureAsync(setupSource, setup, cancellationToken);
			}

			stage = "schema setup";
			await using var migration = ProductionDatabase.Create(setup.Target, setup.Migration, dependencies.Tokens, dependencies.DatabaseSslMode);

			await PostgresSchemaInitializer.InitializeAsync(migration, roles, cancellationToken);
			stage = "instruction defaults";
			await InstructionDefaultsStore.ImportAsync(migration, EmbeddedInstructions.CreateBundle(dependencies.ToolVersion), setup.OwnerRole, cancellationToken);
		}
		catch (UnrecognizedSchemaException exception)
		{
			// The text names the schema problem only.
			throw new ProductionStartupException($"Database setup failed at stage '{stage}': {exception.Message}", exception);
		}
		catch (Exception exception) when (exception is not OperationCanceledException)
		{
			var code = exception is PostgresException postgres ? $" (SQLSTATE {postgres.SqlState})" : "";
			throw new ProductionStartupException($"Database setup failed at stage '{stage}': {exception.GetType().Name}{code}.", exception);
		}
	}
}
