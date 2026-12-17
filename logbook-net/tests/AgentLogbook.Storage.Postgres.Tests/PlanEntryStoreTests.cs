using AgentLogbook.Core.Entities;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class PlanEntryStoreTests
{
	private const string Tenant = "tenant-plans";

	private sealed record Fixture(NpgsqlDataSource Runtime, EntitySummary Initiative, EntitySummary Plan, TestDatabase Database);

	private static async Task<Fixture> CreateAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, "other-project");
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Owner" });
		var plan = await EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "plan", Title = "Plan", ParentId = initiative.Id, Body = "## Goal\n\nShip.\n\n## Context\n\nWhy." });
		return new Fixture(runtime, initiative, plan, database);
	}

	private static Task<PlanEntrySummary> Add(Fixture fixture, string role, string body, string? direction = null, string[]? references = null, string[]? supersedes = null) =>
		EntityStore.CreatePlanEntryAsync(
			fixture.Runtime, Tenant, null, "alice",
			new CreatePlanEntryRequest { PlanId = fixture.Plan.Id, Role = role, Body = body, ScopeDirection = direction, ReferencedEntityIds = references, SupersededEntryIds = supersedes });

	private static async Task<string> StatusAsync(Fixture fixture) =>
		(await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id)).Entity.Status;

	private static Task<PlanEntryRecord> Update(Fixture fixture, PlanEntryRecord entry, string body) =>
		EntityStore.UpdatePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new UpdatePlanEntryRequest(entry.Id, body, entry.Revision, entry.ContentHash));

	private static async Task<ProposedPlan> ProposedAsync(Fixture fixture)
	{
		var plan = (await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id)).Entity;
		return PlanProjection.ProjectProposed(plan, await EntityStore.ListPlanEntriesAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id));
	}

	[Test]
	public async Task The_first_entry_of_a_draft_plan_makes_it_in_progress_and_only_the_first()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Assert.That(await StatusAsync(fixture)).IsEqualTo("draft");

		var entry = await Add(fixture, "question", "Which engine?");

		await Assert.That(entry.Revision).IsEqualTo(1);
		await Assert.That(entry.Role).IsEqualTo("question");
		await Assert.That(entry.ScopeDirection).IsNull();
		await Assert.That(entry.Reference).StartsWith("PLAN_ENTRY_");
		await Assert.That(await StatusAsync(fixture)).IsEqualTo("in-progress");
	}

	[Test]
	public async Task An_entry_is_refused_when_its_input_breaks_a_rule()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var messages = new List<string>();
		foreach (var attempt in new Func<Task>[]
		{
			() => Add(fixture, "wish", "Body"),
			() => Add(fixture, "question", "   "),
			() => Add(fixture, "scope", "Body"),
			() => Add(fixture, "scope", "Body", "sideways"),
			() => Add(fixture, "question", "Body", "included"),
			() => Add(fixture, "question", "Body", references: ["ISS404"]),
			() => Add(fixture, "question", "Body", references: [fixture.Initiative.Id, fixture.Initiative.Reference]),
			() => Add(fixture, "question", "Body", supersedes: ["PLAN_ENTRY404"]),
			() => EntityStore.CreatePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new CreatePlanEntryRequest { PlanId = fixture.Initiative.Id, Role = "question", Body = "Body" }),
		})
		{
			messages.Add((await Assert.ThrowsAsync<EntityException>(attempt))!.Message);
		}

		await Assert.That(messages).IsEquivalentTo(
		[
			"Invalid Plan entry role: wish",
			"Plan entry body must not be empty.",
			"Scope Plan entries require a scope direction.",
			"Invalid Plan entry scope direction: sideways",
			"Only scope Plan entries can have a scope direction.",
			"Entity not found: ISS404",
			"Plan entry references contain duplicate entities.",
			"Plan entry not found: PLAN_ENTRY404",
			$"Plan not found: {fixture.Initiative.Id}",
		]);
		await Assert.That(await StatusAsync(fixture)).IsEqualTo("draft");
	}

	[Test]
	public async Task A_decision_supersedes_questions_and_decisions_only_and_each_entry_once()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var question = await Add(fixture, "question", "Which engine?");
		var constraint = await Add(fixture, "constraint", "Keep it small.");

		var wrongRole = await Assert.ThrowsAsync<EntityException>(() => Add(fixture, "decision", "No", supersedes: [constraint.Id]));
		var duplicate = await Assert.ThrowsAsync<EntityException>(() => Add(fixture, "decision", "No", supersedes: [question.Id, question.Reference]));
		var decision = await Add(fixture, "decision", "PostgreSQL", supersedes: [question.Id]);
		var proposed = await ProposedAsync(fixture);

		await Assert.That(wrongRole!.Message).IsEqualTo("A decision can supersede only question or decision Plan entries.");
		await Assert.That(duplicate!.Message).IsEqualTo("Plan entry supersessions contain duplicate entries.");
		await Assert.That(decision.SupersededEntryIds).IsEquivalentTo(new[] { question.Id });
		await Assert.That(proposed.HasActiveQuestions).IsFalse();
	}

	[Test]
	public async Task An_update_needs_the_head_revision_and_hash_and_a_stale_write_reports_the_head()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Add(fixture, "question", "Which engine?");
		var entry = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, created.Id);

		var updated = await Update(fixture, entry, "Use PostgreSQL.");
		var stale = await Assert.ThrowsAsync<PlanEntryConflictError>(() => Update(fixture, entry, "Stale"));
		var wrongHash = await Assert.ThrowsAsync<PlanEntryConflictError>(() =>
			EntityStore.UpdatePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new UpdatePlanEntryRequest(entry.Id, "Body", 2, "0000")));
		var empty = await Assert.ThrowsAsync<EntityException>(() => Update(fixture, updated, "  "));

		await Assert.That(updated.Revision).IsEqualTo(2);
		await Assert.That(updated.Body).IsEqualTo("Use PostgreSQL.");
		await Assert.That(updated.ContentHash).IsNotEqualTo(entry.ContentHash);
		await Assert.That(stale!.ErrorData).IsEquivalentTo(new Dictionary<string, object?> { ["entryId"] = entry.Id, ["currentRevision"] = 2, ["currentContentHash"] = updated.ContentHash });
		await Assert.That(wrongHash!.Message).IsEqualTo($"Stale edit for Plan entry {entry.Id}: current revision is 2.");
		await Assert.That(empty!.Message).IsEqualTo("Plan entry body must not be empty.");
	}

	[Test]
	public async Task A_deleted_entry_keeps_its_row_without_a_body_and_cannot_change_again()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Add(fixture, "question", "Which engine?");
		var entry = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, created.Id);

		var deleted = await EntityStore.DeletePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new DeletePlanEntryRequest(entry.Id, entry.Revision, entry.ContentHash));
		var again = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.DeletePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new DeletePlanEntryRequest(entry.Id, deleted.Revision, deleted.ContentHash)));
		var revive = await Assert.ThrowsAsync<EntityException>(() => Update(fixture, deleted, "Revive"));

		await Assert.That(deleted.Tombstone).IsTrue();
		await Assert.That(deleted.Body).IsNull();
		await Assert.That(deleted.Revision).IsEqualTo(2);
		await Assert.That(again!.Message).IsEqualTo($"Plan entry not found: {entry.Id}");
		await Assert.That(revive!.Message).IsEqualTo($"Plan entry not found: {entry.Id}");
		await Assert.That((await EntityStore.ListPlanEntriesAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id)).Count).IsEqualTo(1);
	}

	[Test]
	public async Task The_history_lists_every_revision_with_its_text_and_tombstone()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Add(fixture, "question", "Which engine?");
		var first = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, created.Id);
		var edited = await Update(fixture, first, "Use PostgreSQL.");
		await EntityStore.DeletePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new DeletePlanEntryRequest(edited.Id, edited.Revision, edited.ContentHash));

		var history = await EntityStore.ListPlanEntryHistoryAsync(fixture.Runtime, Tenant, null, created.Reference);
		var unknown = await EntityStore.ListPlanEntryHistoryAsync(fixture.Runtime, Tenant, null, "PLAN_ENTRY404");

		await Assert.That(history.Select(item => item.TargetRevision)).IsEquivalentTo([1, 2, 3]);
		await Assert.That(history.Select(item => item.Body)).IsEquivalentTo(["Which engine?", "Use PostgreSQL.", "Use PostgreSQL."]);
		await Assert.That(history.Select(item => item.Tombstone)).IsEquivalentTo([false, false, true]);
		await Assert.That(history.All(item => item.HeadRevision == 3 && item.EntryId == created.Id)).IsTrue();
		await Assert.That(unknown).IsEmpty();
	}

	[Test]
	public async Task A_history_with_a_patch_that_cannot_be_applied_gives_the_newer_versions_and_a_statement()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Add(fixture, "question", "One?");
		var first = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, created.Id);
		var second = await Update(fixture, first, "Two.");
		await Update(fixture, second, "Three.");
		await fixture.Database.ExecuteAsync(
			$"UPDATE revision_entries SET patch_format = 99 WHERE record_key = '{RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, created.Id)}' AND revision = 2");

		var history = await EntityStore.ListPlanEntryHistoryAsync(fixture.Runtime, Tenant, null, created.Reference);

		await Assert.That(history.Select(item => item.TargetRevision)).IsEquivalentTo([2, 3]);
		await Assert.That(history.Select(item => item.Body)).IsEquivalentTo(["Two.", "Three."]);
		await Assert.That(history[0].OlderVersionsNote).StartsWith("Revision 1 and older versions are not available");
		await Assert.That(history[1].OlderVersionsNote).IsNull();
	}

	[Test]
	public async Task Links_to_entities_are_idempotent_informs_relations_that_change_the_revision()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var issue = await EntityStore.CreateAsync(fixture.Runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = fixture.Initiative.Id });
		var entry = await Add(fixture, "constraint", "Keep it small.");

		var linked = await EntityStore.LinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(entry.Id, issue.Reference));
		var again = await EntityStore.LinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(entry.Id, issue.Id));
		var details = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, issue.Id);
		var relations = await EntityStore.QueryRelationsAsync(fixture.Runtime, Tenant, null, new QueryEntityRelationsRequest { EntityId = issue.Id });
		var unlinked = await EntityStore.UnlinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(entry.Id, issue.Id));
		var unlinkedAgain = await EntityStore.UnlinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(entry.Id, issue.Id));
		var afterUnlink = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, issue.Id);

		await Assert.That(linked.Created).IsTrue();
		await Assert.That(linked.Relation.Type).IsEqualTo("informs");
		await Assert.That(linked.Relation.FromId).IsEqualTo(entry.Id);
		await Assert.That(linked.Relation.ToId).IsEqualTo(issue.Id);
		await Assert.That(again.Created).IsFalse();
		await Assert.That(details.PlanEntries.Select(item => item.Id)).IsEquivalentTo(new[] { entry.Id });
		await Assert.That(details.PlanEntries[0].ReferencedEntityIds).IsEquivalentTo(new[] { issue.Id });
		await Assert.That(details.PlanEntries[0].Revision).IsEqualTo(2);
		await Assert.That(relations.PlanEntries.Select(item => item.Id)).IsEquivalentTo(new[] { entry.Id });
		await Assert.That(unlinked.Removed).IsTrue();
		await Assert.That(unlinkedAgain.Removed).IsFalse();
		await Assert.That(afterUnlink.PlanEntries).IsEmpty();
		var missing = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.LinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(entry.Id, "ISS404")));
		await Assert.That(missing!.Message).IsEqualTo("Entity not found: ISS404");
	}

	[Test]
	public async Task The_page_holds_fifty_entries_and_a_cursor_leads_to_the_older_ones()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		for (var index = 1; index <= 52; index++)
		{
			await Add(fixture, "consideration", $"Entry {index}");
		}

		var newest = await EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id });
		var older = await EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id, Before = newest.NextBefore });
		var all = await EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id, All = true });
		var invalid = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id, Before = "!!!" }));

		await Assert.That(newest.Entries.Count).IsEqualTo(50);
		await Assert.That(newest.Total).IsEqualTo(52);
		await Assert.That(newest.Entries[^1].Body).IsEqualTo("Entry 52");
		await Assert.That(newest.NextBefore).IsNotNull();
		await Assert.That(older.Entries.Select(entry => entry.Body!)).IsEquivalentTo(["Entry 1", "Entry 2"]);
		await Assert.That(older.NextBefore).IsNull();
		await Assert.That(all.Entries.Count).IsEqualTo(52);
		await Assert.That(all.NextBefore).IsNull();
		await Assert.That(invalid!.Message).IsEqualTo("Invalid Plan entry cursor.");
	}

	[Test]
	public async Task A_question_added_while_the_plan_is_confirmed_never_leaves_a_ready_plan_with_an_active_question()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Add(fixture, "decision", "Use PostgreSQL.");
		var digest = (await ProposedAsync(fixture)).SnapshotDigest;

		var confirm = Task.Run(async () =>
		{
			try
			{
				await EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, digest));
			}
			catch (EntityException)
			{
			}
		});
		var question = Add(fixture, "question", "Which database?");
		await Task.WhenAll(confirm, question);

		var proposed = await ProposedAsync(fixture);
		await Assert.That(proposed.HasActiveQuestions).IsTrue();
		await Assert.That(await StatusAsync(fixture)).IsEqualTo("in-progress");
	}

	[Test]
	public async Task Confirmation_accepts_only_the_digest_of_the_current_state()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Add(fixture, "decision", "Use PostgreSQL.");
		var proposed = await ProposedAsync(fixture);

		var stale = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, new string('0', 64))));
		var confirmed = await EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, proposed.SnapshotDigest));
		var repeated = await EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Reference, proposed.SnapshotDigest));

		await Assert.That(stale!.Message).IsEqualTo($"Plan snapshot is stale: {fixture.Plan.Id}");
		await Assert.That(confirmed.Confirmed).IsTrue();
		await Assert.That(confirmed.PreviousStatus).IsEqualTo("in-progress");
		await Assert.That(confirmed.Entity.Status).IsEqualTo("ready");
		await Assert.That(repeated.Confirmed).IsFalse();
		await Assert.That(repeated.PreviousStatus).IsEqualTo("ready");
	}

	[Test]
	public async Task Confirmation_is_refused_while_a_question_is_active_and_for_a_draft_or_another_kind()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var draftDigest = (await ProposedAsync(fixture)).SnapshotDigest;
		var notReady = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, draftDigest)));
		await Add(fixture, "question", "Which engine?");
		var questionDigest = (await ProposedAsync(fixture)).SnapshotDigest;
		var active = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, questionDigest)));
		var notPlan = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Initiative.Id, "0000")));

		await Assert.That(notReady!.Message).IsEqualTo($"Plan is not ready for confirmation: {fixture.Plan.Id}");
		await Assert.That(active!.Message).IsEqualTo($"Plan has active questions: {fixture.Plan.Id}");
		await Assert.That(notPlan!.Message).IsEqualTo($"Plan not found: {fixture.Initiative.Id}");
	}

	[Test]
	public async Task A_ready_plan_reopens_when_an_active_entry_is_added_changed_or_deleted_but_not_when_references_change()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Add(fixture, "decision", "Use PostgreSQL.");
		var issue = await EntityStore.CreateAsync(fixture.Runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = fixture.Initiative.Id });
		async Task Confirm() => await EntityStore.ConfirmPlanAsync(
			fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, (await ProposedAsync(fixture)).SnapshotDigest));

		await Confirm();
		await EntityStore.LinkPlanEntryEntityAsync(fixture.Runtime, Tenant, null, "alice", new PlanEntryLinkRequest(created.Id, issue.Id));
		var afterLink = await StatusAsync(fixture);
		var entry = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, created.Id);
		await Update(fixture, entry, "Use SQLite.");
		var afterUpdate = await StatusAsync(fixture);
		await Confirm();
		var added = await Add(fixture, "consideration", "Extra");
		var afterAdd = await StatusAsync(fixture);
		await Confirm();
		await EntityStore.DeletePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new DeletePlanEntryRequest(added.Id, added.Revision, added.ContentHash));
		var afterDelete = await StatusAsync(fixture);

		await Assert.That(afterLink).IsEqualTo("ready");
		await Assert.That(afterUpdate).IsEqualTo("in-progress");
		await Assert.That(afterAdd).IsEqualTo("in-progress");
		await Assert.That(afterDelete).IsEqualTo("in-progress");
	}

	[Test]
	public async Task Plan_coverage_comes_from_the_issues_that_the_active_entries_reference()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var issue = await EntityStore.CreateAsync(fixture.Runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Issue", ParentId = fixture.Initiative.Id });
		var other = await EntityStore.CreateAsync(fixture.Runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = "issue", Title = "Other", ParentId = fixture.Initiative.Id });
		await EntityStore.UpdateStatusAsync(
			fixture.Runtime, Tenant, null, "alice", issue.Id, "done",
			System.Text.Json.JsonElement.Parse("{\"state\":\"available\",\"repositoryIdentity\":\"r\",\"commitSha\":\"abc\",\"branch\":\"main\",\"dirty\":false,\"capturedAt\":\"2026-01-01T00:00:00.000Z\",\"calculatedVersion\":{\"state\":\"available\",\"version\":\"1.2.0\"}}"));
		var before = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id);
		var covering = await Add(fixture, "constraint", "Covers the issue.", references: [issue.Id]);
		await Add(fixture, "constraint", "Covers another issue.", references: [other.Id]);
		var covered = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id);
		var bundle = await EntityStore.GetInitiativeBundleAsync(fixture.Runtime, Tenant, null, fixture.Initiative.Id);
		var entry = await EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, covering.Id);
		await EntityStore.DeletePlanEntryAsync(fixture.Runtime, Tenant, null, "alice", new DeletePlanEntryRequest(entry.Id, entry.Revision, entry.ContentHash));
		var afterDelete = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, null, fixture.Plan.Id);

		var expected = new VersionCoverage("available", "1.2.0", 1, "2026-01-01T00:00:00.000Z");
		await Assert.That(before.VersionCoverage).IsEmpty();
		await Assert.That(covered.VersionCoverage).IsEquivalentTo([expected]);
		await Assert.That(bundle.VersionCoverage).IsEquivalentTo([expected]);
		await Assert.That(afterDelete.VersionCoverage).IsEmpty();
	}

	[Test]
	public async Task A_plan_entry_of_another_project_is_not_found()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var entry = await Add(fixture, "question", "Which engine?");

		var otherProject = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, "other-project", entry.Id));
		var unknown = await Assert.ThrowsAsync<EntityException>(() => EntityStore.GetPlanEntryAsync(fixture.Runtime, Tenant, null, "PLAN_ENTRY404"));

		await Assert.That(otherProject!.Message).IsEqualTo($"Plan entry not found: {entry.Id}");
		await Assert.That(unknown!.Message).IsEqualTo("Plan entry not found: PLAN_ENTRY404");
	}

	[Test]
	public async Task The_entries_of_a_plan_of_another_project_are_not_listed()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Add(fixture, "question", "Visible question?");

		var own = await EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id });
		var otherProject = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ListPlanEntryPageAsync(fixture.Runtime, Tenant, "other-project", new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id }));
		var otherTenant = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ListPlanEntryPageAsync(fixture.Runtime, "other-tenant", null, new ListPlanEntryPageRequest { PlanId = fixture.Plan.Id }));

		await Assert.That(own.Entries.Select(entry => entry.Body!)).IsEquivalentTo(["Visible question?"]);
		await Assert.That(own.Total).IsEqualTo(1);
		await Assert.That(otherProject!.Message).IsEqualTo($"Plan not found: {fixture.Plan.Id}");
		await Assert.That(otherTenant!.Message).IsEqualTo($"Plan not found: {fixture.Plan.Id}");
	}

	[Test]
	public async Task A_digest_of_an_earlier_state_is_stale_after_another_entry_is_added()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Add(fixture, "decision", "Use PostgreSQL.");
		var earlier = await ProposedAsync(fixture);
		await Add(fixture, "constraint", "No new services.");
		var current = await ProposedAsync(fixture);

		var stale = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, earlier.SnapshotDigest)));
		var confirmed = await EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, current.SnapshotDigest));
		var repeated = await EntityStore.ConfirmPlanAsync(fixture.Runtime, Tenant, null, "alice", new ConfirmPlanRequest(fixture.Plan.Id, current.SnapshotDigest));

		await Assert.That(earlier.SnapshotDigest).IsNotEqualTo(current.SnapshotDigest);
		await Assert.That(stale!.Message).IsEqualTo($"Plan snapshot is stale: {fixture.Plan.Id}");
		await Assert.That(confirmed.Confirmed).IsTrue();
		await Assert.That(confirmed.PreviousStatus).IsEqualTo("in-progress");
		await Assert.That(confirmed.Entity.Status).IsEqualTo("ready");
		await Assert.That(repeated.Confirmed).IsFalse();
		await Assert.That(repeated.PreviousStatus).IsEqualTo("ready");
	}
}
