using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.ControlDatabase;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Synchronize;

/// <summary>An expected error during automatic one-time migration from legacy local databases.</summary>
public sealed class LocalLegacyMigrationException(string message, Exception? innerException = null)
	: Exception(message, innerException);

/// <summary>One legacy local tenant entry read from the legacy tenant registry.</summary>
public sealed record LegacyTenantSource(string Name, string Database);

/// <summary>The verified migration result of one legacy tenant.</summary>
public sealed record MigratedLegacyTenant(
	string LegacyName,
	string LegacyDatabase,
	ControlTenant TargetTenant,
	MigrationRecordCounts SourceCounts,
	MigrationRecordCounts TargetCounts);

/// <summary>The outcome of checking and running automatic one-time local migration.</summary>
public sealed record LocalLegacyMigrationResult(
	bool Migrated,
	IReadOnlyList<MigratedLegacyTenant> Tenants,
	bool RetiredLegacyRegistry);

/// <summary>
/// Inputs for automatic one-time migration from legacy local databases (<c>agent_logbook</c> and registered extra tenants)
/// into the two-database architecture (<c>agent_logbook_control</c> + <c>agent_logbook_data</c>).
/// </summary>
public sealed record LocalLegacyMigrationRequest(
	ShipyardLogbookFolder Folder,
	string DefaultLegacyDatabase,
	SignInIdentity DefaultUser,
	string LegacyTenantId,
	string LegacyOwnerId,
	IControlStore ControlStore,
	NpgsqlDataSource TargetDataSource,
	Func<string, CancellationToken, Task<bool>> DatabaseExistsAsync,
	Func<string, NpgsqlDataSource> OpenLegacyDatabase)
{
	/// <summary>
	/// Optional hook invoked after a tenant's bundle is imported and before its counts are verified.
	/// Intended for integration tests that simulate a post-import count discrepancy on real PostgreSQL.
	/// </summary>
	internal Func<string, string, CancellationToken, Task>? AfterImportBeforeVerifyAsync { get; init; }

	/// <summary>
	/// Creates a migration request backed by a <see cref="LocalPostgresConnection"/>, using the target data source to check
	/// <c>pg_database</c> and opening legacy databases read-only through <see cref="LocalPostgresDataSource"/>.
	/// </summary>
	public static LocalLegacyMigrationRequest FromLocalConnection(
		ShipyardLogbookFolder folder,
		LocalPostgresConnection baseConnection,
		SignInIdentity defaultUser,
		string osUserName,
		IControlStore controlStore,
		NpgsqlDataSource targetDataSource)
	{
		ArgumentNullException.ThrowIfNull(folder);
		ArgumentNullException.ThrowIfNull(baseConnection);
		ArgumentNullException.ThrowIfNull(defaultUser);
		ArgumentException.ThrowIfNullOrWhiteSpace(osUserName);
		ArgumentNullException.ThrowIfNull(controlStore);
		ArgumentNullException.ThrowIfNull(targetDataSource);

		var trimmedUser = osUserName.Trim();
		return new LocalLegacyMigrationRequest(
			folder,
			baseConnection.Database,
			defaultUser,
			$"local-{trimmedUser}",
			trimmedUser,
			controlStore,
			targetDataSource,
			(databaseName, ct) => LocalLegacyMigration.DatabaseExistsAsync(targetDataSource, databaseName, ct),
			databaseName => LocalPostgresDataSource.Create(baseConnection.WithDatabase(databaseName)));
	}
}

/// <summary>
/// Performs automatic, one-time, count-verified migration from legacy local databases (<c>agent_logbook</c> and any extra
/// tenants in <c>local-api.settings.json</c> / <c>tenants.json</c>) into <c>agent_logbook_control</c> and
/// <c>agent_logbook_data</c>. Legacy databases are read only and never modified or dropped.
/// </summary>
public static class LocalLegacyMigration
{
	public const string DefaultLegacyTenantName = "default";
	public const string LegacyTenantsSettingName = "tenants";
	public const string LegacyTenantsFileName = "tenants.json";
	public const string IncompleteMarkerFileName = "local-legacy-migration.incomplete";

	private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

	/// <summary>Checks whether <paramref name="databaseName"/> exists on the PostgreSQL server of <paramref name="dataSource"/>.</summary>
	public static async Task<bool> DatabaseExistsAsync(NpgsqlDataSource dataSource, string databaseName, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(databaseName);

		await using var command = dataSource.CreateCommand("SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = $1)");
		command.Parameters.AddWithValue(databaseName);
		return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
	}

