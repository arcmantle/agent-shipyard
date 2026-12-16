using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// <c>POST /api/project-mutation</c> and <c>GET /api/entity-detail</c>, through real HTTP requests on fake stores.
/// The scope of a change event comes from the reads that the host makes before and after the write.
/// </summary>
public class SiteMutationRoutesTests
{
	private const string Issue = """{"entity":{"id":"issue-1","reference":"ISS1","kind":"issue","title":"Site issue","status":"todo"},"incoming":[{"relationType":"tracks","entity":{"id":"init-1","kind":"initiative"}}]}""";

	private const string Initiative = """{"entity":{"id":"init-1","reference":"INIT1","kind":"initiative","title":"Site initiative"},"incoming":[]}""";

	/// <summary>A store that knows one issue under an initiative. A deleted entity is no longer found.</summary>
	private static FakeStores Store()
	{
		var stores = new FakeStores();
		var deleted = false;
		stores.Entity
			.On("GetDetailsAsync", arguments => (string)arguments[2]! switch
			{
				"issue-1" or "ISS1" when !deleted => Wire.Read<EntityDetails>(Issue),
				"init-1" or "INIT1" => Wire.Read<EntityDetails>(Initiative),
				"new-1" => Wire.Read<EntityDetails>("""{"entity":{"id":"new-1","kind":"initiative"},"incoming":[]}"""),
				var other => throw new EntityException($"Entity not found: {other}"),
			})
			.Returns("ListAsync", new[] { Wire.Read<EntitySummary>("""{"id":"issue-1","reference":"ISS1","shortReference":"S1","kind":"issue"}""") })
			.On("UpdateStatusAsync", arguments => (string)arguments[3]! == "issue-1"
				? Wire.Read<StatusUpdateResult>("""{"entity":{"id":"issue-1","kind":"issue","status":"in-progress"},"previousStatus":"todo"}""")
				: throw new EntityException($"Entity not found: {arguments[3]}"))
			.On("CreateAsync", _ => Wire.Read<EntitySummary>("""{"id":"new-1","kind":"initiative","title":"No project"}"""))
			.On("DeleteAsync", _ =>
			{
				deleted = true;
				return Wire.Read<DeleteResult>("""{"entity":{"id":"issue-1","kind":"issue"},"removed":true}""");
			});
		return stores;
	}

	private static Task<HttpResponseMessage> MutateAsync(HttpClient client, string query, string json) =>
		client.PostAsync($"/api/project-mutation{query}", new StringContent(json, Encoding.UTF8, "application/json"));

