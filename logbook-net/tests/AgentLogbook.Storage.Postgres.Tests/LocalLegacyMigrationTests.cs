using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.ShipyardData;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.ExternalTracker;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using AgentLogbook.Storage.Postgres.Synchronize;
using AgentLogbook.Storage.Postgres.Workspaces;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Automatic one-time migration from legacy local databases (<c>agent_logbook</c> and registered extra tenants)
/// into the two-database architecture (<c>agent_logbook_control</c> + <c>agent_logbook_data</c>) on real PostgreSQL.
/// </summary>
public class LocalLegacyMigrationTests
{
	private const string LegacyTenantId = "local-roen";
	private const string LegacyOwnerId = "roen";
	private const string DefaultUserObjectId = "0195a000-0000-8000-8000-000000000001";

	private static SignInIdentity DefaultUser => new("local", DefaultUserObjectId, "Roen", "roen@local.agent-logbook", "roen@local.agent-logbook");

	private sealed class TargetDatabases(TestDatabase controlDb, TestDatabase dataDb, NpgsqlDataSource controlRuntime, NpgsqlDataSource dataRuntime) : IAsyncDisposable
	{
		public TestDatabase ControlDb { get; } = controlDb;
		public TestDatabase DataDb { get; } = dataDb;
		public NpgsqlDataSource ControlRuntime { get; } = controlRuntime;
		public NpgsqlDataSource DataRuntime { get; } = dataRuntime;
		public PostgresControlStore ControlStore { get; } = new(controlRuntime, options: new ControlStoreOptions(AccessApprovalMode.Auto));

		public async ValueTask DisposeAsync()
		{
			await DataRuntime.DisposeAsync();
			await ControlRuntime.DisposeAsync();
		}
	}

	private static async Task<TargetDatabases> CreateTargetDatabasesAsync()
	{
		var controlDb = await PostgresFixture.CreateDatabaseAsync();
		await using (var migration = controlDb.Migration())
		{
			await PostgresControlSchemaInitializer.InitializeAsync(migration, PostgresFixture.Roles);
		}

		var dataDb = await PostgresFixture.CreateDatabaseAsync();
		await dataDb.InitializeAsync();

		return new TargetDatabases(controlDb, dataDb, controlDb.Runtime(), dataDb.Runtime());
	}

	private sealed class TemporaryShipyardFolder : IDisposable
	{
		private readonly string root;

		public TemporaryShipyardFolder()
		{
			root = Path.Combine(Path.GetTempPath(), $"alog-legacy-migration-{Guid.NewGuid():N}");
			Folder = ShipyardLogbookFolder.Resolve(
				name => name == ShipyardLogbookFolder.HomeVariable ? root : null,
				root).EnsureExists();
		}

		public ShipyardLogbookFolder Folder { get; }

		public void Dispose()
		{
			if (Directory.Exists(root))
			{
				Directory.Delete(root, recursive: true);
			}
		}
	}

	private static async Task<string> DatabaseNameAsync(TestDatabase database) =>
		await database.ScalarAsync<string>("SELECT current_database()");

