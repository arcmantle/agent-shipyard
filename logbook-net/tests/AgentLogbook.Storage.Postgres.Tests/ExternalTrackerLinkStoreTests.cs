using AgentLogbook.Core.LocalApi;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Entities;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Generic External-tracker link storage on real PostgreSQL with the runtime role:
/// create, read, explicit relink, last-push metadata updates, delete, uniqueness enforcement, and RLS isolation.
/// </summary>
public class ExternalTrackerLinkStoreTests
{
	private const string TenantA = "ext-link-tenant-a";
	private const string TenantB = "ext-link-tenant-b";
	private const string Actor = "alice";
	private const string Project = "ExternalTrackerLinkProject";

	private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
	{
		private DateTimeOffset current = start;

		public override DateTimeOffset GetUtcNow() => current;

		public void Advance(TimeSpan delta) => current = current.Add(delta);
	}

	private static async Task<NpgsqlDataSource> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return database.Runtime();
	}

	private static async Task<EntitySummary> SeedInitiativeAsync(
		NpgsqlDataSource runtime, string tenant, string project, string title = "Initiative One")
	{
		await WorkspaceInitializer.InitializeAsync(runtime, tenant, project);
		return await EntityStore.CreateAsync(
			runtime, tenant, project, Actor, new CreateEntityRequest { Kind = "initiative", Title = title });
	}

	[Test]
	public async Task Create_and_read_round_trip_links_per_provider_and_return_null_when_absent()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var initiative = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresExternalTrackerLinkStore(runtime, clock);

		var before = await store.GetAsync(TenantA, Project, initiative.Reference, "asana");
		await Assert.That(before).IsNull();

		var createdAsana = await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "Asana",
			ParentExternalId = "1200000000000001",
		});

		await Assert.That(createdAsana.Id).IsNotEmpty();
		await Assert.That(createdAsana.InitiativeId).IsEqualTo(initiative.Id);
		await Assert.That(createdAsana.InitiativeReference).IsEqualTo(initiative.Reference);
		await Assert.That(createdAsana.Provider).IsEqualTo("asana");
		await Assert.That(createdAsana.ParentExternalId).IsEqualTo("1200000000000001");
		await Assert.That(createdAsana.ManagedSubtaskId).IsNull();
		await Assert.That(createdAsana.LastPushAt).IsNull();
		await Assert.That(createdAsana.LastPushHash).IsNull();
		await Assert.That(createdAsana.CreatedAt).IsEqualTo("2026-12-19T10:00:00.000Z");
		await Assert.That(createdAsana.UpdatedAt).IsEqualTo("2026-12-19T10:00:00.000Z");

		var fetched = await store.GetAsync(TenantA, Project, initiative.Id, "ASANA");
		await Assert.That(fetched).IsEqualTo(createdAsana);

		var createdLinear = await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.ShortReference,
			Provider = "linear",
			ParentExternalId = "LIN-42",
			ManagedSubtaskId = "LIN-43",
		});

		var listed = await store.ListByInitiativeAsync(TenantA, Project, initiative.Reference);
		await Assert.That(listed).IsEquivalentTo([createdAsana, createdLinear]);
	}

	[Test]
	public async Task Creating_a_second_link_for_the_same_provider_and_initiative_fails_with_conflict_and_database_enforces_uniqueness()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var initiative = await SeedInitiativeAsync(runtime, TenantA, Project);
		var store = new PostgresExternalTrackerLinkStore(runtime);

		var first = await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "1200000000000010",
		});

		var conflict = await Assert.ThrowsAsync<ExternalTrackerLinkConflictError>(async () =>
			await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
			{
				InitiativeId = initiative.Id,
				Provider = "ASANA",
				ParentExternalId = "1200000000000099",
			}));

		await Assert.That(conflict!.InitiativeId).IsEqualTo(initiative.Id);
		await Assert.That(conflict.InitiativeReference).IsEqualTo(initiative.Reference);
		await Assert.That(conflict.Provider).IsEqualTo("asana");
		await Assert.That(conflict.ExistingLinkId).IsEqualTo(first.Id);
		await Assert.That(conflict.ExistingParentExternalId).IsEqualTo("1200000000000010");
		await Assert.That(conflict.ErrorData).IsNotNull();

		// Confirm the PostgreSQL unique constraint itself rejects a second row directly.
		await using var connection = await runtime.OpenConnectionAsync();
		await using var transaction = await connection.BeginTransactionAsync();
		await connection.ExecuteAsync("SELECT set_config('app.tenant_id', @tenant, true)", new { tenant = TenantA }, transaction);
		var projectId = await new TenantWorkspace(connection, transaction, TenantA, CancellationToken.None).ResolveCurrentProjectIdAsync(Project);
		var pgError = await Assert.ThrowsAsync<PostgresException>(async () =>
			await connection.ExecuteAsync(
				"""
				INSERT INTO external_tracker_links (
					tenant_id, id, project_id, initiative_id, provider, parent_external_id, created_at, updated_at)
				VALUES (
					@tenant, @id::uuid, @projectId::uuid, @initiativeId::uuid, 'asana', '1200000000000099',
					'2026-12-19T10:00:00.000Z', '2026-12-19T10:00:00.000Z')
				""",
				new { tenant = TenantA, id = Guid.NewGuid().ToString("D"), projectId, initiativeId = initiative.Id },
				transaction));
		await Assert.That(pgError!.SqlState).IsEqualTo(PostgresErrorCodes.UniqueViolation);
		await Assert.That(pgError.ConstraintName).IsEqualTo("external_tracker_links_tenant_initiative_provider_key");
	}

	[Test]
	public async Task Relink_updates_parent_and_resets_push_metadata_and_fails_when_no_link_exists()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var initiative = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresExternalTrackerLinkStore(runtime, clock);

		await Assert.ThrowsAsync<ExternalTrackerLinkException>(async () =>
			await store.RelinkAsync(TenantA, Project, new RelinkExternalTrackerLinkRequest
			{
				InitiativeId = initiative.Reference,
				Provider = "asana",
				ParentExternalId = "1200000000000020",
			}));

		var created = await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "1200000000000010",
		});

		clock.Advance(TimeSpan.FromMinutes(5));
		await store.UpdatePushMetadataAsync(TenantA, Project, new UpdateExternalTrackerLinkPushRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ManagedSubtaskId = "1200000000000011",
			LastPushHash = "hash-v1",
		});

		clock.Advance(TimeSpan.FromMinutes(5));
		var relinked = await store.RelinkAsync(TenantA, Project, new RelinkExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "1200000000000020",
		});

		await Assert.That(relinked.Id).IsEqualTo(created.Id);
		await Assert.That(relinked.CreatedAt).IsEqualTo(created.CreatedAt);
		await Assert.That(relinked.ParentExternalId).IsEqualTo("1200000000000020");
		await Assert.That(relinked.ManagedSubtaskId).IsNull();
		await Assert.That(relinked.LastPushAt).IsNull();
		await Assert.That(relinked.LastPushHash).IsNull();
		await Assert.That(relinked.UpdatedAt).IsEqualTo("2026-12-19T10:10:00.000Z");

		var fetched = await store.GetAsync(TenantA, Project, initiative.Reference, "asana");
		await Assert.That(fetched).IsEqualTo(relinked);
	}

	[Test]
	public async Task Update_push_metadata_persists_subtask_id_timestamp_and_hash_and_supports_subtask_recreation()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var initiative = await SeedInitiativeAsync(runtime, TenantA, Project);
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero));
		var store = new PostgresExternalTrackerLinkStore(runtime, clock);

		await Assert.ThrowsAsync<ExternalTrackerLinkException>(async () =>
			await store.UpdatePushMetadataAsync(TenantA, Project, new UpdateExternalTrackerLinkPushRequest
			{
				InitiativeId = initiative.Reference,
				Provider = "asana",
				ManagedSubtaskId = "sub-1",
				LastPushHash = "hash-1",
			}));

		await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "parent-1",
		});

		clock.Advance(TimeSpan.FromMinutes(1));
		var firstPush = await store.UpdatePushMetadataAsync(TenantA, Project, new UpdateExternalTrackerLinkPushRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ManagedSubtaskId = "sub-1",
			LastPushHash = "hash-1",
		});

		await Assert.That(firstPush.ManagedSubtaskId).IsEqualTo("sub-1");
		await Assert.That(firstPush.LastPushAt).IsEqualTo("2026-12-19T12:01:00.000Z");
		await Assert.That(firstPush.LastPushHash).IsEqualTo("hash-1");
		await Assert.That(firstPush.UpdatedAt).IsEqualTo("2026-12-19T12:01:00.000Z");

		clock.Advance(TimeSpan.FromMinutes(2));
		var recreatedPush = await store.UpdatePushMetadataAsync(TenantA, Project, new UpdateExternalTrackerLinkPushRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ManagedSubtaskId = "sub-2",
			LastPushAt = "2026-12-19T12:02:30.000Z",
			LastPushHash = "hash-2",
		});

		await Assert.That(recreatedPush.ManagedSubtaskId).IsEqualTo("sub-2");
		await Assert.That(recreatedPush.LastPushAt).IsEqualTo("2026-12-19T12:02:30.000Z");
		await Assert.That(recreatedPush.LastPushHash).IsEqualTo("hash-2");
		await Assert.That(recreatedPush.UpdatedAt).IsEqualTo("2026-12-19T12:03:00.000Z");
	}

	[Test]
	public async Task Delete_removes_only_the_link_and_allows_creating_a_new_link_afterward()
	{
		await using var runtime = await StartAsync();
		await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, Project);
		var initiative = await SeedInitiativeAsync(runtime, TenantA, Project);
		var store = new PostgresExternalTrackerLinkStore(runtime);

		var deletedMissing = await store.DeleteAsync(TenantA, Project, initiative.Reference, "asana");
		await Assert.That(deletedMissing).IsFalse();

		await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "parent-old",
		});

		var deleted = await store.DeleteAsync(TenantA, Project, initiative.Reference, "asana");
		await Assert.That(deleted).IsTrue();
		await Assert.That(await store.GetAsync(TenantA, Project, initiative.Reference, "asana")).IsNull();

		// Initiative entity remains intact.
		var details = await EntityStore.GetDetailsAsync(runtime, TenantA, Project, initiative.Id);
		await Assert.That(details.Entity.Id).IsEqualTo(initiative.Id);

		// A new link for the same provider can now be created.
		var recreated = await store.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "parent-new",
		});
		await Assert.That(recreated.ParentExternalId).IsEqualTo("parent-new");
	}

	[Test]
	public async Task Links_reject_non_initiative_entities_enforce_tenant_rls_and_route_through_routing_stores()
	{
		var defaultDb = await PostgresFixture.CreateDatabaseAsync();
		var workDb = await PostgresFixture.CreateDatabaseAsync();
		await defaultDb.InitializeAsync();
		await workDb.InitializeAsync();

		await using var defaultSource = defaultDb.Runtime();
		await using var workSource = workDb.Runtime();

		var stores = new RoutingLogbookStores(new Dictionary<string, ILogbookStores>(StringComparer.Ordinal)
		{
			[LocalTenantRegistry.DefaultTenantName] = new PostgresLogbookStores(defaultSource),
			["work"] = new PostgresLogbookStores(workSource),
		});

		await WorkspaceInitializer.CreateProjectAsync(defaultSource, TenantA, Project);
		var initA = await SeedInitiativeAsync(defaultSource, TenantA, Project, "Tenant A Initiative");
		var issueA = await EntityStore.CreateAsync(defaultSource, TenantA, Project, Actor, new CreateEntityRequest { Kind = "issue", Title = "Not an initiative", ParentId = initA.Id });

		await Assert.ThrowsAsync<ExternalTrackerLinkException>(async () =>
			await stores.ExternalTrackerLinks.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
			{
				InitiativeId = issueA.Reference,
				Provider = "asana",
				ParentExternalId = "123",
			}));

		await stores.ExternalTrackerLinks.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initA.Reference,
			Provider = "asana",
			ParentExternalId = "tenant-a-parent",
		});

		// Different tenant on same database cannot see Tenant A's link or initiative.
		await WorkspaceInitializer.CreateProjectAsync(defaultSource, TenantB, Project);
		await Assert.ThrowsAsync<ExternalTrackerLinkException>(async () =>
			await stores.ExternalTrackerLinks.GetAsync(TenantB, Project, initA.Reference, "asana"));

		// RoutingLogbookStores routes ExternalTrackerLinks to the active tenant database.
		using (TenantRouteContext.Enter("work"))
		{
			await WorkspaceInitializer.CreateProjectAsync(workSource, TenantA, Project);
			var workInit = await SeedInitiativeAsync(workSource, TenantA, Project, "Work Initiative");
			var workLink = await stores.ExternalTrackerLinks.CreateAsync(TenantA, Project, new CreateExternalTrackerLinkRequest
			{
				InitiativeId = workInit.Reference,
				Provider = "asana",
				ParentExternalId = "work-parent",
			});
			await Assert.That(workLink.ParentExternalId).IsEqualTo("work-parent");
		}

		// Default tenant still sees only its own link.
		var defaultLink = await stores.ExternalTrackerLinks.GetAsync(TenantA, Project, initA.Reference, "asana");
		await Assert.That(defaultLink!.ParentExternalId).IsEqualTo("tenant-a-parent");
	}

	[Test]
	public async Task Moving_an_initiative_to_another_project_and_renaming_a_tenant_preserve_external_tracker_links()
	{
		await using var runtime = await StartAsync();
		var projectOne = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "ProjectOne");
		var projectTwo = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "ProjectTwo");
		var initiative = await EntityStore.CreateAsync(
			runtime, TenantA, projectOne.Project.Id, Actor, new CreateEntityRequest { Kind = "initiative", Title = "Movable Initiative" });
		var store = new PostgresExternalTrackerLinkStore(runtime);

		var created = await store.CreateAsync(TenantA, projectOne.Project.Id, new CreateExternalTrackerLinkRequest
		{
			InitiativeId = initiative.Reference,
			Provider = "asana",
			ParentExternalId = "parent-movable",
		});

		await EntityStore.MoveAsync(runtime, TenantA, projectOne.Project.Id, Actor, new MoveEntityRequest(initiative.Id, projectTwo.Epic.Id));

		var afterMove = await store.GetAsync(TenantA, projectTwo.Project.Id, initiative.Reference, "asana");
		await Assert.That(afterMove).IsEqualTo(created);

		await TenantAdmin.RenameAsync(runtime, TenantA, TenantA, TenantB);

		var afterRename = await store.GetAsync(TenantB, projectTwo.Project.Id, initiative.Reference, "asana");
		await Assert.That(afterRename).IsEqualTo(created);
	}
}
