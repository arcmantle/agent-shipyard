using System.Net;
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

public sealed class CanvasScriptEditorEndpointsTests
{
	private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

	[Fact]
	public async Task Unauthenticated_request_returns_401_with_no_store()
	{
		await using var host = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>(null),
			});

		using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/themes/scripts/{Guid.NewGuid()}/open-editor")
		{
			Content = new StringContent("""{"editor":"zed"}""", Encoding.UTF8, "application/json"),
		};

		using var response = await host.Client.SendAsync(request);
		Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
		Assert.True(response.Headers.CacheControl?.NoStore);

		var body = await response.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
		Assert.NotNull(body);
		Assert.False(string.IsNullOrWhiteSpace(body!.Error));
	}

	[Fact]
	public async Task Loopback_enforcement_rejects_non_loopback_host_and_foreign_origin_and_allows_when_disabled()
	{
		await using var strictHost = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("alice"),
			});

		var script = await strictHost.Store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			"Wave", "Test", "export default class Wave {}"));
		var path = $"/api/themes/scripts/{script.Id}/open-editor";

		using (var nonLoopbackHostReq = CreateJsonPost(path, """{"editor":"zed"}"""))
		{
			nonLoopbackHostReq.Headers.Host = "evil.example";
			using var resp = await strictHost.Client.SendAsync(nonLoopbackHostReq);
			Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
			Assert.True(resp.Headers.CacheControl?.NoStore);
			var err = await resp.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
			Assert.False(string.IsNullOrWhiteSpace(err?.Error));
		}

		using (var foreignOriginReq = CreateJsonPost(path, """{"editor":"zed"}"""))
		{
			foreignOriginReq.Headers.Add("Origin", "http://evil.example");
			using var resp = await strictHost.Client.SendAsync(foreignOriginReq);
			Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
		}

		using (var mismatchedPortOriginReq = CreateJsonPost(path, """{"editor":"zed"}"""))
		{
			mismatchedPortOriginReq.Headers.Add("Origin", "http://127.0.0.1:9");
			using var resp = await strictHost.Client.SendAsync(mismatchedPortOriginReq);
			Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
		}

		var matchingOrigin = strictHost.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);
		using (var matchingOriginReq = CreateJsonPost(path, """{"editor":"zed"}"""))
		{
			matchingOriginReq.Headers.Add("Origin", matchingOrigin);
			using var resp = await strictHost.Client.SendAsync(matchingOriginReq);
			Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
		}

		await using var relaxedHost = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("alice"),
				RequireLoopbackOnly = false,
			});

		var relaxedScript = await relaxedHost.Store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			"Wave2", "Test", "export default class Wave2 {}"));
		using (var remoteReq = CreateJsonPost($"/api/themes/scripts/{relaxedScript.Id}/open-editor", """{"editor":"zed"}"""))
		{
			remoteReq.Headers.Host = "remote.example";
			remoteReq.Headers.Add("Origin", "https://remote.example");
			using var resp = await relaxedHost.Client.SendAsync(remoteReq);
			Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
		}
	}

	[Theory]
	[InlineData("text/plain")]
	[InlineData("application/x-www-form-urlencoded")]
	public async Task Non_json_content_type_returns_400(string mediaType)
	{
		await using var host = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("alice"),
			});

		using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/themes/scripts/{Guid.NewGuid()}/open-editor")
		{
			Content = new StringContent("""{"editor":"zed"}""", Encoding.UTF8, mediaType),
		};

		using var response = await host.Client.SendAsync(request);
		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		Assert.True(response.Headers.CacheControl?.NoStore);
		var err = await response.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
		Assert.Contains("application/json", err?.Error ?? "", StringComparison.OrdinalIgnoreCase);
	}

	[Theory]
	[InlineData("""{"editor":"vim"}""")]
	[InlineData("""{"editor":""}""")]
	[InlineData("""{invalid""")]
	public async Task Invalid_editor_kind_or_malformed_json_returns_400(string rawBody)
	{
		await using var host = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("alice"),
			});

		using var request = CreateJsonPost($"/api/themes/scripts/{Guid.NewGuid()}/open-editor", rawBody);
		using var response = await host.Client.SendAsync(request);
		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		var err = await response.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
		Assert.Contains("zed", err?.Error ?? "", StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task Successful_launch_opens_editor_supports_custom_prefix_and_forwards_notify_key()
	{
		await using var host = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				RoutePrefix = "/custom/themes",
				ResolveOwnerAsync = static ctx => ValueTask.FromResult<string?>(ctx.Request.Headers["X-Owner"].ToString()),
				ResolveNotifyKeyAsync = static ctx => ValueTask.FromResult<string?>(ctx.Request.Headers["X-Notify-Key"].ToString()),
			});

		var script = await host.Store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			"Pulse", "Custom", "export default class Pulse {}"));

		var cases = new (string Input, CanvasEditorKind Expected)[]
		{
			("zed", CanvasEditorKind.Zed),
			("vscode", CanvasEditorKind.VsCode),
			("CODE", CanvasEditorKind.VsCode),
		};

		foreach (var (editorInput, expectedKind) in cases)
		{
			using var request = CreateJsonPost($"/custom/themes/scripts/{script.Id}/open-editor", $$"""{"editor":"{{editorInput}}"}""");
			request.Headers.Add("X-Owner", "alice");
			request.Headers.Add("X-Notify-Key", "tenant-alpha");

			using var response = await host.Client.SendAsync(request);
			Assert.Equal(HttpStatusCode.OK, response.StatusCode);
			Assert.True(response.Headers.CacheControl?.NoStore);

			var body = await response.Content.ReadFromJsonAsync<OpenCanvasScriptEditorResponse>(WebJson);
			Assert.NotNull(body);
			Assert.Equal(host.Bridge.Folder, body!.Folder);
			Assert.True(File.Exists(body.File));
			Assert.Equal(expectedKind, host.Launcher.LastEditor);
			Assert.Equal(body.File, host.Launcher.LastScriptFile);
		}

		Assert.All(host.ResolvedNotifyKeys, key => Assert.Equal("tenant-alpha", key));
		Assert.Equal(3, host.ResolvedNotifyKeys.Count);

		await using var diHost = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("  Alice  "),
			},
			useServiceResolution: true);

		var diScript = await diHost.Store.CreateCanvasScriptAsync("Alice", new CanvasScriptUpsertInput(
			"DefaultNotify", "Custom", "export default class DefaultNotify {}"));
		using var diRequest = CreateJsonPost($"/api/themes/scripts/{diScript.Id}/open-editor", """{"editor":"zed"}""");
		using var diResponse = await diHost.Client.SendAsync(diRequest);
		Assert.Equal(HttpStatusCode.OK, diResponse.StatusCode);
		Assert.Equal(["Alice"], diHost.ResolvedNotifyKeys);
	}

	[Fact]
	public async Task Missing_script_returns_404_and_launch_failure_returns_500()
	{
		await using var host = await TestEditorHost.StartAsync(
			options: new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = static _ => ValueTask.FromResult<string?>("alice"),
			},
			shouldThrowOnLaunch: true);

		using (var missingReq = CreateJsonPost($"/api/themes/scripts/{Guid.NewGuid()}/open-editor", """{"editor":"zed"}"""))
		{
			using var missingResp = await host.Client.SendAsync(missingReq);
			Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);
		}

		var script = await host.Store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			"Failing", "Test", "export default class Failing {}"));
		using (var failReq = CreateJsonPost($"/api/themes/scripts/{script.Id}/open-editor", """{"editor":"vscode"}"""))
		{
			using var failResp = await host.Client.SendAsync(failReq);
			Assert.Equal(HttpStatusCode.InternalServerError, failResp.StatusCode);
			var err = await failResp.Content.ReadFromJsonAsync<ThemeErrorDto>(WebJson);
			Assert.Equal("Editor unavailable.", err?.Error);
		}
	}

	private static HttpRequestMessage CreateJsonPost(string path, string json) =>
		new(HttpMethod.Post, path)
		{
			Content = new StringContent(json, Encoding.UTF8, "application/json"),
		};

	private sealed class FakeLauncher : ICanvasEditorLauncher
	{
		public CanvasEditorKind? LastEditor { get; private set; }
		public string? LastFolder { get; private set; }
		public string? LastScriptFile { get; private set; }
		public bool ShouldThrow { get; init; }

		public Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken)
		{
			if (ShouldThrow)
			{
				throw new CanvasEditorLaunchException("Editor unavailable.");
			}

			LastEditor = editor;
			LastFolder = folder;
			LastScriptFile = scriptFile;
			return Task.CompletedTask;
		}
	}

	private sealed class TestEditorHost : IAsyncDisposable
	{
		private readonly WebApplication app;
		private readonly string tempDir;

		private TestEditorHost(
			WebApplication app,
			HttpClient client,
			InMemoryThemeStore store,
			FakeLauncher launcher,
			CanvasScriptEditorBridge bridge,
			string tempDir,
			List<string> resolvedNotifyKeys)
		{
			this.app = app;
			this.tempDir = tempDir;
			Client = client;
			Store = store;
			Launcher = launcher;
			Bridge = bridge;
			ResolvedNotifyKeys = resolvedNotifyKeys;
		}

		public HttpClient Client { get; }
		public InMemoryThemeStore Store { get; }
		public FakeLauncher Launcher { get; }
		public CanvasScriptEditorBridge Bridge { get; }
		public List<string> ResolvedNotifyKeys { get; }

		public static async Task<TestEditorHost> StartAsync(
			CanvasScriptEditorEndpointOptions options,
			bool shouldThrowOnLaunch = false,
			bool useServiceResolution = false)
		{
			var tempDir = Path.Combine(Path.GetTempPath(), $"theme-studio-editor-ep-{Guid.NewGuid():N}");
			var store = new InMemoryThemeStore();
			var launcher = new FakeLauncher { ShouldThrow = shouldThrowOnLaunch };
			var resolvedNotifyKeys = new List<string>();
			var bridge = new CanvasScriptEditorBridge(
				key =>
				{
					resolvedNotifyKeys.Add(key);
					return store;
				},
				launcher,
				tempDir,
				_ => { },
				debounce: TimeSpan.FromMilliseconds(50));

			var builder = WebApplication.CreateSlimBuilder();
			builder.Logging.ClearProviders();
			builder.WebHost.UseUrls("http://127.0.0.1:0");

			if (useServiceResolution)
			{
				builder.Services.AddSingleton(bridge);
			}

			var app = builder.Build();
			if (useServiceResolution)
			{
				app.MapCanvasScriptEditorEndpoints(options);
			}
			else
			{
				app.MapCanvasScriptEditorEndpoints(bridge, options);
			}

			await app.StartAsync();
			var address = app.Services.GetRequiredService<IServer>()
				.Features.Get<IServerAddressesFeature>()!
				.Addresses.Single();

			var client = new HttpClient { BaseAddress = new Uri(address) };
			return new TestEditorHost(app, client, store, launcher, bridge, tempDir, resolvedNotifyKeys);
		}

		public async ValueTask DisposeAsync()
		{
			Client.Dispose();
			await app.StopAsync();
			await app.DisposeAsync();
			await Bridge.DisposeAsync();
			if (Directory.Exists(tempDir))
			{
				Directory.Delete(tempDir, recursive: true);
			}
		}
	}
}
