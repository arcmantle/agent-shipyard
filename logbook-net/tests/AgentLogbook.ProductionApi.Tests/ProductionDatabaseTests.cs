using System.Net;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>
/// The startup setup and the readiness check of the production host against a real PostgreSQL. This is the only test class of the project that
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
		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT string_agg(id, ',') FROM schema_migrations")).IsEqualTo("agent-logbook-baseline-1,agent-logbook-search-trigram-1,agent-logbook-theme-studio-1");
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

	[Test]
	public async Task A_second_start_finds_the_current_schema_and_changes_nothing()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using (await deployment.StartAsync())
		{
		}

		await using var host = await deployment.StartAsync();

		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) FROM schema_migrations")).IsEqualTo("3");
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
