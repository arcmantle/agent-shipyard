using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class IssueBreakdownStoreTests
{
	private const string Tenant = "tenant-breakdowns";
	private const string Project = "breakdown-project";

	private sealed record Fixture(NpgsqlDataSource Runtime, EntitySummary Initiative);

	private static async Task<Fixture> CreateAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, Project);
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Owner" });
		return new Fixture(runtime, initiative);
	}

	private static JsonObject Issue(string key, string? parentKey = null, params JsonObject[] relations)
	{
		var issue = new JsonObject
		{
			["key"] = key,
			["title"] = $"Issue {key}",
			["outcome"] = "Outcome.",
			["scope"] = new JsonArray("Scope."),
			["workMode"] = "AFK",
			["acceptanceCriteria"] = new JsonArray("Criterion."),
			["relationReferences"] = new JsonArray([.. relations]),
		};
		if (parentKey is not null)
		{
			issue["parentKey"] = parentKey;
		}

		return issue;
	}

	private static Task<IssueBreakdownDraft> Draft(Fixture fixture, params JsonObject[] issues) =>
		EntityStore.CreateIssueBreakdownDraftAsync(
			fixture.Runtime, Tenant, Project, "alice", new CreateIssueBreakdownDraftRequest(fixture.Initiative.Id, new JsonArray([.. issues])));

	private static Task<IssueBreakdownApprovalResult> Approve(Fixture fixture, IssueBreakdownDraft draft, string? digest = null) =>
		EntityStore.ApproveIssueBreakdownDraftAsync(
			fixture.Runtime, Tenant, Project, "alice", new ApproveIssueBreakdownDraftRequest(draft.Id, digest ?? draft.SnapshotDigest));

	private static async Task<int> ChildCountAsync(Fixture fixture) =>
		(await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, Project, fixture.Initiative.Id)).Outgoing.Count;

	[Test]
	public async Task A_later_draft_supersedes_the_active_draft_and_the_latest_read_gives_the_active_one()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;

		var first = await Draft(fixture, Issue("a"));
		var second = await Draft(fixture, Issue("b"));
		var firstAgain = await EntityStore.GetIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, first.Id);
		var latest = await EntityStore.GetLatestIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, fixture.Initiative.Id);

		await Assert.That(firstAgain.Status).IsEqualTo("superseded");
		await Assert.That(latest.Id).IsEqualTo(second.Id);
		await Assert.That(latest.Status).IsEqualTo("active");
		await Assert.That(first.SnapshotDigest).IsNotEqualTo(second.SnapshotDigest);
		await Assert.That(first.SnapshotDigest).IsEqualTo(IssueBreakdownDigest.Compute(fixture.Initiative.Id, fixture.Initiative.Reference, first.Issues));
	}

	[Test]
	public async Task An_approval_creates_the_parent_structure_and_relations_and_repeats_with_the_same_references()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var draft = await Draft(fixture, Issue("first"), Issue("second", "first", new JsonObject { ["relationType"] = "blocks", ["targetKey"] = "first" }));

		var approved = await Approve(fixture, draft);
		var repeated = await Approve(fixture, draft);
		var stored = await EntityStore.GetIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, draft.Id);

		await Assert.That(approved.Status).IsEqualTo("approved");
		await Assert.That(approved.CreatedIssueReferences!.Count).IsEqualTo(2);
		await Assert.That(repeated.CreatedIssueReferences).IsEquivalentTo(approved.CreatedIssueReferences);
		await Assert.That(stored.Status).IsEqualTo("approved");
		await Assert.That(stored.ApprovedAt).IsNotNull();
		await Assert.That(await ChildCountAsync(fixture)).IsEqualTo(1);
	}

	[Test]
	public async Task A_stale_digest_or_a_superseded_draft_creates_nothing_and_returns_the_current_draft()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var old = await Draft(fixture, Issue("old"));
		var current = await Draft(fixture, Issue("current"));

		var superseded = await Approve(fixture, old);
		var wrongDigest = await Approve(fixture, current, new string('0', 64));

		await Assert.That(superseded.Status).IsEqualTo("stale");
		await Assert.That(superseded.Draft!.Id).IsEqualTo(current.Id);
		await Assert.That(wrongDigest.Status).IsEqualTo("stale");
		await Assert.That(await ChildCountAsync(fixture)).IsEqualTo(0);
	}

	[Test]
	public async Task A_failure_while_the_graph_is_created_leaves_no_issue_and_keeps_the_draft_active()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var draft = await Draft(fixture, Issue("first"), Issue("second", null, new JsonObject { ["relationType"] = "blocks", ["targetKey"] = "missing" }));

		var failure = await Assert.ThrowsAsync<EntityException>(() => Approve(fixture, draft));
		var duplicate = await Draft(fixture, Issue("same"), Issue("same"));
		var duplicateFailure = await Assert.ThrowsAsync<EntityException>(() => Approve(fixture, duplicate));
		var orphan = await Draft(fixture, Issue("child", "ghost"));
		var orphanFailure = await Assert.ThrowsAsync<EntityException>(() => Approve(fixture, orphan));
		var stored = await EntityStore.GetIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, orphan.Id);

		await Assert.That(failure!.Message).IsEqualTo("Issue-breakdown draft contains an unresolved relation target for second");
		await Assert.That(duplicateFailure!.Message).IsEqualTo("Issue-breakdown draft contains duplicate issue key: same");
		await Assert.That(orphanFailure!.Message).IsEqualTo("Issue-breakdown draft contains an unknown parent key: ghost");
		await Assert.That(stored.Status).IsEqualTo("active");
		await Assert.That(await ChildCountAsync(fixture)).IsEqualTo(0);
	}

	[Test]
	public async Task A_draft_needs_an_initiative_or_a_user_story_as_its_target_and_a_draft_of_the_project()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var issue = await EntityStore.CreateAsync(fixture.Runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "issue", Title = "Not a target", ParentId = fixture.Initiative.Id });
		var draft = await Draft(fixture, Issue("a"));

		var wrongKind = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.CreateIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, "alice", new CreateIssueBreakdownDraftRequest(issue.Id, new JsonArray(Issue("a")))));
		var missing = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.GetIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, Guid.NewGuid().ToString()));
		var notAnId = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.GetIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, "not-a-uuid"));

		await Assert.That(wrongKind!.Message).IsEqualTo($"Issue-breakdown draft target must be an initiative or user story: {issue.Id}");
		await Assert.That(missing!.Message).IsEqualTo("Issue-breakdown draft not found.");
		await Assert.That(notAnId!.Message).IsEqualTo("Issue-breakdown draft not found.");
		await Assert.That(draft.Status).IsEqualTo("active");
	}

	[Test]
	[Arguments("no-issues")]
	[Arguments("issue-is-null")]
	[Arguments("issue-is-a-string")]
	[Arguments("empty-key")]
	[Arguments("title-is-a-number")]
	[Arguments("missing-outcome")]
	[Arguments("scope-is-a-string")]
	[Arguments("criterion-is-empty")]
	[Arguments("missing-relation-references")]
	[Arguments("relation-is-not-an-object")]
	[Arguments("relation-without-type")]
	[Arguments("relation-target-is-empty")]
	[Arguments("parent-key-is-a-number")]
	[Arguments("plan-entry-id-is-a-number")]
	public async Task A_draft_with_input_that_breaks_the_shape_rules_is_refused_and_keeps_the_active_draft(string fault)
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var kept = await Draft(fixture, Issue("kept"));
		var bad = Issue("bad");
		JsonArray issues = fault switch
		{
			"no-issues" => new JsonArray(),
			"issue-is-null" => new JsonArray(Issue("good"), null),
			"issue-is-a-string" => new JsonArray(Issue("good"), "text"),
			_ => new JsonArray(Mutate(bad, fault)),
		};

		var failure = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.CreateIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, "alice", new CreateIssueBreakdownDraftRequest(fixture.Initiative.Id, issues)));
		var latest = await EntityStore.GetLatestIssueBreakdownDraftAsync(fixture.Runtime, Tenant, Project, fixture.Initiative.Id);

		await Assert.That(failure!.Message).IsEqualTo(fault == "no-issues"
			? "Issue-breakdown input must have a non-empty issues array."
			: $"Issue-breakdown input has an invalid issue at index {(fault is "issue-is-null" or "issue-is-a-string" ? 1 : 0)}.");
		await Assert.That(latest.Id).IsEqualTo(kept.Id);
		await Assert.That(latest.Status).IsEqualTo("active");
	}

	private static JsonObject Mutate(JsonObject issue, string fault)
	{
		switch (fault)
		{
			case "empty-key": issue["key"] = ""; break;
			case "title-is-a-number": issue["title"] = 5; break;
			case "missing-outcome": issue.Remove("outcome"); break;
			case "scope-is-a-string": issue["scope"] = "Scope."; break;
			case "criterion-is-empty": issue["acceptanceCriteria"] = new JsonArray(""); break;
			case "missing-relation-references": issue.Remove("relationReferences"); break;
			case "relation-is-not-an-object": issue["relationReferences"] = new JsonArray("blocks"); break;
			case "relation-without-type": issue["relationReferences"] = new JsonArray(new JsonObject { ["targetKey"] = "a" }); break;
			case "relation-target-is-empty": issue["relationReferences"] = new JsonArray(new JsonObject { ["relationType"] = "blocks", ["targetKey"] = "" }); break;
			case "parent-key-is-a-number": issue["parentKey"] = 1; break;
			case "plan-entry-id-is-a-number": issue["planEntryIds"] = new JsonArray(1); break;
			default: throw new ArgumentOutOfRangeException(nameof(fault), fault, null);
		}

		return issue;
	}
}
