using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The migration-bundle methods through real HTTP requests on fake stores. The tests check the sections of the wire form, the owner of the personal instructions that the host
/// passes, and the answers for a bundle that is not valid. How a database moves a bundle is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class MigrationRpcTests
{
	private const string Counts = """{"entities":3,"relations":1,"contexts":0,"contextTerms":0,"issueComments":0,"planEntries":0,"completionObservations":0,"revisionEntries":3,"issueBreakdownDrafts":0,"projectSettings":0,"instructionOverrides":1,"instructionPersonalFragments":1,"instructionHistory":1}""";

	private const string AlreadyHoldsRecords = "The migration target already contains records. Migrate only into an empty tenant.";

	private static MigrationBundle Bundle() => Wire.Read<MigrationBundle>("""
		{"chains":{"entities":[],"contexts":[],"contextTerms":[],"issueComments":[],"planEntries":[],"users":[]},
		"relations":[],"issueBreakdownDrafts":[],"projectSettings":[],
		"instructions":{"overrides":[],"personalFragments":[],"history":[]}}
		""");

	private static FakeStores Store()
	{
		var stores = new FakeStores();
		var imported = false;
		stores.Migration
			.Returns("ExportAsync", Bundle())
			.Returns("ExportTenantMigrationAsync", Bundle() with { TenantData = new MigrationTenantData([], [], [], [], [], [], []) })
			.Returns("CountAsync", Wire.Read<MigrationRecordCounts>(Counts))
			.Returns("CheckTargetAsync", new MigrationTargetCheck(false))
			.On("ImportAsync", _ =>
			{
				// The store refuses a second import: its target is no longer empty.
				if (imported)
				{
					throw new SynchronizeException(AlreadyHoldsRecords);
				}

				imported = true;
				return Wire.Read<MigrationRecordCounts>(Counts);
			});
		return stores;
	}

	[Test]
	public async Task The_export_has_the_wire_sections_and_the_import_returns_the_counts_of_the_store_and_passes_the_owner()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "migration-wire");

		var exported = await TestApi.ResultAsync(host, MigrationRpc.ExportMigrationBundleMethod);
		var tenantExported = await TestApi.ResultAsync(host, MigrationRpc.ExportTenantMigrationBundleMethod);
		var counts = await TestApi.ResultAsync(host, MigrationRpc.CountMigrationRecordsMethod);
		var target = await TestApi.ResultAsync(host, MigrationRpc.CheckMigrationTargetMethod);
		var imported = await TestApi.ResultAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { bundle = exported });
		var again = await TestApi.CallAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { bundle = exported });

		await Assert.That(exported.EnumerateObject().Select(property => property.Name).Order().ToArray())
			.IsEquivalentTo(["chains", "instructions", "issueBreakdownDrafts", "projectSettings", "relations"]);
		await Assert.That(exported.GetProperty("instructions").EnumerateObject().Select(property => property.Name).Order().ToArray())
			.IsEquivalentTo(["history", "overrides", "personalFragments"]);
		await Assert.That(imported.GetRawText()).IsEqualTo(counts.GetRawText());
		await Assert.That(again.GetProperty("error").GetProperty("message").GetString()).IsEqualTo(AlreadyHoldsRecords);
		await Assert.That(tenantExported.GetProperty("tenantData").GetProperty("projectGroups").GetArrayLength()).IsEqualTo(0);
		await Assert.That(stores.Migration.Single("ExportAsync").Arguments[1]).IsEqualTo("migration-wire");
		await Assert.That(stores.Migration.Single("ExportTenantMigrationAsync").Arguments[1]).IsEqualTo("migration-wire");
		await Assert.That(stores.Migration.Single("CountAsync").Arguments[1]).IsEqualTo("migration-wire");
		await Assert.That(target.GetRawText()).IsEqualTo("""{"empty":false}""");
		await Assert.That(stores.Migration.Single("CheckTargetAsync").Arguments[0]).IsEqualTo("local-migration-wire");
		await Assert.That(stores.Migration.Single("CheckTargetAsync").Arguments[1]).IsEqualTo("migration-wire");
		await Assert.That(stores.Migration.CallsTo("ImportAsync")[0].Arguments[0]).IsEqualTo("local-migration-wire");
		await Assert.That(stores.Migration.CallsTo("ImportAsync")[0].Arguments[2]).IsEqualTo("migration-wire");
	}

	[Test]
	public async Task The_personal_instructions_of_a_bundle_reach_the_store_with_the_login_as_their_owner()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "migration-wire");
		var body = "Use short sentences.\n";
		var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body)));
		var bundle = new
		{
			chains = new { entities = Array.Empty<object>(), contexts = Array.Empty<object>(), contextTerms = Array.Empty<object>(), issueComments = Array.Empty<object>(), planEntries = Array.Empty<object>(), users = Array.Empty<object>() },
			relations = Array.Empty<object>(),
			issueBreakdownDrafts = Array.Empty<object>(),
			projectSettings = Array.Empty<object>(),
			instructions = new
			{
				overrides = new[] { new { itemKey = "skill/example", kind = "skill", body, revision = 2, contentHash = hash, defaultVersion = "1.0.0" } },
				personalFragments = new[] { new { itemKey = "fragment/note", body, revision = 1, contentHash = hash, removed = false } },
				history = new[] { new { itemKey = "skill/example", kind = "skill", body, revision = 2, contentHash = hash, defaultVersion = "1.0.0", isDefault = false } },
			},
		};

		var imported = await TestApi.ResultAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { bundle });

		var call = stores.Migration.Single("ImportAsync").Arguments;
		var received = (MigrationBundle)call[1]!;
		await Assert.That(call[2]).IsEqualTo("migration-wire");
		await Assert.That(received.Instructions.Overrides.Single().Body).IsEqualTo(body);
		await Assert.That(received.Instructions.PersonalFragments.Single().ItemKey).IsEqualTo("fragment/note");
		await Assert.That(received.Instructions.History.Count).IsEqualTo(1);
		await Assert.That(imported.GetProperty("instructionOverrides").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("instructionPersonalFragments").GetInt32()).IsEqualTo(1);
		await Assert.That(imported.GetProperty("instructionHistory").GetInt32()).IsEqualTo(1);
	}

	[Test]
	public async Task A_missing_bundle_or_section_is_an_invalid_migration_bundle()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "migration-wire");
		var exported = await TestApi.ResultAsync(host, MigrationRpc.ExportMigrationBundleMethod);
		var withoutRelations = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(exported.GetRawText())!;
		withoutRelations.Remove("relations");

		var missing = await TestApi.CallAsync(host, MigrationRpc.ImportMigrationBundleMethod, new { });
		var section = await TestApi.CallAsync(host, MigrationRpc.RestoreProjectBundleMethod, new { bundle = withoutRelations });

		await Assert.That(missing.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid migration bundle: chains must be an object.");
		await Assert.That(section.GetProperty("error").GetProperty("message").GetString()).IsEqualTo("Invalid migration bundle: relations must be an array.");
		await Assert.That(stores.Migration.CallsTo("ImportAsync")).IsEmpty();
		await Assert.That(stores.Migration.CallsTo("RestoreProjectAsync")).IsEmpty();
	}
}
