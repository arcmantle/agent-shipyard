using AgentLogbook.Api.Setup;
using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres;
using AgentLogbook.Storage.Postgres.ControlDatabase;

namespace AgentLogbook.ProductionApi.Tests.Setup;

/// <summary><c>--setup-only</c> and the dedicated tenant databases that the control database lists.</summary>
public class DedicatedDatabaseSetupTests
{
	private static readonly MemberSelector Admin = new(MemberKey.EmailOrUpn, "ada@example.com");

	private static PostgresControlStore Store(TestDeployment deployment) => new(deployment.ControlAdmin, deployment.Database);

	/// <summary>A dedicated tenant in control, with its database when <paramref name="create"/> is set.</summary>
	private static async Task<(ControlTenant Tenant, string Database)> RegisterAsync(TestDeployment deployment, string name, bool create = true)
	{
		var database = $"{name}_{deployment.Number}";
		if (create)
		{
			await Sql.ExecuteAsync(deployment.Admin, $"CREATE DATABASE {database}");
		}

		var tenant = await Store(deployment).RegisterDedicatedTenantAsync(new NewTenant(name.Replace('_', '-'), name, Admin), database);
		return (tenant, database);
	}

	[Test]
	public async Task Setup_only_upgrades_every_active_dedicated_tenant_database_and_leaves_an_archived_one()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		var (_, older) = await RegisterAsync(deployment, "older");
		var (archived, untouched) = await RegisterAsync(deployment, "archived");
		await Store(deployment).ArchiveTenantAsync(archived.Id);
		// The database of the previous release: every migration but the last one.
		await Sql.ExecuteAsync(deployment.AdminOf(older), $"ALTER SCHEMA public OWNER TO {deployment.OwnerRole}; GRANT CREATE ON DATABASE {older} TO {deployment.OwnerRole}");
		var roles = new PostgresSchemaRoles(deployment.OwnerRole, deployment.RuntimeRole, deployment.MigrationRole);
		var previous = new PostgresMigrationChain([.. PostgresSchemaInitializer.Chain.Migrations.SkipLast(1)]);
		await PostgresSchemaInitializer.InitializeAsync(deployment.AdminOf(older), previous, roles);

		var (exitCode, _, error) = await deployment.SetupOnlyAsync();

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(older), "SELECT string_agg(id, ',' ORDER BY applied_at, id) FROM schema_migrations"))
			.IsEqualTo(string.Join(",", PostgresSchemaInitializer.Chain.Ids));
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(older), "SELECT count(*) FROM instruction_bundles")).IsEqualTo("1");
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(untouched), "SELECT count(*) FROM pg_class WHERE relnamespace = 'public'::regnamespace")).IsEqualTo("0");
		// The runtime login can use the dedicated database with the same limits as the shared one.
		var environment = deployment.PasswordEnvironment();
		var settings = ProductionSettings.Parse(name => environment.GetValueOrDefault(name));
		await using var runtime = HostedDatabase.Create(settings.Database with { Database = older }, settings.RuntimeLogin, deployment.Tokens, sslMode: null);
		await Assert.That(await PostgresRuntimeRole.IsRestrictedAsync(runtime)).IsTrue();
	}

	[Test]
	[Arguments("CREATE TABLE schema_migrations (version text)")]
	[Arguments("CREATE FUNCTION answer() RETURNS int LANGUAGE sql AS 'SELECT 42'")]
	[Arguments("CREATE SCHEMA app; CREATE TABLE app.orders (id int)")]
	[Arguments("SELECT lo_create(1234)")]
	public async Task Setup_only_changes_nothing_in_a_registered_database_of_another_application(string content)
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		// The store registers any name, as the API of a later release does.
		var (_, database) = await RegisterAsync(deployment, "other_app");
		await Sql.ExecuteAsync(deployment.AdminOf(database), content);

		var (exitCode, _, error) = await deployment.SetupOnlyAsync();

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo(
			$"Database setup failed at stage 'dedicated tenant databases': '{database}': The database '{database}' exists and is not an Agent Logbook database. Nothing was changed.");
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(database), "SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'public'")).IsEqualTo("pg_database_owner");
		await Assert.That(await Sql.ScalarAsync(deployment.Admin, $"SELECT datacl IS NULL FROM pg_database WHERE datname = '{database}'")).IsEqualTo("True");
	}

	[Test]
	public async Task Setup_only_changes_nothing_in_a_database_of_the_server_that_a_registration_names()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		await RegisterAsync(deployment, "server", create: false);
		// The control store refuses the name, so the row is changed by hand.
		await Sql.ExecuteAsync(deployment.ControlAdmin, "UPDATE control_tenants SET database_name = 'postgres'");

		var (exitCode, _, error) = await deployment.SetupOnlyAsync();

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo(
			"Database setup failed at stage 'dedicated tenant databases': 'postgres': The database 'postgres' belongs to the PostgreSQL server. Nothing was changed.");
		await Assert.That(await Sql.ScalarAsync(deployment.Admin, "SELECT datacl IS NULL FROM pg_database WHERE datname = 'postgres'")).IsEqualTo("True");
	}

	[Test]
	public async Task A_dedicated_database_that_cannot_be_prepared_does_not_stop_the_API_at_startup()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		var (_, missing) = await RegisterAsync(deployment, "missing", create: false);
		var environment = deployment.PasswordEnvironment();

		await using var host = await ProductionHost.StartAsync(
			ProductionSettings.Parse(name => environment.GetValueOrDefault(name)), deployment.PasswordDependencies());
		using var client = new HttpClient();

		await Assert.That((await client.GetAsync(new Uri(host.Url, "/health/ready"))).StatusCode).IsEqualTo(System.Net.HttpStatusCode.OK);
		await Assert.That(host.SetupWarning).Contains($"'{missing}': PostgresException (SQLSTATE 3D000).");
	}

	[Test]
	public async Task A_dedicated_database_that_cannot_be_prepared_fails_setup_only_by_name_after_the_others_are_prepared()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await Assert.That((await deployment.SetupOnlyAsync()).ExitCode).IsEqualTo(0);
		// The slugs order the tenants, so the missing database comes first.
		var (_, missing) = await RegisterAsync(deployment, "a_missing", create: false);
		var (_, present) = await RegisterAsync(deployment, "b_present");

		var (exitCode, output, error) = await deployment.SetupOnlyAsync();

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo($"Database setup failed at stage 'dedicated tenant databases': '{missing}': PostgresException (SQLSTATE 3D000).");
		await Assert.That(output).IsEqualTo("");
		await Assert.That(await Sql.ScalarAsync(deployment.AdminOf(present), "SELECT count(*) FROM schema_migrations"))
			.IsEqualTo(PostgresSchemaInitializer.Chain.Ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}
}
