using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class IssueCommentStoreTests
{
	private const string Tenant = "tenant-comments";
	private const string Project = "comment-project";

	private sealed record Fixture(NpgsqlDataSource Runtime, EntitySummary Issue, EntitySummary First, EntitySummary Second, TestDatabase Database);

	private static async Task<Fixture> CreateAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var runtime = database.Runtime();
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, Project);
		var initiative = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Owner" });
		var issue = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "issue", Title = "Commented", ParentId = initiative.Id });
		var first = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "issue", Title = "First reference", ParentId = initiative.Id });
		var second = await EntityStore.CreateAsync(runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "issue", Title = "Second reference", ParentId = initiative.Id });
		return new Fixture(runtime, issue, first, second, database);
	}

	private static Task<IssueCommentSummary> Add(Fixture fixture, string body, string actor = "alice", params string[] references) =>
		EntityStore.CreateIssueCommentAsync(
			fixture.Runtime, Tenant, Project, actor, new CreateIssueCommentRequest { IssueId = fixture.Issue.Id, Body = body, ReferencedIssueIds = references });

	private static Task<IssueCommentRecord> Edit(Fixture fixture, IssueCommentSummary comment, string body, string[]? references = null, string actor = "alice") =>
		EntityStore.UpdateIssueCommentAsync(
			fixture.Runtime, Tenant, Project, actor,
			new UpdateIssueCommentRequest { CommentId = comment.Id, Body = body, ReferencedIssueIds = references, ExpectedRevision = comment.Revision, ExpectedContentHash = comment.ContentHash });

	[Test]
	public async Task A_new_comment_has_the_hash_of_its_body_and_distinct_references_in_order_and_is_listed_with_its_author()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;

		var comment = await Add(fixture, "First comment.", "alice", fixture.Second.Id, fixture.First.Id, fixture.Second.Id);
		var page = await EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Reference });

		await Assert.That(comment.ReferencedIssueIds).IsEquivalentTo([fixture.Second.Id, fixture.First.Id]);
		await Assert.That(comment.ContentHash).IsEqualTo(ContentHash.ForIssueComment("First comment.", [fixture.Second.Id, fixture.First.Id], false));
		await Assert.That(comment.ShortReference).StartsWith("COM_");
		await Assert.That(page.Total).IsEqualTo(1);
		await Assert.That(page.NextBefore).IsNull();
		await Assert.That(page.Comments.Single().Body).IsEqualTo("First comment.");
		await Assert.That(page.Comments.Single().ReferencedIssueIds).IsEquivalentTo([fixture.Second.Id, fixture.First.Id]);
		await Assert.That(page.Users.Single().Id).IsEqualTo(comment.CreatedBy);
		await Assert.That(page.Users.Single().AuthenticationSubject).IsEqualTo("alice");
	}

	[Test]
	public async Task An_edit_keeps_the_references_when_none_are_given_and_replaces_or_clears_them_when_given()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var comment = await Add(fixture, "Initial.", "alice", fixture.First.Id);

		var kept = await Edit(fixture, comment, "Kept.", null, "bob");
		var replaced = await EntityStore.UpdateIssueCommentAsync(
			fixture.Runtime, Tenant, Project, "alice",
			new UpdateIssueCommentRequest { CommentId = comment.Reference, Body = "Replaced.", ReferencedIssueIds = [fixture.Second.Id], ExpectedRevision = kept.Revision, ExpectedContentHash = kept.ContentHash });
		var cleared = await EntityStore.UpdateIssueCommentAsync(
			fixture.Runtime, Tenant, Project, "alice",
			new UpdateIssueCommentRequest { CommentId = comment.Id, Body = "Cleared.", ReferencedIssueIds = [], ExpectedRevision = replaced.Revision, ExpectedContentHash = replaced.ContentHash });

		await Assert.That(kept.ReferencedIssueIds).IsEquivalentTo([fixture.First.Id]);
		await Assert.That(kept.UpdatedBy).IsNotEqualTo(kept.CreatedBy);
		await Assert.That(replaced.ReferencedIssueIds).IsEquivalentTo([fixture.Second.Id]);
		await Assert.That(cleared.ReferencedIssueIds).IsEmpty();
		await Assert.That(cleared.Revision).IsEqualTo(4);
		await Assert.That(cleared.ContentHash).IsEqualTo(ContentHash.ForIssueComment("Cleared.", [], false));
	}

	[Test]
	public async Task A_write_needs_the_current_head_and_a_deleted_comment_is_a_placeholder_that_cannot_change()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var comment = await Add(fixture, "Initial.");
		var current = await Edit(fixture, comment, "Current.");

		var stale = await Assert.ThrowsAsync<IssueCommentConflictError>(() => Edit(fixture, comment, "Stale."));
		var noHead = await Assert.ThrowsAsync<IssueCommentConflictError>(() =>
			EntityStore.DeleteIssueCommentAsync(fixture.Runtime, Tenant, Project, "alice", new DeleteIssueCommentRequest(comment.Id, null, null)));
		var deleted = await EntityStore.DeleteIssueCommentAsync(
			fixture.Runtime, Tenant, Project, "alice", new DeleteIssueCommentRequest(comment.Id, current.Revision, current.ContentHash));
		var again = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.DeleteIssueCommentAsync(fixture.Runtime, Tenant, Project, "alice", new DeleteIssueCommentRequest(comment.Id, deleted.Revision, deleted.ContentHash)));
		var page = await EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Id });

		await Assert.That(stale!.Message).Contains("current revision is 2");
		await Assert.That(noHead!.ErrorData).IsNotNull();
		await Assert.That(deleted.Tombstone).IsTrue();
		await Assert.That(deleted.Body).IsNull();
		await Assert.That(again!.Message).StartsWith("Issue comment not found:");
		await Assert.That(page.Comments.Single().Tombstone).IsTrue();
		await Assert.That(page.Comments.Single().Body).IsNull();
	}

	[Test]
	public async Task The_history_lists_every_revision_with_its_references_and_keeps_the_body_after_a_delete()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var comment = await Add(fixture, "Initial.", "alice", fixture.First.Id);
		var edited = await Edit(fixture, comment, "Edited.", []);
		await EntityStore.DeleteIssueCommentAsync(fixture.Runtime, Tenant, Project, "bob", new DeleteIssueCommentRequest(comment.Id, edited.Revision, edited.ContentHash));

		var history = await EntityStore.ListIssueCommentHistoryAsync(fixture.Runtime, Tenant, Project, comment.ShortReference);
		var unknown = await EntityStore.ListIssueCommentHistoryAsync(fixture.Runtime, Tenant, Project, "COM_NOSUCH");

		await Assert.That(history.Select(entry => entry.TargetRevision).ToArray()).IsEquivalentTo([1, 2, 3]);
		await Assert.That(history.Select(entry => entry.Body).ToArray()).IsEquivalentTo(["Initial.", "Edited.", "Edited."]);
		await Assert.That(history[0].ReferencedIssueIds).IsEquivalentTo([fixture.First.Id]);
		await Assert.That(history[1].ReferencedIssueIds).IsEmpty();
		await Assert.That(history.Select(entry => entry.Tombstone).ToArray()).IsEquivalentTo([false, false, true]);
		await Assert.That(history.All(entry => entry.HeadRevision == 3)).IsTrue();
		await Assert.That(unknown).IsEmpty();
	}

	[Test]
	public async Task A_history_with_a_patch_that_cannot_be_applied_gives_the_newer_versions_and_a_statement()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var comment = await Add(fixture, "One.");
		var second = await Edit(fixture, comment, "Two.");
		await EntityStore.UpdateIssueCommentAsync(
			fixture.Runtime, Tenant, Project, "alice",
			new UpdateIssueCommentRequest { CommentId = comment.Id, Body = "Three.", ExpectedRevision = second.Revision, ExpectedContentHash = second.ContentHash });
		await fixture.Database.ExecuteAsync(
			$"UPDATE revision_entries SET patch_format = 99 WHERE record_key = '{RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, comment.Id)}' AND revision = 2");

		var history = await EntityStore.ListIssueCommentHistoryAsync(fixture.Runtime, Tenant, Project, comment.ShortReference);

		await Assert.That(history.Select(entry => entry.TargetRevision).ToArray()).IsEquivalentTo([2, 3]);
		await Assert.That(history.Select(entry => entry.Body).ToArray()).IsEquivalentTo(["Two.", "Three."]);
		await Assert.That(history[0].OlderVersionsNote).StartsWith("Revision 1 and older versions are not available");
		await Assert.That(history[1].OlderVersionsNote).IsNull();
	}

	[Test]
	public async Task The_newest_page_has_fifty_comments_and_a_cursor_that_reads_the_older_ones_and_all_reads_everything()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		for (var index = 0; index < 51; index++)
		{
			await Add(fixture, $"Comment {index}.");
		}

		var newest = await EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Id });
		var older = await EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Id, Before = newest.NextBefore });
		var all = await EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Id, All = true });
		var invalid = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, Project, new ListIssueCommentsRequest { IssueId = fixture.Issue.Id, Before = "not-a-cursor" }));

		await Assert.That(newest.Comments.Count).IsEqualTo(50);
		await Assert.That(newest.Total).IsEqualTo(51);
		await Assert.That(newest.NextBefore).IsNotNull();
		await Assert.That(older.Comments.Single().Body).IsEqualTo("Comment 0.");
		await Assert.That(older.NextBefore).IsNull();
		await Assert.That(all.Comments.Count).IsEqualTo(51);
		await Assert.That(all.NextBefore).IsNull();
		await Assert.That(all.Comments.Select(comment => comment.Body!).ToArray()).IsEquivalentTo(Enumerable.Range(0, 51).Select(index => $"Comment {index}.").ToArray());
		await Assert.That(invalid!.Message).IsEqualTo("Invalid issue comment cursor.");
	}

	[Test]
	public async Task A_comment_needs_an_issue_of_the_project_and_a_body_and_issues_of_the_project_to_reference()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var initiative = await EntityStore.CreateAsync(fixture.Runtime, Tenant, Project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Not an issue" });

		var notAnIssue = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.CreateIssueCommentAsync(fixture.Runtime, Tenant, Project, "alice", new CreateIssueCommentRequest { IssueId = initiative.Id, Body = "Nowhere." }));
		var blank = await Assert.ThrowsAsync<EntityException>(() => Add(fixture, "  \n"));
		var badReference = await Assert.ThrowsAsync<EntityException>(() => Add(fixture, "Reference.", "alice", "ISS_NOSUCHISSUE"));
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(fixture.Runtime, Tenant, "other-project");
		var otherProject = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.ListIssueCommentsAsync(fixture.Runtime, Tenant, "other-project", new ListIssueCommentsRequest { IssueId = fixture.Issue.Id }));

		await Assert.That(notAnIssue!.Message).IsEqualTo($"Entity not found: {initiative.Id}");
		await Assert.That(blank!.Message).IsEqualTo("Issue comment body must not be empty.");
		await Assert.That(badReference!.Message).IsEqualTo("Entity not found: ISS_NOSUCHISSUE");
		await Assert.That(otherProject!.Message).IsEqualTo($"Entity not found: {fixture.Issue.Id}");
	}

	[Test]
	public async Task An_issue_detail_has_the_newest_page_of_comments_and_another_entity_has_none()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Add(fixture, "Visible.");

		var detail = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, Project, fixture.Issue.Reference);
		var other = await EntityStore.GetDetailsAsync(fixture.Runtime, Tenant, Project, fixture.First.Reference);

		await Assert.That(detail.Comments!.Comments.Single().Body).IsEqualTo("Visible.");
		await Assert.That(detail.Comments.Total).IsEqualTo(1);
		await Assert.That(other.Comments!.Total).IsEqualTo(0);
	}
}
