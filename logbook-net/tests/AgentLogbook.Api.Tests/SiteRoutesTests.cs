using System.Net;
using System.Text.Json;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Api.Tests;

/// <summary>
/// The website read routes under <c>/api</c>, through real HTTP requests on fake stores. The tests cover
/// the answers, the headers, the parameters that reach the store, and the answer for a record that the selected project does not list.
/// </summary>
public class SiteRoutesTests
{
	private static FakeStores InitiativeStore()
	{
		var stores = new FakeStores();
		stores.Entity
			// A project lists only its own initiatives: another project lists none.
			.On("ListAsync", arguments => (string?)arguments[1] == "site-a"
				? new[] { Wire.Read<EntitySummary>("""{"id":"init-1","reference":"ref-1","shortReference":"s-1","kind":"initiative"}""") }
				: [])
			.Returns("GetInitiativeDetailAsync", Wire.Read<InitiativeDetail>("""{"initiative":{"id":"init-1","title":"Site initiative"}}"""));
		return stores;
	}

	[Test]
	public async Task A_route_answers_the_JSON_of_its_result_with_a_line_feed_and_no_caching()
	{
		var stores = InitiativeStore();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/initiative-detail?project=site-a&initiative=init-1");
		var body = await response.Content.ReadAsStringAsync();

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Content.Headers.ContentType!.ToString()).IsEqualTo("application/json; charset=utf-8");
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		await Assert.That(JsonElement.Parse(body).GetProperty("initiative").GetProperty("title").GetString()).IsEqualTo("Site initiative");
		var read = stores.Entity.Single("GetInitiativeDetailAsync").Arguments;
		await Assert.That(read[0]).IsEqualTo("local-site-user");
		await Assert.That(read[1]).IsEqualTo("site-a");
		await Assert.That(read[2]).IsEqualTo("init-1");
	}

	[Test]
	public async Task A_record_that_the_selected_project_does_not_list_and_a_tenant_other_than_the_login_are_unavailable()
	{
		var stores = InitiativeStore();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var otherProject = await client.GetStringAsync("/api/initiative-detail?project=site-b&initiative=init-1");
		var otherTenant = await client.GetStringAsync("/api/initiative-detail?project=site-a&tenant=another&initiative=init-1");

		await Assert.That(JsonElement.Parse(otherProject).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(stores.Entity.CallsTo("GetInitiativeDetailAsync")).IsEmpty();
	}

	[Test]
	public async Task A_request_without_its_required_parameter_is_HTTP_400_with_a_text_body()
	{
		var stores = new FakeStores();
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/initiative-tab?initiative=x&tab=bogus");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(await response.Content.ReadAsStringAsync()).IsEqualTo("Invalid initiative tab request.");
		await Assert.That(stores.Entity.Calls).IsEmpty();
	}

	[Test]
	public async Task The_project_context_route_asks_for_the_context_directory_of_the_selected_project()
	{
		var stores = new FakeStores();
		stores.Entity.Returns("GetContextDirectoryAsync", Wire.Read<ContextDirectory>("""{"shared":{"key":"shared"},"initiatives":[],"terms":[{"term":"Order","sources":[],"hasSharedSource":true,"hasDuplicates":false,"hasConflictingDefinitions":false}],"duplicateTerms":[]}"""));
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var directory = JsonElement.Parse(await client.GetStringAsync("/api/project-context?project=site-a"));

		await Assert.That(directory.GetProperty("terms")[0].GetProperty("term").GetString()).IsEqualTo("Order");
		await Assert.That(stores.Entity.Single("GetContextDirectoryAsync").Arguments[1]).IsEqualTo("site-a");
	}

	[Test]
	public async Task The_issue_comments_route_asks_for_the_comments_of_an_issue_and_answers_unavailable_for_an_issue_that_the_store_does_not_find()
	{
		var stores = new FakeStores();
		stores.Entity.On("ListIssueCommentsAsync", arguments => (string?)arguments[1] == "site-a"
			? Wire.Read<IssueCommentPage>("""{"comments":[{"id":"c1","body":"Visible note."}],"users":[],"total":1,"nextBefore":null}""")
			: throw new EntityException("Entity not found: issue-1"));
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var own = await client.GetStringAsync("/api/issue-comments?project=site-a&issue=issue-1&before=c9&all=true");
		var other = await client.GetStringAsync("/api/issue-comments?project=site-b&issue=issue-1");
		using var invalid = await client.GetAsync("/api/issue-comments?project=site-a");

		await Assert.That(own).Contains("Visible note.");
		await Assert.That(JsonElement.Parse(other).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That((int)invalid.StatusCode).IsEqualTo(400);
		var request = (ListIssueCommentsRequest)stores.Entity.CallsTo("ListIssueCommentsAsync")[0].Arguments[2]!;
		await Assert.That(request.IssueId).IsEqualTo("issue-1");
		await Assert.That(request.Before).IsEqualTo("c9");
		await Assert.That(request.All).IsTrue();
	}

	[Test]
	public async Task The_plan_entries_route_asks_for_the_entries_of_a_plan_and_rejects_a_request_without_one()
	{
		var stores = new FakeStores();
		stores.Entity.Returns("ListPlanEntryPageAsync", Wire.Read<PlanEntryPage>("""{"entries":[{"id":"e1","body":"Visible question?"}],"total":1,"nextBefore":null}"""));
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var own = await client.GetStringAsync("/api/plan-entries?project=site-a&plan=plan-1");
		var invalid = await client.GetAsync("/api/plan-entries?project=site-a");

		await Assert.That(own).Contains("Visible question?");
		await Assert.That((int)invalid.StatusCode).IsEqualTo(400);
		var request = (ListPlanEntryPageRequest)stores.Entity.Single("ListPlanEntryPageAsync").Arguments[2]!;
		await Assert.That(request.PlanId).IsEqualTo("plan-1");
	}

	private static OrchestrationRunRecord SampleOrchestrationRun(string id = "run-1", string reference = "ORUN_1", string initiativeId = "init-1") =>
		new(
			id,
			reference,
			initiativeId,
			"INIT_1",
			"running",
			false,
			"executing",
			1,
			"Wave 1 active",
			null,
			"dev-laptop",
			"agent-issues",
			"site-user",
			"2026-12-16T15:00:00.000Z",
			"2026-12-16T15:05:00.000Z",
			null,
			null,
			null,
			[
				new OrchestrationSubRunRecord(
					"sub-1",
					"OSUB_1",
					id,
					"builder",
					"iss-1",
					"ISS_1",
					1,
					"running",
					"Building slice",
					"2026-12-16T15:01:00.000Z",
					null),
			]);

	[Test]
	public async Task The_project_orchestration_runs_route_lists_latest_50_runs_and_rejects_invalid_limit()
	{
		var stores = new FakeStores();
		stores.Orchestration.Returns("ListRunsAsync", new[] { SampleOrchestrationRun() });
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		using var response = await client.GetAsync("/api/orchestration/runs?project=site-a");
		var body = await response.Content.ReadAsStringAsync();
		var otherTenant = await client.GetStringAsync("/api/orchestration/runs?project=site-a&tenant=another");
		using var customLimit = await client.GetAsync("/api/orchestration/runs?project=site-a&limit=12");
		using var badLimit = await client.GetAsync("/api/orchestration/runs?project=site-a&limit=0");
		using var hugeLimit = await client.GetAsync("/api/orchestration/runs?project=site-a&limit=201");

		await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(response.Headers.CacheControl!.NoStore).IsTrue();
		await Assert.That(body).EndsWith("\n");
		var parsed = JsonElement.Parse(body);
		await Assert.That(parsed.GetProperty("runs").GetArrayLength()).IsEqualTo(1);
		await Assert.That(parsed.GetProperty("runs")[0].GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(parsed.GetProperty("runs")[0].GetProperty("subRuns")[0].GetProperty("reference").GetString()).IsEqualTo("OSUB_1");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(customLimit.StatusCode).IsEqualTo(HttpStatusCode.OK);
		await Assert.That(badLimit.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(hugeLimit.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var calls = stores.Orchestration.CallsTo("ListRunsAsync");
		await Assert.That(calls.Count).IsEqualTo(2);
		var defaultReq = (ListOrchestrationRunsRequest)calls[0].Arguments[2]!;
		await Assert.That(calls[0].Arguments[1]).IsEqualTo("site-a");
		await Assert.That(defaultReq.InitiativeId).IsNull();
		await Assert.That(defaultReq.Limit).IsEqualTo(50);
		var customReq = (ListOrchestrationRunsRequest)calls[1].Arguments[2]!;
		await Assert.That(customReq.Limit).IsEqualTo(12);
	}

	[Test]
	public async Task The_initiative_orchestration_runs_route_lists_latest_20_runs_for_an_initiative_in_the_selected_project()
	{
		var stores = InitiativeStore();
		stores.Orchestration.Returns("ListRunsAsync", new[] { SampleOrchestrationRun() });
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var own = await client.GetStringAsync("/api/orchestration/initiative-runs?project=site-a&initiative=init-1");
		var otherProject = await client.GetStringAsync("/api/orchestration/initiative-runs?project=site-b&initiative=init-1");
		var otherTenant = await client.GetStringAsync("/api/orchestration/initiative-runs?project=site-a&tenant=another&initiative=init-1");
		using var missing = await client.GetAsync("/api/orchestration/initiative-runs?project=site-a");
		using var badLimit = await client.GetAsync("/api/orchestration/initiative-runs?project=site-a&initiative=init-1&limit=abc");

		var parsed = JsonElement.Parse(own);
		await Assert.That(parsed.GetProperty("runs").GetArrayLength()).IsEqualTo(1);
		await Assert.That(parsed.GetProperty("runs")[0].GetProperty("initiativeId").GetString()).IsEqualTo("init-1");
		await Assert.That(JsonElement.Parse(otherProject).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
		await Assert.That(badLimit.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

		var call = stores.Orchestration.Single("ListRunsAsync");
		await Assert.That(call.Arguments[1]).IsEqualTo("site-a");
		var req = (ListOrchestrationRunsRequest)call.Arguments[2]!;
		await Assert.That(req.InitiativeId).IsEqualTo("init-1");
		await Assert.That(req.Limit).IsEqualTo(20);
	}

	[Test]
	public async Task The_orchestration_run_detail_route_returns_run_details_or_unavailable_when_missing()
	{
		var stores = new FakeStores();
		stores.Orchestration.On("GetRunAsync", arguments => (string)arguments[2]! == "ORUN_1"
			? SampleOrchestrationRun()
			: throw new OrchestrationException($"Orchestration run not found: {arguments[2]}"));
		await using var host = await TestApi.StartAsync(stores, "site-user");
		using var client = new HttpClient { BaseAddress = host.Url };

		var own = await client.GetStringAsync("/api/orchestration/run?project=site-a&run=ORUN_1");
		var notFound = await client.GetStringAsync("/api/orchestration/run?project=site-a&run=ORUN_MISSING");
		var otherTenant = await client.GetStringAsync("/api/orchestration/run?project=site-a&tenant=another&run=ORUN_1");
		using var missing = await client.GetAsync("/api/orchestration/run?project=site-a");

		var parsed = JsonElement.Parse(own);
		await Assert.That(parsed.GetProperty("reference").GetString()).IsEqualTo("ORUN_1");
		await Assert.That(parsed.GetProperty("subRuns")[0].GetProperty("role").GetString()).IsEqualTo("builder");
		await Assert.That(JsonElement.Parse(notFound).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(JsonElement.Parse(otherTenant).GetProperty("kind").GetString()).IsEqualTo("unavailable");
		await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
	}
}
