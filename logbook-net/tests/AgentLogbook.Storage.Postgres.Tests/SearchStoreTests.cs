using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Search;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class SearchStoreTests
{
	private const string Tenant = "tenant-search";

	private static readonly SearchRequest NoRequest = new("", false, null, null, null, null, null);

	private static SearchRequest Query(string query, params string[] sourceTypes) =>
		new(query, false, null, sourceTypes.Length == 0 ? null : sourceTypes, null, null, null);

	private static async Task<(NpgsqlDataSource Runtime, EntitySummary Initiative)> CreateAsync(string project = "search-a", string tenant = Tenant)
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var runtime = database.Runtime();
		var initiative = await EntityStore.CreateAsync(runtime, tenant, project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Zebra programme" });
		return (runtime, initiative);
	}

	private static async Task<IReadOnlyList<SearchResult>> FindAsync(NpgsqlDataSource runtime, string tenant, string query, params string[] sourceTypes)
	{
		var response = await EntityStore.SearchAsync(runtime, tenant, null, Query(query, sourceTypes));
		await Assert.That(response.State).IsEqualTo("available");
		return response.Results!;
	}

	[Test]
	public async Task Every_source_type_is_found_with_the_navigation_target_of_its_type()
	{
		var (runtime, initiative) = await CreateAsync();
		await using var _ = runtime;
		var issue = await EntityStore.CreateAsync(runtime, Tenant, "search-a", "alice", new CreateEntityRequest { Kind = "issue", Title = "Zebra issue", ParentId = initiative.Id });
		var plan = await EntityStore.CreateAsync(runtime, Tenant, "search-a", "alice", new CreateEntityRequest { Kind = "plan", Title = "Zebra plan", ParentId = initiative.Id });
		var entry = await EntityStore.CreatePlanEntryAsync(runtime, Tenant, "search-a", "alice", new CreatePlanEntryRequest { PlanId = plan.Id, Role = "question", Body = "Where is the zebra?" });
		var comment = await EntityStore.CreateIssueCommentAsync(runtime, Tenant, "search-a", "alice", new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A zebra comment." });
		await EntityStore.UpsertContextAsync(runtime, Tenant, "search-a", "alice", new UpsertContextRequest(initiative.Id, "Zebra context", "About the zebra.", null, null, null));
		await EntityStore.DefineContextTermAsync(runtime, Tenant, "search-a", "alice", new DefineContextTermRequest(initiative.Id, "Zebra", "A striped animal.", null, null, null, null));

		var results = await FindAsync(runtime, Tenant, "zebra");
		var byType = results.GroupBy(result => result.Identity.SourceType).ToDictionary(group => group.Key, group => group.ToList());

		await Assert.That(byType.Keys).IsEquivalentTo(["entity", "plan-entry", "issue-comment", "context", "context-term"]);
		await Assert.That(byType["plan-entry"].Single().NavigationTarget).IsEqualTo(new SearchNavigationTarget("plan-entry", PlanId: plan.Id, EntryId: entry.Id));
		await Assert.That(byType["issue-comment"].Single().NavigationTarget).IsEqualTo(new SearchNavigationTarget("issue-comment", IssueId: issue.Id, CommentId: comment.Id));
		await Assert.That(byType["context"].Single().NavigationTarget).IsEqualTo(new SearchNavigationTarget("context", ScopeRef: initiative.Id));
		await Assert.That(byType["context-term"].Single().NavigationTarget).IsEqualTo(new SearchNavigationTarget("context-term", ScopeRef: initiative.Id, Term: "Zebra"));
		await Assert.That(byType["context-term"].Single().Identity.Reference).StartsWith("TERM_");
		await Assert.That(byType["issue-comment"].Single().Title).IsEqualTo("Zebra issue");
		await Assert.That(byType["entity"].Select(result => result.NavigationTarget.EntityId)).Contains(initiative.Id);
		await Assert.That((await FindAsync(runtime, Tenant, "zebra", "context-term", "issue-comment")).Select(result => result.Identity.SourceType).Distinct().Order()).IsEquivalentTo(["context-term", "issue-comment"]);
	}

	[Test]
	public async Task A_current_project_search_stays_in_its_project_and_a_search_never_crosses_the_tenant()
	{
		var (runtime, firstInitiative) = await CreateAsync("search-a");
		await using var _ = runtime;
		await EntityStore.CreateAsync(runtime, Tenant, "search-b", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Zebra other project" });
		await EntityStore.CreateAsync(runtime, "tenant-other", "search-a", "alice", new CreateEntityRequest { Kind = "initiative", Title = "Zebra other tenant" });

		var all = await FindAsync(runtime, Tenant, "zebra");
		var firstProject = all.Single(result => result.Identity.SourceId == firstInitiative.Id).ProjectId;
		var secondProject = all.Single(result => result.Title == "Zebra other project").ProjectId;
		var inFirst = await EntityStore.SearchAsync(runtime, Tenant, "search-b", new SearchRequest("zebra", true, firstProject, null, null, null, null));
		var inSecond = await EntityStore.SearchAsync(runtime, Tenant, null, new SearchRequest("zebra", true, secondProject, null, null, null, null));
		var inUnknown = await EntityStore.SearchAsync(runtime, Tenant, null, new SearchRequest("zebra", true, "00000000-0000-4000-8000-000000000000", null, null, null, null));
		var inNone = await EntityStore.SearchAsync(runtime, Tenant, null, new SearchRequest("zebra", true, null, null, null, null, null));

		await Assert.That(all.Select(result => result.Title)).IsEquivalentTo(["Zebra programme", "Zebra other project"]);
		await Assert.That(firstProject).IsNotEqualTo(secondProject);
		await Assert.That(inFirst.Results!.Select(result => result.Title)).IsEquivalentTo(["Zebra programme"]);
		await Assert.That(inSecond.Results!.Select(result => result.Title)).IsEquivalentTo(["Zebra other project"]);
		await Assert.That(inUnknown.Results).IsEmpty();
		await Assert.That(inNone.Results).IsEmpty();
		await Assert.That((await FindAsync(runtime, "tenant-other", "zebra")).Select(result => result.Title)).IsEquivalentTo(["Zebra other tenant"]);
		await Assert.That(await FindAsync(runtime, "tenant-empty", "zebra")).IsEmpty();
	}

	[Test]
	public async Task A_deleted_comment_a_forgotten_term_and_a_deleted_entity_are_not_found()
	{
		var (runtime, initiative) = await CreateAsync();
		await using var _ = runtime;
		var issue = await EntityStore.CreateAsync(runtime, Tenant, "search-a", "alice", new CreateEntityRequest { Kind = "issue", Title = "Plain issue", ParentId = initiative.Id });
		var other = await EntityStore.CreateAsync(runtime, Tenant, "search-a", "alice", new CreateEntityRequest { Kind = "issue", Title = "Zebra leaf", ParentId = initiative.Id });
		var comment = await EntityStore.CreateIssueCommentAsync(runtime, Tenant, "search-a", "alice", new CreateIssueCommentRequest { IssueId = issue.Id, Body = "A zebra comment." });
		var term = await EntityStore.DefineContextTermAsync(runtime, Tenant, "search-a", "alice", new DefineContextTermRequest(initiative.Id, "Zebra term", "Striped.", null, null, null, null));
		await Assert.That((await FindAsync(runtime, Tenant, "zebra")).Select(result => result.Identity.SourceType)).Contains("issue-comment").And.Contains("context-term");

		await EntityStore.DeleteIssueCommentAsync(runtime, Tenant, "search-a", "alice", new DeleteIssueCommentRequest(comment.Id, comment.Revision, comment.ContentHash));
		await EntityStore.ForgetContextTermAsync(runtime, Tenant, "search-a", "alice", new ForgetContextTermRequest(initiative.Id, "Zebra term", null, term.Term.Revision, term.Term.ContentHash));
		await EntityStore.DeleteAsync(runtime, Tenant, "search-a", "alice", other.Id);

		var remaining = await FindAsync(runtime, Tenant, "zebra");

		await Assert.That(remaining.Select(result => result.Identity.SourceType)).DoesNotContain("issue-comment").And.DoesNotContain("context-term");
		await Assert.That(remaining.Select(result => result.Identity.SourceId)).DoesNotContain(other.Id).And.Contains(initiative.Id);
	}

	[Test]
	public async Task An_unreadable_request_a_parse_error_and_an_empty_query_are_answers_with_a_state()
	{
		var (runtime, _) = await CreateAsync();
		await using var _ = runtime;

		var unreadable = await EntityStore.SearchAsync(runtime, Tenant, null, null);
		var noScope = await EntityStore.SearchAsync(runtime, Tenant, null, Query("zebra") with { ScopeMissing = true });
		var noScopeButEmpty = await EntityStore.SearchAsync(runtime, Tenant, null, NoRequest with { ScopeMissing = true });
		var parse = await EntityStore.SearchAsync(runtime, Tenant, null, Query("zebra OR"));
		var emptyFilter = await EntityStore.SearchAsync(runtime, Tenant, null, Query("zebra") with { SourceTypes = [] });
		var noMatch = await EntityStore.SearchAsync(runtime, Tenant, null, Query("zzzz", "entity"));

		await Assert.That(unreadable.State).IsEqualTo("operational-error");
		await Assert.That(noScope.State).IsEqualTo("operational-error");
		await Assert.That(noScopeButEmpty.State).IsEqualTo("available");
		await Assert.That(noScopeButEmpty.Results).IsEmpty();
		await Assert.That(parse.State).IsEqualTo("parse-error");
		await Assert.That(parse.Error).IsEqualTo(new SearchQueryParseError("Expected a search term.", 8, 8));
		await Assert.That(emptyFilter.Results).IsEmpty();
		await Assert.That(noMatch.Results).IsEmpty();
	}
}