	/// <summary>
	/// Runs the automatic one-time migration when <c>agent_logbook_control</c> is uninitialized (contains no users or tenants)
	/// and legacy local data exists. Returns <see cref="LocalLegacyMigrationResult.Migrated"/> = <c>false</c> when already
	/// initialized or when no legacy data exists.
	/// </summary>
	/// <exception cref="LocalLegacyMigrationException">
	/// A legacy tenant entry is invalid, a legacy database is missing or unreadable, or post-import counts differ from source counts.
	/// The legacy tenant registry is not retired when an exception is thrown.
	/// </exception>
	public static async Task<LocalLegacyMigrationResult> MigrateAsync(
		LocalLegacyMigrationRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentNullException.ThrowIfNull(request.Folder);
		ArgumentException.ThrowIfNullOrWhiteSpace(request.DefaultLegacyDatabase);
		ArgumentNullException.ThrowIfNull(request.DefaultUser);
		ArgumentException.ThrowIfNullOrWhiteSpace(request.LegacyTenantId);
		ArgumentException.ThrowIfNullOrWhiteSpace(request.LegacyOwnerId);
		ArgumentNullException.ThrowIfNull(request.ControlStore);
		ArgumentNullException.ThrowIfNull(request.TargetDataSource);
		ArgumentNullException.ThrowIfNull(request.DatabaseExistsAsync);
		ArgumentNullException.ThrowIfNull(request.OpenLegacyDatabase);

		// 0. Refuse to silently skip startup if a previous migration attempt aborted after writing to target databases.
		var incompleteMarker = Path.Combine(request.Folder.Path, IncompleteMarkerFileName);
		if (File.Exists(incompleteMarker))
		{
			throw new LocalLegacyMigrationException(
				$"A previous automatic legacy migration did not complete cleanly (marker '{incompleteMarker}' is present). "
				+ "Legacy databases and tenant registry were left intact; reset the target databases and remove the marker before retrying.");
		}

		// 1. Idempotency: if agent_logbook_control already has any user or tenant, migration has already occurred (or DB is in use).
		var existingUsers = await request.ControlStore.ListUsersAsync(cancellationToken);
		var existingTenants = await request.ControlStore.ListTenantsAsync(cancellationToken: cancellationToken);
		if (existingUsers.Count > 0 || existingTenants.Count > 0)
		{
			return new LocalLegacyMigrationResult(Migrated: false, Tenants: [], RetiredLegacyRegistry: false);
		}

		// 2. Read any extra legacy tenant entries from local-api.settings.json ("tenants") and optional standalone tenants.json.
		var extraEntries = ReadLegacyExtraTenants(request.Folder);

		// 3. Stage exports and source counts from every legacy database BEFORE writing anything to control or data databases.
		var stagedDefault = await TryStageLegacyDatabaseAsync(
			request,
			DefaultLegacyTenantName,
			request.DefaultLegacyDatabase,
			required: false,
			cancellationToken);

		var stagedExtras = new List<StagedTenant>(extraEntries.Count);
		foreach (var entry in extraEntries)
		{
			if (!TenantSlug.IsValid(entry.Name))
			{
				throw new LocalLegacyMigrationException(
					$"Cannot migrate legacy tenant '{entry.Name}': the name is not a valid tenant slug.");
			}

			var staged = await TryStageLegacyDatabaseAsync(
				request,
				entry.Name,
				entry.Database,
				required: true,
				cancellationToken);
			stagedExtras.Add(staged!);
		}

		var defaultHasData = stagedDefault is not null && HasAnyRecords(stagedDefault.SourceCounts);
		if (!defaultHasData && stagedExtras.Count == 0)
		{
			return new LocalLegacyMigrationResult(Migrated: false, Tenants: [], RetiredLegacyRegistry: false);
		}

		// 4. Write the incomplete marker before mutating target databases so an aborted migration or crash cannot be silently skipped on restart.
		File.WriteAllText(incompleteMarker, DateTimeOffset.UtcNow.ToString("O"));

		// Sign in the default local user (creates their personal tenant in agent_logbook_control) and import each tenant.
		var signIn = await request.ControlStore.SignInAsync(request.DefaultUser, cancellationToken);
		var personalTenant = signIn.PersonalTenant
			?? throw new LocalLegacyMigrationException("Default local user sign-in did not create a personal tenant.");
		var ownerIdentity = StableIdentity.DeriveUser(signIn.User.Subject);
		var migrated = new List<MigratedLegacyTenant>(1 + stagedExtras.Count);
		var usedThemeIds = new UsedThemeIds();

		if (stagedDefault is not null && defaultHasData)
		{
			var result = await ImportAndVerifyAsync(
				request,
				stagedDefault,
				personalTenant,
				ownerIdentity,
				signIn.User.Subject,
				signIn.User.DisplayName,
				usedThemeIds,
				cancellationToken);
			migrated.Add(result);
		}

		foreach (var extra in stagedExtras)
		{
			var sharedTenant = await request.ControlStore.CreateSharedTenantAsync(
				new NewTenant(extra.Name, extra.Name, new MemberSelector(MemberKey.ObjectId, signIn.User.Subject)),
				cancellationToken);

			var result = await ImportAndVerifyAsync(
				request,
				extra,
				sharedTenant,
				ownerIdentity,
				signIn.User.Subject,
				signIn.User.DisplayName,
				usedThemeIds,
				cancellationToken);
			migrated.Add(result);
		}

		// 5. All tenants passed equal-count verification. Now retire the legacy tenant registry and clear the incomplete marker.
		var retired = RetireLegacyRegistry(request.Folder);
		File.Delete(incompleteMarker);
		return new LocalLegacyMigrationResult(Migrated: true, Tenants: migrated, RetiredLegacyRegistry: retired);
	}

