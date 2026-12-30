using System.Net;
using System.Security.Cryptography;
using System.Text;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Setup;
using AgentLogbook.Api.Tenants;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.Instructions;
using AgentLogbook.Storage.Postgres.Synchronize;
using Npgsql;

namespace AgentLogbook.Api;

/// <summary>
/// The foreground Local API host: shared API, two-database multi-tenant control (<c>agent_logbook_control</c> +
/// <c>agent_logbook_data</c>, <c>agent_logbook_runtime</c> with <c>NOCREATEDB</c> and forced PostgreSQL RLS),
/// <see cref="HostedTenantRouter"/>, and <see cref="LocalLoopbackAuthProvider"/> on loopback only.
/// </summary>
public sealed class LocalApiHost : IForegroundHost
{
	public const string OwnerRoleName = "agent_logbook_owner";
	public const string MigrationRoleName = "agent_logbook_migration";
	public const string RuntimeRoleName = "agent_logbook_runtime";

	private static readonly TimeSpan StartLockTimeout = TimeSpan.FromSeconds(30);

	private readonly RunningApiHost host;
	private readonly ShipyardLogbookFolder folder;
	private readonly HostedTenantRouter? tenantRouter;
	private readonly NpgsqlDataSource? runtimeDataSource;
	private readonly NpgsqlDataSource? runtimeControlDataSource;

	private readonly CancellationTokenSource stopRequested;

	private LocalApiHost(
		RunningApiHost host,
		ShipyardLogbookFolder folder,
		HostedTenantRouter? tenantRouter,
		NpgsqlDataSource? runtimeDataSource,
		NpgsqlDataSource? runtimeControlDataSource,
		LocalApiDiscovery discovery,
		CancellationTokenSource stopRequested)
	{
		this.stopRequested = stopRequested;
		this.host = host;
		this.folder = folder;
		this.tenantRouter = tenantRouter;
		this.runtimeDataSource = runtimeDataSource;
		this.runtimeControlDataSource = runtimeControlDataSource;
		Discovery = discovery;
	}

	public LocalApiDiscovery Discovery { get; }

	/// <summary>The services of the running API. A test reads them to see what the host registered.</summary>
	internal IServiceProvider Services => host.Services;

	/// <summary>Is cancelled when a client asks this host to stop through the local control path. The owner then calls <see cref="StopAsync"/>.</summary>
	public CancellationToken StopRequested => stopRequested.Token;

