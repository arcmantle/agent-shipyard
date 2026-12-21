using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Instructions;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.Instructions;
using Arcmantle.ThemeStudio;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace AgentLogbook.Api;

/// <summary>An expected error while managing local tenants through the Local API control path.</summary>
internal sealed class LocalTenantOperationException(int statusCode, string message, Exception? innerException = null)
	: Exception(message, innerException)
{
	public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Owns one connection pool, one <see cref="ILogbookStores"/>, one <see cref="IDirectQueryStore"/>, and one
/// <see cref="IThemeStore"/> for each registered local tenant database, and routes requests by tenant name.
/// Only <c>default</c> opens at host start; every other registered tenant opens on its first request and
/// remembers whether it opened or failed so one broken database fails only its own tenant's requests.
/// </summary>
internal sealed class LocalTenantRouter : IAsyncDisposable
{
	private sealed record OpenedTenant(
		NpgsqlDataSource DataSource,
		ILogbookStores Stores,
		IDirectQueryStore DirectQueryStore,
		IThemeStore ThemeStore);

	private sealed class TenantSlot(LocalTenantEntry entry)
	{
		public LocalTenantEntry Entry { get; } = entry;

		public SemaphoreSlim Gate { get; } = new(1, 1);

		private volatile OpenedTenant? opened;
		private volatile string? failureReason;
		private volatile bool removed;

		public OpenedTenant? Opened => opened;

		public string? FailureReason => failureReason;

		public bool Removed => removed;

		public LocalTenantState State =>
			opened is not null
				? LocalTenantState.Open
				: failureReason is not null
					? LocalTenantState.Failed
					: LocalTenantState.Unopened;

		public void SetOpened(OpenedTenant tenant)
		{
			failureReason = null;
			opened = tenant;
		}

		public void SetFailed(string reason)
		{
			failureReason = reason;
		}

		public void MarkRemoved()
		{
			removed = true;
		}

		public OpenedTenant? TakeOpened()
		{
			var current = opened;
			opened = null;
			failureReason = null;
			return current;
		}

		public LocalTenantStatus ToStatus() =>
			new(Entry.Name, Entry.Database, State, failureReason);
	}

	private readonly ShipyardLogbookFolder folder;
	private readonly LocalPostgresConnection baseConnection;
	private readonly InstructionBundle bundle;
	private readonly string toolVersion;
	private readonly Lock slotsLock = new();
	private readonly SemaphoreSlim addGate = new(1, 1);
	private readonly List<TenantSlot> orderedSlots;
	private readonly Dictionary<string, TenantSlot> slotsByName;
	private LocalTenantRegistry registry;

	private LocalTenantRouter(
		ShipyardLogbookFolder folder,
		LocalPostgresConnection baseConnection,
		LocalTenantRegistry registry,
		InstructionBundle bundle,
		string toolVersion,
		NpgsqlDataSource defaultDataSource,
		List<TenantSlot> orderedSlots,
		Dictionary<string, TenantSlot> slotsByName)
	{
		this.folder = folder;
		this.baseConnection = baseConnection;
		this.registry = registry;
		this.bundle = bundle;
		this.toolVersion = toolVersion;
		DefaultDataSource = defaultDataSource;
		this.orderedSlots = orderedSlots;
		this.slotsByName = slotsByName;
		Stores = new RoutingLogbookStores(name => ResolveOpened(name).Stores);
		DirectQueryStore = new RoutingDirectQueryStore(name => ResolveOpened(name).DirectQueryStore);
		ThemeStore = new RoutingThemeStore(name => ResolveOpened(name).ThemeStore);
	}

	public LocalTenantRegistry Registry
	{
		get
		{
			lock (slotsLock)
			{
				return registry;
			}
		}
	}

	public NpgsqlDataSource DefaultDataSource { get; }

	public RoutingLogbookStores Stores { get; }

	public RoutingDirectQueryStore DirectQueryStore { get; }

	public RoutingThemeStore ThemeStore { get; }

	public bool IsRegistered(string tenantName)
	{
		lock (slotsLock)
		{
			return slotsByName.ContainsKey(tenantName);
		}
	}

	public void EnsureRegistered(string tenantName)
	{
		if (!IsRegistered(tenantName))
		{
			throw new UnknownLocalTenantException(tenantName);
		}
	}

	/// <summary>Returns the current state of every registered tenant in registry order.</summary>
	public IReadOnlyList<LocalTenantStatus> GetTenantStatuses()
	{
		lock (slotsLock)
		{
			return orderedSlots.Select(slot => slot.ToStatus()).ToArray();
		}
	}

	private bool TryGetSlot(string tenantName, out TenantSlot slot)
	{
		lock (slotsLock)
		{
			return slotsByName.TryGetValue(tenantName, out slot!);
		}
	}

	/// <summary>
	/// Ensures that <paramref name="tenantName"/> is registered and its database pool and schema are open.
	/// Opens non-default tenants on first request under a per-tenant gate and remembers the outcome.
	/// </summary>
	public async Task EnsureReadyAsync(string tenantName, CancellationToken cancellationToken)
	{
		if (!TryGetSlot(tenantName, out var slot) || slot.Removed)
		{
			throw new UnknownLocalTenantException(tenantName);
		}

		if (slot.Opened is not null)
		{
			return;
		}

		if (slot.FailureReason is { } knownFailure)
		{
			throw new LocalTenantUnavailableException(tenantName, knownFailure);
		}

		await slot.Gate.WaitAsync(cancellationToken);
		try
		{
			if (slot.Removed)
			{
				throw new UnknownLocalTenantException(tenantName);
			}

			if (slot.Opened is not null)
			{
				return;
			}

			if (slot.FailureReason is { } racedFailure)
			{
				throw new LocalTenantUnavailableException(tenantName, racedFailure);
			}

			try
			{
				var opened = await OpenTenantDatabaseAsync(
					baseConnection,
					slot.Entry,
					bundle,
					toolVersion,
					cancellationToken);
				slot.SetOpened(opened);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception exception)
			{
				var reason = string.IsNullOrWhiteSpace(exception.Message)
					? exception.GetType().Name
					: exception.Message;
				slot.SetFailed(reason);
				throw new LocalTenantUnavailableException(tenantName, reason);
			}
		}
		finally
		{
			slot.Gate.Release();
		}
	}

	/// <summary>
	/// Validates <paramref name="name"/>, verifies <c>CREATEDB</c>, creates <c>agent_logbook_&lt;name&gt;</c>,
	/// applies the schema, copies personal settings (themes and instruction overrides) from <c>default</c>,
	/// persists the entry in <c>local-api.settings.json</c>, and registers the tenant live in this host.
	/// </summary>
	public async Task<LocalTenantStatus> AddTenantAsync(
		string name,
		string tenantId,
		string ownerId,
		CancellationToken cancellationToken)
	{
		if (!LocalTenantRegistry.TryValidateTenantName(name, out var validationError))
		{
			throw new LocalTenantOperationException(StatusCodes.Status400BadRequest, validationError);
		}

		await addGate.WaitAsync(cancellationToken);
		try
		{
			if (IsRegistered(name))
			{
				throw new LocalTenantOperationException(StatusCodes.Status409Conflict, $"Tenant '{name}' is already registered.");
			}

			var database = LocalTenantRegistry.DatabaseNameFor(name);
			var entry = new LocalTenantEntry(name, database);

			await EnsureCanCreateDatabaseAsync(DefaultDataSource, baseConnection.Username, cancellationToken);
			await CreateDatabaseAsync(DefaultDataSource, baseConnection.Username, database, cancellationToken);

			OpenedTenant? opened = null;
			try
			{
				opened = await OpenTenantDatabaseAsync(baseConnection, entry, bundle, toolVersion, cancellationToken);
				await LocalTenantPersonalSettingsCopier.CopyAsync(DefaultDataSource, opened.DataSource, tenantId, ownerId, cancellationToken);
				LocalTenantRegistry.Add(folder, entry);
			}
			catch
			{
				if (opened is not null)
				{
					await opened.DataSource.DisposeAsync();
				}

				await TryDropDatabaseAsync(DefaultDataSource, database);
				throw;
			}

			var slot = new TenantSlot(entry);
			slot.SetOpened(opened);
			lock (slotsLock)
			{
				orderedSlots.Add(slot);
				slotsByName[name] = slot;
				registry = LocalTenantRegistry.FromEntries(
					registry.Default.Database,
					orderedSlots.Skip(1).Select(existing => existing.Entry));
			}

			return slot.ToStatus();
		}
		finally
		{
			addGate.Release();
		}
	}

	/// <summary>
	/// Unregisters <paramref name="name"/> from <c>local-api.settings.json</c> and this live router, disposing its
	/// connection pool if open. When <paramref name="drop"/> is true, drops the tenant database as well.
	/// </summary>
	public async Task<LocalTenantEntry> RemoveTenantAsync(string name, bool drop, CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			throw new LocalTenantOperationException(StatusCodes.Status400BadRequest, "Tenant name must not be empty.");
		}

		if (name == LocalTenantRegistry.DefaultTenantName)
		{
			throw new LocalTenantOperationException(
				StatusCodes.Status400BadRequest,
				$"The '{LocalTenantRegistry.DefaultTenantName}' tenant cannot be removed.");
		}

		await addGate.WaitAsync(cancellationToken);
		try
		{
			if (!TryGetSlot(name, out var slot))
			{
				throw new LocalTenantOperationException(StatusCodes.Status404NotFound, $"Tenant '{name}' is not registered.");
			}

			await slot.Gate.WaitAsync(cancellationToken);
			try
			{
				if (drop)
				{
					if (slot.TakeOpened() is { } openedToDrop)
					{
						await openedToDrop.DataSource.DisposeAsync();
					}

					await DropDatabaseAsync(DefaultDataSource, baseConnection.Username, slot.Entry.Database, cancellationToken);
				}

				LocalTenantRegistry.Remove(folder, name);

				slot.MarkRemoved();
				lock (slotsLock)
				{
					slotsByName.Remove(name);
					orderedSlots.Remove(slot);
					registry = LocalTenantRegistry.FromEntries(
						registry.Default.Database,
						orderedSlots.Skip(1).Select(existing => existing.Entry));
				}

				if (slot.TakeOpened() is { } opened)
				{
					await opened.DataSource.DisposeAsync();
				}

				return slot.Entry;
			}
			finally
			{
				slot.Gate.Release();
			}
		}
		finally
		{
			addGate.Release();
		}
	}

	private OpenedTenant ResolveOpened(string tenantName)
	{
		if (!TryGetSlot(tenantName, out var slot))
		{
			throw new UnknownLocalTenantException(tenantName);
		}

		if (slot.Opened is { } opened)
		{
			return opened;
		}

		if (slot.FailureReason is { } failureReason)
		{
			throw new LocalTenantUnavailableException(tenantName, failureReason);
		}

		throw new LocalTenantUnavailableException(tenantName, "The tenant database has not been opened yet.");
	}

	/// <summary>
	/// Returns the key for live events and in-memory caches: the registered tenant name when multi-tenant
	/// routing is active, or <see cref="Auth.ApiIdentity.TenantId"/> on single-database hosts.
	/// </summary>
	public static string ScopeKey(LocalTenantRouter? router, Auth.ApiIdentity identity) =>
		router is not null ? TenantRouteContext.Current : identity.TenantId;

	/// <summary>
	/// Reads <see cref="RpcWire.TenantHeader"/> from <paramref name="request"/>. Absence means <c>default</c>;
	/// a present blank or multi-valued header returns an unregistered value and never falls back to <c>default</c>.
	/// When <paramref name="allowQueryFallback"/> is true (for <c>EventSource</c> on <c>/events</c>, which cannot send
	/// custom headers), an absent header may fall back to the <c>tenant</c> query parameter with the same strict validation.
	/// </summary>
	public static string ReadRequestTenantName(HttpRequest request, bool allowQueryFallback = false)
	{
		if (request.Headers.TryGetValue(RpcWire.TenantHeader, out var values))
		{
			return values.Count == 1 && !string.IsNullOrWhiteSpace(values[0])
				? values[0]!.Trim()
				: string.Empty;
		}

		if (allowQueryFallback && request.Query.TryGetValue("tenant", out var queryValues))
		{
			return queryValues.Count == 1 && !string.IsNullOrWhiteSpace(queryValues[0])
				? queryValues[0]!.Trim()
				: string.Empty;
		}

		return LocalTenantRegistry.DefaultTenantName;
	}

	/// <summary>
	/// Opens only the <c>default</c> tenant database at host start. Other registered tenants stay
	/// <see cref="LocalTenantState.Unopened"/> until their first request.
	/// </summary>
	public static async Task<LocalTenantRouter> OpenAsync(
		ShipyardLogbookFolder folder,
		LocalPostgresConnection baseConnection,
		LocalTenantRegistry registry,
		InstructionBundle bundle,
		string toolVersion,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(folder);
		ArgumentNullException.ThrowIfNull(baseConnection);
		ArgumentNullException.ThrowIfNull(registry);
		ArgumentNullException.ThrowIfNull(bundle);

		var orderedSlots = new List<TenantSlot>(registry.Tenants.Count);
		var slotsByName = new Dictionary<string, TenantSlot>(registry.Tenants.Count, StringComparer.Ordinal);
		foreach (var entry in registry.Tenants)
		{
			var slot = new TenantSlot(entry);
			orderedSlots.Add(slot);
			slotsByName[entry.Name] = slot;
		}

		try
		{
			var defaultSlot = slotsByName[LocalTenantRegistry.DefaultTenantName];
			var openedDefault = await OpenTenantDatabaseAsync(
				baseConnection,
				defaultSlot.Entry,
				bundle,
				toolVersion,
				cancellationToken);
			defaultSlot.SetOpened(openedDefault);

			return new LocalTenantRouter(
				folder,
				baseConnection,
				registry,
				bundle,
				toolVersion,
				openedDefault.DataSource,
				orderedSlots,
				slotsByName);
		}
		catch
		{
			foreach (var slot in orderedSlots)
			{
				if (slot.Opened is { } opened)
				{
					await opened.DataSource.DisposeAsync();
				}

				slot.Gate.Dispose();
			}

			throw;
		}
	}

	private static async Task EnsureCanCreateDatabaseAsync(
		NpgsqlDataSource defaultDataSource,
		string roleName,
		CancellationToken cancellationToken)
	{
		await using var command = defaultDataSource.CreateCommand(
			"SELECT rolcreatedb OR rolsuper FROM pg_roles WHERE rolname = current_user");
		var canCreate = await command.ExecuteScalarAsync(cancellationToken) as bool?;
		if (canCreate != true)
		{
			throw new LocalTenantOperationException(
				StatusCodes.Status403Forbidden,
				$"The PostgreSQL role '{roleName}' lacks the CREATEDB right. Grant CREATEDB to the role before adding a tenant.");
		}
	}

	private static async Task CreateDatabaseAsync(
		NpgsqlDataSource defaultDataSource,
		string roleName,
		string database,
		CancellationToken cancellationToken)
	{
		try
		{
			await using var command = defaultDataSource.CreateCommand($"CREATE DATABASE \"{database}\"");
			await command.ExecuteNonQueryAsync(cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.DuplicateDatabase)
		{
			throw new LocalTenantOperationException(
				StatusCodes.Status409Conflict,
				$"Database '{database}' already exists.",
				exception);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
		{
			throw new LocalTenantOperationException(
				StatusCodes.Status403Forbidden,
				$"The PostgreSQL role '{roleName}' lacks the CREATEDB right. Grant CREATEDB to the role before adding a tenant.",
				exception);
		}
	}

	private static async Task DropDatabaseAsync(
		NpgsqlDataSource defaultDataSource,
		string roleName,
		string database,
		CancellationToken cancellationToken)
	{
		var quoted = database.Replace("\"", "\"\"", StringComparison.Ordinal);
		try
		{
			await using var command = defaultDataSource.CreateCommand($"DROP DATABASE IF EXISTS \"{quoted}\" WITH (FORCE)");
			await command.ExecuteNonQueryAsync(cancellationToken);
		}
		catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.InsufficientPrivilege)
		{
			throw new LocalTenantOperationException(
				StatusCodes.Status403Forbidden,
				$"The PostgreSQL role '{roleName}' cannot drop database '{database}': {exception.MessageText}",
				exception);
		}
	}

	private static async Task TryDropDatabaseAsync(NpgsqlDataSource defaultDataSource, string database)
	{
		var quoted = database.Replace("\"", "\"\"", StringComparison.Ordinal);
		try
		{
			await using var command = defaultDataSource.CreateCommand($"DROP DATABASE IF EXISTS \"{quoted}\" WITH (FORCE)");
			await command.ExecuteNonQueryAsync();
		}
		catch
		{
			// Best-effort cleanup after a failed tenant creation.
		}
	}

	private static async Task<OpenedTenant> OpenTenantDatabaseAsync(
		LocalPostgresConnection baseConnection,
		LocalTenantEntry entry,
		InstructionBundle bundle,
		string toolVersion,
		CancellationToken cancellationToken)
	{
		var connection = entry.Name == LocalTenantRegistry.DefaultTenantName
			? baseConnection
			: baseConnection.WithDatabase(entry.Database);
		var dataSource = LocalPostgresDataSource.Create(connection);
		try
		{
			await PostgresSchemaInitializer.InitializeAsync(dataSource, cancellationToken: cancellationToken);
			await InstructionDefaultsStore.ImportAsync(dataSource, bundle, cancellationToken: cancellationToken);
			if (InstructionBuilder.IsDevelopmentVersion(toolVersion))
			{
				await InstructionDefaultsStore.RemoveUnusedDevelopmentReleasesAsync(dataSource, toolVersion, cancellationToken);
			}

			return new OpenedTenant(
				dataSource,
				new PostgresLogbookStores(dataSource),
				new PostgresDirectQueryStore(dataSource),
				new PostgresThemeStore(dataSource));
		}
		catch
		{
			await dataSource.DisposeAsync();
			throw;
		}
	}

	public async ValueTask DisposeAsync()
	{
		TenantSlot[] snapshot;
		lock (slotsLock)
		{
			snapshot = orderedSlots.ToArray();
		}

		foreach (var slot in snapshot)
		{
			if (slot.Opened is { } opened)
			{
				await opened.DataSource.DisposeAsync();
			}

			slot.Gate.Dispose();
		}

		addGate.Dispose();
	}
}
