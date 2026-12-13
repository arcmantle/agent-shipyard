namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>The restriction check of the runtime role on real PostgreSQL. The production host reports not ready while this check fails.</summary>
public class PostgresRuntimeRoleTests
{
	[Test]
	public async Task The_check_fails_while_the_runtime_role_can_create_objects_and_passes_again_after_the_repair()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var name = await database.ScalarAsync<string>("SELECT current_database()");
		await using var runtime = database.Runtime();

		var before = await PostgresRuntimeRole.IsRestrictedAsync(runtime);
		await database.ExecuteAsync($"GRANT CREATE ON DATABASE {name} TO {PostgresFixture.Roles.Runtime}");
		var broken = await PostgresRuntimeRole.IsRestrictedAsync(runtime);
		await database.ExecuteAsync($"REVOKE CREATE ON DATABASE {name} FROM {PostgresFixture.Roles.Runtime}");
		var repaired = await PostgresRuntimeRole.IsRestrictedAsync(runtime);

		await Assert.That(before).IsTrue();
		await Assert.That(broken).IsFalse();
		await Assert.That(repaired).IsTrue();
	}

	[Test]
	public async Task The_database_and_its_tables_belong_to_the_owner_role_and_the_ledger_holds_every_migration_after_the_setup()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();

		var databaseOwner = await database.ScalarAsync<string>("SELECT pg_get_userbyid(datdba) FROM pg_database WHERE datname = current_database()");
		var tableOwners = await database.ColumnAsync("SELECT DISTINCT tableowner FROM pg_tables WHERE schemaname = 'public'");
		var ledger = await database.ColumnAsync("SELECT id FROM schema_migrations");

		await Assert.That(databaseOwner).IsEqualTo(PostgresFixture.Roles.Owner);
		await Assert.That(tableOwners.Single()).IsEqualTo(PostgresFixture.Roles.Owner);
		await Assert.That(ledger).IsEquivalentTo(PostgresSchemaInitializer.Chain.Ids);
	}
}
