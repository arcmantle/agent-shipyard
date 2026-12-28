using AgentLogbook.Api.Setup;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;
using Npgsql;
using Testcontainers.PostgreSql;

namespace AgentLogbook.ProductionApi.Tests.Tenants;

/// <summary>The operator commands of the executable: <c>tenant create-dedicated</c> and <c>tenant purge</c>.</summary>
public class TenantCommandTests
{
	private static PostgresControlStore Store(TestDeployment deployment) => new(deployment.ControlAdmin, deployment.Database);

	private static Task<(int ExitCode, string Output, string Error)> RunAsync(TestDeployment deployment, params string[] arguments) =>
		ProductionExecutable.RunAsync(deployment.PasswordEnvironment(), arguments);

	private static async Task<TestDeployment> SetUpAsync()
	{
		var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		return deployment;
	}

	private static Task<string> DatabaseExistsAsync(TestDeployment deployment, string database) =>
		Sql.ScalarAsync(deployment.Admin, $"SELECT EXISTS (SELECT 1 FROM pg_database WHERE datname = '{database}')");

	[Test]
	public async Task Create_dedicated_provisions_a_restricted_database_with_the_default_name_and_registers_the_tenant()
	{
		await using var deployment = await SetUpAsync();
		var slug = $"acme-{deployment.Number}";
		var database = $"agent_logbook_tenant_{slug}";

		var (exitCode, output, error) = await RunAsync(deployment, "tenant", "create-dedicated", slug, "--name", "Acme Inc", "--admin", "Ada@Example.com");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		var tenant = (await Store(deployment).ListTenantsAsync()).Single();
		await Assert.That(output.Trim()).IsEqualTo($"Created the dedicated tenant '{slug}' ({tenant.DataTenantId}) with the database '{database}'.");
		await Assert.That(tenant).IsEqualTo(new ControlTenant(tenant.Id, slug, "Acme Inc", TenantKind.Shared, TenantStatus.Active, database));
		var admin = (await Store(deployment).ListMembersAsync(tenant.Id)).Preassignments.Single();
		await Assert.That((admin.Match, admin.Role)).IsEqualTo((new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com"), TenantRole.Admin));
		var dedicated = deployment.AdminOf(database);
		await Assert.That(await Sql.ScalarAsync(dedicated, "SELECT count(*) FROM instruction_bundles")).IsEqualTo("1");
		await Assert.That(await Sql.ScalarAsync(dedicated, "SELECT relrowsecurity AND relforcerowsecurity FROM pg_class WHERE oid = 'public.entities'::regclass")).IsEqualTo("True");
		var environment = deployment.PasswordEnvironment();
		var settings = ProductionSettings.Parse(name => environment.GetValueOrDefault(name));
		await using var runtime = HostedDatabase.Create(settings.Database with { Database = database }, settings.RuntimeLogin, deployment.Tokens, sslMode: null);
		await Assert.That(await PostgresRuntimeRole.IsRestrictedAsync(runtime)).IsTrue();
	}

	[Test]
	[Arguments("CREATE TABLE schema_migrations (version text)")]
	// Data and settings that are not in a table.
	[Arguments("SELECT lo_create(1234)")]
	[Arguments("CREATE FOREIGN DATA WRAPPER wrapper; CREATE SERVER remote FOREIGN DATA WRAPPER wrapper; CREATE USER MAPPING FOR postgres SERVER remote OPTIONS (password 'x')")]
	[Arguments("CREATE PUBLICATION changes")]
	public async Task Create_dedicated_refuses_a_database_of_another_application_and_changes_nothing_in_it(string content)
	{
		await using var deployment = await SetUpAsync();
		var database = $"other_app_{deployment.Number}";
		await Sql.ExecuteAsync(deployment.Admin, $"CREATE DATABASE {database}");
		await Sql.ExecuteAsync(deployment.AdminOf(database), content);

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo($"The database '{database}' exists and is not an Agent Logbook database. Nothing was changed.");
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(database), "SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'public'")).IsNotEqualTo(deployment.OwnerRole);
		await Assert.That(await Store(deployment).ListTenantsAsync()).IsEmpty();
	}