	[Test]
	public async Task A_mutation_writes_through_its_method_and_answers_the_event_and_the_result()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await MutateAsync(client, "?project=site-a", JsonSerializer.Serialize(new { correlationId = "c-1", method = "updateEntityStatus", @params = new { entityId = "issue-1", status = "in-progress" } }));
		var body = await response.Content.ReadAsStringAsync();
		var answer = JsonElement.Parse(body);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(answer.GetProperty("result").GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("in-progress");
		var changed = answer.GetProperty("event");
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo("entity");
		await Assert.That(changed.GetProperty("correlationId").GetString()).IsEqualTo("c-1");
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo("site-a");
		await Assert.That(changed.GetProperty("affectsProjectSummary").GetBoolean()).IsTrue();
		await Assert.That(changed.GetProperty("affectedEntityIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo(["issue-1"]);
		await Assert.That(changed.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo(["init-1"]);
		await Assert.That(changed.GetProperty("at").GetString()).Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");
		var write = stores.Entity.Single("UpdateStatusAsync").Arguments;
		await Assert.That(write[0]).IsEqualTo("local-site-user");
		await Assert.That(write[1]).IsEqualTo("site-a");
	}

	[Test]
	public async Task A_mutation_without_a_project_answers_an_event_without_a_project()
	{
		await using var host = await TestApi.StartAsync(Store(), "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await MutateAsync(client, string.Empty, JsonSerializer.Serialize(new { correlationId = "c-2", method = "createEntity", @params = new { kind = "initiative", title = "No project" } }));
		var changed = JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("event");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(changed.TryGetProperty("projectId", out _)).IsFalse();
		await Assert.That(changed.GetProperty("affectedEntityKinds").EnumerateArray().Select(kind => kind.GetString()!)).IsEquivalentTo(["initiative"]);
	}

	[Test]
	[Arguments("not json")]
	[Arguments("[]")]
	[Arguments("{\"method\":\"updateEntity\"}")]
	[Arguments("{\"correlationId\":\"\",\"method\":\"updateEntity\"}")]
	[Arguments("{\"correlationId\":\"c\",\"method\":\"getEntityDetails\"}")]
	[Arguments("{\"correlationId\":\"c\",\"method\":\"noSuchMethod\"}")]
	public async Task A_request_that_is_not_a_known_write_is_HTTP_400_with_a_text_body(string json)
	{
		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await MutateAsync(client, string.Empty, json);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Invalid project mutation request.");
		await Assert.That(stores.Entity.Calls).IsEmpty();
	}

	[Test]
	public async Task A_body_over_five_megabytes_is_HTTP_400_and_a_read_of_the_route_is_HTTP_405()
	{
		await using var host = await TestApi.StartAsync(new FakeStores(), "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var large = await MutateAsync(client, string.Empty, new string(' ', (5 * 1024 * 1024) + 1));
		using var read = await client.GetAsync("/api/project-mutation");

		await Assert.That(large.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await large.Content.ReadAsStringAsync()).IsEqualTo("Request body is too large.");
		await Assert.That(read.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(await read.Content.ReadAsStringAsync()).IsEqualTo("Method Not Allowed");
	}

	[Test]
	public async Task A_failed_method_and_a_tenant_other_than_the_login_are_HTTP_500_with_a_text_body()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var failed = await MutateAsync(client, string.Empty, JsonSerializer.Serialize(new { correlationId = "c-3", method = "updateEntityStatus", @params = new { entityId = "missing", status = "done" } }));
		var writesBeforeOtherTenant = stores.Entity.CallsTo("CreateAsync").Count;
		using var otherTenant = await MutateAsync(client, "?tenant=another", JsonSerializer.Serialize(new { correlationId = "c-4", method = "createEntity", @params = new { kind = "initiative", title = "Other" } }));

		await Assert.That(failed.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That(await failed.Content.ReadAsStringAsync()).IsEqualTo("Entity not found: missing");
		await Assert.That(otherTenant.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That(await otherTenant.Content.ReadAsStringAsync()).IsEqualTo("Project mutation failed.");
		await Assert.That(stores.Entity.CallsTo("CreateAsync").Count).IsEqualTo(writesBeforeOtherTenant);
	}

	[Test]
	public async Task A_mutation_event_names_the_scope_of_a_deleted_entity_from_before_the_write()
	{
		await using var host = await TestApi.StartAsync(Store(), "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await MutateAsync(client, "?project=site-a", JsonSerializer.Serialize(new { correlationId = "c-5", method = "deleteEntity", @params = new { entityId = "ISS1" } }));
		var changed = JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("event");

		await Assert.That(changed.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo(["init-1"]);
		await Assert.That(changed.GetProperty("affectedEntityKinds").EnumerateArray().Select(kind => kind.GetString()!)).IsEquivalentTo(["issue"]);
	}

	[Test]
	public async Task The_entity_detail_route_answers_unavailable_for_an_entity_that_the_project_does_not_list_and_HTTP_400_without_an_entity()
	{
		var stores = Store();
		stores.Entity.On("ListAsync", arguments => (string?)arguments[1] == "site-a"
			? new[] { Wire.Read<EntitySummary>("""{"id":"init-1","reference":"INIT1","shortReference":"I1","kind":"initiative"}""") }
			: []);
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var own = JsonElement.Parse(await client.GetStringAsync("/api/entity-detail?project=site-a&entity=init-1"));
		var other = JsonElement.Parse(await client.GetStringAsync("/api/entity-detail?project=site-b&entity=init-1"));
		using var invalid = await client.GetAsync("/api/entity-detail");

		await Assert.That(own.GetProperty("entity").GetProperty("title").GetString()).IsEqualTo("Site initiative");
		await Assert.That(other.GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await invalid.Content.ReadAsStringAsync()).IsEqualTo("Invalid entity detail request.");
	}

	[Test]
	public async Task The_orchestration_stop_route_stops_a_run_for_any_authenticated_tenant_member_and_broadcasts_a_tenant_scoped_event()
	{
		var stores = Store();
		stores.Orchestration.On("StopRunAsync", arguments =>
		{
			var actor = (string)arguments[2]!;
			var request = (StopOrchestrationRunRequest)arguments[3]!;
			var initiativeId = request.RunId == "ORUN_BETA" ? "init-beta" : "init-1";
			return new OrchestrationRunRecord(
				request.RunId == "ORUN_BETA" ? "run-beta" : "run-1",
				request.RunId!,
				initiativeId,
				request.RunId == "ORUN_BETA" ? "INIT_BETA" : "INIT1",
				request.Status ?? "stopped",
				false,
				"executing",
				1,
				"Wave 1",
				request.StopReason,
				null,
				null,
				"member-1",
				"2026-12-16T15:00:00.000Z",
				"2026-12-16T15:05:00.000Z",
				"2026-12-16T15:06:00.000Z",
				request.EndedBy,
				actor,
				[
					new OrchestrationSubRunRecord(
						"sub-1",
						"OSUB_1",
						request.RunId == "ORUN_BETA" ? "run-beta" : "run-1",
						"builder",
						"issue-1",
						"ISS1",
						1,
						"cancelled",
						"Cancelled",
						"2026-12-16T15:01:00.000Z",
						"2026-12-16T15:06:00.000Z"),
				]);
		});

		var auth = new TokenTenantAuthProvider(new Dictionary<string, ApiIdentity>(StringComparer.Ordinal)
		{
			["token-alpha"] = new("tenant-alpha", "member-2", null),
			["token-beta"] = new("tenant-beta", "beta-user", null),
		});

		await using var host = await TestApi.StartAsync(stores, auth: auth);
		using var alphaClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var betaClient = new HttpClient { BaseAddress = host.Url, Timeout = Timeout.InfiniteTimeSpan };
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

		var (alphaEvents, alphaReader) = await OpenEventsAsync(alphaClient, "token-alpha", timeout.Token);
		using var _alphaEvents = alphaEvents;
		using var _alphaReader = alphaReader;
		var (betaEvents, betaReader) = await OpenEventsAsync(betaClient, "token-beta", timeout.Token);
		using var _betaEvents = betaEvents;
		using var _betaReader = betaReader;

		using var stopRequest = new HttpRequestMessage(HttpMethod.Post, "/api/orchestration/stop?project=site-a")
		{
			Content = new StringContent(
				JsonSerializer.Serialize(new { runId = "ORUN_1", status = "cancelled", stopReason = "Stopped from site", correlationId = "stop-1" }),
				Encoding.UTF8,
				"application/json"),
		};
		stopRequest.Headers.TryAddWithoutValidation("Authorization", "Bearer token-alpha");
		using var response = await alphaClient.SendAsync(stopRequest, timeout.Token);
		var body = await response.Content.ReadAsStringAsync(timeout.Token);
		var answer = JsonElement.Parse(body);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(answer.GetProperty("result").GetProperty("status").GetString()).IsEqualTo("cancelled");
		await Assert.That(answer.GetProperty("result").GetProperty("endedBy").GetString()).IsEqualTo("user");
		await Assert.That(answer.GetProperty("result").GetProperty("stoppedBy").GetString()).IsEqualTo("member-2");
		await Assert.That(answer.GetProperty("result").GetProperty("subRuns")[0].GetProperty("status").GetString()).IsEqualTo("cancelled");

		var changed = answer.GetProperty("event");
		await Assert.That(changed.GetProperty("type").GetString()).IsEqualTo("snapshot-changed");
		await Assert.That(changed.GetProperty("category").GetString()).IsEqualTo("orchestration");
		await Assert.That(changed.GetProperty("correlationId").GetString()).IsEqualTo("stop-1");
		await Assert.That(changed.GetProperty("projectId").GetString()).IsEqualTo("site-a");
		await Assert.That(changed.GetProperty("affectsProjectSummary").GetBoolean()).IsFalse();
		await Assert.That(changed.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo(["init-1"]);

		var stopCall = stores.Orchestration.Single("StopRunAsync");
		await Assert.That(stopCall.Arguments[0]).IsEqualTo("tenant-alpha");
		await Assert.That(stopCall.Arguments[1]).IsEqualTo("site-a");
		await Assert.That(stopCall.Arguments[2]).IsEqualTo("member-2");
		var stopArgs = (StopOrchestrationRunRequest)stopCall.Arguments[3]!;
		await Assert.That(stopArgs.RunId).IsEqualTo("ORUN_1");
		await Assert.That(stopArgs.Status).IsEqualTo("cancelled");
		await Assert.That(stopArgs.StopReason).IsEqualTo("Stopped from site");
		await Assert.That(stopArgs.EndedBy).IsEqualTo("user");

		// Send a sentinel stop for tenant-beta to verify tenant-beta never received tenant-alpha's event.
		using var betaStop = new HttpRequestMessage(HttpMethod.Post, "/api/orchestration/stop?project=site-b")
		{
			Content = new StringContent(JsonSerializer.Serialize(new { runId = "ORUN_BETA", correlationId = "stop-beta" }), Encoding.UTF8, "application/json"),
		};
		betaStop.Headers.TryAddWithoutValidation("Authorization", "Bearer token-beta");
		using var betaStopResponse = await betaClient.SendAsync(betaStop, timeout.Token);
		await Assert.That(betaStopResponse.StatusCode).IsEqualTo(HttpStatusCode.OK);

		var alphaSse = await ReadEventDataAsync(alphaReader, timeout.Token);
		var betaSse = await ReadEventDataAsync(betaReader, timeout.Token);
		await Assert.That(alphaSse.GetProperty("correlationId").GetString()).IsEqualTo("stop-1");
		await Assert.That(alphaSse.GetProperty("category").GetString()).IsEqualTo("orchestration");
		await Assert.That(betaSse.GetProperty("correlationId").GetString()).IsEqualTo("stop-beta");
		await Assert.That(betaSse.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo(["init-beta"]);
	}

	[Test]
	public async Task The_orchestration_stop_route_validates_method_body_tenant_and_maps_domain_errors()
	{
		var stores = new FakeStores();
		stores.Orchestration.On("StopRunAsync", arguments => ((StopOrchestrationRunRequest)arguments[3]!).RunId switch
		{
			"ORUN_CLOSED" => throw new OrchestrationRunClosedError("Orchestration run is already closed.", "run-closed", "ORUN_CLOSED", "completed"),
			var missing => throw new OrchestrationException($"Orchestration run not found: {missing}"),
		});
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var badMethod = await client.GetAsync("/api/orchestration/stop");
		using var badJson = await client.PostAsync("/api/orchestration/stop", new StringContent("not json", Encoding.UTF8, "application/json"));
		using var missingRun = await client.PostAsync("/api/orchestration/stop", new StringContent("{}", Encoding.UTF8, "application/json"));
		using var badStatus = await client.PostAsync("/api/orchestration/stop", new StringContent("""{"runId":"ORUN_1","status":"completed"}""", Encoding.UTF8, "application/json"));
		using var otherTenant = await client.PostAsync("/api/orchestration/stop?tenant=another", new StringContent("""{"runId":"ORUN_1"}""", Encoding.UTF8, "application/json"));
		using var closed = await client.PostAsync("/api/orchestration/stop?project=site-a", new StringContent("""{"runId":"ORUN_CLOSED"}""", Encoding.UTF8, "application/json"));
		using var notFound = await client.PostAsync("/api/orchestration/stop?project=site-a", new StringContent("""{"runId":"ORUN_MISSING"}""", Encoding.UTF8, "application/json"));

		await Assert.That(badMethod.StatusCode).IsEqualTo(HttpStatusCode.MethodNotAllowed);
		await Assert.That(badJson.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(missingRun.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(badStatus.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(otherTenant.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(closed.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
		var closedBody = JsonElement.Parse(await closed.Content.ReadAsStringAsync());
		await Assert.That(closedBody.GetProperty("error").GetString()).IsEqualTo("Orchestration run is already closed.");
		await Assert.That(closedBody.GetProperty("data").GetProperty("orchestrationRunClosed").GetBoolean()).IsTrue();
		await Assert.That(notFound.StatusCode).IsEqualTo(HttpStatusCode.UnprocessableEntity);
		var notFoundBody = JsonElement.Parse(await notFound.Content.ReadAsStringAsync());
		await Assert.That(notFoundBody.GetProperty("error").GetString()).IsEqualTo("Orchestration run not found: ORUN_MISSING");
	}

	private static async Task<(HttpResponseMessage Response, StreamReader Reader)> OpenEventsAsync(HttpClient client, string bearerToken, CancellationToken cancellationToken)
	{
		using var request = new HttpRequestMessage(HttpMethod.Get, "/events");
		request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearerToken}");
		var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
		response.EnsureSuccessStatusCode();
		var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
		await Assert.That(await reader.ReadLineAsync(cancellationToken)).IsEqualTo("retry: 1000");
		var connected = await ReadEventDataAsync(reader, cancellationToken);
		await Assert.That(connected.GetProperty("type").GetString()).IsEqualTo("connected");
		return (response, reader);
	}

	private static async Task<JsonElement> ReadEventDataAsync(StreamReader reader, CancellationToken cancellationToken)
	{
		while (true)
		{
			var line = await reader.ReadLineAsync(cancellationToken)
				?? throw new EndOfStreamException("The /events stream closed before the expected SSE event arrived.");
			if (line.StartsWith("data: ", StringComparison.Ordinal))
			{
				var payload = JsonElement.Parse(line["data: ".Length..]);
				await reader.ReadLineAsync(cancellationToken);
				return payload;
			}
		}
	}

	private sealed class TokenTenantAuthProvider(Dictionary<string, ApiIdentity> identitiesByToken) : IAuthProvider
	{
		public object Metadata => new { provider = "test-tokens" };

		public bool RequiresLoopback => true;

		public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context)
		{
			var header = context.Request.Headers.Authorization.FirstOrDefault();
			const string prefix = "Bearer ";
			return ValueTask.FromResult(header is not null
				&& header.StartsWith(prefix, StringComparison.Ordinal)
				&& identitiesByToken.TryGetValue(header[prefix.Length..], out var identity)
					? identity
					: null);
		}
	}
}
