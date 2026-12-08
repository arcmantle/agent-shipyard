using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

public class RelationStoreTests
{
	private const string Tenant = "tenant-relations";
	private const string Actor = "alice";

	private static async Task<NpgsqlDataSource> NewRuntimeAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static Task<EntitySummary> CreateAsync(NpgsqlDataSource runtime, string kind, string title, string? parent = null) =>
		EntityStore.CreateAsync(runtime, Tenant, null, Actor, new CreateEntityRequest { Kind = kind, Title = title, ParentId = parent });

	private static Task<LinkResult> LinkAsync(NpgsqlDataSource runtime, string from, string to, string type) =>
		EntityStore.LinkAsync(runtime, Tenant, null, Actor, new RelationRequest(from, to, type));

	private static async Task<string> FailureOfAsync(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (EntityException exception)
		{
			return exception.Message;
		}

		throw new InvalidOperationException("The call did not fail.");
	}

	[Test]
	public async Task Linking_creates_a_relation_once_and_the_query_reads_it_from_both_ends()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);

		var created = await LinkAsync(runtime, first.Id, second.Id, "blocks");
		var again = await LinkAsync(runtime, first.Id, second.Id, "blocks");

		await Assert.That(created.Created).IsTrue();
		await Assert.That(created.Relation.Type).IsEqualTo("blocks");
		await Assert.That(again.Created).IsFalse();
		var blocker = await EntityStore.QueryRelationsAsync(runtime, Tenant, null, new QueryEntityRelationsRequest { EntityId = first.Id, Direction = "outgoing", Types = ["blocks"] });
		var blocked = await EntityStore.QueryRelationsAsync(runtime, Tenant, null, new QueryEntityRelationsRequest { EntityId = second.Id, Direction = "incoming", Types = ["blocks"] });
		await Assert.That(blocker.Outgoing.Select(link => link.Entity.Id)).IsEquivalentTo(new[] { second.Id });
		await Assert.That(blocker.Incoming.Count).IsEqualTo(0);
		await Assert.That(blocked.Incoming.Select(link => link.Entity.Id)).IsEquivalentTo(new[] { first.Id });
	}

	[Test]
	public async Task Linking_refuses_a_self_relation_a_forbidden_pair_and_a_cycle()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);
		await LinkAsync(runtime, first.Id, second.Id, "blocks");

		await Assert.That(await FailureOfAsync(() => LinkAsync(runtime, first.Id, first.Id, "blocks")))
			.IsEqualTo("Cannot create a relation from an entity to itself.");
		await Assert.That(await FailureOfAsync(() => LinkAsync(runtime, first.Id, initiative.Id, "blocks")))
			.StartsWith("Relation blocks is not allowed from issue to initiative. Valid relation types:");
		await Assert.That(await FailureOfAsync(() => LinkAsync(runtime, second.Id, first.Id, "blocks")))
			.IsEqualTo($"Linking {second.Id} -> {first.Id} as blocks would create a cycle.");
	}

	[Test]
	public async Task Unlinking_removes_a_relation_and_refuses_one_that_would_orphan_a_subtree()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var parent = await CreateAsync(runtime, "issue", "Parent", initiative.Id);
		await CreateAsync(runtime, "issue", "Child", parent.Id);
		var other = await CreateAsync(runtime, "issue", "Other", initiative.Id);
		await LinkAsync(runtime, other.Id, parent.Id, "blocks");

		var removed = await EntityStore.UnlinkAsync(runtime, Tenant, null, new RelationRequest(other.Id, parent.Id, "blocks"));

		await Assert.That(removed.Removed).IsTrue();
		await Assert.That(await FailureOfAsync(() => EntityStore.UnlinkAsync(runtime, Tenant, null, new RelationRequest(other.Id, parent.Id, "blocks"))))
			.IsEqualTo($"Relation not found: {other.Id} -> {parent.Id} as blocks");
		var orphan = await FailureOfAsync(() => EntityStore.UnlinkAsync(runtime, Tenant, null, new RelationRequest(initiative.Id, parent.Id, "tracks")));
		await Assert.That(orphan).StartsWith($"Unlinking {initiative.Id} -> {parent.Id} as tracks would orphan a subtree");
	}

	[Test]
	public async Task Linking_selects_entities_by_reference_and_refuses_a_second_structural_owner_of_debt()
	{
		await using var runtime = await NewRuntimeAsync();
		var initiative = await CreateAsync(runtime, "initiative", "Initiative");
		var first = await CreateAsync(runtime, "issue", "First", initiative.Id);
		var second = await CreateAsync(runtime, "issue", "Second", initiative.Id);

		var byReference = await LinkAsync(runtime, first.Reference, second.ShortReference, "blocks");

		await Assert.That(byReference.Relation.FromId).IsEqualTo(first.Id);
		await Assert.That(byReference.Relation.ToId).IsEqualTo(second.Id);
		var debt = await EntityStore.CreateAsync(runtime, Tenant, null, Actor, new CreateEntityRequest
		{
			Kind = "debt", Title = "Debt", ParentId = first.Id, Category = "technical", Priority = "high",
		});
		var message = await FailureOfAsync(() => LinkAsync(runtime, second.Id, debt.Id, "records"));
		await Assert.That(message).IsEqualTo($"Debt {debt.Id} already has a structural owner.");
	}
}