	[Test]
	public async Task Create_dedicated_takes_a_database_that_an_earlier_run_prepared()
	{
		await using var deployment = await SetUpAsync();
		var database = await PrepareLogbookDatabaseAsync(deployment);
		// An earlier run also installed the instruction defaults. They belong to the release, not to a tenant.
		await Sql.ExecuteAsync(deployment.AdminOf(database), "INSERT INTO instruction_bundles (version, content_hash) VALUES ('0', 'hash')");

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().DedicatedDatabase).IsEqualTo(database);
	}

	private const string OtherTenantRecord = "INSERT INTO counters (tenant_id, kind, next_value) VALUES ('other-tenant', 'issue', 2)";

	private const string OtherTenantTheme =
		"INSERT INTO theme_studio_themes (id, owner_id, name, slug, created_at, updated_at) VALUES (gen_random_uuid(), 'other-tenant:oid-1', 'Dark', 'dark', now(), now())";

	/// <summary>A data database of this deployment with its schema, as an earlier setup left it.</summary>
	private static async Task<string> PrepareLogbookDatabaseAsync(TestDeployment deployment)
	{
		var database = $"earlier_{deployment.Number}";
		await Sql.ExecuteAsync(deployment.Admin, $"CREATE DATABASE {database}");
		await Sql.ExecuteAsync(deployment.AdminOf(database), $"ALTER SCHEMA public OWNER TO {deployment.OwnerRole}; GRANT CREATE ON DATABASE {database} TO {deployment.OwnerRole}");
		await PostgresSchemaInitializer.InitializeAsync(deployment.AdminOf(database), new PostgresSchemaRoles(deployment.OwnerRole, deployment.RuntimeRole, deployment.MigrationRole));
		return database;
	}

	[Test]
	[Arguments(OtherTenantRecord)]
	[Arguments(OtherTenantTheme)]
	public async Task Create_dedicated_refuses_a_database_that_holds_tenant_data(string data)
	{
		await using var deployment = await SetUpAsync();
		var database = await PrepareLogbookDatabaseAsync(deployment);
		await Sql.ExecuteAsync(deployment.AdminOf(database), data);

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo($"The database '{database}' already holds data. A dedicated tenant needs a new or empty database. Nothing was changed.");
		await Assert.That(await Store(deployment).ListTenantsAsync()).IsEmpty();
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(database), "SELECT count(*) FROM pg_class WHERE relrowsecurity AND NOT relforcerowsecurity")).IsEqualTo("0");
	}

	[Test]
	public async Task Create_dedicated_takes_an_empty_database_that_an_operator_created_and_closed_to_other_logins()
	{
		await using var deployment = await SetUpAsync();
		var database = $"empty_{deployment.Number}";
		await Sql.ExecuteAsync(deployment.Admin, $"CREATE DATABASE {database}");
		await Sql.ExecuteAsync(deployment.Admin, $"REVOKE CONNECT ON DATABASE {database} FROM PUBLIC");

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
	}

	[Test]
	public async Task Purge_never_drops_a_database_of_the_server_that_a_registration_names()
	{
		await using var deployment = await SetUpAsync();
		var tenant = await Store(deployment).RegisterDedicatedTenantAsync(
			new NewTenant("gone", "Gone", new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com")), $"server_{deployment.Number}");
		await Store(deployment).ArchiveTenantAsync(tenant.Id);
		// The control store refuses the name, so the row is changed by hand.
		await Sql.ExecuteAsync(deployment.ControlAdmin, "UPDATE control_tenants SET database_name = 'template1'");

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo("'template1' is a database of the deployment or of the server, not a dedicated tenant database. Nothing was changed.");
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().Id).IsEqualTo(tenant.Id);
	}

	[Test]
	public async Task Create_dedicated_makes_a_fresh_database_also_when_the_server_template_has_objects()
	{
		// A server of its own: the template of the shared server must stay empty for the other tests.
		await using var server = new PostgreSqlBuilder("postgres:16-alpine").WithTmpfsMount("/var/lib/postgresql/data").Build();
		await server.StartAsync();
		await using var deployment = await TestDeployment.CreateAsync(server);
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		await Sql.ExecuteAsync(deployment.AdminOf("template1"), "CREATE TABLE added_by_the_administrator (id int)");

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
	}

	[Test]
	public async Task Purge_drops_a_restored_database_in_which_another_login_owns_the_extension()
	{
		await using var deployment = await SetUpAsync();
		var database = $"restored_{deployment.Number}";
		var created = await RunAsync(deployment, "tenant", "create-dedicated", "gone", "--name", "Gone", "--admin-oid", "oid-1", "--database", database);
		await Assert.That(created.ExitCode).IsEqualTo(0);
		await Store(deployment).ArchiveTenantAsync((await Store(deployment).ListTenantsAsync()).Single().Id);
		// pg_upgrade and a restore of a dump give an extension to the login that runs them.
		await Sql.ExecuteAsync(deployment.AdminOf(database),
			"SET allow_system_table_mods = on; UPDATE pg_extension SET extowner = (SELECT oid FROM pg_roles WHERE rolname = 'postgres') WHERE extname = 'pg_trgm'");

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("False");
	}

	[Test]
	public async Task Create_dedicated_refuses_the_database_name_of_an_archived_tenant()
	{
		await using var deployment = await SetUpAsync();
		var database = $"taken_{deployment.Number}";
		var archived = await Store(deployment).RegisterDedicatedTenantAsync(
			new NewTenant("old", "Old", new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com")), database);
		await Store(deployment).ArchiveTenantAsync(archived.Id);

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo($"The database '{database}' is already in use.");
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("False");
	}

	[Test]
	[Arguments(OtherTenantRecord, "holds data that is not of the tenant")]
	[Arguments(OtherTenantTheme, "holds data that is not of the tenant")]
	// Data in a database of this deployment that is in no table of it.
	[Arguments("SELECT lo_create(1234)", "holds data that is not of the tenant")]
	[Arguments("CREATE PUBLICATION changes", "holds data that is not of the tenant")]
	[Arguments("CREATE SEQUENCE other_numbers", "holds data that is not of the tenant")]
	[Arguments("DROP SCHEMA public CASCADE; CREATE SCHEMA public; CREATE TABLE orders (id int)", "is not an Agent Logbook database")]
	public async Task Purge_keeps_a_dedicated_database_that_is_not_only_of_the_tenant(string data, string reason)
	{
		await using var deployment = await SetUpAsync();
		var database = $"dedicated_{deployment.Number}";
		var created = await RunAsync(deployment, "tenant", "create-dedicated", "gone", "--name", "Gone", "--admin-oid", "oid-1", "--database", database);
		await Assert.That(created.ExitCode).IsEqualTo(0);
		var tenant = (await Store(deployment).ListTenantsAsync()).Single();
		await Store(deployment).ArchiveTenantAsync(tenant.Id);
		await Sql.ExecuteAsync(deployment.AdminOf(database), data);

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo(
			$"The database '{database}' {reason}. Nothing was changed. To remove only the registration of the tenant, rename or drop the database yourself and run the purge again.");
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("True");
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().Id).IsEqualTo(tenant.Id);
	}

	/// <summary>
	/// An archived dedicated tenant and a setup login that is no superuser and has <c>CREATEDB</c> and <c>CREATEROLE</c>. With
	/// <paramref name="ownsDatabase"/> it owns the dedicated database. With <paramref name="adminOfApiRoles"/> it administers the runtime
	/// and migration roles, as the login that created them does.
	/// </summary>
	private static async Task<(ControlTenant Tenant, string Database)> ArchivedTenantWithLimitedSetupLoginAsync(
		TestDeployment deployment, bool adminOfApiRoles, bool ownsDatabase = true)
	{
		var database = $"limited_{deployment.Number}";
		var created = await RunAsync(deployment, "tenant", "create-dedicated", "gone", "--name", "Gone", "--admin-oid", "oid-1", "--database", database);
		await Assert.That(created.ExitCode).IsEqualTo(0);
		var tenant = (await Store(deployment).ListTenantsAsync()).Single();
		await Store(deployment).ArchiveTenantAsync(tenant.Id);
		var login = $"{deployment.Prefix}_setup";
		await Sql.ExecuteAsync(deployment.Admin, $"CREATE ROLE {login} LOGIN CREATEDB CREATEROLE PASSWORD 'limited-secret'");
		await Sql.ExecuteAsync(deployment.Admin, $"GRANT CONNECT ON DATABASE {deployment.ControlDatabase} TO {login}");
		if (ownsDatabase)
		{
			await Sql.ExecuteAsync(deployment.Admin, $"ALTER DATABASE {database} OWNER TO {login}");
		}

		if (adminOfApiRoles)
		{
			await Sql.ExecuteAsync(deployment.Admin, $"GRANT {deployment.RuntimeRole}, {deployment.MigrationRole} TO {login} WITH ADMIN TRUE, INHERIT FALSE, SET FALSE");
		}

		deployment.SetupRole = login;
		deployment.SetupRolePassword = "limited-secret";
		return (tenant, database);
	}

	/// <summary>A connection of the API to a dedicated database.</summary>
	private static NpgsqlDataSource RuntimeSource(TestDeployment deployment, string database) => NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder
	{
		Host = deployment.Host,
		Port = deployment.Port,
		Database = database,
		Username = deployment.RuntimeRole,
		Password = TestDeployment.RuntimePassword,
		SslMode = SslMode.Disable,
		Pooling = false,
	}.ConnectionString);

	[Test]
	public async Task Purge_drops_the_database_with_an_open_API_connection_for_a_setup_login_that_is_no_superuser()
	{
		await using var deployment = await SetUpAsync();
		var (_, database) = await ArchivedTenantWithLimitedSetupLoginAsync(deployment, adminOfApiRoles: true);
		await using var runtime = RuntimeSource(deployment, database);
		await using var open = await runtime.OpenConnectionAsync();

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("False");
		await Assert.That(await Store(deployment).ListTenantsAsync()).IsEmpty();
		// The rights for the drop are taken back.
		await Assert.That(await Sql.ScalarAsync(deployment.Admin, $"SELECT count(*) FROM pg_auth_members WHERE member = '{deployment.SetupRole}'::regrole AND inherit_option")).IsEqualTo("0");
	}

	[Test]
	[Arguments(true, """cannot end the open connections to the database '{database}'. Nothing was changed. As an administrator, run GRANT pg_signal_backend TO "{login}"; and close every superuser connection, or close all connections. Then run the purge again.""")]
	[Arguments(false, """does not own the database '{database}', so it cannot drop it. Nothing was changed. As an administrator, run ALTER DATABASE "{database}" OWNER TO "{login}"; then run the purge again.""")]
	public async Task Purge_names_the_missing_right_and_changes_nothing_when_the_setup_login_cannot_drop_the_database(bool ownsDatabase, string message)
	{
		await using var deployment = await SetUpAsync();
		var (tenant, database) = await ArchivedTenantWithLimitedSetupLoginAsync(deployment, adminOfApiRoles: false, ownsDatabase);
		await using var runtime = RuntimeSource(deployment, database);
		await using var open = await runtime.OpenConnectionAsync();

		var (exitCode, _, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo(
			$"The setup login '{deployment.SetupRole}' " + message.Replace("{database}", database).Replace("{login}", deployment.SetupRole));
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("True");
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().Id).IsEqualTo(tenant.Id);
		// The refused purge ended no connection.
		await using var stillOpen = new NpgsqlCommand("SELECT 1", open);
		await Assert.That(await stillOpen.ExecuteScalarAsync()).IsEqualTo(1);
	}

	[Test]
	[Arguments("tenant")]
	[Arguments("tenant drop acme")]
	[Arguments("tenant purge --confirm acme")]
	[Arguments("tenant purge acme --confirm")]
	[Arguments("tenant purge acme --force yes")]
	[Arguments("tenant create-dedicated acme --admin ada@example.com")]
	[Arguments("tenant create-dedicated acme --name Acme")]
	[Arguments("tenant create-dedicated acme --name Acme --admin ada@example.com --admin-oid oid-1")]
	public async Task A_tenant_command_with_wrong_arguments_prints_the_usage_and_starts_nothing(string commandLine)
	{
		using var output = new StringWriter();
		using var error = new StringWriter();

		var exitCode = await ProductionProgram.RunAsync(commandLine.Split(' '), _ => null, output, error);

		await Assert.That(exitCode).IsEqualTo(2);
		await Assert.That(error.ToString()).StartsWith("Usage:");
	}

	[Test]
	public async Task Create_dedicated_creates_no_database_for_a_taken_slug()
	{
		await using var deployment = await SetUpAsync();
		await Store(deployment).CreateSharedTenantAsync(new NewTenant("acme", "Acme", new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com")));
		var database = $"second_{deployment.Number}";

		var (exitCode, _, error) = await RunAsync(deployment,
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com", "--database", database);

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo("A tenant with the slug 'acme' already exists.");
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("False");
	}

	[Test]
	[Arguments(false, "tenant purge gone --confirm gone", 1)]
	[Arguments(true, "tenant purge gone", 2)]
	[Arguments(true, "tenant purge gone --confirm kept", 2)]
	public async Task Purge_changes_nothing_without_an_archived_tenant_and_its_typed_slug(bool archived, string commandLine, int expected)
	{
		await using var deployment = await SetUpAsync();
		var tenant = await CreateSharedAsync(deployment, "gone");
		if (archived)
		{
			await Store(deployment).ArchiveTenantAsync(tenant.Id);
		}

		await SeedAsync(deployment.Admin, tenant.DataTenantId);

		var (exitCode, output, error) = await RunAsync(deployment, commandLine.Split(' '));

		await Assert.That(exitCode).IsEqualTo(expected);
		if (archived)
		{
			await Assert.That(output).Contains($"Nothing was changed. To purge, run: tenant purge gone --confirm gone");
		}
		else
		{
			await Assert.That(error.Trim()).IsEqualTo("Tenant 'gone' is not archived. Archive it first.");
		}

		await Assert.That(await RowsAsync(deployment.Admin, tenant.DataTenantId)).IsEqualTo(SeededRows);
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().Id).IsEqualTo(tenant.Id);
	}

	[Test]
	public async Task Purge_removes_every_row_and_the_registration_of_an_archived_shared_tenant_only()
	{
		await using var deployment = await SetUpAsync();
		var gone = await CreateSharedAsync(deployment, "gone");
		var kept = await CreateSharedAsync(deployment, "kept");
		await SeedAsync(deployment.Admin, gone.DataTenantId);
		await SeedAsync(deployment.Admin, kept.DataTenantId);
		await Store(deployment).ArchiveTenantAsync(gone.Id);

		var (exitCode, output, error) = await RunAsync(deployment, "tenant", "purge", "gone", "--confirm", "gone");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(output.Trim()).IsEqualTo($"Purged the tenant 'gone': deleted its rows in the database '{deployment.Database}' and its registration.");
		await Assert.That(await RowsAsync(deployment.Admin, gone.DataTenantId)).IsEqualTo(0);
		await Assert.That(await RowsAsync(deployment.Admin, kept.DataTenantId)).IsEqualTo(SeededRows);
		await Assert.That((await Store(deployment).ListTenantsAsync()).Single().Id).IsEqualTo(kept.Id);
		// The purge lifts forced row-level security inside its transaction only.
		await Assert.That(await Sql.ScalarAsync(deployment.Admin, "SELECT count(*) FROM pg_class WHERE relrowsecurity AND NOT relforcerowsecurity")).IsEqualTo("0");
	}

	[Test]
	public async Task Purge_drops_the_database_of_an_archived_dedicated_tenant_also_with_an_open_connection()
	{
		await using var deployment = await SetUpAsync();
		var database = $"dedicated_{deployment.Number}";
		var created = await RunAsync(deployment, "tenant", "create-dedicated", "gone", "--name", "Gone", "--admin-oid", "oid-1", "--database", database);
		await Assert.That(created.ExitCode).IsEqualTo(0);
		var tenant = (await Store(deployment).ListTenantsAsync()).Single();
		await Store(deployment).ArchiveTenantAsync(tenant.Id);
		await using var open = await deployment.AdminOf(database).OpenConnectionAsync();

		var (exitCode, output, error) = await RunAsync(deployment, "tenant", "purge", tenant.DataTenantId, "--confirm", "gone");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(output.Trim()).IsEqualTo($"Purged the tenant 'gone': dropped the database '{database}' and deleted its registration.");
		await Assert.That(await DatabaseExistsAsync(deployment, database)).IsEqualTo("False");
		await Assert.That(await Store(deployment).ListTenantsAsync()).IsEmpty();
	}

	private static Task<ControlTenant> CreateSharedAsync(TestDeployment deployment, string slug) =>
		Store(deployment).CreateSharedTenantAsync(new NewTenant(slug, slug, new MemberSelector(MemberKey.EmailOrUpn, "ada@example.com")));

	private const int SeededRows = 11;

	private static readonly string[] ThemeTables = ["theme_studio_themes", "theme_studio_backgrounds", "theme_studio_canvas_scripts"];

	/// <summary>Rows of one tenant in a shared data database: tracker records, user-scoped instruction settings and Theme Studio settings.</summary>
	private static Task SeedAsync(NpgsqlDataSource admin, string tenantId) => Sql.ExecuteAsync(admin, $"""
		INSERT INTO counters (tenant_id, kind, next_value) VALUES ('{tenantId}', 'issue', 2);
		INSERT INTO users (tenant_id, id, authentication_subject, created_at, updated_at) VALUES ('{tenantId}', gen_random_uuid(), 'oid-1', 'now', 'now');
		WITH project AS (
			INSERT INTO entities (tenant_id, id, reference, kind, title, status, created_at, updated_at)
			VALUES ('{tenantId}', gen_random_uuid(), 'PROJ_1', 'project', 'Project', 'active', 'now', 'now') RETURNING id
		), outer_group AS (
			INSERT INTO project_groups (tenant_id, id, name, color, icon, created_at, updated_at)
			VALUES ('{tenantId}', gen_random_uuid(), 'Outer', 'red', 'folder', 'now', 'now') RETURNING id
		), inner_group AS (
			INSERT INTO project_groups (tenant_id, id, name, color, icon, created_at, updated_at, parent_group_id)
			SELECT '{tenantId}', gen_random_uuid(), 'Inner', 'red', 'folder', 'now', 'now', id FROM outer_group RETURNING id
		)
		INSERT INTO project_group_members (tenant_id, group_id, project_id, created_at)
		SELECT '{tenantId}', inner_group.id, project.id, 'now' FROM inner_group, project;
		INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version)
		VALUES ('{tenantId}', 'oid-1', 'skill/x', 'skill', 'body', 1, 'hash', '1');
		-- A user who has settings but no row in the user directory.
		INSERT INTO instruction_history (tenant_id, user_id, item_key, revision, kind, body, content_hash, default_version)
		VALUES ('{tenantId}', 'oid-2', 'skill/x', 1, 'skill', 'body', 'hash', '1');
		INSERT INTO theme_studio_themes (id, owner_id, name, slug, created_at, updated_at) VALUES (gen_random_uuid(), '{tenantId}:oid-1', 'Dark', 'dark', now(), now());
		INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
		VALUES (gen_random_uuid(), '{tenantId}:oid-1', 'a.png', 'a.png', 'image/png', 1, '\x00', now());
		INSERT INTO theme_studio_canvas_scripts (id, owner_id, name, slug, source_ts, created_at, updated_at) VALUES (gen_random_uuid(), '{tenantId}:oid-1', 'Rain', 'rain', 'x', now(), now());
		""");

	/// <summary>Every row of the tenant, in every table that has a tenant column, and its Theme Studio rows.</summary>
	private static async Task<int> RowsAsync(NpgsqlDataSource admin, string tenantId)
	{
		var tables = await Sql.ScalarAsync(admin,
			"SELECT string_agg(table_name, ',') FROM information_schema.columns WHERE table_schema = 'public' AND column_name = 'tenant_id'");
		var counts = tables.Split(',').Select(table => $"(SELECT count(*) FROM {table} WHERE tenant_id = '{tenantId}')")
			.Concat(ThemeTables.Select(table => $"(SELECT count(*) FROM {table} WHERE owner_id LIKE '{tenantId}:%')"));
		return int.Parse(await Sql.ScalarAsync(admin, $"SELECT {string.Join(" + ", counts)}"), System.Globalization.CultureInfo.InvariantCulture);
	}

	[Test]
	public async Task A_failed_tenant_command_prints_no_password()
	{
		await using var deployment = await TestDeployment.CreateAsync();

		var (exitCode, output, error) = await ProductionExecutable.RunAsync(
			deployment.PasswordEnvironment(overrides: ("DATABASE_SETUP_PASSWORD", "wrong-setup-secret")),
			"tenant", "create-dedicated", "acme", "--name", "Acme", "--admin", "ada@example.com");

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo("The tenant command failed: PostgresException (SQLSTATE 28P01).");
		await Assert.That(output + error).DoesNotContain("secret");
	}
}
