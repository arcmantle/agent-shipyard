using System.Net;
using System.Net.Sockets;
using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>
/// The startup setup, the password mode, <c>--setup-only</c>, and the readiness check of the production host against a real PostgreSQL. This is the only test class of the project that
/// needs a database server: the order of the setup steps, the role contract, and the readiness check with a changed role right. The rest
/// of the host behavior is in <see cref="ProductionHostTests"/> with fake stores.
/// </summary>
public class ProductionDatabaseTests
{
	private static async Task<string> ScalarAsync(NpgsqlDataSource source, string sql)
	{
		await using var command = source.CreateCommand(sql);
		return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
	}

	[Test]
	public async Task Startup_setup_creates_the_roles_and_schema_in_order_and_the_host_serves_the_ready_probe()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using var host = await deployment.StartAsync();
		using var client = new HttpClient();

		await Assert.That((await client.GetAsync(new Uri(host.Url, "/health/ready"))).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT string_agg(id, ',' ORDER BY applied_at, id) FROM schema_migrations")).IsEqualTo(string.Join(",", PostgresSchemaInitializer.Chain.Ids));
		await Assert.That(await ScalarAsync(deployment.Admin, $"SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'public'")).IsEqualTo(deployment.OwnerRole);
		await Assert.That(await ScalarAsync(deployment.Admin, $"SELECT count(*) FROM instruction_bundles WHERE version = '0.0.0-production-test'")).IsEqualTo("1");

		using var themeRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(host.Url, "/api/themes/active"));
		themeRequest.Headers.TryAddWithoutValidation("Authorization", $"Bearer {deployment.Signing.Token()}");
		using var themeResponse = await client.SendAsync(themeRequest);
		await Assert.That(themeResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) FROM theme_studio_themes")).IsEqualTo("2");

		// Each role connects with the token of its own identity: the setup identity first for the role setup, then the migration identity for the schema, then the runtime identity.
		var requested = deployment.Tokens.Requested.ToList();
		await Assert.That(requested.First()).IsEqualTo(deployment.SetupClient);
		await Assert.That(requested.IndexOf(deployment.MigrationClient)).IsGreaterThan(requested.LastIndexOf(deployment.SetupClient));
		await Assert.That(requested.IndexOf(deployment.RuntimeClient)).IsGreaterThan(requested.LastIndexOf(deployment.MigrationClient));
	}

	private static async Task<ProductionHost> StartPasswordHostAsync(TestDeployment deployment, Dictionary<string, string?> environment) =>
		await ProductionHost.StartAsync(ProductionSettings.Parse(name => environment.GetValueOrDefault(name)), deployment.PasswordDependencies());

	[Test]
	public async Task A_new_password_takes_effect_at_the_next_setup()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		using var client = new HttpClient();
		await using (await StartPasswordHostAsync(deployment, deployment.PasswordEnvironment()))
		{
		}

		await using var rotated = await StartPasswordHostAsync(deployment, deployment.PasswordEnvironment(overrides: ("DATABASE_PASSWORD", "rotated-secret")));
		await using var old = await StartPasswordHostAsync(deployment, deployment.PasswordEnvironment(setup: false));

		await Assert.That((await client.GetAsync(new Uri(rotated.Url, "/health/ready"))).StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await client.GetAsync(new Uri(old.Url, "/health/ready"))).StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
	}

	[Test]
	public async Task Setup_only_prepares_the_database_without_a_listener_and_the_API_then_starts_with_the_runtime_password_only()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		// The port is taken, so a setup that opened it would fail.
		using var taken = new TcpListener(IPAddress.Loopback, 0);
		taken.Start();
		var port = ((IPEndPoint)taken.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);

		var (exitCode, output, error) = await ProductionExecutable.RunAsync(deployment.PasswordEnvironment(overrides: ("PORT", port)), "--setup-only");

		await Assert.That(error).IsEqualTo("");
		await Assert.That(exitCode).IsEqualTo(0);
		await Assert.That(output.Trim()).IsEqualTo("Database setup completed.");
		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) FROM instruction_bundles")).IsEqualTo("1");
		await Assert.That(await ScalarAsync(deployment.Admin, $"""
			SELECT string_agg(concat_ws(' ', rolname, rolcanlogin, rolinherit, rolsuper, rolcreatedb, rolcreaterole, rolreplication, rolbypassrls), '; ' ORDER BY rolname)
			FROM pg_roles WHERE rolname LIKE '{deployment.Prefix}\_%'
			""")).IsEqualTo($"{deployment.MigrationRole} t f f f f f f; {deployment.OwnerRole} f f f f f f f; {deployment.RuntimeRole} t f f f f f f");
		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) > 0 FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relrowsecurity AND relforcerowsecurity")).IsEqualTo("True");

		await using var host = await StartPasswordHostAsync(deployment, deployment.PasswordEnvironment(setup: false));
		using var client = new HttpClient();
		await Assert.That((await client.GetAsync(new Uri(host.Url, "/health/ready"))).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task A_failed_setup_only_run_exits_with_code_1_and_prints_no_password()
	{
		await using var deployment = await TestDeployment.CreateAsync();

		var (exitCode, output, error) = await ProductionExecutable.RunAsync(deployment.PasswordEnvironment(overrides: ("DATABASE_SETUP_PASSWORD", "wrong-setup-secret")), "--setup-only");

		await Assert.That(exitCode).IsEqualTo(1);
		await Assert.That(error.Trim()).IsEqualTo("Database setup failed at stage 'role registration': PostgresException (SQLSTATE 28P01).");
		await Assert.That(output + error).DoesNotContain("secret");
	}

	[Test]
	public async Task A_second_start_finds_the_current_schema_and_changes_nothing()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using (await deployment.StartAsync())
		{
		}

		await using var host = await deployment.StartAsync();

		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) FROM schema_migrations")).IsEqualTo(PostgresSchemaInitializer.Chain.Ids.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
	}

	[Test]
	public async Task The_host_refuses_to_start_on_a_database_that_it_did_not_create_and_listens_nowhere()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using (var create = deployment.Admin.CreateCommand("CREATE TABLE stray (id int)"))
		{
			await create.ExecuteNonQueryAsync();
		}

		var error = await Assert.ThrowsAsync<ProductionStartupException>(async () => await deployment.StartAsync());

		await Assert.That(error!.Message).Contains("Database setup failed at stage 'schema setup'");
		await Assert.That(error.Message).DoesNotContain("postgres://");
	}

	[Test]
	public async Task The_host_reports_not_ready_while_the_database_role_is_not_restricted_and_ready_again_after_the_repair()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using var host = await deployment.StartAsync();
		using var client = new HttpClient();
		var ready = new Uri(host.Url, "/health/ready");

		await using (var grant = deployment.Admin.CreateCommand($"GRANT CREATE ON DATABASE {deployment.Database} TO \"{deployment.RuntimeRole}\""))
		{
			await grant.ExecuteNonQueryAsync();
		}

		var broken = await client.GetAsync(ready);
		var live = await client.GetAsync(new Uri(host.Url, "/health/live"));
		await using (var revoke = deployment.Admin.CreateCommand($"REVOKE CREATE ON DATABASE {deployment.Database} FROM \"{deployment.RuntimeRole}\""))
		{
			await revoke.ExecuteNonQueryAsync();
		}

		await Assert.That(broken.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(await broken.Content.ReadAsStringAsync()).IsEqualTo("""{"status":"not-ready"}""");
		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await client.GetAsync(ready)).StatusCode).IsEqualTo(HttpStatusCode.OK);
	}
}
