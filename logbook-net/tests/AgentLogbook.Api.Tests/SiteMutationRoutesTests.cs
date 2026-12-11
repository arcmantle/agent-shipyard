using System.Net;
using System.Text;
using System.Text.Json;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// <c>POST /api/project-mutation</c> and <c>GET /api/entity-detail</c>, through real HTTP requests on fake stores. The parity cases compare the results with the TypeScript release;
/// these tests cover what a case cannot hold. The scope of a change event comes from the reads that the host makes before and after the write.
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
}