	private sealed record StagedTenant(string Name, string Database, MigrationBundle Bundle, MigrationRecordCounts SourceCounts);

	private sealed class UsedThemeIds
	{
		public HashSet<string> Themes { get; } = new(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> Scripts { get; } = new(StringComparer.OrdinalIgnoreCase);
		public HashSet<string> Backgrounds { get; } = new(StringComparer.OrdinalIgnoreCase);
	}

	private static async Task<StagedTenant?> TryStageLegacyDatabaseAsync(
		LocalLegacyMigrationRequest request,
		string tenantName,
		string databaseName,
		bool required,
		CancellationToken cancellationToken)
	{
		var exists = await request.DatabaseExistsAsync(databaseName, cancellationToken);
		if (!exists)
		{
			if (required)
			{
				throw new LocalLegacyMigrationException(
					$"Legacy tenant '{tenantName}' references database '{databaseName}', which does not exist on PostgreSQL. Migration aborted.");
			}

			return null;
		}

		await using var source = request.OpenLegacyDatabase(databaseName);
		if (!await HasLogbookSchemaAsync(source, cancellationToken))
		{
			if (required)
			{
				throw new LocalLegacyMigrationException(
					$"Legacy tenant '{tenantName}' references database '{databaseName}', which does not contain an Agent Logbook schema. Migration aborted.");
			}

			return null;
		}

		var bundle = await MigrationBundleStore.ExportTenantMigrationAsync(
			source, request.LegacyTenantId, request.LegacyOwnerId, cancellationToken);
		var counts = await MigrationBundleStore.CountAsync(
			source, request.LegacyTenantId, request.LegacyOwnerId, cancellationToken);

		return new StagedTenant(tenantName, databaseName, bundle, counts);
	}

	private static async Task<bool> HasLogbookSchemaAsync(NpgsqlDataSource source, CancellationToken cancellationToken)
	{
		await using var command = source.CreateCommand(
			"SELECT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname = 'schema_migrations')");
		return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
	}

	private static async Task<MigratedLegacyTenant> ImportAndVerifyAsync(
		LocalLegacyMigrationRequest request,
		StagedTenant staged,
		ControlTenant targetTenant,
		UserIdentity ownerIdentity,
		string ownerObjectId,
		string? ownerDisplayName,
		UsedThemeIds usedThemeIds,
		CancellationToken cancellationToken)
	{
		var authored = MigrationBundles.AssignAuthorship(staged.Bundle, ownerIdentity, ownerDisplayName);
		var prepared = RemapCollidingThemeIds(authored, usedThemeIds);

		if (HasAnyRecords(staged.SourceCounts))
		{
			await MigrationBundleStore.ImportAsync(
				request.TargetDataSource,
				targetTenant.DataTenantId,
				prepared,
				ownerObjectId,
				cancellationToken);
		}

		if (request.AfterImportBeforeVerifyAsync is { } hook)
		{
			await hook(staged.Name, targetTenant.DataTenantId, cancellationToken);
		}

		var targetCounts = await MigrationBundleStore.CountAsync(
			request.TargetDataSource,
			targetTenant.DataTenantId,
			ownerObjectId,
			cancellationToken);

		var differences = MigrationRecordCounts.Differences(staged.SourceCounts, targetCounts);
		if (differences.Count > 0)
		{
			throw new LocalLegacyMigrationException(
				$"Legacy migration count verification failed for tenant '{staged.Name}' (database '{staged.Database}'): "
				+ $"mismatched categories: {string.Join(", ", differences)}. "
				+ "Legacy databases and tenant registry were left intact.");
		}

		return new MigratedLegacyTenant(staged.Name, staged.Database, targetTenant, staged.SourceCounts, targetCounts);
	}