	private static async Task<MigrationRecordCounts> PopulateLegacyDatabaseAsync(
		TestDatabase database,
		string projectName,
		string themeName,
		string themeSlug,
		string? sharedThemeId = null,
		string? sharedScriptId = null,
		string? sharedBackgroundId = null)
	{
		await database.InitializeAsync();
		await using var runtime = database.Runtime();

		await WorkspaceInitializer.CreateProjectAsync(runtime, LegacyTenantId, projectName);
		var initiative = await EntityStore.CreateAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new CreateEntityRequest { Kind = "initiative", Title = $"{projectName} Initiative", Body = "Body one" });
		var issue = await EntityStore.CreateAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new CreateEntityRequest { Kind = "issue", Title = $"{projectName} Issue", ParentId = initiative.Id });
		await EntityStore.UpdateAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new UpdateEntityRequest
			{
				EntityId = initiative.Id,
				Body = "Body two",
				ExpectedRevision = initiative.Revision,
				ExpectedContentHash = initiative.ContentHash,
			});
		await EntityStore.CreateIssueCommentAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new CreateIssueCommentRequest { IssueId = issue.Id, Body = "Legacy comment" });
		await EntityStore.UpsertContextAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new UpsertContextRequest(null, "Glossary", "Legacy terms.", null, null, null));
		await EntityStore.DefineContextTermAsync(
			runtime, LegacyTenantId, projectName, LegacyOwnerId,
			new DefineContextTermRequest(null, "Tenant", "A workspace.", ["Org"], null, null, null));

		var projectId = (await CanonicalChainStore.ExportAsync(runtime, LegacyTenantId))
			.Entities.Single(chain => chain.Head.Id == initiative.Id).Head.ProjectId!;

		await ProjectSettingsStore.UpsertAsync(
			runtime, LegacyTenantId, projectName,
			new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings { WorkspaceGid = "1001", WorkspaceName = projectName, BoardGid = "2001", BoardName = $"{projectName} Board" },
				},
			});

		var group = await ProjectGroupStore.CreateAsync(runtime, LegacyTenantId, new CreateProjectGroupRequest { Name = $"{projectName} Group" });
		await ProjectGroupStore.AssignProjectAsync(runtime, LegacyTenantId, group.Id, projectName);

		await ExternalTrackerLinkStore.CreateAsync(
			runtime, LegacyTenantId, projectName,
			new CreateExternalTrackerLinkRequest { InitiativeId = initiative.Id, Provider = "asana", ParentExternalId = $"ext-{projectName}" });

		// Personal instructions + Theme Studio rows (imported via MigrationBundleStore or direct theme store).
		var themeOwner = TenantContent.ThemeOwnerId(LegacyTenantId, LegacyOwnerId);
		var bgId = sharedBackgroundId is not null ? Guid.Parse(sharedBackgroundId) : Guid.NewGuid();
		var scriptId = sharedScriptId is not null ? Guid.Parse(sharedScriptId) : Guid.NewGuid();
		var themeId = sharedThemeId is not null ? Guid.Parse(sharedThemeId) : Guid.NewGuid();
		var now = DateTimeOffset.UtcNow;

		await using (var admin = database.Admin())
		await using (var conn = await admin.OpenConnectionAsync())
		await using (var tx = await conn.BeginTransactionAsync())
		{
			await using (var cmd = new NpgsqlCommand(
				"INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)",
				conn, tx))
			{
				var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
				cmd.Parameters.AddWithValue(bgId);
				cmd.Parameters.AddWithValue(themeOwner);
				cmd.Parameters.AddWithValue("bg.png");
				cmd.Parameters.AddWithValue($"{bgId:N}.png");
				cmd.Parameters.AddWithValue("image/png");
				cmd.Parameters.AddWithValue((long)bytes.Length);
				cmd.Parameters.AddWithValue(bytes);
				cmd.Parameters.AddWithValue(now);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand(
				"INSERT INTO theme_studio_canvas_scripts (id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)",
				conn, tx))
			{
				cmd.Parameters.AddWithValue(scriptId);
				cmd.Parameters.AddWithValue(themeOwner);
				cmd.Parameters.AddWithValue($"{themeName} Script");
				cmd.Parameters.AddWithValue($"{themeSlug}-script");
				cmd.Parameters.AddWithValue("Legacy script");
				cmd.Parameters.AddWithValue("export function draw() {}");
				cmd.Parameters.AddWithValue(false);
				cmd.Parameters.AddWithValue(now);
				cmd.Parameters.AddWithValue(now);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand("""
				INSERT INTO theme_studio_themes (
					id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
					background_mode, background_image_id, canvas_script_id, canvas_script_params_json,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, background_image_fit, background_image_crop_json)
				VALUES ($1, $2, $3, $4, 'dark', false, true, '{}'::jsonb, 'image', $5, $6, '{}'::jsonb, 1.0, 0, 1.0, 0, $7, $7, 'cover', NULL)
				""", conn, tx))
			{
				cmd.Parameters.AddWithValue(themeId);
				cmd.Parameters.AddWithValue(themeOwner);
				cmd.Parameters.AddWithValue(themeName);
				cmd.Parameters.AddWithValue(themeSlug);
				cmd.Parameters.AddWithValue(bgId);
				cmd.Parameters.AddWithValue(scriptId);
				cmd.Parameters.AddWithValue(now);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand(
				"SELECT set_config('app.tenant_id', $1, true), set_config('app.instruction_user_id', $2, true)",
				conn, tx))
			{
				cmd.Parameters.AddWithValue(LegacyTenantId);
				cmd.Parameters.AddWithValue(LegacyOwnerId);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version)
				VALUES ($1, $2, 'skill/custom', 'skill', 'Custom body\n', 2, 'abc123', '1.0.0')
				""", conn, tx))
			{
				cmd.Parameters.AddWithValue(LegacyTenantId);
				cmd.Parameters.AddWithValue(LegacyOwnerId);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed)
				VALUES ($1, $2, 'fragment/note', 1, 'Personal note\n', 'def456', false)
				""", conn, tx))
			{
				cmd.Parameters.AddWithValue(LegacyTenantId);
				cmd.Parameters.AddWithValue(LegacyOwnerId);
				await cmd.ExecuteNonQueryAsync();
			}

			await using (var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_history (tenant_id, user_id, item_key, revision, kind, body, content_hash, default_version, is_default)
				VALUES ($1, $2, 'skill/custom', 2, 'skill', 'Custom body\n', 'abc123', '1.0.0', false)
				""", conn, tx))
			{
				cmd.Parameters.AddWithValue(LegacyTenantId);
				cmd.Parameters.AddWithValue(LegacyOwnerId);
				await cmd.ExecuteNonQueryAsync();
			}

			await tx.CommitAsync();
		}

		return await MigrationBundleStore.CountAsync(runtime, LegacyTenantId, LegacyOwnerId);
	}

	[Test]
	public async Task Migrating_populated_legacy_default_and_extra_tenants_produces_equal_counts_preserves_legacy_and_retires_registry()
	{
		using var temp = new TemporaryShipyardFolder();

		// Legacy databases: default + two extra tenants ("work" and "sandbox"), sharing Theme Studio IDs as LocalTenantPersonalSettingsCopier did.
		var sharedBgId = Guid.NewGuid().ToString("D");
		var sharedScriptId = Guid.NewGuid().ToString("D");
		var sharedThemeId = Guid.NewGuid().ToString("D");

		var legacyDefault = await PostgresFixture.CreateDatabaseAsync();
		var legacyWork = await PostgresFixture.CreateDatabaseAsync();
		var legacySandbox = await PostgresFixture.CreateDatabaseAsync();

		var defaultDbName = await DatabaseNameAsync(legacyDefault);
		var workDbName = await DatabaseNameAsync(legacyWork);
		var sandboxDbName = await DatabaseNameAsync(legacySandbox);

		var defaultSourceCounts = await PopulateLegacyDatabaseAsync(legacyDefault, "DefaultProject", "Neon", "neon", sharedThemeId, sharedScriptId, sharedBgId);
		var workSourceCounts = await PopulateLegacyDatabaseAsync(legacyWork, "WorkProject", "Neon", "neon", sharedThemeId, sharedScriptId, sharedBgId);
		var sandboxSourceCounts = await PopulateLegacyDatabaseAsync(legacySandbox, "SandboxProject", "Neon", "neon", sharedThemeId, sharedScriptId, sharedBgId);

		// Write local-api.settings.json with postgresUrl + one legacy tenant, and a standalone tenants.json with a second legacy tenant.
		var settingsJson = new JsonObject
		{
			["postgresUrl"] = "postgres://agent_logbook:dev@127.0.0.1:54329/agent_logbook",
			["tenants"] = new JsonArray
			{
				new JsonObject { ["name"] = "work", ["database"] = workDbName },
			},
		};
		await File.WriteAllTextAsync(temp.Folder.SettingsFile, settingsJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		var standaloneTenantsFile = Path.Combine(temp.Folder.Path, LocalLegacyMigration.LegacyTenantsFileName);
		var standaloneJson = new JsonArray
		{
			new JsonObject { ["name"] = "sandbox", ["database"] = sandboxDbName },
		};
		await File.WriteAllTextAsync(standaloneTenantsFile, standaloneJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		// New two-database target: empty control DB + empty data DB.
		await using var target = await CreateTargetDatabasesAsync();

		var databases = new Dictionary<string, TestDatabase>(StringComparer.Ordinal)
		{
			[defaultDbName] = legacyDefault,
			[workDbName] = legacyWork,
			[sandboxDbName] = legacySandbox,
		};

		var result = await LocalLegacyMigration.MigrateAsync(new LocalLegacyMigrationRequest(
			temp.Folder,
			defaultDbName,
			DefaultUser,
			LegacyTenantId,
			LegacyOwnerId,
			target.ControlStore,
			target.DataRuntime,
			(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
			db => databases[db].Admin()));

		await Assert.That(result.Migrated).IsTrue();
		await Assert.That(result.RetiredLegacyRegistry).IsTrue();
		await Assert.That(result.Tenants.Count).IsEqualTo(3);

		// Verify control database state: 1 user, 1 personal tenant + 2 active shared tenants with default user as admin.
		var users = await target.ControlStore.ListUsersAsync();
		await Assert.That(users.Count).IsEqualTo(1);
		var user = users[0];
		await Assert.That(user.Subject).IsEqualTo(DefaultUserObjectId);

		var accessList = await target.ControlStore.ListTenantsForUserAsync(user.Id);
		await Assert.That(accessList.Count).IsEqualTo(3);

		var personalAccess = accessList.Single(a => a.Tenant.Kind == TenantKind.Personal);
		var workAccess = accessList.Single(a => a.Tenant.Slug == "work");
		var sandboxAccess = accessList.Single(a => a.Tenant.Slug == "sandbox");

		await Assert.That(personalAccess.Role).IsEqualTo(TenantRole.Admin);
		await Assert.That(workAccess.Tenant.Kind).IsEqualTo(TenantKind.Shared);
		await Assert.That(workAccess.Tenant.Status).IsEqualTo(TenantStatus.Active);
		await Assert.That(workAccess.Role).IsEqualTo(TenantRole.Admin);
		await Assert.That(sandboxAccess.Tenant.Kind).IsEqualTo(TenantKind.Shared);
		await Assert.That(sandboxAccess.Tenant.Status).IsEqualTo(TenantStatus.Active);
		await Assert.That(sandboxAccess.Role).IsEqualTo(TenantRole.Admin);

		// Verify equal counts across every record category in agent_logbook_data.
		var personalTargetCounts = await MigrationBundleStore.CountAsync(target.DataRuntime, personalAccess.Tenant.DataTenantId, DefaultUserObjectId);
		var workTargetCounts = await MigrationBundleStore.CountAsync(target.DataRuntime, workAccess.Tenant.DataTenantId, DefaultUserObjectId);
		var sandboxTargetCounts = await MigrationBundleStore.CountAsync(target.DataRuntime, sandboxAccess.Tenant.DataTenantId, DefaultUserObjectId);

		await Assert.That(MigrationRecordCounts.Differences(defaultSourceCounts, personalTargetCounts)).IsEmpty();
		await Assert.That(MigrationRecordCounts.Differences(workSourceCounts, workTargetCounts)).IsEmpty();
		await Assert.That(MigrationRecordCounts.Differences(sandboxSourceCounts, sandboxTargetCounts)).IsEmpty();

		// Verify legacy databases remain completely untouched as backup.
		await using var legacyDefaultRuntime = legacyDefault.Runtime();
		await using var legacyWorkRuntime = legacyWork.Runtime();
		await using var legacySandboxRuntime = legacySandbox.Runtime();
		await Assert.That(await MigrationBundleStore.CountAsync(legacyDefaultRuntime, LegacyTenantId, LegacyOwnerId)).IsEqualTo(defaultSourceCounts);
		await Assert.That(await MigrationBundleStore.CountAsync(legacyWorkRuntime, LegacyTenantId, LegacyOwnerId)).IsEqualTo(workSourceCounts);
		await Assert.That(await MigrationBundleStore.CountAsync(legacySandboxRuntime, LegacyTenantId, LegacyOwnerId)).IsEqualTo(sandboxSourceCounts);

		// Verify legacy "tenants" array was retired from local-api.settings.json while preserving postgresUrl,
		// and standalone tenants.json was retired.
		var updatedSettings = JsonNode.Parse(await File.ReadAllTextAsync(temp.Folder.SettingsFile))!.AsObject();
		await Assert.That(updatedSettings.ContainsKey("tenants")).IsFalse();
		await Assert.That(updatedSettings["postgresUrl"]?.GetValue<string>()).IsEqualTo("postgres://agent_logbook:dev@127.0.0.1:54329/agent_logbook");
		await Assert.That(File.Exists(standaloneTenantsFile)).IsFalse();
	}

	[Test]
	public async Task Count_mismatch_aborts_migration_with_clear_error_and_does_not_retire_legacy_registry()
	{
		using var temp = new TemporaryShipyardFolder();

		var legacyDefault = await PostgresFixture.CreateDatabaseAsync();
		var defaultDbName = await DatabaseNameAsync(legacyDefault);
		var defaultSourceCounts = await PopulateLegacyDatabaseAsync(legacyDefault, "MismatchProject", "Dusk", "dusk");

		var settingsJson = new JsonObject
		{
			["postgresUrl"] = "postgres://agent_logbook:dev@127.0.0.1:54329/agent_logbook",
			["tenants"] = new JsonArray
			{
				new JsonObject { ["name"] = "work", ["database"] = defaultDbName },
			},
		};
		await File.WriteAllTextAsync(temp.Folder.SettingsFile, settingsJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		var standaloneTenantsFile = Path.Combine(temp.Folder.Path, LocalLegacyMigration.LegacyTenantsFileName);
		await File.WriteAllTextAsync(standaloneTenantsFile, "[]");

		await using var target = await CreateTargetDatabasesAsync();

		var request = new LocalLegacyMigrationRequest(
			temp.Folder,
			defaultDbName,
			DefaultUser,
			LegacyTenantId,
			LegacyOwnerId,
			target.ControlStore,
			target.DataRuntime,
			(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
			_ => legacyDefault.Admin())
		{
			AfterImportBeforeVerifyAsync = async (legacyName, targetTenantId, ct) =>
			{
				if (legacyName != LocalLegacyMigration.DefaultLegacyTenantName)
				{
					return;
				}

				// Delete one imported issue comment in agent_logbook_data to force a real PostgreSQL count discrepancy.
				await using var admin = target.DataDb.Admin();
				await using var cmd = admin.CreateCommand(
					"DELETE FROM issue_comments WHERE tenant_id = $1 AND ctid IN (SELECT ctid FROM issue_comments WHERE tenant_id = $1 LIMIT 1)");
				cmd.Parameters.AddWithValue(targetTenantId);
				await cmd.ExecuteNonQueryAsync(ct);
			},
		};

		var error = await Assert.ThrowsAsync<LocalLegacyMigrationException>(() => LocalLegacyMigration.MigrateAsync(request));
		await Assert.That(error!.Message).Contains("count verification failed");
		await Assert.That(error.Message).Contains("issueComments");

		// Legacy tenant registry must NOT be retired on failure.
		var preservedSettings = JsonNode.Parse(await File.ReadAllTextAsync(temp.Folder.SettingsFile))!.AsObject();
		await Assert.That(preservedSettings.ContainsKey("tenants")).IsTrue();
		await Assert.That(File.Exists(standaloneTenantsFile)).IsTrue();

		// Legacy database remains completely untouched.
		await using var legacyRuntime = legacyDefault.Runtime();
		await Assert.That(await MigrationBundleStore.CountAsync(legacyRuntime, LegacyTenantId, LegacyOwnerId)).IsEqualTo(defaultSourceCounts);

		// A subsequent restart after an aborted migration must NOT silently skip with Migrated = false.
		var restartError = await Assert.ThrowsAsync<LocalLegacyMigrationException>(() => LocalLegacyMigration.MigrateAsync(request));
		await Assert.That(restartError!.Message).Contains("did not complete cleanly");
	}

	[Test]
	public async Task Subsequent_restarts_after_migration_are_idempotent_and_do_not_reimport()
	{
		using var temp = new TemporaryShipyardFolder();

		var legacyDefault = await PostgresFixture.CreateDatabaseAsync();
		var defaultDbName = await DatabaseNameAsync(legacyDefault);
		var sourceCounts = await PopulateLegacyDatabaseAsync(legacyDefault, "IdempotentProject", "Dawn", "dawn");

		await using var target = await CreateTargetDatabasesAsync();

		var request = new LocalLegacyMigrationRequest(
			temp.Folder,
			defaultDbName,
			DefaultUser,
			LegacyTenantId,
			LegacyOwnerId,
			target.ControlStore,
			target.DataRuntime,
			(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
			_ => legacyDefault.Admin());

		var first = await LocalLegacyMigration.MigrateAsync(request);
		await Assert.That(first.Migrated).IsTrue();
		await Assert.That(first.Tenants.Count).IsEqualTo(1);

		// Second startup run: control DB is already initialized, so migration is a no-op and does not re-import or fail.
		var second = await LocalLegacyMigration.MigrateAsync(request);
		await Assert.That(second.Migrated).IsFalse();
		await Assert.That(second.Tenants).IsEmpty();
		await Assert.That(second.RetiredLegacyRegistry).IsFalse();

		var personalTenant = first.Tenants[0].TargetTenant;
		var targetCounts = await MigrationBundleStore.CountAsync(target.DataRuntime, personalTenant.DataTenantId, DefaultUserObjectId);
		await Assert.That(targetCounts).IsEqualTo(sourceCounts);
	}

	[Test]
	public async Task Fresh_install_with_no_legacy_database_or_empty_database_skips_migration_cleanly()
	{
		using var temp = new TemporaryShipyardFolder();

		// Empty database (as Docker Compose creates POSTGRES_DB=agent_logbook on first boot) with no Logbook schema.
		var emptyLegacyDb = await PostgresFixture.CreateDatabaseAsync();
		var emptyDbName = await DatabaseNameAsync(emptyLegacyDb);

		await using var target = await CreateTargetDatabasesAsync();

		// Case 1: Legacy database does not exist at all.
		var missingResult = await LocalLegacyMigration.MigrateAsync(new LocalLegacyMigrationRequest(
			temp.Folder,
			"nonexistent_agent_logbook",
			DefaultUser,
			LegacyTenantId,
			LegacyOwnerId,
			target.ControlStore,
			target.DataRuntime,
			(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
			_ => throw new InvalidOperationException("Should not open a nonexistent database.")));
		await Assert.That(missingResult.Migrated).IsFalse();
		await Assert.That(await target.ControlStore.ListUsersAsync()).IsEmpty();

		// Case 2: Legacy database exists on PostgreSQL but has no Agent Logbook schema.
		var emptyResult = await LocalLegacyMigration.MigrateAsync(new LocalLegacyMigrationRequest(
			temp.Folder,
			emptyDbName,
			DefaultUser,
			LegacyTenantId,
			LegacyOwnerId,
			target.ControlStore,
			target.DataRuntime,
			(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
			_ => emptyLegacyDb.Admin()));
		await Assert.That(emptyResult.Migrated).IsFalse();
		await Assert.That(await target.ControlStore.ListUsersAsync()).IsEmpty();
	}

	[Test]
	public async Task Missing_extra_legacy_database_fails_before_writing_to_control_or_data_databases()
	{
		using var temp = new TemporaryShipyardFolder();

		var legacyDefault = await PostgresFixture.CreateDatabaseAsync();
		var defaultDbName = await DatabaseNameAsync(legacyDefault);
		await PopulateLegacyDatabaseAsync(legacyDefault, "SafeProject", "Slate", "slate");

		var settingsJson = new JsonObject
		{
			["tenants"] = new JsonArray
			{
				new JsonObject { ["name"] = "missing-team", ["database"] = "agent_logbook_missing_team" },
			},
		};
		await File.WriteAllTextAsync(temp.Folder.SettingsFile, settingsJson.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

		await using var target = await CreateTargetDatabasesAsync();

		var error = await Assert.ThrowsAsync<LocalLegacyMigrationException>(() => LocalLegacyMigration.MigrateAsync(
			new LocalLegacyMigrationRequest(
				temp.Folder,
				defaultDbName,
				DefaultUser,
				LegacyTenantId,
				LegacyOwnerId,
				target.ControlStore,
				target.DataRuntime,
				(db, ct) => LocalLegacyMigration.DatabaseExistsAsync(target.DataRuntime, db, ct),
				_ => legacyDefault.Admin())));

		await Assert.That(error!.Message).Contains("missing-team");
		await Assert.That(error.Message).Contains("agent_logbook_missing_team");
		await Assert.That(await target.ControlStore.ListUsersAsync()).IsEmpty();
		await Assert.That(await target.ControlStore.ListTenantsAsync()).IsEmpty();

		var preservedSettings = JsonNode.Parse(await File.ReadAllTextAsync(temp.Folder.SettingsFile))!.AsObject();
		await Assert.That(preservedSettings.ContainsKey("tenants")).IsTrue();
	}
}
