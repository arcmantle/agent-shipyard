using System.Net;
using System.Text.Json;
using Npgsql;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>The production host against a real PostgreSQL: startup setup, probes, readiness failure, and the drain.</summary>
public class ProductionHostTests
{
	private static async Task<string> ScalarAsync(NpgsqlDataSource source, string sql)
	{
		await using var command = source.CreateCommand(sql);
		return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
	}

	[Test]
	public async Task Startup_setup_creates_the_roles_and_schema_and_the_host_serves_the_probes_and_the_site()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using var host = await deployment.StartAsync();
		using var client = new HttpClient();

		var live = await client.GetAsync(new Uri(host.Url, "/health/live"));
		var ready = await client.GetAsync(new Uri(host.Url, "/health/ready"));
		var site = await client.GetAsync(new Uri(host.Url, "/"));
		var discovery = JsonDocument.Parse(await client.GetStringAsync(new Uri(host.Url, "/.well-known/agent-logbook")));

		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(site.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(site.Content.Headers.ContentType!.MediaType).IsEqualTo("text/html");
		await Assert.That(discovery.RootElement.GetProperty("auth").GetProperty("provider").GetString()).IsEqualTo("entra");
		await Assert.That(discovery.RootElement.GetProperty("auth").GetProperty("clientId").GetString()).IsEqualTo(TestDeployment.ClientId);

		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT string_agg(id, ',') FROM schema_migrations")).IsEqualTo("agent-logbook-baseline-1");
		await Assert.That(await ScalarAsync(deployment.Admin, $"SELECT pg_get_userbyid(nspowner) FROM pg_namespace WHERE nspname = 'public'")).IsEqualTo(deployment.OwnerRole);
		await Assert.That(await ScalarAsync(deployment.Admin, $"SELECT count(*) FROM instruction_bundles WHERE version = '0.0.0-production-test'")).IsEqualTo("1");

		// Each role connects with the token of its own identity. The setup identity is used for the role setup only.
		await Assert.That(deployment.Tokens.Requested).Contains(deployment.RuntimeClient);
		await Assert.That(deployment.Tokens.Requested).Contains(deployment.MigrationClient);
		await Assert.That(deployment.Tokens.Requested).Contains(deployment.SetupClient);
	}

	[Test]
	public async Task A_second_start_finds_the_current_schema_and_changes_nothing()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		await using (await deployment.StartAsync())
		{
		}

		await using var host = await deployment.StartAsync();

		await Assert.That(await ScalarAsync(deployment.Admin, "SELECT count(*) FROM schema_migrations")).IsEqualTo("1");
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

	[Test]
	public async Task The_host_reports_not_ready_while_the_database_is_unreachable()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		var environment = deployment.Environment(setup: false);
		environment["DATABASE_URL"] = $"postgres://{deployment.RuntimeRole}@127.0.0.1:1/{deployment.Database}?sslmode=verify-full";
		var settings = ProductionSettings.Parse(name => environment.GetValueOrDefault(name));
		await using var host = await ProductionHost.StartAsync(settings, deployment.Dependencies());
		using var client = new HttpClient();

		var ready = await client.GetAsync(new Uri(host.Url, "/health/ready"));
		var live = await client.GetAsync(new Uri(host.Url, "/health/live"));

		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Shutdown_drains_an_active_request_and_never_reports_ready_while_it_stops()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		var host = await deployment.StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token();
		await client.GetAsync(new Uri(host.Url, "/health/ready"));

		// A request that waits for a table lock stays active until the lock is released.
		await using var holder = await deployment.Admin.OpenConnectionAsync();
		await using var transaction = await holder.BeginTransactionAsync();
		await using (var lockTable = new NpgsqlCommand("LOCK TABLE entities IN ACCESS EXCLUSIVE MODE", holder, transaction))
		{
			await lockTable.ExecuteNonQueryAsync();
		}

		var active = HttpHelpers.RpcAsync(client, host.Url, "listEntities", token, """{"kind":"issue"}""");
		await Task.Delay(500);
		var stop = host.StopAsync();
		await Task.Delay(500);

		HttpStatusCode? readyDuringStop = null;
		try
		{
			readyDuringStop = (await client.GetAsync(new Uri(host.Url, "/health/ready"))).StatusCode;
		}
		catch (HttpRequestException)
		{
			// The listener is closed. That is not ready either.
		}

		await Assert.That(stop.IsCompleted).IsFalse();
		await transaction.CommitAsync();
		var drained = await stop;
		var (status, _) = await active;

		await Assert.That(readyDuringStop).IsNotEqualTo(HttpStatusCode.OK);
		await Assert.That(drained).IsTrue();
		await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Shutdown_reports_failure_when_an_active_request_does_not_finish_before_the_deadline()
	{
		await using var deployment = await TestDeployment.CreateAsync();
		var host = await deployment.StartAsync(("SHUTDOWN_TIMEOUT_MS", "1000"));
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token();

		await using var holder = await deployment.Admin.OpenConnectionAsync();
		await using var transaction = await holder.BeginTransactionAsync();
		await using (var lockTable = new NpgsqlCommand("LOCK TABLE entities IN ACCESS EXCLUSIVE MODE", holder, transaction))
		{
			await lockTable.ExecuteNonQueryAsync();
		}

		var active = HttpHelpers.RpcAsync(client, host.Url, "listEntities", token, """{"kind":"issue"}""");
		await Task.Delay(500);

		var drained = await host.StopAsync();
		await transaction.RollbackAsync();
		try
		{
			await active;
		}
		catch (HttpRequestException)
		{
			// The deadline ended the request.
		}

		await Assert.That(drained).IsFalse();
	}
}