	/// <summary>
	/// Theme Studio tables have a database-global primary key (<c>id</c>). Legacy <c>LocalTenantPersonalSettingsCopier</c>
	/// copied Theme Studio rows across legacy tenant databases with identical IDs, so migrating multiple legacy tenants into
	/// one shared <c>agent_logbook_data</c> database remaps colliding IDs while preserving theme-to-background and
	/// theme-to-script references.
	/// </summary>
	private static MigrationBundle RemapCollidingThemeIds(MigrationBundle bundle, UsedThemeIds used)
	{
		if (bundle.TenantData is not { } tenantData)
		{
			return bundle;
		}

		var bgMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var remappedBackgrounds = new List<ArchiveBackgroundImage>(tenantData.BackgroundImages.Count);
		foreach (var bg in tenantData.BackgroundImages)
		{
			var targetId = used.Backgrounds.Add(bg.Id) ? bg.Id : AllocateUnusedId(used.Backgrounds);
			if (!string.Equals(targetId, bg.Id, StringComparison.OrdinalIgnoreCase))
			{
				bgMap[bg.Id] = targetId;
			}

			remappedBackgrounds.Add(bg with { Id = targetId });
		}

		var scriptMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		var remappedScripts = new List<ArchiveCanvasScript>(tenantData.CanvasScripts.Count);
		foreach (var script in tenantData.CanvasScripts)
		{
			var targetId = used.Scripts.Add(script.Id) ? script.Id : AllocateUnusedId(used.Scripts);
			if (!string.Equals(targetId, script.Id, StringComparison.OrdinalIgnoreCase))
			{
				scriptMap[script.Id] = targetId;
			}

			remappedScripts.Add(script with { Id = targetId });
		}

		var remappedThemes = new List<ArchiveTheme>(tenantData.Themes.Count);
		foreach (var theme in tenantData.Themes)
		{
			var targetId = used.Themes.Add(theme.Id) ? theme.Id : AllocateUnusedId(used.Themes);
			var targetBgId = theme.BackgroundImageId is { } bgId && bgMap.TryGetValue(bgId, out var mappedBg) ? mappedBg : theme.BackgroundImageId;
			var targetScriptId = theme.CanvasScriptId is { } scId && scriptMap.TryGetValue(scId, out var mappedSc) ? mappedSc : theme.CanvasScriptId;
			remappedThemes.Add(theme with { Id = targetId, BackgroundImageId = targetBgId, CanvasScriptId = targetScriptId });
		}

		return bundle with
		{
			TenantData = tenantData with
			{
				BackgroundImages = remappedBackgrounds,
				CanvasScripts = remappedScripts,
				Themes = remappedThemes,
			},
		};
	}

	private static string AllocateUnusedId(HashSet<string> used)
	{
		while (true)
		{
			var candidate = Guid.CreateVersion7().ToString("D");
			if (used.Add(candidate))
			{
				return candidate;
			}
		}
	}

	private static bool HasAnyRecords(MigrationRecordCounts counts) =>
		counts.Entities > 0
		|| counts.Relations > 0
		|| counts.Contexts > 0
		|| counts.ContextTerms > 0
		|| counts.IssueComments > 0
		|| counts.PlanEntries > 0
		|| counts.CompletionObservations > 0
		|| counts.RevisionEntries > 0
		|| counts.IssueBreakdownDrafts > 0
		|| counts.ProjectSettings > 0
		|| counts.InstructionOverrides > 0
		|| counts.InstructionPersonalFragments > 0
		|| counts.InstructionHistory > 0
		|| (counts.ProjectGroups ?? 0) > 0
		|| (counts.ProjectGroupMembers ?? 0) > 0
		|| (counts.ExternalTrackerLinks ?? 0) > 0
		|| (counts.Themes ?? 0) > 0
		|| (counts.CanvasScripts ?? 0) > 0
		|| (counts.BackgroundImages ?? 0) > 0;

