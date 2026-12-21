using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using Arcmantle.ThemeStudio;

namespace AgentLogbook.Api.Tests;

/// <summary>The external editor bridge for canvas scripts: it exists on the Local API host only, and a save reaches the database and <c>/events</c>.</summary>
public class CanvasScriptEditorRoutesTests
{
	private sealed class FakeLauncher : ICanvasEditorLauncher
	{
		public List<(CanvasEditorKind Editor, string File)> Launches { get; } = [];

		public bool Fail { get; init; }

		public Task LaunchAsync(CanvasEditorKind editor, string folder, string scriptFile, CancellationToken cancellationToken)
		{
			if (Fail)
			{
				throw new CanvasEditorLaunchException("No editor installed.");
			}

			Launches.Add((editor, scriptFile));
			return Task.CompletedTask;
		}
	}

	private sealed class OtherAuthProvider : IAuthProvider
	{
		public object Metadata => new { provider = "other" };

		public bool RequiresLoopback => false;

		public ValueTask<ApiIdentity?> AuthenticateAsync(Microsoft.AspNetCore.Http.HttpContext context) =>
			ValueTask.FromResult<ApiIdentity?>(new ApiIdentity("tenant-x", "alice"));
	}

	private static string TempFolder() => Path.Combine(Path.GetTempPath(), "canvas-routes-" + Guid.NewGuid().ToString("N"));

