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
using ThemeStudio;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

namespace ThemeStudio.Tests;

public sealed class ThemeEndpointsTests
{
	private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

	[Test]
	public async Task Unauthenticated_Requests_Return_401_With_NoStore()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: static _ => ValueTask.FromResult<string?>(null),
			useEmptyBuilder: true);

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
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Unauthorized);
			await Assert.That(response.Headers.CacheControl?.NoStore).IsTrue();

			var body = await response.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
			await Assert.That(body).IsNotNull();
			await Assert.That(string.IsNullOrWhiteSpace(body!.Error)).IsFalse();
		}
	}

	[Test]
	public async Task Theme_Endpoints_Match_Quartermaster_Contract_And_Isolate_Owners()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: HeaderOwnerResolver,
			useEmptyBuilder: true);

		using var activeResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes/active");
		await Assert.That(activeResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(activeResp.Headers.CacheControl?.NoStore).IsTrue();

		var activeJson = await activeResp.Content.ReadAsStringAsync();
		using (var doc = JsonDocument.Parse(activeJson))
		{
			var root = doc.RootElement;
			await Assert.That(root.TryGetProperty("ownerId", out _)).IsFalse();
			await Assert.That(root.GetProperty("name").GetString()).IsEqualTo("Quartermaster Dark");
			await Assert.That(root.GetProperty("slug").GetString()).IsEqualTo("dark");
			await Assert.That(root.GetProperty("baseMode").GetString()).IsEqualTo("dark");
			await Assert.That(root.GetProperty("isSystem").GetBoolean()).IsTrue();
			await Assert.That(root.GetProperty("isActive").GetBoolean()).IsTrue();
			await Assert.That(root.GetProperty("tokens").EnumerateObject().Count()).IsEqualTo(16);
			await Assert.That(root.GetProperty("backgroundMode").GetString()).IsEqualTo("canvas");
			await Assert.That(root.GetProperty("backgroundImageUrl").ValueKind).IsEqualTo(JsonValueKind.Null);
			await Assert.That(root.GetProperty("canvasScriptName").GetString()).IsEqualTo("Constellation Mesh");
			await Assert.That(root.GetProperty("canvasScriptSource").GetString()).IsNotNull();
			await Assert.That(root.TryGetProperty("canvasScriptParams", out _)).IsTrue();
			await Assert.That(root.TryGetProperty("updatedAt", out _)).IsTrue();
		}

		var activeDto = JsonSerializer.Deserialize<ThemeItemDto>(activeJson, WebJson)!;

		using var listResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes");
		await Assert.That(listResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var listed = await listResp.Content.ReadFromJsonAsync<List<ThemeItemDto>>(WebJson);
		await Assert.That(listed).IsNotNull();
		await Assert.That(listed!.Count).IsEqualTo(2);
		await Assert.That(listed.All(t => t.CanvasScriptName is null && t.CanvasScriptSource is null)).IsTrue();

		using var badJsonResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes", "{not-json");
		await Assert.That(badJsonResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var invalidPayload = new UpsertThemePayload("   ", "dark", null, "none", null, null, null, 0.8, 0, 0.8, 10);
		using var emptyNameResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes", JsonSerializer.Serialize(invalidPayload, WebJson));
		await Assert.That(emptyNameResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var createPayload = new UpsertThemePayload(
			Name: "Ocean Slate",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string> { ["--accent"] = "#0ea5e9", ["invalid"] = "ignored" },
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: activeDto.CanvasScriptId,
			CanvasScriptParams: new Dictionary<string, JsonElement>
			{
				["speed"] = JsonSerializer.SerializeToElement(1.5),
			},
			BackgroundOpacity: 0.9,
			BackgroundBlurPx: 4,
			SurfaceOpacity: 0.82,
			SurfaceBlurPx: 12);

		using var createResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes", JsonSerializer.Serialize(createPayload, WebJson));
		await Assert.That(createResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var created = await createResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(created).IsNotNull();
		await Assert.That(createResp.Headers.Location?.ToString()).IsEqualTo($"/api/themes/{created!.Id}");
		await Assert.That(created.Tokens.ContainsKey("--accent")).IsTrue();
		await Assert.That(created.Tokens.ContainsKey("invalid")).IsFalse();

		var updatePayload = createPayload with { Name = "Ocean Slate V2", BackgroundBlurPx = 8 };
		using var updateResp = await SendAsAsync(host.Client, "alice", HttpMethod.Put, $"/api/themes/{created.Id}", JsonSerializer.Serialize(updatePayload, WebJson));
		await Assert.That(updateResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var updated = await updateResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(updated!.Name).IsEqualTo("Ocean Slate V2");
		await Assert.That(updated.CanvasScriptName).IsEqualTo("Constellation Mesh");
		await Assert.That(string.IsNullOrWhiteSpace(updated.CanvasScriptSource)).IsFalse();

		using var activateResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, $"/api/themes/{created.Id}/activate");
		await Assert.That(activateResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var activated = await activateResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(activated!.IsActive).IsTrue();
		await Assert.That(activated.CanvasScriptName).IsEqualTo("Constellation Mesh");

		using var bobPut = await SendAsAsync(host.Client, "bob", HttpMethod.Put, $"/api/themes/{created.Id}", JsonSerializer.Serialize(updatePayload, WebJson));
		await Assert.That(bobPut.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobActivate = await SendAsAsync(host.Client, "bob", HttpMethod.Post, $"/api/themes/{created.Id}/activate");
		await Assert.That(bobActivate.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobDelete = await SendAsAsync(host.Client, "bob", HttpMethod.Delete, $"/api/themes/{created.Id}");
		await Assert.That(bobDelete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobActive = await SendAsAsync(host.Client, "bob", HttpMethod.Get, "/api/themes/active");
		var bobActiveDto = await bobActive.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(bobActiveDto!.Slug).IsEqualTo("dark");

		using var deleteSystemResp = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/{activeDto.Id}");
		await Assert.That(deleteSystemResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var deleteCustomResp = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/{created.Id}");
		await Assert.That(deleteCustomResp.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		using var fallbackActive = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes/active");
		var fallbackDto = await fallbackActive.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(fallbackDto!.Slug).IsEqualTo("dark");
	}

	[Test]
	public async Task Background_Endpoints_Enforce_5MB_Limit_Content_Types_Cache_And_Owner_Isolation()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: HeaderOwnerResolver,
			useEmptyBuilder: true);

		using var nonMultipart = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes/backgrounds", "{}");
		await Assert.That(nonMultipart.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var badTypeResp = await UploadFileAsync(host.Client, "alice", "/api/themes/backgrounds", "notes.txt", "text/plain", [1, 2, 3]);
		await Assert.That(badTypeResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var oversizeBytes = new byte[ThemeLimits.MaxBackgroundImageBytes + 1];
		oversizeBytes[0] = 0x89;
		using var oversizeResp = await UploadFileAsync(host.Client, "alice", "/api/themes/backgrounds", "too-big.png", "image/png", oversizeBytes);
		await Assert.That(oversizeResp.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
		var oversizeError = await oversizeResp.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
		await Assert.That(oversizeError!.Error).Contains("5 MB");

		var exactMaxBytes = new byte[ThemeLimits.MaxBackgroundImageBytes];
		exactMaxBytes[0] = 0x89;
		exactMaxBytes[^1] = 0x42;
		using var uploadResp = await UploadFileAsync(host.Client, "alice", "/api/themes/backgrounds", "wallpaper.png", "image/png", exactMaxBytes);
		await Assert.That(uploadResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var uploaded = await uploadResp.Content.ReadFromJsonAsync<BackgroundAssetDto>(WebJson);
		await Assert.That(uploaded).IsNotNull();
		await Assert.That(uploaded!.FileName).IsEqualTo("wallpaper.png");
		await Assert.That(uploaded.ContentType).IsEqualTo("image/png");
		await Assert.That(uploaded.SizeBytes).IsEqualTo(ThemeLimits.MaxBackgroundImageBytes);
		await Assert.That(uploaded.Url).IsEqualTo($"/api/themes/backgrounds/{uploaded.Id}");
		await Assert.That(uploadResp.Headers.Location?.ToString()).IsEqualTo(uploaded.Url);

		using var listResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes/backgrounds");
		await Assert.That(listResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var list = await listResp.Content.ReadFromJsonAsync<List<BackgroundAssetDto>>(WebJson);
		await Assert.That(list!.Count).IsEqualTo(1);
		await Assert.That(list[0].Id).IsEqualTo(uploaded.Id);

		using var fetchResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, uploaded.Url);
		await Assert.That(fetchResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(fetchResp.Content.Headers.ContentType?.MediaType).IsEqualTo("image/png");
		await Assert.That(fetchResp.Headers.CacheControl?.Private).IsTrue();
		await Assert.That(fetchResp.Headers.CacheControl?.Public).IsFalse();
		await Assert.That(fetchResp.Headers.CacheControl?.ToString()).Contains("max-age=31536000");
		await Assert.That(fetchResp.Headers.CacheControl?.ToString()).Contains("immutable");
		var downloaded = await fetchResp.Content.ReadAsByteArrayAsync();
		await Assert.That(downloaded.Length).IsEqualTo(exactMaxBytes.Length);
		await Assert.That(downloaded[0]).IsEqualTo((byte)0x89);
		await Assert.That(downloaded[^1]).IsEqualTo((byte)0x42);

		using var bobFetch = await SendAsAsync(host.Client, "bob", HttpMethod.Get, uploaded.Url);
		await Assert.That(bobFetch.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobDelete = await SendAsAsync(host.Client, "bob", HttpMethod.Delete, uploaded.Url);
		await Assert.That(bobDelete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var aliceDelete = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, uploaded.Url);
		await Assert.That(aliceDelete.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

		using var fetchAfterDelete = await SendAsAsync(host.Client, "alice", HttpMethod.Get, uploaded.Url);
		await Assert.That(fetchAfterDelete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
	}

	[Test]
	public async Task Canvas_Script_Endpoints_Support_Json_And_Multipart_Upload_And_Enforce_Limits()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: new InMemoryThemeStore(),
			resolveOwner: HeaderOwnerResolver,
			useEmptyBuilder: true);

		using var listResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, "/api/themes/scripts");
		await Assert.That(listResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var listJson = await listResp.Content.ReadAsStringAsync();
		using (var doc = JsonDocument.Parse(listJson))
		{
			await Assert.That(doc.RootElement.GetArrayLength()).IsEqualTo(10);
			await Assert.That(doc.RootElement[0].TryGetProperty("ownerId", out _)).IsFalse();
		}

		var builtInScripts = JsonSerializer.Deserialize<List<CanvasScriptDto>>(listJson, WebJson)!;
		var systemScript = builtInScripts.First(s => s.IsSystem);

		var jsonPayload = new UpsertCanvasScriptPayload("Starfield", "Twinkling stars", "export function render() {}");
		using var jsonCreateResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes/scripts", JsonSerializer.Serialize(jsonPayload, WebJson));
		await Assert.That(jsonCreateResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var jsonCreated = await jsonCreateResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		await Assert.That(jsonCreated!.Name).IsEqualTo("Starfield");
		await Assert.That(jsonCreateResp.Headers.Location?.ToString()).IsEqualTo($"/api/themes/scripts/{jsonCreated.Id}");

		using var getResp = await SendAsAsync(host.Client, "alice", HttpMethod.Get, $"/api/themes/scripts/{jsonCreated.Id}");
		await Assert.That(getResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var fetched = await getResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		await Assert.That(fetched!.SourceTs).IsEqualTo("export function render() {}");

		var tsBytes = Encoding.UTF8.GetBytes("\uFEFFexport function render(frame: any) { frame.ctx.clearRect(0, 0, 1, 1); }");
		using var uploadResp = await UploadFileAsync(host.Client, "alice", "/api/themes/scripts", "neon-grid.ts", "text/typescript", tsBytes);
		await Assert.That(uploadResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var uploaded = await uploadResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		await Assert.That(uploaded!.Name).IsEqualTo("neon-grid");
		await Assert.That(uploaded.Description).IsEqualTo("Uploaded from neon-grid.ts");
		await Assert.That(uploaded.SourceTs.StartsWith("export function", StringComparison.Ordinal)).IsTrue();

		var bomOnlyBytes = Encoding.UTF8.GetBytes("\uFEFF   \n\t ");
		using var bomOnlyResp = await UploadFileAsync(host.Client, "alice", "/api/themes/scripts", "empty.ts", "text/typescript", bomOnlyBytes);
		await Assert.That(bomOnlyResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var oversizeScriptBytes = Encoding.UTF8.GetBytes(new string('a', (int)ThemeLimits.MaxCanvasScriptBytes + 1));
		using var oversizeUpload = await UploadFileAsync(host.Client, "alice", "/api/themes/scripts", "huge.ts", "text/typescript", oversizeScriptBytes);
		await Assert.That(oversizeUpload.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);

		var oversizeJson = new UpsertCanvasScriptPayload("TooBig", null, new string('x', (int)ThemeLimits.MaxCanvasScriptBytes + 1));
		using var oversizeJsonResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/api/themes/scripts", JsonSerializer.Serialize(oversizeJson, WebJson));
		await Assert.That(oversizeJsonResp.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);

		using var oversizePutResp = await SendAsAsync(host.Client, "alice", HttpMethod.Put, $"/api/themes/scripts/{jsonCreated.Id}", JsonSerializer.Serialize(oversizeJson, WebJson));
		await Assert.That(oversizePutResp.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);

		var updatePayload = new UpsertCanvasScriptPayload("Starfield V2", "Brighter stars", "export function render() { return 2; }");
		using var updateResp = await SendAsAsync(host.Client, "alice", HttpMethod.Put, $"/api/themes/scripts/{jsonCreated.Id}", JsonSerializer.Serialize(updatePayload, WebJson));
		await Assert.That(updateResp.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var updated = await updateResp.Content.ReadFromJsonAsync<CanvasScriptDto>(WebJson);
		await Assert.That(updated!.Name).IsEqualTo("Starfield V2");

		using var bobGet = await SendAsAsync(host.Client, "bob", HttpMethod.Get, $"/api/themes/scripts/{jsonCreated.Id}");
		await Assert.That(bobGet.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobPut = await SendAsAsync(host.Client, "bob", HttpMethod.Put, $"/api/themes/scripts/{jsonCreated.Id}", JsonSerializer.Serialize(updatePayload, WebJson));
		await Assert.That(bobPut.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var bobDelete = await SendAsAsync(host.Client, "bob", HttpMethod.Delete, $"/api/themes/scripts/{jsonCreated.Id}");
		await Assert.That(bobDelete.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

		using var deleteSystem = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/scripts/{systemScript.Id}");
		await Assert.That(deleteSystem.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var deleteCustom = await SendAsAsync(host.Client, "alice", HttpMethod.Delete, $"/api/themes/scripts/{jsonCreated.Id}");
		await Assert.That(deleteCustom.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
	}

	[Test]
	public async Task Custom_RoutePrefix_And_Di_Overload_Work()
	{
		await using var host = await TestThemeHost.StartAsync(
			store: null,
			resolveOwner: HeaderOwnerResolver,
			options: new ThemeEndpointOptions { RoutePrefix = "/v2/themes/" },
			useEmptyBuilder: false);

		using var uploadResp = await UploadFileAsync(host.Client, "alice", "/v2/themes/backgrounds", "bg.webp", "image/webp", [1, 2, 3, 4]);
		await Assert.That(uploadResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var bg = await uploadResp.Content.ReadFromJsonAsync<BackgroundAssetDto>(WebJson);
		await Assert.That(bg!.Url).IsEqualTo($"/v2/themes/backgrounds/{bg.Id}");
		await Assert.That(uploadResp.Headers.Location?.ToString()).IsEqualTo(bg.Url);

		var themePayload = new UpsertThemePayload("Custom Prefixed", "light", null, "image", bg.Id, null, null, 0.7, 2, 0.85, 8);
		using var createResp = await SendAsAsync(host.Client, "alice", HttpMethod.Post, "/v2/themes", JsonSerializer.Serialize(themePayload, WebJson));
		await Assert.That(createResp.StatusCode).IsEqualTo(HttpStatusCode.Created);
		var theme = await createResp.Content.ReadFromJsonAsync<ThemeItemDto>(WebJson);
		await Assert.That(theme!.BackgroundImageUrl).IsEqualTo($"/v2/themes/backgrounds/{bg.Id}");
		await Assert.That(createResp.Headers.Location?.ToString()).IsEqualTo($"/v2/themes/{theme.Id}");
	}

	private static ValueTask<string?> HeaderOwnerResolver(HttpContext context)
	{
		var owner = context.Request.Headers["X-Test-Owner"].FirstOrDefault();
		return ValueTask.FromResult<string?>(owner);
	}

	private static async Task<HttpResponseMessage> SendAsAsync(
		HttpClient client,
		string owner,
		HttpMethod method,
		string path,
		string? jsonBody = null)
	{
		using var request = new HttpRequestMessage(method, path);
		request.Headers.Add("X-Test-Owner", owner);
		if (jsonBody is not null)
		{
			request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
		}

		return await client.SendAsync(request);
	}

	private static async Task<HttpResponseMessage> UploadFileAsync(
		HttpClient client,
		string owner,
		string path,
		string fileName,
		string contentType,
		byte[] bytes)
	{
		using var form = new MultipartFormDataContent();
		using var fileContent = new ByteArrayContent(bytes);
		fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
		form.Add(fileContent, "file", fileName);

		using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
		request.Headers.Add("X-Test-Owner", owner);
		return await client.SendAsync(request);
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
			IThemeStore? store,
			ThemeOwnerResolver resolveOwner,
			ThemeEndpointOptions? options = null,
			bool useEmptyBuilder = true)
		{
			WebApplication app;
			if (useEmptyBuilder)
			{
				var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
				builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(kestrel =>
				{
					kestrel.Listen(IPAddress.Loopback, 0);
				});
				builder.Services.AddRoutingCore();
				builder.Logging.SetMinimumLevel(LogLevel.Warning);
				if (store is null)
				{
					builder.Services.AddSingleton<IThemeStore>(new InMemoryThemeStore());
				}

				app = builder.Build();
			}
			else
			{
				var builder = WebApplication.CreateBuilder();
				builder.WebHost.ConfigureKestrel(kestrel =>
				{
					kestrel.Listen(IPAddress.Loopback, 0);
				});
				builder.Logging.SetMinimumLevel(LogLevel.Warning);
				if (store is null)
				{
					builder.Services.AddSingleton<IThemeStore>(new InMemoryThemeStore());
				}

				app = builder.Build();
			}

			if (store is not null)
			{
				app.MapThemeEndpoints(store, resolveOwner, options);
			}
			else
			{
				app.MapThemeEndpoints(resolveOwner, options);
			}

			await app.StartAsync();
			var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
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
