using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.ProjectSettings;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Generic Project settings storage on real PostgreSQL with the runtime role:
/// read when absent, upsert with revision increment and updated_at, provider clear preserving other sections,
/// and tenant/project isolation.
/// </summary>
public class ProjectSettingsStoreTests
{
	private const string TenantA = "proj-settings-tenant-a";
	private const string TenantB = "proj-settings-tenant-b";
	private const string ProjectA = "ProjectSettingsAlpha";
	private const string ProjectB = "ProjectSettingsBeta";

	private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
	{
		private DateTimeOffset current = start;

		public override DateTimeOffset GetUtcNow() => current;

		public void Advance(TimeSpan delta) => current = current.Add(delta);
	}

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	[Test]
	public async Task Get_returns_empty_default_settings_without_error_when_project_is_unconfigured()
	{
		await using var runtime = await StartAsync();
		var workspace = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, ProjectA);
		var store = new PostgresProjectSettingsStore(runtime);

		var result = await store.GetAsync(TenantA, ProjectA);

		await Assert.That(result.ProjectId).IsEqualTo(workspace.Project.Id);
		await Assert.That(result.Settings.ExternalTrackers.Asana).IsNull();
		await Assert.That(result.Revision).IsEqualTo(0);
		await Assert.That(result.UpdatedAt).IsNull();
	}

	[Test]
	public async Task Upsert_persists_typed_jsonb_settings_increments_revision_and_updates_timestamp_without_clobbering_prospector_settings()
	{
		await using var runtime = await StartAsync();
		var workspace = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, ProjectA);
		await ProspectorSettingsStore.SetAsync(runtime, TenantA, ProjectA, JsonNode.Parse("""{"tagPrefix":"v"}"""));

		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresProjectSettingsStore(runtime, clock);

		var first = await store.UpsertAsync(TenantA, ProjectA, new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings
				{
					WorkspaceGid = "111",
					WorkspaceName = "Engineering",
					BoardGid = "222",
					BoardName = "Roadmap",
					DefaultColumnGid = "333",
					DefaultColumnName = "Backlog",
				},
			},
		});

		await Assert.That(first.ProjectId).IsEqualTo(workspace.Project.Id);
		await Assert.That(first.Revision).IsEqualTo(1);
		await Assert.That(first.UpdatedAt).IsEqualTo("2026-12-19T10:00:00.000Z");
		await Assert.That(first.Settings.ExternalTrackers.Asana!.BoardGid).IsEqualTo("222");
		await Assert.That(first.Settings.ExternalTrackers.Asana.DefaultColumnName).IsEqualTo("Backlog");

		clock.Advance(TimeSpan.FromMinutes(5));
		var second = await store.UpsertAsync(TenantA, ProjectA, new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings
				{
					WorkspaceGid = "111",
					WorkspaceName = "Engineering",
					BoardGid = "444",
					BoardName = "Delivery",
					DefaultColumnGid = null,
					DefaultColumnName = null,
				},
			},
		});

		await Assert.That(second.Revision).IsEqualTo(2);
		await Assert.That(second.UpdatedAt).IsEqualTo("2026-12-19T10:05:00.000Z");
		await Assert.That(second.Settings.ExternalTrackers.Asana!.BoardGid).IsEqualTo("444");
		await Assert.That(second.Settings.ExternalTrackers.Asana.DefaultColumnGid).IsNull();

		var readBack = await store.GetAsync(TenantA, ProjectA);
		await Assert.That(readBack).IsEqualTo(second);

		var prospector = await ProspectorSettingsStore.GetAsync(runtime, TenantA, ProjectA);
		await Assert.That(prospector.ToJsonString()).IsEqualTo("""{"tagPrefix":"v"}""");
	}

	[Test]
	public async Task ClearProvider_removes_externalTrackers_asana_without_removing_other_setting_sections_and_is_idempotent()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		var workspace = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, ProjectA);

		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 11, 0, 0, TimeSpan.Zero));
		var store = new PostgresProjectSettingsStore(runtime, clock);

		// Clearing before any row exists is a safe no-op.
		var emptyClear = await store.ClearProviderAsync(TenantA, ProjectA, "asana");
		await Assert.That(emptyClear.Revision).IsEqualTo(0);
		await Assert.That(emptyClear.UpdatedAt).IsNull();
		await Assert.That(emptyClear.Settings.ExternalTrackers.Asana).IsNull();

		await store.UpsertAsync(TenantA, ProjectA, new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings
				{
					WorkspaceGid = "111",
					WorkspaceName = "Engineering",
					BoardGid = "222",
					BoardName = "Roadmap",
				},
			},
		});

		// Inject another top-level section and another provider under externalTrackers in the JSONB document.
		await using (var admin = database.Admin())
		await using (var connection = await admin.OpenConnectionAsync())
		{
			await connection.ExecuteAsync(
				"""
				UPDATE project_settings
				SET settings = jsonb_set(
					jsonb_set(settings, '{otherSection}', '{"enabled":true}'::jsonb),
					'{externalTrackers,linear}', '{"teamKey":"ENG"}'::jsonb)
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid
				""",
				new { tenantId = TenantA, projectId = workspace.Project.Id });
		}

		clock.Advance(TimeSpan.FromMinutes(2));
		var cleared = await store.ClearProviderAsync(TenantA, ProjectA, "ASANA");

		await Assert.That(cleared.Revision).IsEqualTo(2);
		await Assert.That(cleared.UpdatedAt).IsEqualTo("2026-12-19T11:02:00.000Z");
		await Assert.That(cleared.Settings.ExternalTrackers.Asana).IsNull();

		// Verify raw JSONB still preserves otherSection and externalTrackers.linear while removing externalTrackers.asana.
		string rawJson;
		await using (var admin = database.Admin())
		await using (var connection = await admin.OpenConnectionAsync())
		{
			rawJson = await connection.QuerySingleAsync<string>(
				"SELECT settings::text FROM project_settings WHERE tenant_id = @tenantId AND project_id = @projectId::uuid",
				new { tenantId = TenantA, projectId = workspace.Project.Id });
		}

		using var doc = JsonDocument.Parse(rawJson);
		await Assert.That(doc.RootElement.GetProperty("otherSection").GetProperty("enabled").GetBoolean()).IsTrue();
		var trackers = doc.RootElement.GetProperty("externalTrackers");
		await Assert.That(trackers.TryGetProperty("asana", out _)).IsFalse();
		await Assert.That(trackers.GetProperty("linear").GetProperty("teamKey").GetString()).IsEqualTo("ENG");

		// Clearing a second time does not increment revision.
		clock.Advance(TimeSpan.FromMinutes(1));
		var secondClear = await store.ClearProviderAsync(TenantA, ProjectA, "asana");
		await Assert.That(secondClear.Revision).IsEqualTo(2);
		await Assert.That(secondClear.UpdatedAt).IsEqualTo("2026-12-19T11:02:00.000Z");
	}

	[Test]
	public async Task Settings_are_isolated_across_projects_tenants_and_routing_databases()
	{
		var defaultDb = await PostgresFixture.CreateDatabaseAsync();
		var workDb = await PostgresFixture.CreateDatabaseAsync();
		await defaultDb.InitializeAsync();
		await workDb.InitializeAsync();
		await using var defaultRuntime = defaultDb.Runtime();
		await using var workRuntime = workDb.Runtime();

		await WorkspaceInitializer.CreateProjectAsync(defaultRuntime, TenantA, ProjectA);
		await WorkspaceInitializer.CreateProjectAsync(defaultRuntime, TenantA, ProjectB);
		await WorkspaceInitializer.CreateProjectAsync(defaultRuntime, TenantB, ProjectA);
		await WorkspaceInitializer.CreateProjectAsync(workRuntime, TenantA, ProjectA);

		var stores = new RoutingLogbookStores(new Dictionary<string, ILogbookStores>(StringComparer.Ordinal)
		{
			[RpcWire.DefaultTenantName] = new PostgresLogbookStores(defaultRuntime),
			["work"] = new PostgresLogbookStores(workRuntime),
		});

		await stores.ProjectSettings.UpsertAsync(TenantA, ProjectA, new ProjectSettingsDocument
		{
			ExternalTrackers = new ProjectExternalTrackersSettings
			{
				Asana = new AsanaProjectSettings { BoardGid = "board-a" },
			},
		});

		// Different project in same tenant does not see ProjectA settings.
		var projectB = await stores.ProjectSettings.GetAsync(TenantA, ProjectB);
		await Assert.That(projectB.Settings.ExternalTrackers.Asana).IsNull();
		await Assert.That(projectB.Revision).IsEqualTo(0);

		// Different tenant with same project identity does not see TenantA settings.
		var tenantB = await stores.ProjectSettings.GetAsync(TenantB, ProjectA);
		await Assert.That(tenantB.Settings.ExternalTrackers.Asana).IsNull();
		await Assert.That(tenantB.Revision).IsEqualTo(0);

		// Routed work tenant database is isolated from default database.
		using (TenantRouteContext.Enter("work"))
		{
			var workBefore = await stores.ProjectSettings.GetAsync(TenantA, ProjectA);
			await Assert.That(workBefore.Settings.ExternalTrackers.Asana).IsNull();

			await stores.ProjectSettings.UpsertAsync(TenantA, ProjectA, new ProjectSettingsDocument
			{
				ExternalTrackers = new ProjectExternalTrackersSettings
				{
					Asana = new AsanaProjectSettings { BoardGid = "board-work" },
				},
			});
		}

		var defaultAfter = await stores.ProjectSettings.GetAsync(TenantA, ProjectA);
		await Assert.That(defaultAfter.Settings.ExternalTrackers.Asana!.BoardGid).IsEqualTo("board-a");
	}
}
