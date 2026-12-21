using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using Arcmantle.ThemeStudio;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>The Theme Studio <c>/api/themes/*</c> adapter routes on <see cref="ApiHost"/>: local no-auth, 401 gating, and per-login owner isolation.</summary>
public class SiteThemeRoutesTests
{
	private static readonly byte[] TinyPng =
	[
		0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
		0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
		0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
		0x08, 0x06, 0x00, 0x00, 0x00, 0x1F, 0x15, 0xC4,
		0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41,
		0x54, 0x78, 0x9C, 0x63, 0x00, 0x01, 0x00, 0x00,
		0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00,
		0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44, 0xAE,
		0x42, 0x60, 0x82,
	];

	private static Task<RunningApiHost> StartAsync(IAuthProvider? authProvider = null, IThemeStore? themeStore = null) =>
		ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = authProvider ?? LocalNoAuthProvider.Enable("theme-user"),
			Stores = new FakeStores(),
			ThemeStore = themeStore,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});

	[Test]
	public async Task Local_no_auth_serves_seeded_themes_custom_themes_backgrounds_and_scripts()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var activeResponse = await client.GetAsync("/api/themes/active");
		await Assert.That(activeResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var active = JsonElement.Parse(await activeResponse.Content.ReadAsStringAsync());
		await Assert.That(active.GetProperty("isActive").GetBoolean()).IsTrue();
		await Assert.That(active.GetProperty("canvasScriptSource").GetString()).IsNotNull();

		using var createResponse = await client.PostAsJsonAsync("/api/themes", new
		{
			name = "Nordic Frost",
			baseMode = "dark",
			tokens = new Dictionary<string, string> { ["--accent"] = "#38bdf8" },
			backgroundMode = "none",
			backgroundOpacity = 0.85,
			backgroundBlurPx = 0,
			surfaceOpacity = 0.88,
			surfaceBlurPx = 14,
		});
		await Assert.That(createResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var createdId = JsonElement.Parse(await createResponse.Content.ReadAsStringAsync()).GetProperty("id").GetString()!;

		using var activateResponse = await client.PostAsync($"/api/themes/{createdId}/activate", content: null);
		await Assert.That(activateResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var activated = JsonElement.Parse(await activateResponse.Content.ReadAsStringAsync());
		await Assert.That(activated.GetProperty("name").GetString()).IsEqualTo("Nordic Frost");
		await Assert.That(activated.GetProperty("isActive").GetBoolean()).IsTrue();

		using var uploadContent = new MultipartFormDataContent();
		using var imageContent = new ByteArrayContent(TinyPng);
		imageContent.Headers.ContentType = MediaTypeHeaderValue.Parse("image/png");
		uploadContent.Add(imageContent, "file", "dot.png");
		using var bgResponse = await client.PostAsync("/api/themes/backgrounds", uploadContent);
		await Assert.That(bgResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var bgUrl = JsonElement.Parse(await bgResponse.Content.ReadAsStringAsync()).GetProperty("url").GetString()!;

		using var streamResponse = await client.GetAsync(bgUrl);
		await Assert.That(streamResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That((await streamResponse.Content.ReadAsByteArrayAsync()).SequenceEqual(TinyPng)).IsTrue();

		using var scriptResponse = await client.PostAsJsonAsync("/api/themes/scripts", new
		{
			name = "Pulse Grid",
			description = "Test script",
			sourceTs = "export function render() {}",
		});
		await Assert.That(scriptResponse.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var scriptId = JsonElement.Parse(await scriptResponse.Content.ReadAsStringAsync()).GetProperty("id").GetString()!;

		using var deleteScript = await client.DeleteAsync($"/api/themes/scripts/{scriptId}");
		await Assert.That(deleteScript.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		using var deleteTheme = await client.DeleteAsync($"/api/themes/{createdId}");
		await Assert.That(deleteTheme.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task Unauthenticated_requests_to_theme_routes_return_401()
	{
		await using var host = await StartAsync(new RejectingAuthProvider());
		using var client = new HttpClient { BaseAddress = host.Url };

		foreach (var path in new[] { "/api/themes/active", "/api/themes", "/api/themes/backgrounds", "/api/themes/scripts" })
		{
			using var response = await client.GetAsync(path);
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
		}
	}

	[Test]
	public async Task Themes_are_isolated_by_tenant_and_user_identity()
	{
		var store = new InMemoryThemeStore();
		await using var host = await StartAsync(new HeaderIdentityAuthProvider(), store);
		using var client = new HttpClient { BaseAddress = host.Url };

		using var createForAlice = new HttpRequestMessage(HttpMethod.Post, "/api/themes")
		{
			Content = JsonContent.Create(new
			{
				name = "Alice Private Theme",
				baseMode = "light",
				tokens = new Dictionary<string, string> { ["--accent"] = "#1d58c4" },
				backgroundMode = "none",
				backgroundOpacity = 0.85,
				backgroundBlurPx = 0,
				surfaceOpacity = 0.88,
				surfaceBlurPx = 14,
			}),
		};
		createForAlice.Headers.Add("X-Test-Tenant", "tenant-a");
		createForAlice.Headers.Add("X-Test-User", "alice");
		using var created = await client.SendAsync(createForAlice);
		await Assert.That(created.StatusCode).IsEqualTo(HttpStatusCode.Created);

		using var listForBob = new HttpRequestMessage(HttpMethod.Get, "/api/themes");
		listForBob.Headers.Add("X-Test-Tenant", "tenant-a");
		listForBob.Headers.Add("X-Test-User", "bob");
		using var bobResponse = await client.SendAsync(listForBob);
		var bobBody = await bobResponse.Content.ReadAsStringAsync();

		using var listForAliceOtherTenant = new HttpRequestMessage(HttpMethod.Get, "/api/themes");
		listForAliceOtherTenant.Headers.Add("X-Test-Tenant", "tenant-b");
		listForAliceOtherTenant.Headers.Add("X-Test-User", "alice");
		using var otherTenantResponse = await client.SendAsync(listForAliceOtherTenant);
		var otherTenantBody = await otherTenantResponse.Content.ReadAsStringAsync();

		await Assert.That(bobBody).DoesNotContain("Alice Private Theme");
		await Assert.That(otherTenantBody).DoesNotContain("Alice Private Theme");
	}

	private sealed class RejectingAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "rejecting" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) => ValueTask.FromResult<ApiIdentity?>(null);
	}

	private sealed class HeaderIdentityAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "header" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
		{
			var tenant = context.Request.Headers["X-Test-Tenant"].FirstOrDefault();
			var user = context.Request.Headers["X-Test-User"].FirstOrDefault();
			return ValueTask.FromResult(
				string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(user)
					? null
					: new ApiIdentity(tenant, user));
		}
	}
}
