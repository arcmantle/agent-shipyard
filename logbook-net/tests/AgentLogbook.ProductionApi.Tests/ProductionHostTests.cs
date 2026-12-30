using System.Net;
using System.Text.Json;

namespace AgentLogbook.ProductionApi.Tests;

/// <summary>
/// The production host with fake stores and no database: probes, site, discovery, and the drain. The startup setup and the role check
/// are in <see cref="ProductionDatabaseTests"/>.
/// </summary>
public class ProductionHostTests
{
	[Test]
	public async Task The_host_serves_the_probes_the_site_and_the_discovery_document()
	{
		await using var host = await new FakeDeployment().StartAsync();
		using var client = new HttpClient();

		var live = await client.GetAsync(new Uri(host.Url, "/health/live"));
		var ready = await client.GetAsync(new Uri(host.Url, "/health/ready"));
		var site = await client.GetAsync(new Uri(host.Url, "/"));
		var discovery = JsonDocument.Parse(await client.GetStringAsync(new Uri(host.Url, "/.well-known/agent-logbook")));

		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(site.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(site.Content.Headers.ContentType!.MediaType).IsEqualTo("text/html");
		var auth = discovery.RootElement.GetProperty("auth");
		await Assert.That(auth.GetProperty("provider").GetString()).IsEqualTo("oidc");
		await Assert.That(auth.GetProperty("issuer").GetString()).IsEqualTo(TestIds.Issuer);
		await Assert.That(auth.GetProperty("clientId").GetString()).IsEqualTo(TestIds.ClientId);
		await Assert.That(auth.GetProperty("audience").GetString()).IsEqualTo(TestIds.Audience);
		await Assert.That(auth.TryGetProperty("cliClientId", out _)).IsFalse();
		await Assert.That(auth.GetProperty("scopes").EnumerateArray().Select(scope => scope.GetString()!).ToArray())
			.IsEquivalentTo(["openid", "profile", "email"]);
	}

	[Test]
	public async Task The_host_reports_not_ready_while_the_database_is_unreachable()
	{
		await using var host = await new FakeDeployment().StartWithUnreachableDatabaseAsync();
		using var client = new HttpClient();

		var ready = await client.GetAsync(new Uri(host.Url, "/health/ready"));
		var live = await client.GetAsync(new Uri(host.Url, "/health/live"));

		await Assert.That(ready.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
		await Assert.That(live.StatusCode).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Shutdown_drains_an_active_request_and_never_reports_ready_while_it_stops()
	{
		var deployment = new FakeDeployment();
		var host = await deployment.StartAsync();
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token();

		// A request in the store stays active until the test releases the gate.
		var active = HttpHelpers.RpcAsync(client, host.Url, "listEntities", token, """{"kind":"issue"}""");
		await deployment.Stores.ListEntered.Task;
		var stop = host.StopAsync();
		await Task.Delay(300);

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
		deployment.Stores.ListGate.SetResult();
		var drained = await stop;
		var (status, _) = await active;

		await Assert.That(readyDuringStop).IsNotEqualTo(HttpStatusCode.OK);
		await Assert.That(drained).IsTrue();
		await Assert.That(status).IsEqualTo(HttpStatusCode.OK);
	}

	[Test]
	public async Task Shutdown_reports_failure_when_an_active_request_does_not_finish_before_the_deadline()
	{
		var deployment = new FakeDeployment();
		var host = await deployment.StartAsync(("SHUTDOWN_TIMEOUT_MS", "1000"));
		await using var _ = host;
		using var client = new HttpClient();
		var token = deployment.Signing.Token();

		var active = HttpHelpers.RpcAsync(client, host.Url, "listEntities", token, """{"kind":"issue"}""");
		await deployment.Stores.ListEntered.Task;

		var drained = await host.StopAsync();
		deployment.Stores.ListGate.SetResult();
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
