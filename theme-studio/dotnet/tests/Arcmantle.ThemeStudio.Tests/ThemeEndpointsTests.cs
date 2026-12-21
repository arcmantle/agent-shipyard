using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Arcmantle.ThemeStudio.Tests;

public sealed class ThemeEndpointsTests
{
	private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task Unauthenticated_requests_return_401_with_no_store()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: static _ => ValueTask.FromResult<string?>(null));

		var checks = new (HttpMethod Method, string Path)[]
		{
			(HttpMethod.Get, "/api/themes/active"),
			(HttpMethod.Get, "/api/themes"),
			(HttpMethod.Post, "/api/themes"),
			(HttpMethod.Get, "/api/themes/backgrounds"),
			(HttpMethod.Get, "/api/themes/scripts"),
		};

		foreach (var (method, path) in checks)
		{
			using var request = new HttpRequestMessage(method, path);
			if (method == HttpMethod.Post)
			{
				request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
			}

			using var response = await host.Client.SendAsync(request);
			Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
			Assert.True(response.Headers.CacheControl?.NoStore);

			var body = await response.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
			Assert.NotNull(body);
			Assert.False(string.IsNullOrWhiteSpace(body!.Error));
		}
	}

	[Fact]
	public async Task Theme_endpoints_return_neutral_defaults_and_isolate_owners()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: HeaderOwnerResolver);

		using var activeResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes/active");
		Assert.Equal(HttpStatusCode.OK, activeResp.StatusCode);
		Assert.True(activeResp.Headers.CacheControl?.NoStore);

		var activeJson = await activeResp.Content.ReadAsStringAsync();
		using (var doc = JsonDocument.Parse(activeJson))
		{
			var root = doc.RootElement;
			Assert.False(root.TryGetProperty("ownerId", out _));
			Assert.Equal("Default Dark", root.GetProperty("name").GetString());
			Assert.Equal("dark", root.GetProperty("slug").GetString());
			Assert.Equal("dark", root.GetProperty("baseMode").GetString());
			Assert.True(root.GetProperty("isSystem").GetBoolean());
			Assert.True(root.GetProperty("isActive").GetBoolean());
			Assert.Equal(16, root.GetProperty("tokens").EnumerateObject().Count());
			Assert.Equal("canvas", root.GetProperty("backgroundMode").GetString());
			Assert.Equal("Constellation Mesh", root.GetProperty("canvasScriptName").GetString());
			Assert.NotNull(root.GetProperty("canvasScriptSource").GetString());
		}

		var activeDto = JsonSerializer.Deserialize<ThemeItemDto>(activeJson, WebJson)!;

		var createPayload = new UpsertThemePayload(
			Name: "Ocean Slate",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string> { ["--accent"] = "#0ea5e9" },
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: activeDto.CanvasScriptId,
			CanvasScriptParams: new Dictionary<string, JsonElement> { ["speed"] = JsonSerializer.SerializeToElement(1.5) },
			BackgroundOpacity: 0.9,
			BackgroundBlurPx: 4,
			SurfaceOpacity: 0.82,
			SurfaceBlurPx: 12);

		using var createResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes", JsonSerializer.Serialize(createPayload, WebJson));
		Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
		var created = await createResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		Assert.NotNull(created);
		Assert.Equal($"/api/themes/{created!.Id}", createResp.Headers.Location?.ToString());

		using var activateOtherOwner = await SendAsAsync(host.Client, "bob", HttpMethod.Post, $"/api/themes/{created.Id}/activate");
		Assert.Equal(HttpStatusCode.NotFound, activateOtherOwner.StatusCode);

		using var activateResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, $"/api/themes/{created.Id}/activate");
		Assert.Equal(HttpStatusCode.OK, activateResp.StatusCode);
		var activated = await activateResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		Assert.True(activated!.IsActive);

		using var deleteSystem = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/{activeDto.Id}");
		Assert.Equal(HttpStatusCode.BadRequest, deleteSystem.StatusCode);

		using var deleteCustom = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/{created.Id}");
		Assert.Equal(HttpStatusCode.NoContent, deleteCustom.StatusCode);
	}

	[Fact]
	public async Task Background_and_script_endpoints_support_upload_stream_update_and_delete()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: HeaderOwnerResolver,
			options: new ThemeEndpointOptions { RoutePrefix = "/custom/themes" });

		var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
		using var bgForm = new MultipartFormDataContent();
		var bgContent = new ByteArrayContent(pngBytes);
		bgContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
		bgForm.Add(bgContent, "file", "backdrop.png");

		using var bgUploadReq = new HttpRequestMessage(HttpMethod.Post, "/custom/themes/backgrounds") { Content = bgForm };
		bgUploadReq.Headers.Add("X-Owner", "alice");
		using var bgUploadResp = await host.Client.SendAsync(bgUploadReq);
		Assert.Equal(HttpStatusCode.Created, bgUploadResp.StatusCode);
		var uploaded = await bgUploadResp.Content.ReadFromJsonAsync<BackgroundAssetDto>(WebJson);
		Assert.NotNull(uploaded);
		Assert.Equal($"/custom/themes/backgrounds/{uploaded!.Id}", uploaded.Url);

		using var streamResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, uploaded.Url);
		Assert.Equal(HttpStatusCode.OK, streamResp.StatusCode);
		Assert.Equal("image/png", streamResp.Content.Headers.ContentType?.MediaType);
		Assert.Contains("immutable", streamResp.Headers.CacheControl?.ToString() ?? "", StringComparison.Ordinal);
		Assert.Equal(pngBytes, await streamResp.Content.ReadAsByteArrayAsync());

		using var deleteBgResp = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, uploaded.Url);
		Assert.Equal(HttpStatusCode.NoContent, deleteBgResp.StatusCode);

		var createScriptPayload = new UpsertCanvasScriptPayload("Pulse Grid", "Test pulse", "export default class Pulse {}");
		using var createScriptResp = await SendAsAsync(
			host.Client,
			"alice",
			HttpMethod.Post,
			"/custom/themes/scripts",
			JsonSerializer.Serialize(createScriptPayload, WebJson));
		Assert.Equal(HttpStatusCode.Created, createScriptResp.StatusCode);
		var scriptDto = await createScriptResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		Assert.NotNull(scriptDto);

		var updateScriptPayload = new UpsertCanvasScriptPayload("Pulse Grid v2", "Updated", "export default class PulseV2 {}");
		using var updateScriptResp = await SendAsAsync(
			host.Client,
			"alice",
			HttpMethod.Put,
			$"/custom/themes/scripts/{scriptDto!.Id}",
			JsonSerializer.Serialize(updateScriptPayload, WebJson));
		Assert.Equal(HttpStatusCode.OK, updateScriptResp.StatusCode);
		var updatedScript = await updateScriptResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		Assert.Equal("Pulse Grid v2", updatedScript!.Name);

		using var deleteScriptResp = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/custom/themes/scripts/{scriptDto.Id}");
		Assert.Equal(HttpStatusCode.NoContent, deleteScriptResp.StatusCode);
	}

	[Fact]
	public async Task PublicUrlPrefix_overrides_response_urls_while_keeping_route_prefix()
	{
		var store = new InMemoryThemeStore();
		await using var host = await TestThemeHost.StartAsync(
			store,
			HeaderOwnerResolver,
			new ThemeEndpointOptions
			{
				RoutePrefix = "/proxy/themes",
				PublicUrlPrefix = "/api/themes/",
			});

		using var uploadForm = new MultipartFormDataContent();
		var pngBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
		var fileContent = new ByteArrayContent(pngBytes);
		fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
		uploadForm.Add(fileContent, "file", "bg.png");

		using var uploadReq = new HttpRequestMessage(HttpMethod.Post, "/proxy/themes/backgrounds") { Content = uploadForm };
		uploadReq.Headers.Add("X-Owner", "alice");
		using var uploadResp = await host.Client.SendAsync(uploadReq);
		Assert.Equal(HttpStatusCode.Created, uploadResp.StatusCode);
		var asset = await uploadResp.Content.ReadFromJsonAsync<BackgroundAssetDto>(WebJson);
		Assert.NotNull(asset);
		Assert.Equal($"/api/themes/backgrounds/{asset!.Id}", asset.Url);
		Assert.Equal($"/api/themes/backgrounds/{asset.Id}", uploadResp.Headers.Location?.ToString());

		var createThemePayload = new UpsertThemePayload(
			Name: "Proxy Theme",
			BaseMode: "dark",
			Tokens: new() { ["--accent"] = "#2e70e5" },
			BackgroundMode: "image",
			BackgroundImageId: asset.Id,
			CanvasScriptId: null,
			CanvasScriptParams: null,
			BackgroundOpacity: 0.85,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.86,
			SurfaceBlurPx: 14);
		using var createResp = await SendAsAsync(
			host.Client,
			"alice",
			HttpMethod.Post,
			"/proxy/themes",
			JsonSerializer.Serialize(createThemePayload, WebJson));
		Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
		var theme = await createResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		Assert.NotNull(theme);
		Assert.Equal($"/api/themes/backgrounds/{asset.Id}", theme!.BackgroundImageUrl);
		Assert.Equal($"/api/themes/{theme.Id}", createResp.Headers.Location?.ToString());
	}

	private static ValueTask<string?> HeaderOwnerResolver(HttpContext context) =>
		ValueTask.FromResult(context.Request.Headers.TryGetValue("X-Owner", out var value) ? value.ToString() : null);

	private static Task<HttpResponseMessage> SendAsAsync(
		HttpClient client,
		string owner,
		HttpMethod method,
		string path,
		string? jsonBody = null)
	{
		var request = new HttpRequestMessage(method, path);
		request.Headers.Add("X-Owner", owner);
		if (jsonBody is not null)
		{
			request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
		}

		return client.SendAsync(request);
	}

	private sealed class TestThemeHost : IAsyncDisposable
	{
		private readonly WebApplication app;

		private TestThemeHost(WebApplication app, HttpClient client)
		{
			this.app = app;
			Client = client;
		}

		public HttpClient Client { get; }

		public static async Task<TestThemeHost> StartAsync(
			IThemeStore store,
			ThemeOwnerResolver resolveOwner,
			ThemeEndpointOptions? options = null)
		{
			var builder = WebApplication.CreateSlimBuilder();
			builder.Logging.ClearProviders();
			builder.WebHost.UseUrls("http://127.0.0.1:0");
			builder.Services.AddSingleton(store);

			var app = builder.Build();
			app.MapThemeEndpoints(resolveOwner, options);

			await app.StartAsync();
			var address = app.Services.GetRequiredService<IServer>()
				.Features.Get<IServerAddressesFeature>()!
				.Addresses.Single();

			var client = new HttpClient { BaseAddress = new Uri(address) };
			return new TestThemeHost(app, client);
		}

		public async ValueTask DisposeAsync()
		{
			Client.Dispose();
			await app.StopAsync();
			await app.DisposeAsync();
		}
	}
}
