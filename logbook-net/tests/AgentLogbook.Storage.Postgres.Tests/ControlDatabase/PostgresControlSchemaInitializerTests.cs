using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlSchemaInitializerTests
{
	private const string Ledger = "SELECT id FROM control_schema_migrations ORDER BY applied_at, id";

	[Test]
	public async Task Hosts_that_start_together_create_the_control_schema_once_and_a_repeated_start_changes_nothing()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();

		var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => InitializeAsync(database, PostgresControlSchemaInitializer.Chain)));
		var repeat = await InitializeAsync(database, PostgresControlSchemaInitializer.Chain);

		await Assert.That(results.Count(result => result == PostgresSchemaInitialization.Created)).IsEqualTo(1);
		await Assert.That(repeat).IsEqualTo(PostgresSchemaInitialization.AlreadyCurrent);
		await Assert.That(await database.ColumnAsync(Ledger)).IsEquivalentTo(PostgresControlSchemaInitializer.Chain.Ids);
	}

	[Test]
	public async Task A_later_migration_upgrades_an_existing_control_database()
	{
		const string addColumn = "ALTER TABLE control_users ADD COLUMN note text";
		var scratch = await PostgresFixture.CreateDatabaseAsync();
		await InitializeAsync(scratch, PostgresControlSchemaInitializer.Chain);
		await scratch.ExecuteAsync(addColumn);
		var chain = new PostgresMigrationChain(
		[
			.. PostgresControlSchemaInitializer.Chain.Migrations,
			new PostgresMigration("test-1-note", addColumn, await scratch.SignatureAsync()),
		]);
		var database = await PostgresFixture.CreateDatabaseAsync();
		await InitializeAsync(database, PostgresControlSchemaInitializer.Chain);

		var result = await InitializeAsync(database, chain);

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.ColumnAsync(Ledger)).IsEquivalentTo(chain.Ids);
	}

	[Test]
	public async Task Upgrading_from_baseline_shortens_legacy_personal_tenant_slugs_and_avoids_collisions()
	{
		var baselineOnly = new PostgresMigrationChain([PostgresControlSchemaInitializer.Chain.Migrations[0]]);
		var database = await PostgresFixture.CreateDatabaseAsync();
		await InitializeAsync(database, baselineOnly);

		var firstUserId = Guid.CreateVersion7();
		var firstTenantId = Guid.CreateVersion7();
		var secondUserId = Guid.CreateVersion7();
		var secondTenantId = Guid.CreateVersion7();
		var expectedFirst = TenantSlug.PersonalSlug(firstTenantId);
		var expectedSecond = TenantSlug.PersonalSlug(secondTenantId);

		await database.ExecuteAsync(
			$"""
			INSERT INTO control_users (id, entra_object_id, display_name) VALUES
				('{firstUserId:D}', 'oid-first', 'First'),
				('{secondUserId:D}', 'oid-second', 'Second');
			INSERT INTO control_tenants (id, slug, display_name, kind, owner_user_id) VALUES
				('{firstTenantId:D}', 'personal-{firstTenantId:N}', 'First', 'personal', '{firstUserId:D}'),
				('{secondTenantId:D}', 'personal-{secondTenantId:N}', 'Second', 'personal', '{secondUserId:D}'),
				('{Guid.CreateVersion7():D}', '{expectedSecond}', 'Collision', 'shared', NULL);
			""");

		var result = await InitializeAsync(database, PostgresControlSchemaInitializer.Chain);

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		var slugs = await database.ColumnAsync($"SELECT slug FROM control_tenants WHERE id IN ('{firstTenantId:D}', '{secondTenantId:D}') ORDER BY created_at, id");
		await Assert.That(slugs).IsEquivalentTo([expectedFirst, $"{expectedSecond}-2"]);
	}

	[Test]
	public async Task The_runtime_role_cannot_change_the_schema_delete_users_or_tenants_or_reroute_a_tenant()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await InitializeAsync(database, PostgresControlSchemaInitializer.Chain);
		await using var runtime = database.Runtime();

		foreach (var statement in new[]
		{
			"SELECT 1 FROM control_schema_migrations",
			"DELETE FROM control_users",
			"DELETE FROM control_tenants",
			"UPDATE control_users SET issuer = 'other'",
			"UPDATE control_users SET subject = 'other'",
			"UPDATE control_tenants SET database_name = 'agent_logbook_tenant_other'",
			"UPDATE control_tenant_memberships SET user_id = user_id",
			"TRUNCATE control_tenant_memberships",
			"CREATE TABLE forbidden_check (id int)",
		})
		{
			await using var command = runtime.CreateCommand(statement);
			var error = await Assert.ThrowsAsync<PostgresException>(async () => await command.ExecuteNonQueryAsync());
			await Assert.That(error!.SqlState).IsEqualTo("42501");
		}
	}

	private static async Task<PostgresSchemaInitialization> InitializeAsync(TestDatabase database, PostgresMigrationChain chain)
	{
		await using var migration = database.Migration();
		return await PostgresControlSchemaInitializer.InitializeAsync(migration, chain, PostgresFixture.Roles);
	}
}
