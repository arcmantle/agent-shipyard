using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class PostgresMigrationTests
{
	private const string CreateLabels = "CREATE TABLE labels (id int PRIMARY KEY, name text NOT NULL);";
	private const string BackfillLabels = "INSERT INTO labels (id, name) VALUES (1, 'draft'), (2, 'ready'); UPDATE labels SET name = upper(name);";
	private const string AddNote = "ALTER TABLE labels ADD COLUMN note text; UPDATE labels SET note = 'backfilled';";

	private const string LabelTable = "SELECT relname FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname = 'labels'";

	private static string TableList() => "SELECT relname FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relkind = 'r'";

	/// <summary>The migrations of the storage. The test migrations come after them.</summary>
	private static readonly IReadOnlyList<PostgresMigration> Current = PostgresSchemaInitializer.Chain.Migrations;

	private static readonly string[] CurrentIds = [.. PostgresSchemaInitializer.Chain.Ids];

	/// <summary>The signature that a migration sequence must give, found by running it once in a scratch database.</summary>
	private static async Task<string> SignatureAfterAsync(params string[] sql)
	{
		var scratch = await PostgresFixture.CreateDatabaseAsync();
		await scratch.InitializeAsync();
		foreach (var statement in sql)
		{
			await scratch.ExecuteAsync(statement);
		}

		return await scratch.SignatureAsync();
	}

	private static async Task<PostgresMigrationChain> TwoMigrationsAsync() => new(
	[
		.. Current,
		new PostgresMigration("test-1-labels", CreateLabels + BackfillLabels, await SignatureAfterAsync(CreateLabels)),
		new PostgresMigration("test-2-note", AddNote, await SignatureAfterAsync(CreateLabels, AddNote)),
	]);

	[Test]
	public async Task An_upgrade_applies_the_pending_migrations_in_order_and_a_repeated_start_applies_none()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var chain = await TwoMigrationsAsync();

		var upgrade = await database.InitializeAsync(chain);
		var repeat = await database.InitializeAsync(chain);

		await Assert.That(upgrade).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(repeat).IsEqualTo(PostgresSchemaInitialization.AlreadyCurrent);
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo([.. CurrentIds, "test-1-labels", "test-2-note"]);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM labels")).IsEqualTo(2L);
	}

	[Test]
	public async Task The_migration_that_drops_the_hash_columns_keeps_the_old_rows_readable()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.DropRevisionHashesId)]);
		await database.InitializeAsync(before);
		await database.ExecuteAsync(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash, restored_from_revision, created_at)
			VALUES ('old-2', 'tenant-old', '11111111-1111-4111-8111-111111111111', 'entity', 'entity:22222222-2222-4222-8222-222222222222', 2, 'alice', 1, '\x0102'::bytea,
				decode(repeat('ab', 32), 'hex'), decode(repeat('cd', 32), 'hex'), NULL, '2026-01-02T00:00:00.000Z'),
				('old-1', 'tenant-old', '11111111-1111-4111-8111-111111111111', 'entity', 'entity:22222222-2222-4222-8222-222222222222', 1, 'alice', 1, '\x'::bytea,
				decode(repeat('cd', 32), 'hex'), decode(repeat('cd', 32), 'hex'), NULL, '2026-01-01T00:00:00.000Z')
			""");

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'revision_entries' AND column_name LIKE '%hash%'")).IsEmpty();
		await Assert.That(await database.ColumnAsync("SELECT conname FROM pg_constraint WHERE conrelid = 'revision_entries'::regclass AND conname LIKE '%hash%'")).IsEmpty();
		await Assert.That(await database.ColumnAsync("SELECT id || ':' || revision || ':' || author || ':' || patch_format || ':' || encode(reverse_patch, 'hex') FROM revision_entries ORDER BY revision"))
			.IsEquivalentTo(["old-1:1:alice:1:", "old-2:2:alice:1:0102"]);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.DropRevisionHashesId);
		await database.ExecuteAsync(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, restored_from_revision, created_at)
			VALUES ('new-3', 'tenant-old', '11111111-1111-4111-8111-111111111111', 'entity', 'entity:22222222-2222-4222-8222-222222222222', 3, 'alice', 1, '\x'::bytea, NULL, '2026-01-03T00:00:00.000Z')
			""");
	}

	[Test]
	public async Task The_external_tracker_links_migration_upgrades_an_existing_schema_with_table_unique_constraint_and_rls()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.ExternalTrackerLinksId)]);
		await database.InitializeAsync(before);

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.ExternalTrackerLinksId);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'external_tracker_links' ORDER BY ordinal_position"))
			.IsEquivalentTo([
				"tenant_id", "id", "project_id", "initiative_id", "provider", "parent_external_id",
				"managed_subtask_id", "last_push_at", "last_push_hash", "created_at", "updated_at",
			]);
		await Assert.That(await database.ColumnAsync(
			"SELECT conname FROM pg_constraint WHERE conrelid = 'external_tracker_links'::regclass AND contype = 'u'"))
			.IsEquivalentTo(["external_tracker_links_tenant_initiative_provider_key"]);
	}

	[Test]
	public async Task The_project_settings_migration_upgrades_an_existing_schema_with_jsonb_revision_and_updated_at()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.ProjectSettingsId)]);
		await database.InitializeAsync(before);

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.ProjectSettingsId);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'project_settings' ORDER BY ordinal_position"))
			.IsEquivalentTo(["tenant_id", "project_id", "prospector_settings", "settings", "revision", "updated_at"]);
	}

	[Test]
	public async Task The_project_groups_migration_upgrades_an_existing_schema_with_tables_constraints_cascades_and_rls()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.ProjectGroupsId)]);
		await database.InitializeAsync(before);

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.ProjectGroupsId);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'project_groups' ORDER BY ordinal_position"))
			.IsEquivalentTo([
				"tenant_id", "id", "name", "description", "color", "icon", "sort_order", "created_at", "updated_at",
				"custom_icon_content_type", "custom_icon_bytes", "custom_icon_hash", "parent_group_id",
			]);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'project_group_members' ORDER BY ordinal_position"))
			.IsEquivalentTo(["tenant_id", "group_id", "project_id", "created_at"]);
		await Assert.That(await database.ColumnAsync(
			"SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND tablename = 'project_groups' AND indexdef LIKE 'CREATE UNIQUE INDEX%' ORDER BY indexname"))
			.IsEquivalentTo(["project_groups_pkey", "project_groups_tenant_name_lower_key"]);
		await Assert.That(await database.ColumnAsync(
			"SELECT conname FROM pg_constraint WHERE conrelid = 'project_group_members'::regclass AND contype = 'u'"))
			.IsEquivalentTo(["project_group_members_tenant_project_key"]);
		await Assert.That(await database.ColumnAsync(
			"SELECT conname || ':' || confdeltype::text FROM pg_constraint WHERE conrelid = 'project_group_members'::regclass AND contype = 'f' ORDER BY conname"))
			.IsEquivalentTo([
				"project_group_members_tenant_id_group_id_fkey:c",
				"project_group_members_tenant_id_project_id_fkey:c",
			]);
	}

	[Test]
	public async Task The_project_group_custom_icons_migration_upgrades_existing_groups_with_null_icon_columns()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.ProjectGroupCustomIconsId)]);
		await database.InitializeAsync(before);
		await database.ExecuteAsync(
			"""
			INSERT INTO project_groups (tenant_id, id, name, description, color, icon, sort_order, created_at, updated_at)
			VALUES ('tenant-old', '11111111-1111-4111-8111-111111111111', 'Shipyard', NULL, 'blue', 'ship', 1, '2026-12-20T00:00:00.000Z', '2026-12-20T00:00:00.000Z')
			""");

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.ProjectGroupCustomIconsId);
		await Assert.That(await database.ColumnAsync("SELECT column_name FROM information_schema.columns WHERE table_name = 'project_groups' AND column_name LIKE 'custom_icon_%' ORDER BY ordinal_position"))
			.IsEquivalentTo(["custom_icon_content_type", "custom_icon_bytes", "custom_icon_hash"]);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM project_groups WHERE custom_icon_content_type IS NULL AND custom_icon_bytes IS NULL AND custom_icon_hash IS NULL"))
			.IsEqualTo(1L);
	}

	[Test]
	public async Task The_nested_project_groups_migration_upgrades_existing_groups_with_null_parent_group_id_and_constraints()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var before = new PostgresMigrationChain([.. Current.TakeWhile(migration => migration.Id != PostgresSchemaInitializer.NestedProjectGroupsId)]);
		await database.InitializeAsync(before);
		await database.ExecuteAsync(
			"""
			INSERT INTO project_groups (tenant_id, id, name, description, color, icon, sort_order, created_at, updated_at)
			VALUES ('tenant-old', '11111111-1111-4111-8111-111111111111', 'Shipyard', NULL, 'blue', 'ship', 1, '2026-12-20T00:00:00.000Z', '2026-12-20T00:00:00.000Z')
			""");

		var result = await database.InitializeAsync();

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).Contains(PostgresSchemaInitializer.NestedProjectGroupsId);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM project_groups WHERE parent_group_id IS NULL"))
			.IsEqualTo(1L);
		await Assert.That(await database.ColumnAsync(
			"SELECT conname || ':' || confdeltype::text FROM pg_constraint WHERE conrelid = 'project_groups'::regclass AND contype = 'f' ORDER BY conname"))
			.IsEquivalentTo(["project_groups_tenant_id_parent_group_id_fkey:n"]);
		await Assert.That(await database.ColumnAsync(
			"SELECT indexname FROM pg_indexes WHERE schemaname = 'public' AND tablename = 'project_groups' AND indexname = 'project_groups_tenant_parent_idx'"))
			.IsEquivalentTo(["project_groups_tenant_parent_idx"]);
	}

	[Test]
	public async Task An_upgrade_from_a_middle_ledger_applies_only_the_missing_migrations()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var chain = await TwoMigrationsAsync();
		await database.InitializeAsync(new PostgresMigrationChain([.. chain.Migrations.Take(Current.Count + 1)]));

		var result = await database.InitializeAsync(chain);

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Upgraded);
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo([.. CurrentIds, "test-1-labels", "test-2-note"]);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM labels WHERE note IS NOT NULL")).IsEqualTo(2L);
	}

	[Test]
	public async Task An_upgrade_of_one_migration_at_a_time_passes_the_signature_check_of_every_step()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();

		for (var count = 1; count <= Current.Count; count++)
		{
			await database.InitializeAsync(new PostgresMigrationChain([.. Current.Take(count)]));
		}

		await Assert.That(await database.InitializeAsync()).IsEqualTo(PostgresSchemaInitialization.AlreadyCurrent);
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo(CurrentIds);
	}

	[Test]
	public async Task A_wrong_signature_of_a_middle_migration_fails_even_on_a_fresh_database()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		var good = await TwoMigrationsAsync();
		var chain = new PostgresMigrationChain([.. Current, good.Migrations[Current.Count] with { Signature = "wrong" }, good.Migrations[Current.Count + 1]]);

		await Assert.ThrowsAsync<UnrecognizedSchemaException>(async () => await database.InitializeAsync(chain));

		await Assert.That(await database.ColumnAsync(TableList())).IsEmpty();
	}

	[Test]
	public async Task A_fresh_database_gets_the_baseline_and_every_later_migration()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();

		var result = await database.InitializeAsync(await TwoMigrationsAsync());

		await Assert.That(result).IsEqualTo(PostgresSchemaInitialization.Created);
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo([.. CurrentIds, "test-1-labels", "test-2-note"]);
	}

	[Test]
	public async Task A_migration_can_backfill_data()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();

		await database.InitializeAsync(await TwoMigrationsAsync());

		await Assert.That(await database.ColumnAsync("SELECT name || ':' || note FROM labels ORDER BY id")).IsEquivalentTo(["DRAFT:backfilled", "READY:backfilled"]);
	}

	[Test]
	public async Task Hosts_that_start_together_apply_each_migration_once()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var chain = await TwoMigrationsAsync();

		var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => database.InitializeAsync(chain)));

		await Assert.That(results.Count(result => result == PostgresSchemaInitialization.Upgraded)).IsEqualTo(1);
		await Assert.That(results.Count(result => result == PostgresSchemaInitialization.AlreadyCurrent)).IsEqualTo(3);
		await Assert.That(await database.ScalarAsync<long>("SELECT count(*) FROM labels")).IsEqualTo(2L);
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo([.. CurrentIds, "test-1-labels", "test-2-note"]);
	}

	[Test]
	public async Task A_failed_migration_rolls_back_every_schema_data_and_ledger_change()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var chain = new PostgresMigrationChain(
		[
			.. Current,
			new PostgresMigration("test-1-labels", CreateLabels + BackfillLabels, await SignatureAfterAsync(CreateLabels)),
			new PostgresMigration("test-2-broken", "ALTER TABLE labels ADD COLUMN note text; SELECT 1 / 0;", "unused"),
		]);

		await Assert.ThrowsAsync<PostgresException>(async () => await database.InitializeAsync(chain));

		await Assert.That(await database.LedgerAsync()).IsEquivalentTo(CurrentIds);
		await Assert.That(await database.ColumnAsync(LabelTable)).IsEmpty();
	}

	[Test]
	public async Task A_failed_post_signature_check_rolls_back_the_migrations()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var chain = new PostgresMigrationChain(
		[
			.. Current,
			new PostgresMigration("test-1-labels", CreateLabels + BackfillLabels, "not-the-signature"),
		]);

		var error = await Assert.ThrowsAsync<UnrecognizedSchemaException>(async () => await database.InitializeAsync(chain));

		await Assert.That(error!.Message).Contains("does not match");
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo(CurrentIds);
		await Assert.That(await database.ColumnAsync(LabelTable)).IsEmpty();
	}

	[Test]
	public async Task An_unknown_pre_signature_is_rejected_before_any_migration_runs()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await database.ExecuteAsync("DROP INDEX entities_search_idx");

		var error = await Assert.ThrowsAsync<UnrecognizedSchemaException>(async () => await database.InitializeAsync(await TwoMigrationsAsync()));

		await Assert.That(error!.Message).Contains("does not match");
		await Assert.That(await database.LedgerAsync()).IsEquivalentTo(CurrentIds);
		await Assert.That(await database.ColumnAsync(LabelTable)).IsEmpty();
	}

	[Test]
	public async Task A_ledger_that_is_ahead_of_this_storage_is_rejected()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync(await TwoMigrationsAsync());

		var error = await Assert.ThrowsAsync<UnrecognizedSchemaException>(async () => await database.InitializeAsync());

		await Assert.That(error!.Message).Contains("did not write");
		await Assert.That(await database.LedgerAsync()).Count().IsEqualTo(Current.Count + 2);
	}

	[Test]
	public async Task The_lock_is_held_for_one_database_schema_and_does_not_block_another_schema()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.ExecuteAsync($"CREATE SCHEMA second AUTHORIZATION {PostgresFixture.Roles.Owner}");
		// The baseline alone: the trigram extension lives in one schema of a database, so a second schema cannot share it.
		var baseline = new PostgresMigrationChain([Current[0]]);
		await using var admin = database.Admin();
		await using var holder = await admin.OpenConnectionAsync();
		await using var hold = await holder.BeginTransactionAsync();
		await using (var lockPublic = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext(current_database()), hashtext('public'))", holder, hold))
		{
			await lockPublic.ExecuteNonQueryAsync();
		}

		var blocked = database.InitializeAsync(baseline);
		while (await database.ScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted") == 0)
		{
			await Task.Delay(50);
		}

		var other = database.InitializeAsync(baseline, "second");
		var otherResult = await other.WaitAsync(TimeSpan.FromSeconds(30));
		var stillBlocked = !blocked.IsCompleted;
		await hold.CommitAsync();
		var blockedResult = await blocked.WaitAsync(TimeSpan.FromSeconds(30));

		await Assert.That(otherResult).IsEqualTo(PostgresSchemaInitialization.Created);
		await Assert.That(stillBlocked).IsTrue();
		await Assert.That(blockedResult).IsEqualTo(PostgresSchemaInitialization.Created);
	}
}
