using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.SiteAssets;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>The embedded website, <c>/site-config.json</c> and the stream <c>/events</c>, through real HTTP requests on fake stores.</summary>
public class SiteHostingTests
{
	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Tenant.Returns("ListAsync", new[] { Wire.Read<TenantSummary>("""{"id":"local-site-user","displayName":"Local Site User"}""") });
		stores.Entity.Returns("CreateAsync", Wire.Read<EntitySummary>("""{"id":"new-1","kind":"initiative","title":"Events"}"""));
		return stores;
	}

	private static Task<RunningApiHost> StartAsync(IAuthProvider? authProvider = null) =>
		TestApi.StartAsync(Store(), "site-user", authProvider);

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
			await Assert.That(response.Headers.GetValues("Content-Security-Policy").Single()).Contains("worker-src 'self' blob:");
			await Assert.That(response.Headers.GetValues("Content-Security-Policy").Single()).Contains("script-src 'self' 'sha256-y1rzLuEP7Yrz9+XdsFe+365mYw5RyD8tSA++jJPf1Qo=' blob:");
			await Assert.That((await response.Content.ReadAsByteArrayAsync()).AsSpan().SequenceEqual(asset.Content)).IsTrue();
		}

		using var root = await client.GetAsync("/");
		await Assert.That(root.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(root.Content.Headers.ContentType!.MediaType).IsEqualTo("text/html");
	}

	[Test]
	public async Task The_embedded_site_serves_a_valid_pwa_manifest_icons_and_service_worker()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var manifestResponse = await client.GetAsync("/manifest.webmanifest");
		await Assert.That(manifestResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(manifestResponse.Content.Headers.ContentType!.ToString()).IsEqualTo("application/manifest+json; charset=utf-8");

		var manifest = JsonElement.Parse(await manifestResponse.Content.ReadAsStringAsync());
		await Assert.That(manifest.GetProperty("name").GetString()).IsEqualTo("Agent Logbook");
		await Assert.That(manifest.GetProperty("start_url").GetString()).IsEqualTo("/");
		await Assert.That(manifest.GetProperty("display").GetString()).IsEqualTo("standalone");
		var displayOverride = manifest.GetProperty("display_override").EnumerateArray().Select(item => item.GetString()!).ToArray();
		await Assert.That(displayOverride).IsEquivalentTo(["window-controls-overlay", "standalone"]);

		var icons = manifest.GetProperty("icons");
		await Assert.That(icons.GetArrayLength()).IsGreaterThanOrEqualTo(2);
		foreach (var icon in icons.EnumerateArray())
		{
			var src = icon.GetProperty("src").GetString()!;
			using var iconResponse = await client.GetAsync(src);
			await Assert.That(iconResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
			await Assert.That(iconResponse.Content.Headers.ContentType!.MediaType).IsEqualTo(icon.GetProperty("type").GetString());
		}

		using var swResponse = await client.GetAsync("/sw.js");
		await Assert.That(swResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(swResponse.Content.Headers.ContentType!.ToString()).IsEqualTo("text/javascript; charset=utf-8");
		await Assert.That(string.Join(",", swResponse.Headers.GetValues("Cache-Control"))).IsEqualTo("no-store");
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
		using var response = await client.GetAsync("/site-config.json");
		var body = await response.Content.ReadAsStringAsync();
		var config = JsonElement.Parse(body);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(string.Join(",", response.Headers.GetValues("Cache-Control"))).IsEqualTo("no-store");
		await Assert.That(body).EndsWith("\n");
		await Assert.That(config.GetProperty("dbPath").GetString()).IsEqualTo(string.Empty);
		await Assert.That(config.GetProperty("availableTenants").GetArrayLength()).IsEqualTo(1);
		await Assert.That(config.GetProperty("currentTenant").GetString()).IsEqualTo("local-site-user");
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
