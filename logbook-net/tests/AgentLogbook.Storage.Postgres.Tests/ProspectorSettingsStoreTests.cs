using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Storage.Postgres.ProjectSettings;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class ProspectorSettingsStoreTests
{
	private const string Tenant = "tenant-prospector";

	private static JsonObject Full() => (JsonObject)JsonNode.Parse(
		"""{"trunkBranches":["main","trunk"],"tagPrefix":"release-","enableCommitBumps":false,"commitBumpPatterns":{"major":"BREAKING CHANGE|!:","minor":"^feat:","patch":"^fix:"},"maxCommitScan":1000}""")!;

	[Test]
	public async Task The_settings_are_stored_for_the_selected_project_only_and_a_project_without_settings_has_none()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "first-project");
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "second-project");

		var empty = await ProspectorSettingsStore.GetAsync(runtime, Tenant, "first-project");
		var stored = await ProspectorSettingsStore.SetAsync(runtime, Tenant, "first-project", Full());
		var read = await ProspectorSettingsStore.GetAsync(runtime, Tenant, "first-project");
		var other = await ProspectorSettingsStore.GetAsync(runtime, Tenant, "second-project");

		await Assert.That(empty.ToJsonString()).IsEqualTo("{}");
		await Assert.That(stored.ToJsonString()).IsEqualTo(Full().ToJsonString());
		await Assert.That(read.ToJsonString()).IsEqualTo(Full().ToJsonString());
		await Assert.That(other.ToJsonString()).IsEqualTo("{}");
	}

	[Test]
	public async Task A_new_set_replaces_all_settings_and_drops_unknown_keys_and_a_null_pattern_value_becomes_empty()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "replace-project");

		await ProspectorSettingsStore.SetAsync(runtime, Tenant, "replace-project", Full());
		var replaced = await ProspectorSettingsStore.SetAsync(runtime, Tenant, "replace-project", JsonNode.Parse("""{"maxCommitScan":50,"other":1,"commitBumpPatterns":null}"""));
		var read = await ProspectorSettingsStore.GetAsync(runtime, Tenant, "replace-project");

		await Assert.That(replaced.ToJsonString()).IsEqualTo("""{"commitBumpPatterns":{},"maxCommitScan":50}""");
		await Assert.That(read.ToJsonString()).IsEqualTo(replaced.ToJsonString());
	}

	[Test]
	public async Task A_value_that_is_not_an_object_and_a_trunk_list_that_is_not_an_array_are_refused_and_nothing_is_stored()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "refuse-project");

		var notObject = await Assert.ThrowsAsync<EntityException>(() => ProspectorSettingsStore.SetAsync(runtime, Tenant, "refuse-project", JsonValue.Create("text")));
		var missing = await Assert.ThrowsAsync<EntityException>(() => ProspectorSettingsStore.SetAsync(runtime, Tenant, "refuse-project", null));
		var notArray = await Assert.ThrowsAsync<EntityException>(() => ProspectorSettingsStore.SetAsync(runtime, Tenant, "refuse-project", JsonNode.Parse("""{"trunkBranches":"main"}""")));
		var read = await ProspectorSettingsStore.GetAsync(runtime, Tenant, "refuse-project");

		await Assert.That(notObject!.Message).IsEqualTo("Invalid parameters for setProspectorSettings.");
		await Assert.That(missing!.Message).IsEqualTo("Invalid parameters for setProspectorSettings.");
		await Assert.That(notArray!.Message).IsEqualTo("Invalid parameters for setProspectorSettings.");
		await Assert.That(read.ToJsonString()).IsEqualTo("{}");
	}

	[Test]
	public async Task Stored_text_that_is_not_valid_settings_fails_the_read_with_the_stored_message()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "damaged-project");
		await ProspectorSettingsStore.SetAsync(runtime, Tenant, "damaged-project", Full());
		await using (var admin = database.Admin())
		{
			await admin.CreateCommand("UPDATE project_settings SET prospector_settings = 'not json'").ExecuteNonQueryAsync();
		}

		var failure = await Assert.ThrowsAsync<EntityException>(() => ProspectorSettingsStore.GetAsync(runtime, Tenant, "damaged-project"));

		await Assert.That(failure!.Message).IsEqualTo("Stored Prospector settings are invalid.");
	}
}
