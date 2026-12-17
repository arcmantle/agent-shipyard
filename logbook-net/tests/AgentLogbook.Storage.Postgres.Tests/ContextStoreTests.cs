using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class ContextStoreTests
{
	private const string Tenant = "tenant-contexts";

	private sealed record Fixture(NpgsqlDataSource Runtime, EntitySummary Initiative);

	private static async Task<Fixture> CreateAsync(string? project = "ctx-project")
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		var runtime = database.Runtime();
		if (project is not null)
		{
			await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(runtime, Tenant, project);
		}

		var initiative = await EntityStore.CreateAsync(runtime, Tenant, project, "alice", new CreateEntityRequest { Kind = "initiative", Title = "Owner" });
		return new Fixture(runtime, initiative);
	}

	private static Task<ContextWriteResult> Upsert(Fixture fixture, string title, string summary, ContextSummary? head = null, string? project = "ctx-project") =>
		EntityStore.UpsertContextAsync(
			fixture.Runtime, Tenant, project, "alice",
			new UpsertContextRequest(fixture.Initiative.Id, title, summary, null, head?.Revision, head?.ContentHash));

	private static Task<DefineContextTermAcknowledgement> Define(Fixture fixture, string term, string definition, ContextTermSummary? head = null, string[]? avoid = null) =>
		EntityStore.DefineContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new DefineContextTermRequest(fixture.Initiative.Id, term, definition, avoid, null, head?.Revision, head?.ContentHash));

	[Test]
	public async Task A_project_selector_gives_the_shared_glossary_of_the_project_and_none_gives_the_tenant_glossary()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;

		var project = await EntityStore.GetContextDetailsAsync(fixture.Runtime, Tenant, "ctx-project", new GetContextDetailsRequest(null));
		var tenant = await EntityStore.GetContextDetailsAsync(fixture.Runtime, Tenant, null, new GetContextDetailsRequest(null));

		await Assert.That(project.Context.ScopeKind).IsEqualTo("project");
		await Assert.That(project.Context.Key).StartsWith("default:");
		await Assert.That(project.Context.Exists).IsFalse();
		await Assert.That(tenant.Context.ScopeKind).IsEqualTo("default");
		await Assert.That(tenant.Context.Key).IsEqualTo("default");
		await Assert.That(tenant.Context.Title).IsEqualTo("Shared Context");
	}

	[Test]
	public async Task A_context_is_edited_only_from_its_head_and_each_edit_adds_a_revision()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var first = (await Upsert(fixture, "First", "First summary.")).Context;

		var noHead = await Assert.ThrowsAsync<ContextConflictError>(() => Upsert(fixture, "No head", "No head."));
		var second = (await Upsert(fixture, "Second", "Second summary.", first)).Context;
		var stale = await Assert.ThrowsAsync<ContextConflictError>(() => Upsert(fixture, "Stale", "Stale.", first));
		var emptyTitle = await Assert.ThrowsAsync<EntityException>(() => Upsert(fixture, "  ", "Summary.", second));

		await Assert.That(first.Revision).IsEqualTo(1);
		await Assert.That(second.Revision).IsEqualTo(2);
		await Assert.That(noHead!.ErrorData).IsNotNull();
		await Assert.That(stale!.Message).Contains("current revision is 2");
		await Assert.That(emptyTitle!.Message).IsEqualTo("Context title must not be empty.");
	}

	[Test]
	public async Task A_restore_makes_an_old_revision_the_new_head_and_keeps_the_newer_history()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var first = (await Upsert(fixture, "First", "First summary.")).Context;
		var second = (await Upsert(fixture, "Second", "Second summary.", first)).Context;

		var restored = await EntityStore.RestoreContextRevisionAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new RestoreContextRevisionRequest(fixture.Initiative.Id, 1, null, second.Revision, second.ContentHash));
		var secondAgain = await EntityStore.MaterializeContextRevisionAsync(fixture.Runtime, Tenant, "ctx-project", new MaterializeContextRevisionRequest(fixture.Initiative.Id, 2));
		var outOfRange = await Assert.ThrowsAsync<ContextRevisionError>(() =>
			EntityStore.MaterializeContextRevisionAsync(fixture.Runtime, Tenant, "ctx-project", new MaterializeContextRevisionRequest(fixture.Initiative.Id, 9)));

		await Assert.That(restored.HeadRevision).IsEqualTo(3);
		await Assert.That(restored.Title).IsEqualTo("First");
		await Assert.That(restored.RestoredFromRevision).IsEqualTo(1);
		await Assert.That(secondAgain.Title).IsEqualTo("Second");
		await Assert.That(outOfRange!.Message).Contains("head is at revision 3");
	}

	[Test]
	public async Task A_forgotten_term_stays_as_a_tombstone_and_a_matching_define_brings_it_back()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var created = await Define(fixture, "Order", "A purchase.", avoid: ["Sale", "order", "sale"]);
		var forgotten = await EntityStore.ForgetContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new ForgetContextTermRequest(fixture.Initiative.Id, "Order", null, created.Term.Revision, created.Term.ContentHash));
		var forgottenAgain = await EntityStore.ForgetContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new ForgetContextTermRequest(fixture.Initiative.Id, "Order", null, forgotten.CurrentRevision, forgotten.CurrentContentHash));
		var hidden = await EntityStore.GetContextDetailsAsync(fixture.Runtime, Tenant, "ctx-project", new GetContextDetailsRequest(fixture.Initiative.Id));
		var back = await EntityStore.DefineContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new DefineContextTermRequest(fixture.Initiative.Id, "Order", "Back again.", null, null, forgotten.CurrentRevision, forgotten.CurrentContentHash));
		var missing = await EntityStore.ForgetContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice", new ForgetContextTermRequest(fixture.Initiative.Id, "Missing", null, null, null));

		await Assert.That(created.Created).IsTrue();
		await Assert.That(created.Term.Avoid).IsEquivalentTo(["Sale"]);
		await Assert.That(forgotten.Removed).IsTrue();
		await Assert.That(forgotten.CurrentRevision).IsEqualTo(2);
		await Assert.That(forgottenAgain.Removed).IsFalse();
		await Assert.That(forgottenAgain.CurrentRevision).IsEqualTo(2);
		await Assert.That(hidden.Terms).IsEmpty();
		await Assert.That(back.Created).IsFalse();
		await Assert.That(back.Term.Revision).IsEqualTo(3);
		await Assert.That(missing.Removed).IsFalse();
		await Assert.That(missing.CurrentRevision).IsNull();
	}

	[Test]
	public async Task A_term_is_edited_only_from_its_head_and_its_revisions_are_readable_and_restorable()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var first = (await Define(fixture, "Order", "A purchase.")).Term;
		var noHead = await Assert.ThrowsAsync<ContextTermConflictError>(() => Define(fixture, "Order", "No head."));
		var second = (await Define(fixture, "Order", "A confirmed purchase.", first, ["Sale"])).Term;

		var materialized = await EntityStore.MaterializeContextTermRevisionAsync(
			fixture.Runtime, Tenant, "ctx-project", new MaterializeContextTermRevisionRequest(fixture.Initiative.Id, "Order", 1));
		var restored = await EntityStore.RestoreContextTermRevisionAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice",
			new RestoreContextTermRevisionRequest(fixture.Initiative.Id, "Order", 1, null, second.Revision, second.ContentHash));
		var missing = await Assert.ThrowsAsync<ContextRevisionError>(() =>
			EntityStore.MaterializeContextTermRevisionAsync(fixture.Runtime, Tenant, "ctx-project", new MaterializeContextTermRevisionRequest(fixture.Initiative.Id, "Nope", 1)));

		await Assert.That(noHead!.Message).Contains("current revision is 1");
		await Assert.That(materialized.Definition).IsEqualTo("A purchase.");
		await Assert.That(materialized.Avoid).IsEmpty();
		await Assert.That(restored.HeadRevision).IsEqualTo(3);
		await Assert.That(restored.Definition).IsEqualTo("A purchase.");
		await Assert.That(restored.RestoredFromRevision).IsEqualTo(1);
		await Assert.That(missing!.Message).IsEqualTo("Context term not found: Nope");
	}

	[Test]
	public async Task A_term_edit_from_an_old_revision_is_refused_and_the_head_stays()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var first = (await Define(fixture, "Order", "A purchase.")).Term;
		var second = (await Define(fixture, "Order", "A confirmed purchase.", first)).Term;

		var stale = await Assert.ThrowsAsync<ContextTermConflictError>(() => Define(fixture, "Order", "From the old head.", first));
		var wrongHash = await Assert.ThrowsAsync<ContextTermConflictError>(() =>
			EntityStore.DefineContextTermAsync(
				fixture.Runtime, Tenant, "ctx-project", "alice",
				new DefineContextTermRequest(fixture.Initiative.Id, "Order", "Wrong hash.", null, null, second.Revision, first.ContentHash)));

		await Assert.That(stale!.Message).Contains("current revision is 2");
		await Assert.That(wrongHash!.Message).Contains("current revision is 2");
	}

	[Test]
	public async Task An_entity_inside_an_initiative_uses_the_glossary_of_its_initiative()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		var issue = await EntityStore.CreateAsync(fixture.Runtime, Tenant, "ctx-project", "alice", new CreateEntityRequest { Kind = "issue", Title = "Nested", ParentId = fixture.Initiative.Id });
		await Upsert(fixture, "Saved", "Saved summary.");

		var viaIssue = await EntityStore.GetContextDetailsAsync(fixture.Runtime, Tenant, "ctx-project", new GetContextDetailsRequest(issue.Id));
		var missing = await Assert.ThrowsAsync<EntityException>(() =>
			EntityStore.GetContextDetailsAsync(fixture.Runtime, Tenant, "ctx-project", new GetContextDetailsRequest("ISS_NOSUCHENTITY")));

		await Assert.That(viaIssue.Context.ScopeEntityId).IsEqualTo(fixture.Initiative.Id);
		await Assert.That(viaIssue.Context.Title).IsEqualTo("Saved");
		await Assert.That(missing!.Message).IsEqualTo("Entity not found: ISS_NOSUCHENTITY");
	}

	[Test]
	public async Task The_list_counts_active_terms_and_the_directory_merges_the_scopes()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Define(fixture, "Order", "A work item.");
		await EntityStore.DefineContextTermAsync(
			fixture.Runtime, Tenant, "ctx-project", "alice", new DefineContextTermRequest(null, "Order", "A purchase.", null, null, null, null));

		var list = await EntityStore.ListContextsAsync(fixture.Runtime, Tenant, "ctx-project");
		var directory = await EntityStore.QueryContextDirectoryAsync(fixture.Runtime, Tenant, "ctx-project", new QueryContextDirectoryRequest(true, null, null));

		await Assert.That(list.Contexts.Select(item => item.Context.ScopeKind).ToArray()).IsEquivalentTo(["project", "initiative"]);
		await Assert.That(list.Contexts.Select(item => item.TermCount).ToArray()).IsEquivalentTo([1, 1]);
		await Assert.That(directory.DuplicateTerms).IsEquivalentTo(["Order"]);
		await Assert.That(directory.Terms.Single().HasConflictingDefinitions).IsTrue();
	}

	[Test]
	public async Task The_directory_of_a_project_holds_the_terms_of_that_project_only()
	{
		var fixture = await CreateAsync();
		await using var _ = fixture.Runtime;
		await Define(fixture, "Order", "A purchase.");
		await AgentLogbook.Storage.Postgres.Workspaces.WorkspaceInitializer.CreateProjectAsync(fixture.Runtime, Tenant, "other-project");
		await EntityStore.DefineContextTermAsync(
			fixture.Runtime, Tenant, "other-project", "alice", new DefineContextTermRequest(null, "Release", "A shipped build.", null, null, null, null));

		var own = await EntityStore.GetContextDirectoryAsync(fixture.Runtime, Tenant, "ctx-project");
		var other = await EntityStore.GetContextDirectoryAsync(fixture.Runtime, Tenant, "other-project");

		await Assert.That(own.Terms.Select(term => term.Term)).IsEquivalentTo(["Order"]);
		await Assert.That(other.Terms.Select(term => term.Term)).IsEquivalentTo(["Release"]);
	}
}
