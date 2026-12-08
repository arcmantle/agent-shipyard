using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Entities;

namespace AgentLogbook.Storage.Postgres.Tests;

public class OrphanStoreTests
{
	private const string Tenant = "tenant-orphans";

	[Test]
	public async Task Orphans_are_the_entities_that_no_initiative_reaches_and_never_the_initiatives_adrs_or_epics()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();
		Task<EntitySummary> Create(string kind, string title, string? parent = null) =>
			EntityStore.CreateAsync(runtime, Tenant, null, "alice", new CreateEntityRequest { Kind = kind, Title = title, ParentId = parent });
		var initiative = await Create("initiative", "Initiative");
		var attached = await Create("issue", "Attached", initiative.Id);
		var loose = await Create("issue", "Loose");
		await Create("adr", "Decision");

		var all = await EntityStore.ListOrphansAsync(runtime, Tenant, null, null);
		var issues = await EntityStore.ListOrphansAsync(runtime, Tenant, null, "issue");
		var debt = await EntityStore.ListOrphansAsync(runtime, Tenant, null, "debt");

		await Assert.That(all.Select(entity => entity.Id)).IsEquivalentTo(new[] { loose.Id });
		await Assert.That(all.Select(entity => entity.Id)).DoesNotContain(attached.Id);
		await Assert.That(issues.Count).IsEqualTo(1);
		await Assert.That(debt.Count).IsEqualTo(0);
	}

	[Test]
	public async Task Orphans_refuse_an_unknown_kind()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		await using var runtime = database.Runtime();

		var failure = await Assert.ThrowsAsync<EntityException>(() => EntityStore.ListOrphansAsync(runtime, Tenant, null, "nonsense"));

		await Assert.That(failure!.Message).IsEqualTo("Unknown entity kind: nonsense");
	}
}
