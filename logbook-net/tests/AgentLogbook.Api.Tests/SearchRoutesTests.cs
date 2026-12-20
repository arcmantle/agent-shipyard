using System.Net;
using System.Text.Json;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The search RPC methods and the search routes of the website, through real HTTP requests on fake stores.
/// The tests check the request that the host reads and passes to the store, and the answer of a route. What a search finds is checked in <c>AgentLogbook.Storage.Postgres.Tests</c>.
/// </summary>
public class SearchRoutesTests
{
	private static FakeStores Store()
	{
		var stores = new FakeStores();
		stores.Entity.Returns("SearchAsync", Wire.Read<SearchResponse>(
			"""{"state":"available","results":[{"id":"r1","identity":{"sourceType":"entity","sourceId":"init-1","reference":"ref-1","shortReference":"s-1"},"title":"Zebra programme","projectId":"p-1","projectLabel":"P","updatedAt":"t","navigationTarget":{"type":"entity","entityId":"init-1"},"match":{"field":"title"}}]}"""));
		return stores;
	}

	[Test]
	public async Task The_search_route_reads_the_whole_tenant_whatever_its_project_parameter_and_answers_with_a_line_feed()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "search-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/search?query=zebra&scope=all-projects&project=another-project&sourceTypes=entity,context&limit=5");
		var body = await response.Content.ReadAsStringAsync();
		var results = JsonElement.Parse(body).GetProperty("results");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(results.GetArrayLength()).IsEqualTo(1);
		await Assert.That(results[0].GetProperty("identity").GetProperty("sourceId").GetString()).IsEqualTo("init-1");
		await Assert.That(results[0].GetProperty("navigationTarget").GetProperty("type").GetString()).IsEqualTo("entity");
		var call = stores.Entity.Single("SearchAsync").Arguments;
		var request = (SearchRequest)call[2]!;
		await Assert.That(call[0]).IsEqualTo("local-search-user");
		await Assert.That(call[1]).IsNull();
		await Assert.That(request.Query).IsEqualTo("zebra");
		await Assert.That(request.CurrentProject).IsFalse();
		await Assert.That(request.ProjectId).IsNull();
		await Assert.That(request.SourceTypes).IsEquivalentTo(["entity", "context"]);
		await Assert.That(request.Limit).IsEqualTo(5);
	}

	[Test]
	public async Task A_current_project_scope_uses_the_project_parameter_as_the_project_ID()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "search-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		await client.GetStringAsync("/api/search?query=zebra&scope=current-project&project=p-1");

		var request = (SearchRequest)stores.Entity.Single("SearchAsync").Arguments[2]!;
		await Assert.That(request.CurrentProject).IsTrue();
		await Assert.That(request.CurrentGroup).IsFalse();
		await Assert.That(request.ProjectId).IsEqualTo("p-1");
	}

	[Test]
	public async Task A_current_group_scope_uses_the_project_parameter_as_the_project_ID_on_HTTP_and_RPC()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "search-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var missingProject = await client.GetAsync("/api/search?query=zebra&scope=current-group");
		await client.GetStringAsync("/api/search?query=zebra&scope=current-group&project=p-1");
		await TestApi.ResultAsync(host, "search", new { query = "zebra", scope = new { type = "current-group", projectId = "p-2" } });

		await Assert.That(missingProject.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await missingProject.Content.ReadAsStringAsync()).IsEqualTo("Invalid search request.");
		var requests = stores.Entity.CallsTo("SearchAsync").Select(call => (SearchRequest)call.Arguments[2]!).ToList();
		await Assert.That(requests).Count().IsEqualTo(2);
		await Assert.That(requests[0].CurrentProject).IsFalse();
		await Assert.That(requests[0].CurrentGroup).IsTrue();
		await Assert.That(requests[0].ProjectId).IsEqualTo("p-1");
		await Assert.That(requests[1].CurrentProject).IsFalse();
		await Assert.That(requests[1].CurrentGroup).IsTrue();
		await Assert.That(requests[1].ProjectId).IsEqualTo("p-2");
	}

	[Test]
	public async Task The_capability_route_and_the_RPC_methods_report_available_search_with_no_kept_diagnostics()
	{
		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, "search-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var route = JsonElement.Parse(await client.GetStringAsync("/api/search/capability"));
		var capability = await TestApi.ResultAsync(host, "getSearchCapability", new { });
		var diagnostics = await TestApi.ResultAsync(host, "getSearchDiagnostics", new { });

		await Assert.That(route.GetProperty("state").GetString()).IsEqualTo("available");
		await Assert.That(capability.GetProperty("state").GetString()).IsEqualTo("available");
		await Assert.That(diagnostics.GetArrayLength()).IsEqualTo(0);
		await Assert.That(stores.Entity.Calls).IsEmpty();
	}

	[Test]
	public async Task A_tenant_other_than_the_login_is_unsupported_on_both_routes_and_a_bad_request_is_HTTP_400()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "search-user");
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

		await Assert.That(stores.Entity.Calls).IsEmpty();
	}

	[Test]
	public async Task An_RPC_search_request_that_names_no_query_reaches_the_store_as_no_request_and_a_scope_is_read_as_sent()
	{
		var stores = Store();
		await using var host = await TestApi.StartAsync(stores, "search-user");

		await TestApi.ResultAsync(host, "search", new { scope = new { type = "all-projects" } });
		await TestApi.ResultAsync(host, "search", new { query = "zebra" });
		await TestApi.ResultAsync(host, "search", new { query = "zebra OR", scope = new { type = "current-project", projectId = "p-1" } });

		var requests = stores.Entity.CallsTo("SearchAsync").Select(call => (SearchRequest?)call.Arguments[2]).ToList();
		await Assert.That(requests[0]).IsNull();
		await Assert.That(requests[1]!.ScopeMissing).IsTrue();
		await Assert.That(requests[2]!.Query).IsEqualTo("zebra OR");
		await Assert.That(requests[2]!.CurrentProject).IsTrue();
		await Assert.That(requests[2]!.ProjectId).IsEqualTo("p-1");
	}
}
