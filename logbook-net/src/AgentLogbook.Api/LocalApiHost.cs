using System.Net;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;

namespace AgentLogbook.Api;

/// <summary>The foreground Local API host: shared API, explicit no-auth, loopback only, user-supplied PostgreSQL.</summary>
public sealed class LocalApiHost : IForegroundHost
{
	private static readonly TimeSpan StartLockTimeout = TimeSpan.FromSeconds(30);

	private readonly RunningApiHost host;
	private readonly ShipyardLogbookFolder folder;
	private readonly LocalTenantRouter? tenantRouter;

	private readonly CancellationTokenSource stopRequested;

	private LocalApiHost(
		RunningApiHost host,
		ShipyardLogbookFolder folder,
		LocalTenantRouter? tenantRouter,
		LocalApiDiscovery discovery,
		CancellationTokenSource stopRequested)
	{
		this.stopRequested = stopRequested;
		this.host = host;
		this.folder = folder;
		this.tenantRouter = tenantRouter;
		Discovery = discovery;
	}

	public LocalApiDiscovery Discovery { get; }

	/// <summary>The services of the running API. A test reads them to see what the host registered.</summary>
	internal IServiceProvider Services => host.Services;

	/// <summary>Returns the current state of every registered local tenant in registry order.</summary>
	public IReadOnlyList<LocalTenantStatus> GetTenantStatuses() =>
		tenantRouter?.GetTenantStatuses() ?? [];

	/// <summary>Is cancelled when a client asks this host to stop through the local control path. The owner then calls <see cref="StopAsync"/>.</summary>
	public CancellationToken StopRequested => stopRequested.Token;

	/// <summary>
	/// Selects PostgreSQL, sets up the schema, starts the API on 127.0.0.1 with an OS-assigned port, and only then publishes the
	/// discovery file. Any failure leaves no discovery file and no running host.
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
			or Npgsql.NpgsqlException or UnrecognizedSchemaException or InvalidOperationException or ArgumentException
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
		var tenantRegistry = selection is null ? null : LocalTenantRegistry.Read(folder, selection.Connection.Database);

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

		LocalTenantRouter? tenantRouter = null;
		var stopRequested = new CancellationTokenSource();
		RunningApiHost? host = null;
		try
		{
			if (selection is not null && tenantRegistry is not null)
			{
				// The instruction defaults of this tool version. The host serves the instruction reads for that release. A development build has
				// a version of the form <version>-dev.<sha256 of the text> (CliApp.Version), so changed text is a new release and never a conflict.
				// A release row is never changed or removed. The development releases that no build and no owner uses any more are removed.
				tenantRouter = await LocalTenantRouter.OpenAsync(
					folder,
					selection.Connection,
					tenantRegistry,
					createBundle(toolVersion),
					toolVersion,
					cancellationToken);
			}

			if (backend?.Prepare is { } prepare)
			{
				await prepare(cancellationToken);
			}

			var auth = LocalNoAuthProvider.Enable(osUserName);
			var mirrorStores = tenantRouter?.Stores ?? backend?.Stores;
			var asanaCredentialProvider = backend?.AsanaCredentialProvider ?? new AgentLogbook.Core.Asana.LocalAsanaCredentialProvider(folder, getEnvironmentVariable);
			host = await ApiHost.StartAsync(
				new ApiHostOptions
				{
					AuthProvider = auth,
					GitMirror = mirrorStores is null ? null : Mirror.GitMirrorScheduleOptions.ForLocalHost(folder, mirrorStores, auth.Identity, tenantRouter),
					DataSource = tenantRouter?.DefaultDataSource,
					Stores = tenantRouter?.Stores ?? backend?.Stores,
					DirectQueryStore = tenantRouter?.DirectQueryStore ?? backend?.DirectQueryStore,
					ThemeStore = tenantRouter?.ThemeStore ?? backend?.ThemeStore,
					TenantRouter = tenantRouter,
					CanvasScriptsFolder = folder.CanvasScriptsFolder,
					CanvasEditorLauncher = backend?.CanvasEditorLauncher,
					AsanaClient = backend?.AsanaClient ?? new AgentLogbook.Core.Asana.AsanaApiClient(asanaCredentialProvider),
					AsanaCredentialProvider = asanaCredentialProvider,
					ToolVersion = toolVersion,
					ListenAddress = IPAddress.Loopback,
					ListenPort = listenPort,
					OnStopRequested = stopRequested.Cancel,
				},
				cancellationToken);

			var discovery = new LocalApiDiscovery(
				host.Url.GetLeftPart(UriPartial.Authority),
				host.Port,
				Environment.ProcessId,
				toolVersion,
				DateTimeOffset.UtcNow);
			discovery.Write(folder);

			return new LocalApiHost(host, folder, tenantRouter, discovery, stopRequested);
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

			stopRequested.Dispose();
			throw;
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
	AgentLogbook.Core.Asana.IAsanaCredentialProvider? AsanaCredentialProvider = null);