	private static List<LegacyTenantSource> ReadLegacyExtraTenants(ShipyardLogbookFolder folder)
	{
		var entries = new List<LegacyTenantSource>();
		var seen = new HashSet<string>(StringComparer.Ordinal);

		ReadFromSettingsFile(folder.SettingsFile, entries, seen);
		ReadFromStandaloneTenantsFile(Path.Combine(folder.Path, LegacyTenantsFileName), entries, seen);

		return entries;
	}

	private static void ReadFromSettingsFile(string file, List<LegacyTenantSource> entries, HashSet<string> seen)
	{
		if (!File.Exists(file))
		{
			return;
		}

		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
			if (document.RootElement.ValueKind != JsonValueKind.Object)
			{
				throw new LocalLegacyMigrationException($"The settings file '{file}' must contain a JSON object.");
			}

			if (!document.RootElement.TryGetProperty(LegacyTenantsSettingName, out var tenantsElement))
			{
				return;
			}

			ParseTenantArray(tenantsElement, file, entries, seen);
		}
		catch (LocalLegacyMigrationException)
		{
			throw;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new LocalLegacyMigrationException($"Cannot read legacy tenants from '{file}': {exception.Message}", exception);
		}
	}

	private static void ReadFromStandaloneTenantsFile(string file, List<LegacyTenantSource> entries, HashSet<string> seen)
	{
		if (!File.Exists(file))
		{
			return;
		}

		try
		{
			using var document = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip });
			var root = document.RootElement;
			if (root.ValueKind == JsonValueKind.Array)
			{
				ParseTenantArray(root, file, entries, seen);
			}
			else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(LegacyTenantsSettingName, out var tenantsElement))
			{
				ParseTenantArray(tenantsElement, file, entries, seen);
			}
			else
			{
				throw new LocalLegacyMigrationException($"The legacy tenant file '{file}' must contain a JSON array or an object with a '{LegacyTenantsSettingName}' array.");
			}
		}
		catch (LocalLegacyMigrationException)
		{
			throw;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new LocalLegacyMigrationException($"Cannot read legacy tenants from '{file}': {exception.Message}", exception);
		}
	}

	private static void ParseTenantArray(JsonElement array, string file, List<LegacyTenantSource> entries, HashSet<string> seen)
	{
		if (array.ValueKind != JsonValueKind.Array)
		{
			throw new LocalLegacyMigrationException($"The legacy tenant list in '{file}' must be a JSON array.");
		}

		foreach (var item in array.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Object
				|| !item.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String
				|| !item.TryGetProperty("database", out var databaseElement) || databaseElement.ValueKind != JsonValueKind.String)
			{
				throw new LocalLegacyMigrationException($"Each legacy tenant entry in '{file}' must have string 'name' and 'database' fields.");
			}

			var name = nameElement.GetString()!;
			var database = databaseElement.GetString()!;
			if (string.Equals(name, DefaultLegacyTenantName, StringComparison.Ordinal))
			{
				continue;
			}

			if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(database))
			{
				throw new LocalLegacyMigrationException($"Legacy tenant entries in '{file}' must have non-empty 'name' and 'database' values.");
			}

			if (seen.Add(name))
			{
				entries.Add(new LegacyTenantSource(name, database));
			}
		}
	}

	private static bool RetireLegacyRegistry(ShipyardLogbookFolder folder)
	{
		var retired = false;

		if (File.Exists(folder.SettingsFile))
		{
			var root = JsonNode.Parse(File.ReadAllText(folder.SettingsFile), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
			if (root is not null && root.Remove(LegacyTenantsSettingName))
			{
				var temporary = Path.Combine(folder.Path, $"{ShipyardLogbookFolder.SettingsFileName}.{Guid.NewGuid():N}.tmp");
				try
				{
					File.WriteAllText(temporary, root.ToJsonString(Indented));
					File.Move(temporary, folder.SettingsFile, overwrite: true);
				}
				finally
				{
					if (File.Exists(temporary))
					{
						File.Delete(temporary);
					}
				}

				retired = true;
			}
		}

		var standaloneFile = Path.Combine(folder.Path, LegacyTenantsFileName);
		if (File.Exists(standaloneFile))
		{
			File.Delete(standaloneFile);
			retired = true;
		}

		return retired;
	}
}
