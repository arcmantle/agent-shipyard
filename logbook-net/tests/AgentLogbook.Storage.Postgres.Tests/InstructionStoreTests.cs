using AgentLogbook.Core.Rpc;
using AgentLogbook.Instructions;
using AgentLogbook.Storage.Postgres.Instructions;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class InstructionStoreTests
{
	private const string Tenant = "tenant-instructions";
	private const string Owner = "owner-one";

	private static InstructionBundle Bundle(string version, string text = "Text.\n") =>
		new(version, [new InstructionItem("fragment/a", InstructionKind.Fragment, text), new InstructionItem("skill/s", InstructionKind.Skill, "S <!-- include:fragment/a -->")]);

	private static async Task<(TestDatabase Database, NpgsqlDataSource Migration, NpgsqlDataSource Runtime)> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return (database, database.Migration(), database.Runtime());
	}

	[Test]
	public async Task An_import_installs_a_release_once_and_a_release_never_changes()
	{
		var (database, migration, runtime) = await StartAsync();
		await using var migrationScope = migration;
		await using var runtimeScope = runtime;

		await InstructionDefaultsStore.ImportAsync(migration, Bundle("1.0.0"), PostgresFixture.Roles.Owner);
		await InstructionDefaultsStore.ImportAsync(migration, Bundle("1.0.0"), PostgresFixture.Roles.Owner);
		var changed = await Assert.That(async () => await InstructionDefaultsStore.ImportAsync(migration, Bundle("1.0.0", "Other.\n"), PostgresFixture.Roles.Owner)).Throws<InvalidOperationException>();
		var invalid = await Assert.That(async () => await InstructionDefaultsStore.ImportAsync(migration, new InstructionBundle("2.0.0", []), PostgresFixture.Roles.Owner)).Throws<InstructionException>();

		await Assert.That(changed!.Message).IsEqualTo("Instruction bundle is immutable: 1.0.0");
		await Assert.That(invalid!.Message).IsEqualTo("Invalid instruction bundle.");
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_bundles")).IsEqualTo(1L);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM instruction_defaults")).IsEqualTo(2L);
		await Assert.That(await database.ScalarAsync<string>("SELECT content_hash FROM instruction_bundles")).IsEqualTo(InstructionBuilder.ItemsHash(Bundle("1.0.0").Items));
	}

	[Test]
	public async Task The_runtime_role_reads_the_defaults_and_only_the_rows_of_its_owner()
	{
		var (database, migration, runtime) = await StartAsync();
		await using var migrationScope = migration;
		await using var runtimeScope = runtime;
		await InstructionDefaultsStore.ImportAsync(migration, Bundle("1.0.0"), PostgresFixture.Roles.Owner);
		await using (var admin = database.Admin())
		{
			foreach (var owner in new[] { Owner, "owner-two" })
			{
				await using var insert = admin.CreateCommand(
					"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES ($1, $2, 'fragment/a', 'fragment', $3, 2, 'h', '1.0.0')");
				insert.Parameters.AddWithValue(Tenant);
				insert.Parameters.AddWithValue(owner);
				insert.Parameters.AddWithValue($"Text of {owner}.\n");
				await insert.ExecuteNonQueryAsync();
			}
		}

		var first = await InstructionStore.RetrieveAsync(runtime, Tenant, Owner, "1.0.0", "skill/s");
		var second = await InstructionStore.RetrieveAsync(runtime, Tenant, "owner-two", "1.0.0", "skill/s");
		var stranger = await InstructionStore.RetrieveAsync(runtime, Tenant, "owner-three", "1.0.0", "skill/s");
		var otherTenant = await InstructionStore.RetrieveAsync(runtime, "other-tenant", Owner, "1.0.0", "skill/s");

		await Assert.That(first.Body).IsEqualTo("S Text of owner-one.\n");
		await Assert.That(first.Fragments.Single().Source.Type).IsEqualTo("override");
		await Assert.That(second.Body).IsEqualTo("S Text of owner-two.\n");
		await Assert.That(stranger.Body).IsEqualTo("S Text.\n");
		await Assert.That(stranger.Fragments.Single().Source.Type).IsEqualTo("default");
		await Assert.That(otherTenant.Body).IsEqualTo("S Text.\n");
	}

	[Test]
	public async Task A_personal_fragment_that_has_the_key_of_a_release_default_is_refused()
	{
		var (database, migration, runtime) = await StartAsync();
		await using var migrationScope = migration;
		await using var runtimeScope = runtime;
		await InstructionDefaultsStore.ImportAsync(migration, Bundle("1.0.0"), PostgresFixture.Roles.Owner);
		await using (var admin = database.Admin())
		{
			await using var insert = admin.CreateCommand(
				"INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES ($1, $2, 'fragment/a', 1, 'Mine', 'h', FALSE)");
			insert.Parameters.AddWithValue(Tenant);
			insert.Parameters.AddWithValue(Owner);
			await insert.ExecuteNonQueryAsync();
		}

		var failure = await Assert.That(async () => await InstructionStore.ListAsync(runtime, Tenant, Owner, "1.0.0")).Throws<InstructionRpcException>();
		var noOwner = await Assert.That(async () => await InstructionStore.ListAsync(runtime, Tenant, "", "1.0.0")).Throws<InstructionRpcException>();

		await Assert.That(failure!.Message).IsEqualTo("Personal fragment conflicts with release default: fragment/a");
		await Assert.That(noOwner!.Message).IsEqualTo("Instruction retrieval requires an authenticated owner.");
	}

	[Test]
	[Arguments("1.2.3", "1.2.4", true)]
	[Arguments("1.2.3", "1.2.3", false)]
	[Arguments("2.0.0", "1.99.99", false)]
	[Arguments("1.0.0-beta.2", "1.0.0-beta.11", true)]
	[Arguments("1.0.0-alpha", "1.0.0", true)]
	[Arguments("1.0.0-1", "1.0.0-alpha", true)]
	[Arguments("1.0.0-alpha", "1.0.0-alpha.1", true)]
	[Arguments("v1.0.0", "1.0.1+build", true)]
	public async Task Release_versions_compare_as_the_semver_package_does(string older, string newer, bool expected)
	{
		var left = SemanticVersion.TryParse(older)!;
		var right = SemanticVersion.TryParse(newer)!;

		await Assert.That(right > left).IsEqualTo(expected);
	}

	[Test]
	[Arguments("1.2")]
	[Arguments("01.2.3")]
	[Arguments("1.2.3-01")]
	[Arguments("latest")]
	[Arguments("=1.0.0")]
	[Arguments("vv1.0.0")]
	[Arguments("")]
	public async Task A_text_that_is_not_a_version_does_not_parse(string text) =>
		await Assert.That(SemanticVersion.TryParse(text)).IsNull();
}
