using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres;
using Npgsql;

namespace AgentLogbook.Api.Tests;

/// <summary>The search RPC methods and the search routes of the website, through real HTTP requests. The parity cases compare their answers with the TypeScript release.</summary>
public class SearchRoutesTests
{
	private static int databaseCounter;

	private static async Task<RunningApiHost> StartAsync()
	{
		var container = await ApiPostgresServer.Container();
		var name = $"search_routes_{Interlocked.Increment(ref databaseCounter)}";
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
			AuthProvider = LocalNoAuthProvider.Enable("search-user"),
			DataSource = dataSource,
			ToolVersion = "9.9.9",
			ListenAddress = IPAddress.Loopback,
		});
	}

	private static async Task<JsonElement> RpcAsync(HttpClient client, string method, object parameters)
	{
		using var request = new HttpRequestMessage(HttpMethod.Post, RpcWire.Path)
		{
			Content = JsonContent.Create(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }),
		};
		request.Headers.Add(RpcWire.ProjectIdentityHeader, "search-a");
		using var response = await client.SendAsync(request);
		return JsonElement.Parse(await response.Content.ReadAsStringAsync()).GetProperty("result");
	}

	[Test]
	public async Task The_search_route_reads_the_whole_tenant_whatever_its_project_parameter_and_answers_with_a_line_feed()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		var initiative = await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Zebra programme" });

		using var response = await client.GetAsync("/api/search?query=zebra&scope=all-projects&project=another-project&sourceTypes=entity,context&limit=5");
		var body = await response.Content.ReadAsStringAsync();
		var results = JsonElement.Parse(body).GetProperty("results");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(results.GetArrayLength()).IsEqualTo(1);
		await Assert.That(results[0].GetProperty("identity").GetProperty("sourceId").GetString()).IsEqualTo(initiative.GetProperty("id").GetString());
		await Assert.That(results[0].GetProperty("navigationTarget").GetProperty("type").GetString()).IsEqualTo("entity");
	}

	[Test]
	public async Task A_current_project_scope_uses_the_project_parameter_as_the_project_ID()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Zebra programme" });
		var found = JsonElement.Parse(await client.GetStringAsync("/api/search?query=zebra&scope=all-projects")).GetProperty("results")[0];
		var projectId = found.GetProperty("projectId").GetString();

		var same = JsonElement.Parse(await client.GetStringAsync($"/api/search?query=zebra&scope=current-project&project={projectId}")).GetProperty("results");
		var other = JsonElement.Parse(await client.GetStringAsync("/api/search?query=zebra&scope=current-project&project=search-a")).GetProperty("results");

		await Assert.That(same.GetArrayLength()).IsEqualTo(1);
		await Assert.That(other.GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task The_capability_route_and_the_RPC_methods_report_available_search_with_no_kept_diagnostics()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		await RpcAsync(client, "search", new { query = "zebra", scope = new { type = "all-projects" } });

		var route = JsonElement.Parse(await client.GetStringAsync("/api/search/capability"));
		var capability = await RpcAsync(client, "getSearchCapability", new { });
		var diagnostics = await RpcAsync(client, "getSearchDiagnostics", new { });

		await Assert.That(route.GetProperty("state").GetString()).IsEqualTo("available");
		await Assert.That(capability.GetProperty("state").GetString()).IsEqualTo("available");
		await Assert.That(diagnostics.GetArrayLength()).IsEqualTo(0);
	}

	[Test]
	public async Task A_tenant_other_than_the_login_is_unsupported_on_both_routes_and_a_bad_request_is_HTTP_400()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };

		var search = JsonElement.Parse(await client.GetStringAsync("/api/search?query=zebra&scope=all-projects&tenant=another"));
		var capability = JsonElement.Parse(await client.GetStringAsync("/api/search/capability?tenant=another"));
		using var invalid = await client.GetAsync("/api/search?query=zebra&scope=current-project");
		using var invalidLimit = await client.GetAsync("/api/search?query=zebra&scope=all-projects&limit=101");
		using var invalidType = await client.GetAsync("/api/search?query=zebra&scope=all-projects&sourceTypes=entity,nothing");

		await Assert.That(search.GetProperty("state").GetString()).IsEqualTo("unsupported");
		await Assert.That(capability.GetProperty("state").GetString()).IsEqualTo("unsupported");
		foreach (var response in new[] { invalid, invalidLimit, invalidType })
		{
			await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
			await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Invalid search request.");
		}
	}

	[Test]
	public async Task A_malformed_RPC_search_request_answers_the_state_operational_error_and_not_an_RPC_error()
	{
		await using var host = await StartAsync();
		using var client = new HttpClient { BaseAddress = host.Url };
		await RpcAsync(client, "createEntity", new { kind = "initiative", title = "Zebra programme" });

		var noQuery = await RpcAsync(client, "search", new { scope = new { type = "all-projects" } });
		var noScope = await RpcAsync(client, "search", new { query = "zebra" });
		var parseError = await RpcAsync(client, "search", new { query = "zebra OR", scope = new { type = "all-projects" } });

		await Assert.That(noQuery.GetProperty("state").GetString()).IsEqualTo("operational-error");
		await Assert.That(noScope.GetProperty("state").GetString()).IsEqualTo("operational-error");
		await Assert.That(parseError.GetProperty("state").GetString()).IsEqualTo("parse-error");
		await Assert.That(parseError.GetProperty("error").GetProperty("start").GetInt32()).IsEqualTo(8);
	}
}
