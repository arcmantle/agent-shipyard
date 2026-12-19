using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Asana;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// HTTP tests for the website External-tracker sync routes under <c>/api/external-tracker</c>.
/// </summary>
public class SiteExternalTrackerRoutesTests
{
	private sealed class StubCredentialProvider(string? token) : IAsanaCredentialProvider
	{
		public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default) =>
			token is not null
				? Task.FromResult(token)
				: Task.FromException<string>(new AsanaCredentialException("No Asana Personal Access Token is configured. Set ASANA_ACCESS_TOKEN or run `alog asana token set`."));

		public Task<AsanaCredentialStatus> GetStatusAsync(CancellationToken cancellationToken = default) =>
			Task.FromResult(new AsanaCredentialStatus(
				token is not null,
				token is not null ? AsanaCredentialSource.Environment : AsanaCredentialSource.None,
				token is not null,
				false,
				"/tmp/asana-credentials.json"));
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

	private static FakeStores InitiativeStores(string project = "site-a")
	{
		var stores = new FakeStores();
		stores.Entity
			.On("ListAsync", arguments => (string?)arguments[1] == project
				? new[] { Wire.Read<EntitySummary>("""{"id":"init-1","reference":"INIT_1","shortReference":"INIT_S1","kind":"initiative"}""") }
				: [])
			.Returns("GetInitiativeBundleAsync", Wire.Read<InitiativeBundle>("""
				{
					"initiative": {"id":"init-1","reference":"INIT_1","shortReference":"INIT_S1","kind":"initiative","title":"Asana Sync","status":"active"},
					"entities": [
						{"id":"iss-1","reference":"ISS_1","shortReference":"ISS_S1","kind":"issue","title":"First issue","status":"done"},
						{"id":"iss-2","reference":"ISS_2","shortReference":"ISS_S2","kind":"issue","title":"Second issue","status":"todo"}
					],
					"relations": []
				}
				"""));
		return stores;
	}

	private static ExternalTrackerLinkRecord SampleLink(
		string parentGid = "1209876543210987",
		string? managedSubtaskId = null,
		string? lastPushAt = null,
		string? lastPushHash = null) => new(
		"link-1",
		"init-1",
		"INIT_1",
		"asana",
		parentGid,
		managedSubtaskId,
		lastPushAt,
		lastPushHash,
		"2026-12-19T00:00:00.000Z",
		"2026-12-19T00:00:00.000Z");

