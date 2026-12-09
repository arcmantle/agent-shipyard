using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary><c>POST /api/project-mutation</c> and <c>GET /api/entity-detail</c>, through real HTTP requests. The parity cases compare the results with the TypeScript release; these tests cover what a case cannot hold.</summary>
public class SiteMutationRoutesTests
{
	private static int databaseCounter;

	private static async Task<RunningApiHost> StartAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = $"site_mutation_{Interlocked.Increment(ref databaseCounter)}";
		await using (var admin = new NpgsqlConnection(container.GetConnectionString()))
		{
			await admin.OpenAsync();
			await using var create = new NpgsqlCommand($"CREATE DATABASE {name}", admin);
			await create.ExecuteNonQueryAsync();
		}

		var dataSource = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = name });
		await PostgresSchemaInitializer.InitializeAsync(dataSource);
		return await ApiHost.StartAsync(new ApiHostOptions
		{
			AuthProvider = LocalNoAuthProvider.Enable("site-user"),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});
	}

	private static async Task<JsonElement> RpcAsync(HttpClient client, string method, object parameters, string project)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }),
		};
		request.Headers.Add(RpcWire.ProjectIdentityHeader, project);
		using var response = await client.SendAsync(request);
		return JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("result");
	}

	private static Task<HttpResponseMessage> MutateAsync(HttpClient client, string query, string json) =>
		client.PostAsync($"/api/project-mutation{query}", new StringContent(json, Encoding.UTF8, "application/json"));

	[Test]
	public async Task A_mutation_writes_through_its_method_and_answers_the_event_and_the_result()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Site initiative" }, "site-a");
		var issue = await RpcAsync(client, "createEntity", new { kind = "issue", title = "Site issue", parentId = initiative.GetProperty("id").GetString() }, "site-a");
		var issueId = issue.GetProperty("id").GetString();

		using var response = await MutateAsync(client, "?project=site-a", JsonSerializer.Serialize(new { correlationId = "c-1", method = "updateEntityStatus", @params = new { entityId = issueId, status = "in-progress" } }));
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
		await Assert.That(changed.GetProperty("affectedEntityIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo([issueId]);
		await Assert.That(changed.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo([initiative.GetProperty("id").GetString()]);
		await Assert.That(changed.GetProperty("at").GetString()).Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$");

		var detail = JsonElement.Parse(await client.GetStringAsync($"/api/entity-detail?project=site-a&entity={issueId}"));
		await Assert.That(detail.GetProperty("entity").GetProperty("status").GetString()).IsEqualTo("in-progress");
	}

	[Test]
	public async Task A_mutation_without_a_project_answers_an_event_without_a_project()
	{
		await using var host = await StartAsync();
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
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await MutateAsync(client, string.Empty, json);

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Invalid project mutation request.");
	}

	[Test]
	public async Task A_body_over_five_megabytes_is_HTTP_400_and_a_read_of_the_route_is_HTTP_405()
	{
		await using var host = await StartAsync();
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
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var failed = await MutateAsync(client, string.Empty, JsonSerializer.Serialize(new { correlationId = "c-3", method = "updateEntityStatus", @params = new { entityId = "missing", status = "done" } }));
		using var otherTenant = await MutateAsync(client, "?tenant=another", JsonSerializer.Serialize(new { correlationId = "c-4", method = "createEntity", @params = new { kind = "initiative", title = "Other" } }));

		await Assert.That(failed.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That(await failed.Content.ReadAsStringAsync()).IsEqualTo("Entity not found: missing");
		await Assert.That(otherTenant.StatusCode).IsEqualTo(HttpStatusCode.InternalServerError);
		await Assert.That(await otherTenant.Content.ReadAsStringAsync()).IsEqualTo("Project mutation failed.");
	}

	[Test]
	public async Task A_mutation_event_names_the_scope_of_a_deleted_entity_from_before_the_write()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Site initiative" }, "site-a");
		var issue = await RpcAsync(client, "createEntity", new { kind = "issue", title = "Doomed", parentId = initiative.GetProperty("id").GetString() }, "site-a");

		using var response = await MutateAsync(client, "?project=site-a", JsonSerializer.Serialize(new { correlationId = "c-5", method = "deleteEntity", @params = new { entityId = issue.GetProperty("reference").GetString() } }));
		var changed = JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("event");

		await Assert.That(changed.GetProperty("affectedInitiativeIds").EnumerateArray().Select(id => id.GetString()!)).IsEquivalentTo([initiative.GetProperty("id").GetString()]);
		await Assert.That(changed.GetProperty("affectedEntityKinds").EnumerateArray().Select(kind => kind.GetString()!)).IsEquivalentTo(["issue"]);
	}

	[Test]
	public async Task The_entity_detail_route_answers_unavailable_for_another_project_and_HTTP_400_without_an_entity()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Site initiative" }, "site-a");

		var other = JsonElement.Parse(await client.GetStringAsync($"/api/entity-detail?project=site-b&entity={initiative.GetProperty("id").GetString()}"));
		using var invalid = await client.GetAsync("/api/entity-detail");

		await Assert.That(other.GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(invalid.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await invalid.Content.ReadAsStringAsync()).IsEqualTo("Invalid entity detail request.");
	}
}
