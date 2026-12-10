using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The website read routes under <c>/api</c>, through real HTTP requests. The parity cases compare their results with the TypeScript release; these tests cover what a case cannot hold.</summary>
public class SiteRoutesTests
{
	private static int databaseCounter;

	private static async Task<RunningApiHost> StartAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = $"site_routes_{Interlocked.Increment(ref databaseCounter)}";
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

	[Test]
	public async Task A_route_answers_the_JSON_of_its_result_with_a_line_feed_and_no_caching()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Site initiative" }, "site-a");

		using var response = await client.GetAsync($"/api/initiative-detail?project=site-a&initiative={initiative.GetProperty("id").GetString()}");
		var body = await response.Content.ReadAsStringAsync();

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(JsonElement.Parse(body).GetProperty("initiative").GetProperty("title").GetString()).IsEqualTo("Site initiative");
	}

	[Test]
	public async Task A_record_of_another_project_and_a_tenant_other_than_the_login_are_unavailable()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Site initiative" }, "site-a");
		var id = initiative.GetProperty("id").GetString();

		var otherProject = await client.GetStringAsync($"/api/initiative-detail?project=site-b&initiative={id}");
		var otherTenant = await client.GetStringAsync($"/api/initiative-detail?project=site-a&tenant=another&initiative={id}");

		await Assert.That(JsonElement.Parse(otherProject).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
	}

	[Test]
	public async Task A_request_without_its_required_parameter_is_HTTP_400_with_a_text_body()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/initiative-tab?initiative=x&tab=bogus");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Invalid initiative tab request.");
	}

	[Test]
	public async Task The_project_context_route_answers_the_context_directory_of_the_selected_project_only()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		await RpcAsync(client, "defineContextTerm", new { term = "Order", definition = "A purchase." }, "site-a");
		await RpcAsync(client, "defineContextTerm", new { term = "Release", definition = "A shipped build." }, "site-b");

		var directory = JsonElement.Parse(await client.GetStringAsync("/api/project-context?project=site-a"));

		await Assert.That(directory.ToString()).Contains("Order");
		await Assert.That(directory.ToString()).DoesNotContain("Release");
	}

	[Test]
	public async Task The_issue_comments_route_answers_the_comments_of_an_issue_of_the_selected_project_only()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var issue = await RpcAsync(client, "createEntity", new { kind = "issue", title = "Commented" }, "site-a");
		var issueId = issue.GetProperty("id").GetString();
		await RpcAsync(client, "createIssueComment", new { issueId, body = "Visible note." }, "site-a");

		var own = await client.GetStringAsync($"/api/issue-comments?project=site-a&issue={issueId}");
		var other = await client.GetStringAsync($"/api/issue-comments?project=site-b&issue={issueId}");

		await Assert.That(own).Contains("Visible note.");
		await Assert.That(JsonElement.Parse(other).GetProperty("kind").GetString()).IsEqualTo("unavailable");
	}

	[Test]
	public async Task The_plan_entries_route_answers_the_entries_of_a_plan_and_rejects_a_request_without_one()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Owner" }, "site-a");
		var plan = await RpcAsync(client, "createEntity", new { kind = "plan", title = "Plan", parentId = initiative.GetProperty("id").GetString() }, "site-a");
		var planId = plan.GetProperty("id").GetString();
		await RpcAsync(client, "createPlanEntry", new { planId, role = "question", body = "Visible question?" }, "site-a");

		var own = await client.GetStringAsync($"/api/plan-entries?project=site-a&plan={planId}");
		var invalid = await client.GetAsync("/api/plan-entries?project=site-a");

		await Assert.That(own).Contains("Visible question?");
		await Assert.That((int)invalid.StatusCode).IsEqualTo(400);
	}
}