	private static Task<RunningApiHost> StartAsync(string? folder, ICanvasEditorLauncher? launcher, IAuthProvider? auth = null)
	{
		var stores = new FakeStores();
		stores.Tenant.Returns("ListAsync", new[] { Wire.Read<TenantSummary>("""{"id":"local-editor-user","displayName":"Local Editor User"}""") });
		return ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = auth ?? LocalNoAuthProvider.Enable("editor-user"),
			Stores = stores,
			ThemeStore = new InMemoryThemeStore(),
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
			CanvasScriptsFolder = folder,
			CanvasEditorLauncher = launcher,
		});
	}

	private static async Task<string> CreateScriptAsync(HttpClient client)
	{
		using var response = await client.PostAsJsonAsync("/api/themes/scripts", new { name = "Editor Script", description = "d", sourceTs = "export function render() {}" });
		response.EnsureSuccessStatusCode();
		return JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("id").GetString()!;
	}

	private static StringContent Json(string body) => new(body, Encoding.UTF8, "application/json");

	[Test]
	public async Task The_local_host_writes_the_files_starts_the_editor_and_a_save_reaches_the_database_and_the_event_stream()
	{
		var folder = TempFolder();
		var launcher = new FakeLauncher();
		await using var host = await StartAsync(folder, launcher);
		using var client = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
		try
		{
			var scriptId = await CreateScriptAsync(client);
			using var config = await client.GetAsync("/site-config.json", timeout.Token);
			await Assert.That(JsonElement.Parse(await config.Content.ReadAsStringAsync()).GetProperty("localEditor").GetBoolean()).IsTrue();

			using var events = await client.GetAsync("/events", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
			await using var stream = await events.Content.ReadAsStreamAsync(timeout.Token);
			using var reader = new StreamReader(stream);
			await reader.ReadLineAsync(timeout.Token);
			await reader.ReadLineAsync(timeout.Token);
			await reader.ReadLineAsync(timeout.Token);

			using var open = await client.PostAsync($"/api/themes/scripts/{scriptId}/open-editor", Json("""{"editor":"zed"}"""), timeout.Token);
			await Assert.That(open.StatusCode).IsEqualTo(HttpStatusCode.OK);
			var opened = JsonElement.Parse(await open.Content.ReadAsStringAsync());
			var file = opened.GetProperty("file").GetString()!;
			await Assert.That(file).IsEqualTo(Path.Combine(Path.GetFullPath(folder), $"editor-script-{scriptId.Replace("-", "")[..8]}.ts"));
			await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo("export function render() {}");
			await Assert.That(File.Exists(Path.Combine(folder, "canvas-types.d.ts"))).IsTrue();
			await Assert.That(File.Exists(Path.Combine(folder, "tsconfig.json"))).IsTrue();
			await Assert.That(launcher.Launches.Single()).IsEqualTo((CanvasEditorKind.Zed, file));

			await File.WriteAllTextAsync(file, "export function render() { /* edited in Zed */ }", timeout.Token);

			string? line;
			JsonElement changed = default;
			while ((line = await reader.ReadLineAsync(timeout.Token)) is not null)
			{
				if (line.StartsWith("data: ", StringComparison.Ordinal))
				{
					changed = JsonElement.Parse(line["data: ".Length..]);
					break;
				}
			}

			await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("canvas-script-changed");
			await Assert.That(changed.GetProperty("scriptId").GetString()).IsEqualTo(scriptId);
			using var script = await client.GetAsync($"/api/themes/scripts/{scriptId}", timeout.Token);
			await Assert.That(JsonElement.Parse(await script.Content.ReadAsStringAsync()).GetProperty("sourceTs").GetString()).IsEqualTo("export function render() { /* edited in Zed */ }");
		}
		finally
		{
			Directory.Delete(folder, true);
		}
	}

	[Test]
	public async Task Bad_requests_and_a_failed_launch_get_clear_errors()
	{
		var folder = TempFolder();
		await using var good = await StartAsync(folder, new FakeLauncher());
		await using var failing = await StartAsync(folder, new FakeLauncher { Fail = true });
		using var client = new HttpClient { BaseAddress = good.Url };
		using var failingClient = new HttpClient { BaseAddress = failing.Url };
		try
		{
			var scriptId = await CreateScriptAsync(client);
			using var badEditor = await client.PostAsync($"/api/themes/scripts/{scriptId}/open-editor", Json("""{"editor":"notepad"}"""));
			using var notJson = await client.PostAsync($"/api/themes/scripts/{scriptId}/open-editor", new StringContent("""{"editor":"zed"}""", Encoding.UTF8, "text/plain"));
			using var foreign = new HttpRequestMessage(HttpMethod.Post, $"/api/themes/scripts/{scriptId}/open-editor") { Content = Json("""{"editor":"zed"}""") };
			foreign.Headers.TryAddWithoutValidation("Origin", "http://evil.example");
			using var foreignResponse = await client.SendAsync(foreign);
			await Assert.That(foreignResponse.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
			using var missing = await client.PostAsync($"/api/themes/scripts/{Guid.NewGuid()}/open-editor", Json("""{"editor":"vscode"}"""));
			var failingId = await CreateScriptAsync(failingClient);
			using var failed = await failingClient.PostAsync($"/api/themes/scripts/{failingId}/open-editor", Json("""{"editor":"vscode"}"""));

			await Assert.That(badEditor.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
			await Assert.That(notJson.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
			await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
			await Assert.That(failed.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
			await Assert.That(await failed.Content.ReadAsStringAsync()).Contains("No editor installed.");
		}
		finally
		{
			if (Directory.Exists(folder))
			{
				Directory.Delete(folder, true);
			}
		}
	}

	[Test]
	public async Task A_host_without_a_folder_or_with_another_auth_provider_has_no_bridge_route_and_reports_no_local_editor()
	{
		var folder = TempFolder();
		await using var noFolder = await StartAsync(null, new FakeLauncher());
		await using var otherAuth = await StartAsync(folder, new FakeLauncher(), new OtherAuthProvider());
		foreach (var host in new[] { noFolder, otherAuth })
		{
			using var client = new HttpClient { BaseAddress = host.Url };
			var scriptId = await CreateScriptAsync(client);
			using var open = await client.PostAsync($"/api/themes/scripts/{scriptId}/open-editor", Json("""{"editor":"zed"}"""));
			using var config = await client.GetAsync("/site-config.json");

			await Assert.That(open.StatusCode).IsIn(HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed);
			await Assert.That(JsonElement.Parse(await config.Content.ReadAsStringAsync()).GetProperty("localEditor").GetBoolean()).IsFalse();
		}

		await Assert.That(Directory.Exists(folder)).IsFalse();
	}
}
