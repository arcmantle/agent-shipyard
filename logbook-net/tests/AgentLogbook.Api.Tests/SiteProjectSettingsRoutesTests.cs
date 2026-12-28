using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.ProjectSettings;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// HTTP tests for the website Project settings and Asana discovery/credential-status routes.
/// </summary>
public class SiteProjectSettingsRoutesTests
{
	private sealed class StubCredentialProvider(
		string? token,
		AsanaCredentialSource source = AsanaCredentialSource.Environment,
		bool environmentConfigured = true,
		bool localFileConfigured = false) : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException("No Asana Personal Access Token is configured."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? source : AsanaCredentialSource.None,
				token is not null && environmentConfigured,
				token is not null && localFileConfigured,
				"/Users/tester/.shipyard/logbook/asana-credentials.json"));
	}

	private sealed class RecordingAsanaHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
	{
		public List<(HttpMethod Method, Uri? Uri)> Requests { get; } = [];

		protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
		{
			Requests.Add((request.Method, request.RequestUri));
			return Task.FromResult(respond(request));
		}
	}

	private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
		new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

	[Test]
	public async Task Project_settings_get_set_asana_and_clear_routes_persist_cached_names_and_reject_secrets()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Product Board","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120900000000001","name":"Todo"},{"gid":"120900000000002","name":"Doing"}]}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});
		using var httpClient = new HttpClient(handler);
		var credProvider = new StubCredentialProvider("test-pat");
		using var asanaClient = new AsanaApiClient(credProvider, httpClient);

		var current = ProjectSettingsDocument.Empty;
		var revision = 0;
		var stores = new FakeStores();
		stores.ProjectSettings
			.On("GetAsync", _ => new ProjectSettingsRecord("proj-1", current, revision, revision == 0 ? null : "2026-12-19T12:00:00.000Z"))
			.On("UpsertAsync", args =>
			{
				current = (ProjectSettingsDocument)args[2]!;
				revision++;
				return new ProjectSettingsRecord("proj-1", current, revision, "2026-12-19T12:01:00.000Z");
			})
			.On("ClearProviderAsync", _ =>
			{
				current = ProjectSettingsDocument.Empty;
				revision++;
				return new ProjectSettingsRecord("proj-1", current, revision, "2026-12-19T12:02:00.000Z");
			});

		await using var host = await TestApi.StartAsync(stores, "site-user", asanaClient: asanaClient, asanaCredentialProvider: credProvider);
		using var client = new HttpClient { BaseAddress = host.Url };

		// Empty GET
		using var initial = await client.GetAsync("/api/project-settings?project=site-a");
		await Assert.That(initial.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(initial.Headers.CacheControl!.NoStore).IsTrue();
		var initialJson = JsonElement.Parse(await initial.Content.ReadAsStringAsync());
		await Assert.That(initialJson.GetProperty("revision").GetInt32()).IsEqualTo(0);

		// Missing project returns unavailable
		var noProject = JsonElement.Parse(await client.GetStringAsync("/api/project-settings"));
		await Assert.That(noProject.GetProperty("kind").GetString()).IsEqualTo("unavailable");

		// Secret field rejected with 422
		using var secretResponse = await client.PostAsJsonAsync(
			"/api/project-settings/asana?project=site-a",
			new { board = "120555666777888", token = "1/secret" });
		await Assert.That(secretResponse.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		var secretError = JsonElement.Parse(await secretResponse.Content.ReadAsStringAsync());
		await Assert.That(secretError.GetProperty("error").GetString()).Contains("secrets");

		// Save with pasted URL + column by GID
		using var savedResponse = await client.PostAsJsonAsync(
			"/api/project-settings/asana?project=site-a",
			new { board = "https://app.asana.com/0/120555666777888/board", defaultColumn = "120900000000002" });
		await Assert.That(savedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var savedJson = JsonElement.Parse(await savedResponse.Content.ReadAsStringAsync());
		var asana = savedJson.GetProperty("settings").GetProperty("externalTrackers").GetProperty("asana");
		await Assert.That(asana.GetProperty("workspaceGid").GetString()).IsEqualTo("120111222333444");
		await Assert.That(asana.GetProperty("workspaceName").GetString()).IsEqualTo("Arcmantle");
		await Assert.That(asana.GetProperty("boardGid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(asana.GetProperty("boardName").GetString()).IsEqualTo("Product Board");
		await Assert.That(asana.GetProperty("defaultColumnGid").GetString()).IsEqualTo("120900000000002");
		await Assert.That(asana.GetProperty("defaultColumnName").GetString()).IsEqualTo("Doing");

		// Clear Asana section
		using var clearedResponse = await client.PostAsJsonAsync(
			"/api/project-settings/clear?project=site-a",
			new { provider = "asana" });
		await Assert.That(clearedResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var clearedJson = JsonElement.Parse(await clearedResponse.Content.ReadAsStringAsync());
		await Assert.That(clearedJson.GetProperty("revision").GetInt32()).IsEqualTo(2);
		await Assert.That(clearedJson.GetProperty("settings").GetProperty("externalTrackers").TryGetProperty("asana", out _)).IsFalse();

		// Non-POST rejected with 405
		using var getOnPost = await client.GetAsync("/api/project-settings/asana?project=site-a");
		await Assert.That(getOnPost.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
	}

	[Test]
	public async Task External_tracker_credential_status_boards_and_sections_routes_work_and_never_expose_tokens()
	{
		const string secretToken = "1/never-expose-this-token";
		using var handler = new RecordingAsanaHandler(request =>
		{
			var path = request.RequestUri!.AbsolutePath;
			if (path.EndsWith("/workspaces", StringComparison.Ordinal))
			{
				return JsonResponse("""{"data":[{"gid":"120111222333444","name":"Arcmantle"}]}""");
			}

			if (path.EndsWith("/projects", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120555666777888","name":"Product Board","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}]}
					""");
			}

			if (path.EndsWith("/projects/120555666777888", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":{"gid":"120555666777888","name":"Product Board","archived":false,"permalink_url":"https://app.asana.com/0/120555666777888","workspace":{"gid":"120111222333444","name":"Arcmantle"}}}
					""");
			}

			if (path.EndsWith("/projects/120555666777888/sections", StringComparison.Ordinal))
			{
				return JsonResponse("""
					{"data":[{"gid":"120900000000001","name":"Todo"},{"gid":"120900000000002","name":"Doing"}]}
					""");
			}

			throw new InvalidOperationException($"Unexpected Asana request: {request.RequestUri}");
		});

		var credProvider = new StubCredentialProvider(secretToken, AsanaCredentialSource.Environment, environmentConfigured: true, localFileConfigured: false);
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(credProvider, httpClient);

		await using var host = await TestApi.StartAsync(new FakeStores(), "site-user", asanaClient: asanaClient, asanaCredentialProvider: credProvider);
		using var client = new HttpClient { BaseAddress = host.Url };

		// Credential status
		using var statusResponse = await client.GetAsync("/api/external-tracker/credential-status");
		var statusBody = await statusResponse.Content.ReadAsStringAsync();
		await Assert.That(statusResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(statusBody).DoesNotContain(secretToken);
		var statusJson = JsonElement.Parse(statusBody);
		await Assert.That(statusJson.GetProperty("configured").GetBoolean()).IsTrue();
		await Assert.That(statusJson.GetProperty("source").GetString()).IsEqualTo("environment");

		// Boards discovery
		using var boardsResponse = await client.GetAsync("/api/external-tracker/boards");
		await Assert.That(boardsResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var boardsJson = JsonElement.Parse(await boardsResponse.Content.ReadAsStringAsync());
		await Assert.That(boardsJson.GetProperty("boards").GetArrayLength()).IsEqualTo(1);
		await Assert.That(boardsJson.GetProperty("boards")[0].GetProperty("name").GetString()).IsEqualTo("Product Board");

		// Sections discovery for pasted URL
		var encodedUrl = Uri.EscapeDataString("https://app.asana.com/1/120111222333444/project/120555666777888/list");
		using var sectionsResponse = await client.GetAsync($"/api/external-tracker/sections?board={encodedUrl}");
		await Assert.That(sectionsResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var sectionsJson = JsonElement.Parse(await sectionsResponse.Content.ReadAsStringAsync());
		await Assert.That(sectionsJson.GetProperty("board").GetProperty("gid").GetString()).IsEqualTo("120555666777888");
		await Assert.That(sectionsJson.GetProperty("sections").GetArrayLength()).IsEqualTo(2);

		// Missing board query returns 400; invalid board returns 422
		using var missingBoard = await client.GetAsync("/api/external-tracker/sections");
		await Assert.That(missingBoard.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		using var invalidBoard = await client.GetAsync("/api/external-tracker/sections?board=not-a-board");
		await Assert.That(invalidBoard.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
	}

	[Test]
	public async Task Local_api_host_reports_credential_status_from_configured_folder_and_environment_provider()
	{
		const string envSecretToken = "1/local-host-env-secret";
		const string fileSecretToken = "1/local-host-file-secret";
		var folderPath = Path.Combine(Path.GetTempPath(), "alog-cred-status-" + Guid.NewGuid().ToString("N"));
		try
		{
			var folder = AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.Resolve(
				name => name == AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.HomeVariable ? folderPath : null,
				folderPath).EnsureExists();
			await new LocalAsanaCredentialProvider(folder).SetLocalTokenAsync(fileSecretToken);

			// Environment variable provided by the LocalApiHost delegate takes precedence over the local file.
			await using (var envHost = await LocalApiHost.StartWithStoresAsync(
				"9.9.9",
				name => name switch
				{
					AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.HomeVariable => folderPath,
					LocalAsanaCredentialProvider.EnvironmentVariableName => envSecretToken,
					_ => null,
				},
				"tester",
				new StoreBackend(new FakeStores())))
			{
				using var client = new HttpClient { BaseAddress = new Uri(envHost.Discovery.Url) };
				using var response = await client.GetAsync("/api/external-tracker/credential-status");
				var body = await response.Content.ReadAsStringAsync();

				await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
				await Assert.That(body).DoesNotContain(envSecretToken);
				await Assert.That(body).DoesNotContain(fileSecretToken);
				var json = JsonElement.Parse(body);
				await Assert.That(json.GetProperty("configured").GetBoolean()).IsTrue();
				await Assert.That(json.GetProperty("source").GetString()).IsEqualTo("environment");
				await Assert.That(json.GetProperty("environmentConfigured").GetBoolean()).IsTrue();
				await Assert.That(json.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
				await Assert.That(json.GetProperty("localFilePath").GetString()).IsEqualTo(folder.AsanaCredentialsFile);
				await envHost.StopAsync();
			}

			// Without the environment variable, both Site route and RPC read the local credential file from the configured folder.
			var fileStores = new FakeStores();
			fileStores.Entity.Returns(nameof(AgentLogbook.Storage.IEntityStore.UpsertUserAsync), null);
			await using (var fileHost = await LocalApiHost.StartWithStoresAsync(
				"9.9.9",
				name => name == AgentLogbook.Core.ShipyardData.ShipyardLogbookFolder.HomeVariable ? folderPath : null,
				"tester",
				new StoreBackend(fileStores)))
			{
				using var client = new HttpClient { BaseAddress = new Uri(fileHost.Discovery.Url) };

				using var siteResponse = await client.GetAsync("/api/external-tracker/credential-status");
				var siteBody = await siteResponse.Content.ReadAsStringAsync();
				await Assert.That(siteResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				await Assert.That(siteBody).DoesNotContain(fileSecretToken);
				var siteJson = JsonElement.Parse(siteBody);
				await Assert.That(siteJson.GetProperty("configured").GetBoolean()).IsTrue();
				await Assert.That(siteJson.GetProperty("source").GetString()).IsEqualTo("localFile");
				await Assert.That(siteJson.GetProperty("environmentConfigured").GetBoolean()).IsFalse();
				await Assert.That(siteJson.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
				await Assert.That(siteJson.GetProperty("localFilePath").GetString()).IsEqualTo(folder.AsanaCredentialsFile);

				using var rpcResponse = await client.PostAsJsonAsync(
					AgentLogbook.Core.Rpc.RpcWire.Path,
					new Dictionary<string, object?>
					{
						["jsonrpc"] = "2.0",
						["id"] = 1,
						["method"] = "getExternalTrackerCredentialStatus",
						["params"] = new { },
					});
				var rpcBody = await rpcResponse.Content.ReadAsStringAsync();
				await Assert.That(rpcResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
				await Assert.That(rpcBody).DoesNotContain(fileSecretToken);
				var rpcResult = JsonElement.Parse(rpcBody).GetProperty("result");
				await Assert.That(rpcResult.GetProperty("configured").GetBoolean()).IsTrue();
				await Assert.That(rpcResult.GetProperty("source").GetString()).IsEqualTo("localFile");
				await Assert.That(rpcResult.GetProperty("environmentConfigured").GetBoolean()).IsFalse();
				await Assert.That(rpcResult.GetProperty("localFileConfigured").GetBoolean()).IsTrue();
				await Assert.That(rpcResult.GetProperty("localFilePath").GetString()).IsEqualTo(folder.AsanaCredentialsFile);

				await fileHost.StopAsync();
			}
		}
		finally
		{
			if (Directory.Exists(folderPath))
			{
				Directory.Delete(folderPath, recursive: true);
			}
		}
	}
}
