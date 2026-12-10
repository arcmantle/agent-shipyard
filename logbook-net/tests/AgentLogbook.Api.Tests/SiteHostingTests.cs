using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.SiteAssets;
using AgentLogbook.Storage.Postgres;
using Microsoft.AspNetCore.Http;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The embedded website, <c>/site-config.json</c> and the stream <c>/events</c>, through real HTTP requests.</summary>
public class SiteHostingTests
{
	private static int databaseCounter;

	private static async Task<RunningApiHost> StartAsync(IAuthProvider? authProvider = null)
	{
		var container = await ApiPostgresServer.Container();
		var name = $"site_hosting_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		return await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = authProvider ?? LocalNoAuthProvider.Enable("site-user"),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});
	}

	[Test]
	public async Task The_embedded_site_has_an_entry_page_and_hashed_files()
	{
		await Assert.That(EmbeddedSite.TryGet("/", out var entry)).IsTrue();
		await Assert.That(entry.Path).IsEqualTo("index.html");
		await Assert.That(EmbeddedSite.All.Count).IsGreaterThan(1);
		await Assert.That(EmbeddedSite.TryGet("/assets/../index.html", out _)).IsFalse();
		await Assert.That(EmbeddedSite.TryGet("/missing.js", out _)).IsFalse();
	}

	[Test]
	public async Task Every_file_of_the_site_is_served_with_its_type_cache_rule_and_security_headers()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		foreach (var asset in EmbeddedSite.All)
		{
			using var response = await client.GetAsync($"/{asset.Path}");
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo(asset.ContentType);
			await Assert.That(string.Join(",", response.Headers.GetValues("Cache-Control"))).IsEqualTo(asset.Path.StartsWith("assets/", StringComparison.Ordinal) ? "public, max-age=31536000, immutable" : "no-store");
			await Assert.That(response.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
			await Assert.That(response.Headers.GetValues("Content-Security-Policy").Single()).Contains("frame-ancestors 'none'");
			await Assert.That((await response.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(asset.Content)).IsTrue();
		}

		using var root = await client.GetAsync("/");
		await Assert.That(root.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(root.Content.Headers.ContentType!.MediaType).IsEqualTo("text/html");
	}

	[Test]
	public async Task A_path_that_names_no_file_keeps_the_answer_for_an_unknown_path()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var missing = await client.GetAsync("/assets/missing.js");
		using var directory = await client.GetAsync("/assets");

		await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
		await Assert.That(directory.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task The_site_config_names_the_tenant_of_the_login()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		using var create = new HttpRequestMessage(HttpMethod.Post, "/rpc")
		{
			Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"createEntity","params":{"kind":"initiative","title":"Config"}}""", Encoding.UTF8, "application/json"),
		};
		create.Headers.Add("x-agent-issues-project-identity", "site-config");
		using var created = await client.SendAsync(create);
		created.EnsureSuccessStatusCode();

		using var response = await client.GetAsync("/site-config.json");
		var body = await response.Content.ReadAsStringAsync();
		var config = JsonElement.Parse(body);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(string.Join(",", response.Headers.GetValues("Cache-Control"))).IsEqualTo("no-store");
		await Assert.That(body).EndsWith("\n");
		await Assert.That(config.GetProperty("dbPath").GetString()).IsEqualTo(string.Empty);
		await Assert.That(config.GetProperty("availableTenants").GetArrayLength()).IsEqualTo(1);
		await Assert.That(config.GetProperty("currentTenant").GetString()).IsEqualTo(config.GetProperty("availableTenants")[0].GetProperty("id").GetString());
	}

	[Test]
	[Arguments("/site-config.json")]
	[Arguments("/events")]
	public async Task A_request_without_a_login_is_HTTP_401(string path)
	{
		await using var host = await StartAsync(new RejectingAuthProvider());
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync(path);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
		await Assert.That(JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("error").GetString()).IsEqualTo("Invalid or expired bearer token.");
	}

	[Test]
	public async Task The_event_stream_sends_a_connected_event_and_then_the_change_events_of_a_mutation()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		using var response = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
		using var reader = new StreamReader(stream);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("text/event-stream; charset=utf-8");
		await Assert.That(response.Headers.CacheControl!.NoCache && response.Headers.CacheControl.NoTransform).IsTrue();
		await Assert.That(await reader.ReadLineAsync(timeout.Token)).IsEqualTo("retry: 1000");
		var connected = JsonElement.Parse((await reader.ReadLineAsync(timeout.Token))!["data: ".Length..]);
		await Assert.That(connected.GetProperty("type").GetString()).IsEqualTo("connected");
		await reader.ReadLineAsync(timeout.Token);

		using var other = new HttpClient { BaseAddress = host.Url };
		using var mutation = new HttpRequestMessage(HttpMethod.Post, "/api/project-mutation?project=site-events")
		{
			Content = new StringContent("""{"correlationId":"events-1","method":"createEntity","params":{"kind":"initiative","title":"Events"}}""", Encoding.UTF8, "application/json"),
		};
		using var mutated = await other.SendAsync(mutation, timeout.Token);
		mutated.EnsureSuccessStatusCode();

		var changed = JsonElement.Parse((await reader.ReadLineAsync(timeout.Token))!["data: ".Length..]);
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("correlationId").GetString()).IsEqualTo("events-1");
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo("site-events");
	}

	private sealed class RejectingAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "rejecting" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) => ValueTask.FromResult<ApiIdentity?>(null);
	}
}