	/// <summary>
	/// Selects PostgreSQL, runs two-database setup and any needed one-time legacy migration, starts the API on 127.0.0.1 with an OS-assigned port,
	/// and only then publishes the discovery file. Any failure leaves no discovery file and no running host.
	/// </summary>
	/// <exception cref="LocalApiStartupException">The host cannot start. The message says why.</exception>
	public static async Task<LocalApiHost> StartAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		CancellationToken cancellationToken = default) =>
		await StartAsync(toolVersion, getEnvironmentVariable, osUserName, listenPort: 0, cancellationToken);

	/// <summary>Starts the host as above, on <paramref name="listenPort"/> of 127.0.0.1. A port of 0 lets the OS choose.</summary>
	public static async Task<LocalApiHost> StartAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		int listenPort,
		CancellationToken cancellationToken = default) =>
		await StartAsync(toolVersion, getEnvironmentVariable, osUserName, version => EmbeddedInstructions.CreateBundle(version), listenPort, backend: null, cancellationToken);

	/// <summary>Starts the host with the instruction defaults that <paramref name="createBundle"/> gives for the tool version. The tests use it to change the instruction text.</summary>
	internal static async Task<LocalApiHost> StartAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		Func<string, InstructionBundle> createBundle,
		CancellationToken cancellationToken = default) =>
		await StartAsync(toolVersion, getEnvironmentVariable, osUserName, createBundle, listenPort: 0, backend: null, cancellationToken);

	/// <summary>
	/// Starts the host on other stores and no database, with the same start lock, discovery file and stop path as the PostgreSQL host. A test
	/// host uses it to serve fixed answers.
	/// </summary>
	internal static async Task<LocalApiHost> StartWithStoresAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		StoreBackend backend,
		int listenPort = 0,
		CancellationToken cancellationToken = default) =>
		await StartAsync(toolVersion, getEnvironmentVariable, osUserName, version => EmbeddedInstructions.CreateBundle(version), listenPort, backend, cancellationToken);

	private static async Task<LocalApiHost> StartAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		Func<string, InstructionBundle> createBundle,
		int listenPort,
		StoreBackend? backend,
		CancellationToken cancellationToken)
	{
		try
		{
			return await StartCoreAsync(toolVersion, getEnvironmentVariable, osUserName, createBundle, listenPort, backend, cancellationToken);
		}
		catch (Exception exception) when (exception is LocalPostgresSettingsException or ShipyardDataFolderException
			or DatabaseSetupException or LocalLegacyMigrationException
			or NpgsqlException or UnrecognizedSchemaException or InvalidOperationException or ArgumentException
			or System.Security.Authentication.AuthenticationException or IOException
			or System.Net.Sockets.SocketException or UnauthorizedAccessException)
		{
			throw new LocalApiStartupException(exception.Message, exception);
		}
	}

	private static async Task<LocalApiHost> StartCoreAsync(
		string toolVersion,
		Func<string, string?> getEnvironmentVariable,
		string osUserName,
		Func<string, InstructionBundle> createBundle,
		int listenPort,
		StoreBackend? backend,
		CancellationToken cancellationToken)
	{
		var folder = ShipyardLogbookFolder.Resolve(getEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)).EnsureExists();
		var selection = backend is null ? LocalPostgresSelection.Select(getEnvironmentVariable, folder) : null;

		// One start at a time: the check of the discovery file and the write of the new one must not interleave with another start.
		await using var startLock = await AcquireStartLockAsync(folder, cancellationToken);

		var existing = LocalApiDiscovery.Read(folder);
		if (existing is not null)
		{
			if (existing.IsProcessAlive())
			{
				throw new LocalApiStartupException(
					$"A Local API host is already running at {existing.Url} (process {existing.ProcessId}). Stop it before you start another one.");
			}

			// A host that was killed leaves its file. Remove it so that a failed start cannot look like a host.
			File.Delete(folder.DiscoveryFile);
		}

		HostedTenantRouter? tenantRouter = null;
		HostedTenantAdministration? tenantAdministration = null;
		NpgsqlDataSource? runtimeDataSource = null;
		NpgsqlDataSource? runtimeControlDataSource = null;
		IControlStore? controlStore = null;
		var stopRequested = new CancellationTokenSource();
		RunningApiHost? host = null;
		try
		{
			var auth = LocalLoopbackAuthProvider.Enable(osUserName);
			if (selection is not null)
			{
				var baseConnection = selection.Connection;
				var controlDb = ControlDatabaseNameFor(baseConnection.Database);
				var dataDb = DataDatabaseNameFor(baseConnection.Database);

				// Startup setup uses the local container superuser only to create the two databases, configure roles/schemas/RLS,
				// and prune unused development instruction releases. Hold a server-wide advisory lock on 'postgres' so concurrent
				// starts against the same PostgreSQL server (including parallel test databases) never race on cluster-wide roles.
				// All runtime connections below use agent_logbook_runtime only.
				DatabaseSetupConfiguration setupConfig;
				await using (var maintenance = LocalPostgresDataSource.Create(baseConnection.WithDatabase("postgres")))
				await using (var serverLock = await LockServerSetupAsync(maintenance, cancellationToken))
				{
					await EnsureDatabaseExistsAsync(maintenance, controlDb, cancellationToken);
					await EnsureDatabaseExistsAsync(maintenance, dataDb, cancellationToken);

					setupConfig = new DatabaseSetupConfiguration(
						Target: new DatabaseTarget(baseConnection.Host, baseConnection.Port, dataDb, baseConnection.Username, SslMode.Prefer),
						ControlDatabaseName: controlDb,
						TenantId: null,
						OwnerRole: OwnerRoleName,
						Setup: new DatabaseIdentity(null, null, baseConnection.Username, new DatabasePassword(baseConnection.Password ?? string.Empty)),
						Runtime: new DatabaseIdentity(null, null, RuntimeRoleName, DeriveRolePassword(baseConnection, RuntimeRoleName)),
						Migration: new DatabaseIdentity(null, null, MigrationRoleName, DeriveRolePassword(baseConnection, MigrationRoleName)));

					await DatabaseSetup.RunAsync(
						setupConfig,
						new DatabaseSetupOptions
						{
							DatabaseSslMode = SslMode.Prefer,
							ToolVersion = toolVersion,
							CreateBundle = createBundle,
						},
						cancellationToken);

					if (InstructionBuilder.IsDevelopmentVersion(toolVersion))
					{
						await using var setupDataSource = HostedDatabase.Create(setupConfig.Target, setupConfig.Setup, sslMode: SslMode.Prefer);
						await InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync(setupDataSource, toolVersion, cancellationToken);
					}
				}

				runtimeControlDataSource = HostedDatabase.Create(setupConfig.ControlTarget, setupConfig.Runtime, sslMode: SslMode.Prefer);
				runtimeDataSource = HostedDatabase.Create(setupConfig.Target, setupConfig.Runtime, sslMode: SslMode.Prefer);
				controlStore = new PostgresControlStore(
					runtimeControlDataSource,
					dataDb,
					new ControlStoreOptions(AccessApprovalMode.Auto, BootstrapAdminSubject: auth.DefaultIdentity.UserName));

				var defaultUser = new SignInIdentity(
					auth.DefaultIdentity.Issuer ?? LocalLoopbackAuthProvider.Provider,
					auth.DefaultIdentity.UserName,
					auth.DefaultIdentity.DisplayName,
					auth.DefaultIdentity.Email,
					auth.DefaultIdentity.Upn);
				await LocalLegacyMigration.MigrateAsync(
					LocalLegacyMigrationRequest.FromLocalConnection(
						folder,
						baseConnection,
						defaultUser,
						osUserName,
						controlStore,
						runtimeDataSource),
					cancellationToken);

				NpgsqlDataSource OpenDedicated(string database) =>
					HostedDatabase.Create(setupConfig.Target with { Database = database }, setupConfig.Runtime, sslMode: SslMode.Prefer);
				var registration = new DedicatedTenantRegistration(controlStore, runtimeDataSource, controlDb, dataDb, OpenDedicated);
				tenantRouter = new HostedTenantRouter(
					controlStore,
					TenantDatabase.On(runtimeDataSource),
					database => TenantDatabase.On(OpenDedicated(database)));
				tenantAdministration = new HostedTenantAdministration(controlStore, registration.RegisterAsync);
			}
			else if (backend?.ControlStore is { } backendControl)
			{
				controlStore = backendControl;
				var shared = new TenantDatabase(backend.Stores, backend.ThemeStore ?? new Arcmantle.ThemeStudio.InMemoryThemeStore())
				{
					DirectQueryStore = backend.DirectQueryStore,
				};
				tenantRouter = new HostedTenantRouter(controlStore, shared, _ => shared);
				tenantAdministration = new HostedTenantAdministration(
					controlStore,
					(tenant, database, token) => controlStore.RegisterDedicatedTenantAsync(tenant, database, token));
			}

			if (backend?.Prepare is { } prepare)
			{
				await prepare(cancellationToken);
			}

			var mirrorStores = tenantRouter?.Routed.Stores ?? backend?.Stores;
			var asanaCredentialProvider = backend?.AsanaCredentialProvider ?? new AgentLogbook.Core.Asana.LocalAsanaCredentialProvider(folder, getEnvironmentVariable);
			host = await ApiHost.StartAsync(
				new ApiHostOptions
				{
					AuthProvider = auth,
					GitMirror = mirrorStores is null ? null : Mirror.GitMirrorScheduleOptions.ForLocalHost(folder, mirrorStores, auth.DefaultIdentity, controlStore, tenantRouter),
					DataSource = runtimeDataSource,
					Stores = tenantRouter?.Routed.Stores ?? backend?.Stores,
					DirectQueryStore = tenantRouter?.Routed.DirectQueryStore ?? backend?.DirectQueryStore,
					ThemeStore = tenantRouter?.Routed.ThemeStore ?? backend?.ThemeStore,
					TenantRouter = tenantRouter,
					TenantAdministration = tenantAdministration,
					CanvasScriptsFolder = folder.CanvasScriptsFolder,
					CanvasEditorLauncher = backend?.CanvasEditorLauncher,
					AsanaClient = backend?.AsanaClient ?? new AgentLogbook.Core.Asana.AsanaApiClient(asanaCredentialProvider),
					AsanaCredentialProvider = asanaCredentialProvider,
					ToolVersion = toolVersion,
					ListenAddress = IPAddress.Loopback,
					ListenPort = listenPort,
					OnStopRequested = stopRequested.Cancel,
					ReadinessCheck = runtimeDataSource is not null && runtimeControlDataSource is not null
						? async check =>
						{
							if (!await PostgresRuntimeRole.IsRestrictedAsync(runtimeDataSource, check)
								|| !await PostgresControlRuntimeRole.IsRestrictedAsync(runtimeControlDataSource, check))
							{
								throw new InvalidOperationException("The database role of the API is not restricted.");
							}
						}
						: null,
				},
				cancellationToken);

			var discovery = new LocalApiDiscovery(
				host.Url.GetLeftPart(UriPartial.Authority),
				host.Port,
				Environment.ProcessId,
				toolVersion,
				DateTimeOffset.UtcNow);
			discovery.Write(folder);

			return new LocalApiHost(host, folder, tenantRouter, runtimeDataSource, runtimeControlDataSource, discovery, stopRequested);
		}
		catch
		{
			if (host is not null)
			{
				await host.DisposeAsync();
			}

			if (tenantRouter is not null)
			{
				await tenantRouter.DisposeAsync();
			}

			if (runtimeDataSource is not null)
			{
				await runtimeDataSource.DisposeAsync();
			}

			if (runtimeControlDataSource is not null)
			{
				await runtimeControlDataSource.DisposeAsync();
			}

			stopRequested.Dispose();
			throw;
		}
	}

	internal static string ControlDatabaseNameFor(string baseDatabase) => $"{baseDatabase}_control";

	internal static string DataDatabaseNameFor(string baseDatabase) => $"{baseDatabase}_data";

	private static DatabasePassword DeriveRolePassword(LocalPostgresConnection connection, string roleName)
	{
		var seed = $"agent-logbook:local-role:{connection.Username}:{connection.Password ?? string.Empty}:{roleName}";
		var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed)));
		return new DatabasePassword($"lb_{hash[..32]}");
	}

	private static async Task<NpgsqlConnection> LockServerSetupAsync(
		NpgsqlDataSource maintenance,
		CancellationToken cancellationToken)
	{
		var connection = await maintenance.OpenConnectionAsync(cancellationToken);
		try
		{
			await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(hashtext('agent_logbook_local_setup'), 0)", connection)
			{
				CommandTimeout = 0,
			};
			await command.ExecuteNonQueryAsync(cancellationToken);
			return connection;
		}
		catch
		{
			await connection.DisposeAsync();
			throw;
		}
	}

	private static async Task EnsureDatabaseExistsAsync(
		NpgsqlDataSource maintenance,
		string databaseName,
		CancellationToken cancellationToken)
	{
		if (await LocalLegacyMigration.DatabaseExistsAsync(maintenance, databaseName, cancellationToken))
		{
			return;
		}

		var quoted = DatabaseRoleSetup.Quote(databaseName);
		try
		{
			await using var create = maintenance.CreateCommand($"CREATE DATABASE {quoted} TEMPLATE template0");
			await create.ExecuteNonQueryAsync(cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DuplicateDatabase)
		{
			// Another start created the database concurrently.
		}
	}

	private static async Task<FileStream> AcquireStartLockAsync(ShipyardLogbookFolder folder, CancellationToken cancellationToken)
	{
		var deadline = System.Diagnostics.Stopwatch.StartNew();
		while (true)
		{
			try
			{
				return new FileStream(folder.StartLockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
			}
			catch (IOException) when (deadline.Elapsed < StartLockTimeout)
			{
				await Task.Delay(100, cancellationToken);
			}
		}
	}

	/// <summary>
	/// Marks the discovery file as stopping, drains the active requests and stops the API, then removes the file. The file stays while the
	/// process drains, so no client sees "no host" and starts a replacement beside it.
	/// </summary>
	public async Task StopAsync(CancellationToken cancellationToken = default)
	{
		Discovery.MarkStopping(folder);
		await host.StopAsync(cancellationToken);
		Discovery.RemoveIfCurrent(folder);
	}

	public async ValueTask DisposeAsync()
	{
		Discovery.RemoveIfCurrent(folder);
		await host.DisposeAsync();
		if (tenantRouter is not null)
		{
			await tenantRouter.DisposeAsync();
		}

		if (runtimeDataSource is not null)
		{
			await runtimeDataSource.DisposeAsync();
		}

		if (runtimeControlDataSource is not null)
		{
			await runtimeControlDataSource.DisposeAsync();
		}

		stopRequested.Dispose();
	}
}

/// <summary>The stores that <see cref="LocalApiHost"/> serves instead of PostgreSQL. A test host sets it. <see cref="Prepare"/> runs where the PostgreSQL host sets up its schema.</summary>
internal sealed record StoreBackend(
	AgentLogbook.Storage.ILogbookStores Stores,
	AgentLogbook.Storage.IDirectQueryStore? DirectQueryStore = null,
	Func<CancellationToken, Task>? Prepare = null,
	Arcmantle.ThemeStudio.IThemeStore? ThemeStore = null,
	Arcmantle.ThemeStudio.ICanvasEditorLauncher? CanvasEditorLauncher = null,
	AgentLogbook.Core.Asana.IAsanaApiClient? AsanaClient = null,
	AgentLogbook.Core.Asana.IAsanaCredentialProvider? AsanaCredentialProvider = null,
	IControlStore? ControlStore = null);