	[Test]
	public async Task Get_link_returns_status_for_selected_project_and_unavailable_for_other_project_or_tenant()
	{
		var stores = InitiativeStores();
		stores.ExternalTrackerLink.Returns("GetAsync", SampleLink(managedSubtaskId: "999000111", lastPushAt: "2026-12-19T01:00:00Z"));
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var ok = await client.GetAsync("/api/external-tracker/link?project=site-a&initiative=init-1");
		var okBody = await ok.Content.ReadAsStringAsync();
		var otherProject = await client.GetStringAsync("/api/external-tracker/link?project=site-b&initiative=init-1");
		var otherTenant = await client.GetStringAsync("/api/external-tracker/link?project=site-a&tenant=another&initiative=init-1");
		using var missing = await client.GetAsync("/api/external-tracker/link?project=site-a");

		await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(ok.Headers.CacheControl!.NoStore).IsTrue();
		var parsed = JsonElement.Parse(okBody);
		await Assert.That(parsed.GetProperty("linked").GetBoolean()).IsTrue();
		await Assert.That(parsed.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");
		await Assert.That(parsed.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("999000111");
		await Assert.That(JsonElement.Parse(otherProject).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}

	[Test]
	public async Task Preview_returns_dry_run_summary_without_calling_asana()
	{
		using var handler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Preview must not call Asana."));
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider(null), httpClient);

		var stores = InitiativeStores();
		stores.ExternalTrackerLink.Returns("GetAsync", (ExternalTrackerLinkRecord?)null);
		await using var host = await TestApi.StartAsync(stores, "site-user", asanaClient: asanaClient);
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/external-tracker/preview?project=site-a&initiative=init-1");
		var parsed = JsonElement.Parse(await response.Content.ReadAsStringAsync());

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(parsed.GetProperty("dryRun").GetBoolean()).IsTrue();
		await Assert.That(parsed.GetProperty("linked").GetBoolean()).IsFalse();
		await Assert.That(parsed.GetProperty("summary").GetProperty("counts").GetProperty("done").GetInt32()).IsEqualTo(1);
		await Assert.That(parsed.GetProperty("summary").GetProperty("counts").GetProperty("remaining").GetInt32()).IsEqualTo(1);
		await Assert.That(parsed.GetProperty("htmlNotes").GetString()).Contains("First issue");
		await Assert.That(handler.Requests).IsEmpty();
	}

	[Test]
	public async Task Link_relink_and_unlink_routes_delegate_to_external_tracker_rpc_and_map_conflict_to_409()
	{
		using var handler = new RecordingAsanaHandler(request =>
		{
			var gid = request.RequestUri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Last();
			return new HttpResponseMessage(HttpStatusCode.OK)
			{
				Content = new StringContent(
					$$$"""{"data":{"gid":"{{{gid}}}","name":"Task {{{gid}}}","completed":false,"permalink_url":"https://app.asana.com/0/1/{{{gid}}}"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var httpClient = new HttpClient(handler);
		using var asanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), httpClient);

		ExternalTrackerLinkRecord? current = null;
		var stores = InitiativeStores();
		stores.ExternalTrackerLink
			.On("GetAsync", _ => current)
			.On("CreateAsync", args =>
			{
				var req = (CreateExternalTrackerLinkRequest)args[2]!;
				current = SampleLink(req.ParentExternalId!);
				return current;
			})
			.On("RelinkAsync", args =>
			{
				var req = (RelinkExternalTrackerLinkRequest)args[2]!;
				current = SampleLink(req.ParentExternalId!);
				return current;
			})
			.On("DeleteAsync", _ =>
			{
				var existed = current is not null;
				current = null;
				return existed;
			});

		await using var host = await TestApi.StartAsync(stores, "site-user", asanaClient: asanaClient);
		using var client = new HttpClient { BaseAddress = host.Url };

		using var linkResponse = await client.PostAsJsonAsync(
			"/api/external-tracker/link?project=site-a",
			new { initiativeId = "init-1", target = "https://app.asana.com/0/111/1209876543210987" });
		await Assert.That(linkResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var linkJson = JsonElement.Parse(await linkResponse.Content.ReadAsStringAsync());
		await Assert.That(linkJson.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210987");

		using var conflictResponse = await client.PostAsJsonAsync(
			"/api/external-tracker/link?project=site-a",
			new { initiativeId = "init-1", target = "1209876543210999" });
		await Assert.That(conflictResponse.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		var conflictJson = JsonElement.Parse(await conflictResponse.Content.ReadAsStringAsync());
		await Assert.That(conflictJson.GetProperty("error").GetString()).Contains("already has a 'asana' External-tracker link");

		using var relinkResponse = await client.PostAsJsonAsync(
			"/api/external-tracker/relink?project=site-a",
			new { initiativeId = "init-1", target = "1209876543210999" });
		await Assert.That(relinkResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var relinkJson = JsonElement.Parse(await relinkResponse.Content.ReadAsStringAsync());
		await Assert.That(relinkJson.GetProperty("link").GetProperty("parentExternalId").GetString()).IsEqualTo("1209876543210999");

		using var unlinkResponse = await client.PostAsJsonAsync(
			"/api/external-tracker/unlink?project=site-a",
			new { initiativeId = "init-1" });
		await Assert.That(unlinkResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var unlinkJson = JsonElement.Parse(await unlinkResponse.Content.ReadAsStringAsync());
		await Assert.That(unlinkJson.GetProperty("unlinked").GetBoolean()).IsTrue();
	}

	[Test]
	public async Task Push_route_reports_recreated_subtask_and_returns_422_when_token_is_missing()
	{
		using var recreateHandler = new RecordingAsanaHandler(request =>
		{
			if (request.Method == HttpMethod.Put)
			{
				return new HttpResponseMessage(HttpStatusCode.NotFound)
				{
					Content = new StringContent("""{"errors":[{"message":"Unknown object"}]}""", Encoding.UTF8, "application/json"),
				};
			}

			return new HttpResponseMessage(HttpStatusCode.Created)
			{
				Content = new StringContent(
					"""{"data":{"gid":"555666777","name":"Logbook Progress: Asana Sync (INIT_1)","completed":false,"permalink_url":"https://app.asana.com/0/1/555666777"}}""",
					Encoding.UTF8,
					"application/json"),
			};
		});
		using var recreateHttpClient = new HttpClient(recreateHandler);
		using var recreateAsanaClient = new AsanaApiClient(new StubCredentialProvider("test-pat"), recreateHttpClient);

		var stores = InitiativeStores();
		stores.ExternalTrackerLink
			.Returns("GetAsync", SampleLink(managedSubtaskId: "444333222"))
			.On("UpdatePushMetadataAsync", args =>
			{
				var req = (UpdateExternalTrackerLinkPushRequest)args[2]!;
				return SampleLink(managedSubtaskId: req.ManagedSubtaskId, lastPushAt: req.LastPushAt, lastPushHash: req.LastPushHash);
			});

		await using var host = await TestApi.StartAsync(stores, "site-user", asanaClient: recreateAsanaClient);
		using var client = new HttpClient { BaseAddress = host.Url };

		using var pushResponse = await client.PostAsJsonAsync(
			"/api/external-tracker/push?project=site-a",
			new { initiativeId = "init-1" });
		await Assert.That(pushResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);
		var pushJson = JsonElement.Parse(await pushResponse.Content.ReadAsStringAsync());
		await Assert.That(pushJson.GetProperty("recreated").GetBoolean()).IsTrue();
		await Assert.That(pushJson.GetProperty("link").GetProperty("managedSubtaskId").GetString()).IsEqualTo("555666777");

		using var missingTokenHandler = new RecordingAsanaHandler(_ => throw new InvalidOperationException("Should not call Asana without token."));
		using var missingTokenHttp = new HttpClient(missingTokenHandler);
		using var missingTokenAsana = new AsanaApiClient(new StubCredentialProvider(null), missingTokenHttp);

		var missingTokenStores = InitiativeStores();
		missingTokenStores.ExternalTrackerLink.Returns("GetAsync", SampleLink());
		await using var missingTokenHost = await TestApi.StartAsync(missingTokenStores, "site-user", asanaClient: missingTokenAsana);
		using var missingTokenClient = new HttpClient { BaseAddress = missingTokenHost.Url };

		using var errorResponse = await missingTokenClient.PostAsJsonAsync(
			"/api/external-tracker/push?project=site-a",
			new { initiativeId = "init-1" });
		await Assert.That(errorResponse.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		var errorJson = JsonElement.Parse(await errorResponse.Content.ReadAsStringAsync());
		await Assert.That(errorJson.GetProperty("error").GetString()).Contains("No Asana Personal Access Token is configured");
	}
}
