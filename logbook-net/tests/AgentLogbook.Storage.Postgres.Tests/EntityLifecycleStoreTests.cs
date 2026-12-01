using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class EntityLifecycleStoreTests
{
	private const string Tenant = "tenant-lifecycle";
	private const string Actor = "alice";

	private static async Task<(TestDatabase Database, NpgsqlDataSource Runtime)> NewDatabaseAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return (database, database.Runtime());
	}

	private static Task<EntitySummary> CreateAsync(NpgsqlDataSource runtime, string kind, string title, string? parent = null, string? body = null) =>
		EntityStore.CreateAsync(runtime, Tenant, null, Actor, new CreateEntityRequest { Kind = kind, Title = title, ParentId = parent, Body = body });

	private static Task<EntityDetails> DetailsAsync(NpgsqlDataSource runtime, string id) => EntityStore.GetDetailsAsync(runtime, Tenant, null, id);

	private static async Task<TException> ExpectAsync<TException>(Func<Task> action) where TException : Exception
	{
		try
		{
			await action();
		}
		catch (TException exception)
		{
			return exception;
		}

		throw new InvalidOperationException("The call did not fail.");
	}

	[Test]
	public async Task An_edit_writes_one_revision_and_the_history_reads_every_state_back()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "  First title  ", initiative.Id, "first body");

		var edited = await EntityStore.UpdateAsync(runtime, Tenant, null, Actor, new UpdateEntityRequest
		{
			EntityId = issue.Id,
			Title = "  Second title \t",
			Body = "second body",
			ExpectedRevision = issue.Revision,
			ExpectedContentHash = issue.ContentHash,
		});

		await Assert.That(edited.Title).IsEqualTo("Second title");
		await Assert.That(edited.Revision).IsEqualTo(2);
		await Assert.That(edited.ContentHash).IsEqualTo(ContentHash.ForEntity("Second title", "second body"));
		await Assert.That(edited.BodySource).IsEqualTo("authored");

		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, null, issue.Id);
		await Assert.That(history.Count).IsEqualTo(2);
		await Assert.That(history[0].Version).IsEqualTo(1);
		await Assert.That(history[0].Title).IsEqualTo("First title");
		await Assert.That(history[0].Body).IsEqualTo("first body");
		await Assert.That(history[0].ParentId).IsEqualTo(initiative.Id);
		await Assert.That(history[1].Title).IsEqualTo("Second title");

		var first = await EntityStore.MaterializeAsync(runtime, Tenant, null, new MaterializeEntityRevisionRequest(issue.Id, 1));
		await Assert.That(first.Title).IsEqualTo("First title");
		await Assert.That(first.HeadRevision).IsEqualTo(2);
		await Assert.That(first.TargetRevision).IsEqualTo(1);
		await Assert.That(first.Tombstone == false).IsTrue();
		await Assert.That(first.RestoredFromRevision).IsNull();
	}

	[Test]
	public async Task A_stale_edit_fails_with_the_current_revision_and_hash()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);
		await EntityStore.SetBodyAsync(runtime, Tenant, null, Actor, new SetEntityBodyRequest
		{
			EntityId = issue.Id,
			Body = "changed",
			ExpectedRevision = 1,
			ExpectedContentHash = issue.ContentHash,
		});

		var conflict = await ExpectAsync<EntityConflictError>(() => EntityStore.SetBodyAsync(runtime, Tenant, null, Actor, new SetEntityBodyRequest
		{
			EntityId = issue.Reference,
			Body = "again",
			ExpectedRevision = 1,
			ExpectedContentHash = issue.ContentHash,
		}));

		var data = (Dictionary<string, object?>)conflict.ErrorData!;
		await Assert.That(data["entityId"]).IsEqualTo(issue.Reference);
		await Assert.That(data["currentRevision"]).IsEqualTo(2);
		await Assert.That(data["currentContentHash"]).IsEqualTo(ContentHash.ForEntity("Issue", "changed"));
		await Assert.That(conflict.Message).IsEqualTo($"Stale edit for {issue.Reference}: expected a matching revision/hash but current revision is 2.");
	}

	[Test]
	public async Task An_edit_without_a_field_or_with_an_invalid_value_is_refused()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");

		static UpdateEntityRequest Request(EntitySummary entity, Func<UpdateEntityRequest, UpdateEntityRequest> change) =>
			change(new UpdateEntityRequest { EntityId = entity.Id, ExpectedRevision = entity.Revision, ExpectedContentHash = entity.ContentHash });

		var none = await ExpectAsync<EntityException>(() => EntityStore.UpdateAsync(runtime, Tenant, null, Actor, Request(initiative, r => r)));
		await Assert.That(none.Message).IsEqualTo("Entity edit requires --title, --body, --category, --priority, or --type.");

		var category = await ExpectAsync<EntityException>(() => EntityStore.UpdateAsync(runtime, Tenant, null, Actor, Request(initiative, r => r with { Category = "nope" })));
		await Assert.That(category.Message).IsEqualTo("Invalid entity category: nope");

		var blank = await ExpectAsync<EntityException>(() => EntityStore.UpdateAsync(runtime, Tenant, null, Actor, Request(initiative, r => r with { Title = " \n " })));
		await Assert.That(blank.Message).IsEqualTo("Entity title must not be empty.");

		var type = await ExpectAsync<EntityException>(() => EntityStore.UpdateAsync(runtime, Tenant, null, Actor, Request(initiative, r => r with { Type = "pioneer-ticket", TypeIsSet = true })));
		await Assert.That(type.Message).IsEqualTo("Invalid entity type: pioneer-ticket");
	}

	[Test]
	public async Task A_status_change_records_the_previous_status_and_the_chain_restores_it()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);

		var result = await EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, issue.Id, "in-progress");
		await Assert.That(result.PreviousStatus).IsEqualTo("todo");
		await Assert.That(result.Entity.Status).IsEqualTo("in-progress");
		await Assert.That(result.Entity.Revision).IsEqualTo(2);
		await Assert.That(result.Entity.ContentHash).IsEqualTo(issue.ContentHash);

		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, null, issue.Id);
		await Assert.That(string.Join(",", history.Select(entry => entry.Status))).IsEqualTo("todo,in-progress");

		var invalid = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, issue.Id, "approved"));
		await Assert.That(invalid.Message).IsEqualTo("Invalid status for issue: approved");
	}

	[Test]
	public async Task An_issue_with_an_open_blocker_or_sub_issue_cannot_start_or_finish()
	{
		var (database, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var blocker = await CreateAsync(runtime, "issue", "Blocker", initiative.Id);
		var blocked = await CreateAsync(runtime, "issue", "Blocked", initiative.Id);
		var parent = await CreateAsync(runtime, "issue", "Parent", initiative.Id);
		var child = await CreateAsync(runtime, "issue", "Child", parent.Id);
		await database.ExecuteAsync($"INSERT INTO relations (tenant_id, from_id, to_id, type, created_at) VALUES ('{Tenant}', '{blocker.Id}', '{blocked.Id}', 'blocks', '2026-01-01T00:00:00.000Z')");

		var byBlocker = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, blocked.Id, "in-progress"));
		await Assert.That(byBlocker.Message).IsEqualTo($"Cannot set {blocked.Id} to in-progress while blocked by {blocker.Id}.");

		var bySubIssue = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, parent.Id, "done"));
		await Assert.That(bySubIssue.Message).IsEqualTo($"Cannot set {parent.Id} to done while sub-issues remain open: {child.Id}.");

		await EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, blocker.Id, "done");
		var unblocked = await EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, blocked.Id, "in-progress");
		await Assert.That(unblocked.Entity.Status).IsEqualTo("in-progress");
	}

	[Test]
	public async Task A_derived_status_cannot_be_set_directly()
	{
		var (database, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var prd = await CreateAsync(runtime, "prd", "Prd", initiative.Id);
		var story = await CreateAsync(runtime, "userStory", "Story", prd.Id);
		var issue = await CreateAsync(runtime, "issue", "Fix", initiative.Id);
		await database.ExecuteAsync($"INSERT INTO relations (tenant_id, from_id, to_id, type, created_at) VALUES ('{Tenant}', '{issue.Id}', '{story.Id}', 'fixes', '2026-01-01T00:00:00.000Z')");

		var superseded = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, story.Id, "superseded"));
		await Assert.That(superseded.Message).IsEqualTo($"{story.Id} status is derived (superseded); link a replacement record with supersedes instead.");

		var fixing = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, story.Id, "ready"));
		await Assert.That(fixing.Message).IsEqualTo($"{story.Id} status is derived from its fixing issues; update those issues instead of setting it directly.");

		var created = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, prd.Id, "approved"));
		await Assert.That(created.Message).IsEqualTo($"{prd.Id} status is derived from its user stories; update the underlying issues instead of setting it directly.");

		var open = await ExpectAsync<EntityException>(() => EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, initiative.Id, "done"));
		await Assert.That(open.Message).IsEqualTo($"{initiative.Id} cannot be marked done while tracked issues remain open; it completes automatically when they are all done.");
	}

	[Test]
	public async Task Archive_sets_the_closing_status_of_the_kind()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var adr = await CreateAsync(runtime, "adr", "Decision", initiative.Id);

		var archived = await EntityStore.ArchiveAsync(runtime, Tenant, null, Actor, adr.Id);
		await Assert.That(archived.Entity.Status).IsEqualTo("archived");
		await Assert.That(archived.PreviousStatus).IsEqualTo(adr.Status);
	}

	[Test]
	public async Task A_move_changes_the_parent_and_the_history_keeps_the_old_one()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var first = await CreateAsync(runtime, "initiative", "First");
		var second = await CreateAsync(runtime, "initiative", "Second");
		var issue = await CreateAsync(runtime, "issue", "Issue", first.Id);

		var moved = await EntityStore.MoveAsync(runtime, Tenant, null, Actor, new MoveEntityRequest(issue.Id, second.Id));
		await Assert.That(moved.PreviousParentId).IsEqualTo(first.Id);
		await Assert.That(moved.NewParentId).IsEqualTo(second.Id);
		await Assert.That(moved.RelationType).IsEqualTo("tracks");
		await Assert.That(moved.Entity.Revision).IsEqualTo(2);

		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, null, issue.Id);
		await Assert.That(string.Join(",", history.Select(entry => entry.ParentId))).IsEqualTo($"{first.Id},{second.Id}");

		var details = await DetailsAsync(runtime, issue.Id);
		await Assert.That(string.Join(",", details.Incoming.Select(link => link.Entity.Id))).IsEqualTo(second.Id);

		var again = await EntityStore.MoveAsync(runtime, Tenant, null, Actor, new MoveEntityRequest(issue.Id, second.Id));
		await Assert.That(again.Entity.Revision).IsEqualTo(2);
		await Assert.That(again.PreviousParentId).IsEqualTo(second.Id);
	}

	[Test]
	public async Task A_move_under_itself_a_descendant_or_a_wrong_kind_is_refused()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var parent = await CreateAsync(runtime, "issue", "Parent", initiative.Id);
		var child = await CreateAsync(runtime, "issue", "Child", parent.Id);

		var self = await ExpectAsync<EntityException>(() => EntityStore.MoveAsync(runtime, Tenant, null, Actor, new MoveEntityRequest(parent.Id, parent.Id)));
		await Assert.That(self.Message).IsEqualTo("Cannot move an entity under itself.");

		var cycle = await ExpectAsync<EntityException>(() => EntityStore.MoveAsync(runtime, Tenant, null, Actor, new MoveEntityRequest(parent.Id, child.Id)));
		await Assert.That(cycle.Message).IsEqualTo($"Cannot move {parent.Id} under {child.Id} because that would create a cycle.");

		var kind = await ExpectAsync<EntityException>(() => EntityStore.MoveAsync(runtime, Tenant, null, Actor, new MoveEntityRequest(initiative.Id, child.Id)));
		await Assert.That(kind.Message).IsEqualTo("Cannot move initiative under issue.");
	}

	[Test]
	public async Task A_deleted_entity_is_a_tombstone_that_history_reads_and_restore_brings_back()
	{
		var (database, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id, "keep this body");

		var deleted = await EntityStore.DeleteAsync(runtime, Tenant, null, Actor, issue.Id);
		await Assert.That(deleted.Removed).IsTrue();
		await Assert.That(deleted.Entity.Revision).IsEqualTo(2);
		await Assert.That(await database.ScalarAsync<bool>($"SELECT tombstone FROM entities WHERE id = '{issue.Id}'")).IsTrue();

		var missing = await ExpectAsync<EntityException>(() => EntityStore.GetDetailsAsync(runtime, Tenant, null, issue.Id));
		await Assert.That(missing.Message).IsEqualTo($"Entity not found: {issue.Id}");

		var history = await EntityStore.ListHistoryAsync(runtime, Tenant, null, issue.Id);
		await Assert.That(history.Count).IsEqualTo(2);
		await Assert.That(history[0].ParentId).IsEqualTo(initiative.Id);
		await Assert.That(history[1].ParentId).IsNull();

		var head = await EntityStore.MaterializeAsync(runtime, Tenant, null, new MaterializeEntityRevisionRequest(issue.Id, 2));
		await Assert.That(head.Tombstone == true).IsTrue();

		var restored = await EntityStore.RestoreAsync(runtime, Tenant, null, Actor, new RestoreEntityRevisionRequest(issue.Id, 1, 2, ContentHash.ForEntity("Issue", "keep this body")));
		await Assert.That(restored.TargetRevision).IsEqualTo(3);
		await Assert.That(restored.Tombstone == false).IsTrue();
		await Assert.That(restored.ParentId).IsEqualTo(initiative.Id);
		await Assert.That(restored.RestoredFromRevision).IsEqualTo(1);

		var details = await DetailsAsync(runtime, issue.Id);
		await Assert.That(details.Entity.Body).IsEqualTo("keep this body");
		await Assert.That(string.Join(",", details.Incoming.Select(link => link.Entity.Id))).IsEqualTo(initiative.Id);
	}

	[Test]
	public async Task An_entity_with_outgoing_relations_cannot_be_deleted()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		await CreateAsync(runtime, "issue", "Issue", initiative.Id);

		var refused = await ExpectAsync<EntityException>(() => EntityStore.DeleteAsync(runtime, Tenant, null, Actor, initiative.Id));
		await Assert.That(refused.Message).IsEqualTo($"Cannot delete {initiative.Id} while it still has outgoing relations. Unlink or delete dependents first.");
	}

	[Test]
	public async Task A_revision_out_of_range_or_an_unknown_entity_fails_with_a_typed_reason()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");

		var high = await ExpectAsync<EntityRevisionError>(() => EntityStore.MaterializeAsync(runtime, Tenant, null, new MaterializeEntityRevisionRequest(initiative.Id, 5)));
		await Assert.That(high.Message).IsEqualTo($"Revision 5 is out of range for {initiative.Id}: head is at revision 1.");
		var data = (Dictionary<string, object?>)high.ErrorData!;
		await Assert.That(data["reason"]).IsEqualTo("revision-out-of-range");
		await Assert.That(data["headRevision"]).IsEqualTo(1);

		var zero = await ExpectAsync<EntityRevisionError>(() => EntityStore.MaterializeAsync(runtime, Tenant, null, new MaterializeEntityRevisionRequest(initiative.Id, 0)));
		await Assert.That(zero.Message).IsEqualTo($"Revision 0 is out of range for {initiative.Id}: revision must be >= 1.");

		var missing = await ExpectAsync<EntityRevisionError>(() => EntityStore.MaterializeAsync(runtime, Tenant, null, new MaterializeEntityRevisionRequest("ISS_NOPE", 1)));
		await Assert.That(missing.Message).IsEqualTo("Entity not found: ISS_NOPE");
		await Assert.That(((Dictionary<string, object?>)missing.ErrorData!).ContainsKey("headRevision")).IsFalse();

		await Assert.That((await EntityStore.ListHistoryAsync(runtime, Tenant, null, "ISS_NOPE")).Count).IsEqualTo(0);
	}

	[Test]
	public async Task A_restore_with_a_stale_head_fails_with_a_conflict()
	{
		var (_, runtime) = await NewDatabaseAsync();
		await using var _ = runtime;
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var issue = await CreateAsync(runtime, "issue", "Issue", initiative.Id);
		await EntityStore.UpdateStatusAsync(runtime, Tenant, null, Actor, issue.Id, "in-progress");

		var conflict = await ExpectAsync<EntityConflictError>(() =>
			EntityStore.RestoreAsync(runtime, Tenant, null, Actor, new RestoreEntityRevisionRequest(issue.Id, 1, 1, issue.ContentHash)));
		await Assert.That(((Dictionary<string, object?>)conflict.ErrorData!)["currentRevision"]).IsEqualTo(2);
	}
}
