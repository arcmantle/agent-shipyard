using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Workspaces;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Tests;

/// <summary>
/// Tenant-scoped project groups and memberships on real PostgreSQL with the runtime role:
/// empty group CRUD, per-tenant case-insensitive name uniqueness, curated icon/color validation,
/// tenant isolation, single-group reassignment, group delete without modifying projects,
/// and project delete cascade.
/// </summary>
public class ProjectGroupStoreTests
{
	private const string TenantA = "proj-group-tenant-a";
	private const string TenantB = "proj-group-tenant-b";

	private sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
	{
		private DateTimeOffset current = start;

		public override DateTimeOffset GetUtcNow() => current;

		public void Advance(TimeSpan delta) => current = current.Add(delta);
	}

	private static async Task<(TestDatabase Database, NpgsqlDataSource Runtime)> StartAsync()
	{
		var database = await PostgresFixture.CreateDatabaseAsync();
		await database.InitializeAsync();
		return (database, database.Runtime());
	}

	[Test]
	public async Task Empty_project_groups_can_be_created_listed_in_order_edited_and_deleted()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
		var store = new PostgresProjectGroupStore(runtime, clock);

		var beta = await store.CreateAsync(TenantA, new CreateProjectGroupRequest
		{
			Name = "  Beta Tools  ",
			Description = "  Secondary umbrella  ",
			Color = "blue",
			Icon = "anchor",
			SortOrder = 20,
		});
		var alpha = await store.CreateAsync(TenantA, new CreateProjectGroupRequest
		{
			Name = "Alpha Tools",
			SortOrder = 10,
		});

		await Assert.That(beta.Name).IsEqualTo("Beta Tools");
		await Assert.That(beta.Description).IsEqualTo("Secondary umbrella");
		await Assert.That(beta.Color).IsEqualTo("blue");
		await Assert.That(beta.Icon).IsEqualTo("anchor");
		await Assert.That(beta.SortOrder).IsEqualTo(20);
		await Assert.That(beta.ProjectIds).IsEmpty();
		await Assert.That(beta.CreatedAt).IsEqualTo("2026-12-20T10:00:00.000Z");
		await Assert.That(beta.UpdatedAt).IsEqualTo("2026-12-20T10:00:00.000Z");

		await Assert.That(alpha.Color).IsEqualTo(ProjectGroupContract.DefaultColor);
		await Assert.That(alpha.Icon).IsEqualTo(ProjectGroupContract.DefaultIcon);
		await Assert.That(alpha.Description).IsNull();

		var listed = await store.ListAsync(TenantA);
		await Assert.That(listed.Select(g => g.Name).ToArray()).IsEquivalentTo(["Alpha Tools", "Beta Tools"]);

		clock.Advance(TimeSpan.FromMinutes(5));
		var edited = await store.EditAsync(TenantA, beta.Id, new EditProjectGroupRequest
		{
			Name = "Shipyard",
			ClearDescription = true,
			Color = "emerald",
			Icon = "ship",
			SortOrder = 1,
		});

		await Assert.That(edited.Name).IsEqualTo("Shipyard");
		await Assert.That(edited.Description).IsNull();
		await Assert.That(edited.Color).IsEqualTo("emerald");
		await Assert.That(edited.Icon).IsEqualTo("ship");
		await Assert.That(edited.SortOrder).IsEqualTo(1);
		await Assert.That(edited.CreatedAt).IsEqualTo("2026-12-20T10:00:00.000Z");
		await Assert.That(edited.UpdatedAt).IsEqualTo("2026-12-20T10:05:00.000Z");

		var fetched = await store.GetAsync(TenantA, beta.Id);
		await Assert.That(fetched).IsNotNull();
		await Assert.That(fetched!.Id).IsEqualTo(edited.Id);
		await Assert.That(fetched.Name).IsEqualTo("Shipyard");
		await Assert.That(fetched.Description).IsNull();
		await Assert.That(fetched.Color).IsEqualTo("emerald");
		await Assert.That(fetched.Icon).IsEqualTo("ship");
		await Assert.That(fetched.SortOrder).IsEqualTo(1);
		await Assert.That(fetched.ProjectIds).IsEmpty();
		await Assert.That(fetched.UpdatedAt).IsEqualTo("2026-12-20T10:05:00.000Z");

		var reordered = await store.ListAsync(TenantA);
		await Assert.That(reordered.Select(g => g.Name).ToArray()).IsEquivalentTo(["Shipyard", "Alpha Tools"]);

		await Assert.That(await store.DeleteAsync(TenantA, beta.Id)).IsTrue();
		await Assert.That(await store.DeleteAsync(TenantA, beta.Id)).IsFalse();
		await Assert.That(await store.GetAsync(TenantA, beta.Id)).IsNull();
		await Assert.That((await store.ListAsync(TenantA)).Select(g => g.Name).ToArray()).IsEquivalentTo(["Alpha Tools"]);
	}

	[Test]
	public async Task Create_and_edit_enforce_case_insensitive_per_tenant_name_uniqueness_and_curated_values()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var store = new PostgresProjectGroupStore(runtime);

		var shipyard = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Shipyard" });
		var platform = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Platform" });

		// Duplicate name in same tenant (different case and surrounding spaces) is rejected on create and edit.
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "  shipyard  " }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, platform.Id, new EditProjectGroupRequest { Name = "SHIPYARD" }));

		// Editing a group while keeping its own name (different casing) succeeds.
		var recased = await store.EditAsync(TenantA, shipyard.Id, new EditProjectGroupRequest { Name = "shipyard" });
		await Assert.That(recased.Name).IsEqualTo("shipyard");

		// Blank names and uncurated icon/color values are rejected.
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "   " }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Valid", Icon = "invalid-icon" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Valid", Color = "#123456" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, platform.Id, new EditProjectGroupRequest { Icon = "invalid-icon" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, platform.Id, new EditProjectGroupRequest { Color = "chartreuse" }));

		// Another tenant may reuse the same group name.
		var otherTenantGroup = await store.CreateAsync(TenantB, new CreateProjectGroupRequest { Name = "Shipyard" });
		await Assert.That(otherTenantGroup.Name).IsEqualTo("Shipyard");
		await Assert.That(otherTenantGroup.Id).IsNotEqualTo(shipyard.Id);
	}

	[Test]
	public async Task Tenant_isolation_hides_groups_and_blocks_cross_tenant_edits_deletes_and_assignments()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var projectA = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "AlphaProject");
		var projectB = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantB, "BetaProject");
		var store = new PostgresProjectGroupStore(runtime);

		var groupA = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Shipyard" });
		await store.AssignProjectAsync(TenantA, groupA.Id, projectA.Project.Id);

		await Assert.That(await store.GetAsync(TenantB, groupA.Id)).IsNull();
		await Assert.That(await store.ListAsync(TenantB)).IsEmpty();
		await Assert.That(await store.DeleteAsync(TenantB, groupA.Id)).IsFalse();
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantB, groupA.Id, new EditProjectGroupRequest { Name = "Hijacked" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.AssignProjectAsync(TenantB, groupA.Id, projectB.Project.Id));
		await Assert.ThrowsAsync<WorkspaceException>(() =>
			store.AssignProjectAsync(TenantA, groupA.Id, projectB.Project.Id));

		var stillInTenantA = await store.GetAsync(TenantA, groupA.Id);
		await Assert.That(stillInTenantA).IsNotNull();
		await Assert.That(stillInTenantA!.ProjectIds).IsEquivalentTo([projectA.Project.Id]);
	}

	[Test]
	public async Task Assigning_a_project_moves_it_between_groups_unassigning_removes_it_and_relations_stay_untouched()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var logbook = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "Logbook");
		var wayfinder = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "Wayfinder");
		var store = new PostgresProjectGroupStore(runtime);

		var shipyard = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Shipyard" });
		var archive = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Archive" });

		var assigned1 = await store.AssignProjectAsync(TenantA, shipyard.Id, logbook.Project.Id);
		var assigned2 = await store.AssignProjectAsync(TenantA, shipyard.Id, wayfinder.Project.Reference);
		await Assert.That(assigned1.ProjectIds).IsEquivalentTo([logbook.Project.Id]);
		await Assert.That(assigned2.ProjectIds).IsEquivalentTo([logbook.Project.Id, wayfinder.Project.Id]);

		// Reassigning Logbook to Archive moves it out of Shipyard so it belongs to at most one group.
		var moved = await store.AssignProjectAsync(TenantA, archive.Id, logbook.Project.Id);
		await Assert.That(moved.ProjectIds).IsEquivalentTo([logbook.Project.Id]);

		var shipyardAfterMove = await store.GetAsync(TenantA, shipyard.Id);
		await Assert.That(shipyardAfterMove!.ProjectIds).IsEquivalentTo([wayfinder.Project.Id]);

		// Unassigning removes the membership row and is idempotent on repeat.
		await Assert.That(await store.UnassignProjectAsync(TenantA, logbook.Project.Id)).IsTrue();
		await Assert.That(await store.UnassignProjectAsync(TenantA, logbook.Project.Id)).IsFalse();
		await Assert.That((await store.GetAsync(TenantA, archive.Id))!.ProjectIds).IsEmpty();

		// Entity relations table contains no cross-project rows from group assignments.
		var crossProjectRelations = await TenantTransaction.RunAsync(
			runtime,
			TenantA,
			(connection, transaction) => connection.ExecuteScalarAsync<long>(
				new CommandDefinition(
					"""
					SELECT count(*)
					FROM relations r
					JOIN entities f ON f.tenant_id = r.tenant_id AND f.id = r.from_id
					JOIN entities t ON t.tenant_id = r.tenant_id AND t.id = r.to_id
					WHERE r.tenant_id = @tenantId
						AND COALESCE(f.project_id, f.id) <> COALESCE(t.project_id, t.id)
					""",
					new { tenantId = TenantA },
					transaction)),
			CancellationToken.None);
		await Assert.That(crossProjectRelations).IsEqualTo(0L);
	}

	[Test]
	public async Task Deleting_a_group_leaves_projects_intact_and_deleting_a_project_cascades_its_membership()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var logbook = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "Logbook");
		var wayfinder = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "Wayfinder");
		var store = new PostgresProjectGroupStore(runtime);

		var group1 = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "GroupOne" });
		var group2 = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "GroupTwo" });
		await store.AssignProjectAsync(TenantA, group1.Id, logbook.Project.Id);
		await store.AssignProjectAsync(TenantA, group2.Id, wayfinder.Project.Id);

		// Deleting group1 removes only the group and its membership row; Logbook project remains intact.
		await Assert.That(await store.DeleteAsync(TenantA, group1.Id)).IsTrue();
		await Assert.That(await store.GetAsync(TenantA, group1.Id)).IsNull();

		var logbookStillExists = await TenantTransaction.RunAsync(
			runtime,
			TenantA,
			(connection, transaction) => connection.ExecuteScalarAsync<long>(
				new CommandDefinition(
					"SELECT count(*) FROM entities WHERE tenant_id = @tenantId AND id = @projectId::uuid AND kind = 'project' AND tombstone = false",
					new { tenantId = TenantA, projectId = logbook.Project.Id },
					transaction)),
			CancellationToken.None);
		await Assert.That(logbookStillExists).IsEqualTo(1L);

		// Deleting the Wayfinder project cascades its membership row while leaving GroupTwo intact and empty.
		await TenantTransaction.RunAsync(
			runtime,
			TenantA,
			async (connection, transaction) =>
			{
				await connection.ExecuteAsync(new CommandDefinition(
					"DELETE FROM relations WHERE tenant_id = @tenantId AND (from_id = @projectId::uuid OR to_id = @projectId::uuid)",
					new { tenantId = TenantA, projectId = wayfinder.Project.Id },
					transaction));
				await connection.ExecuteAsync(new CommandDefinition(
					"DELETE FROM entities WHERE tenant_id = @tenantId AND (project_id = @projectId::uuid OR id = @projectId::uuid)",
					new { tenantId = TenantA, projectId = wayfinder.Project.Id },
					transaction));
				return 0;
			},
			CancellationToken.None);

		var group2AfterProjectDelete = await store.GetAsync(TenantA, group2.Id);
		await Assert.That(group2AfterProjectDelete).IsNotNull();
		await Assert.That(group2AfterProjectDelete!.ProjectIds).IsEmpty();

		var remainingMembershipRows = await TenantTransaction.RunAsync(
			runtime,
			TenantA,
			(connection, transaction) => connection.ExecuteScalarAsync<long>(
				new CommandDefinition(
					"SELECT count(*) FROM project_group_members WHERE tenant_id = @tenantId",
					new { tenantId = TenantA },
					transaction)),
			CancellationToken.None);
		await Assert.That(remainingMembershipRows).IsEqualTo(0L);
	}

	[Test]
	public async Task Custom_icons_can_be_stored_read_replaced_deleted_and_are_tenant_isolated()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
		var store = new PostgresProjectGroupStore(runtime, clock);

		var groupA = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Shipyard" });
		await Assert.That(groupA.CustomIconHash).IsNull();
		await Assert.That(await store.GetCustomIconAsync(TenantA, groupA.Id)).IsNull();

		byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02];
		var expectedPngHash = ProjectGroupContract.ComputeCustomIconHash(pngBytes);

		clock.Advance(TimeSpan.FromMinutes(2));
		var withPng = await store.SetCustomIconAsync(TenantA, groupA.Id, "IMAGE/PNG; charset=binary", pngBytes);
		await Assert.That(withPng.CustomIconHash).IsEqualTo(expectedPngHash);
		await Assert.That(withPng.UpdatedAt).IsEqualTo("2026-12-20T12:02:00.000Z");

		var storedPng = await store.GetCustomIconAsync(TenantA, groupA.Id);
		await Assert.That(storedPng).IsNotNull();
		await Assert.That(storedPng!.ContentType).IsEqualTo("image/png");
		await Assert.That(storedPng.Bytes).IsEquivalentTo(pngBytes);
		await Assert.That(storedPng.Hash).IsEqualTo(expectedPngHash);

		// Tenant B cannot read, overwrite, or delete Tenant A's custom icon.
		await Assert.That(await store.GetCustomIconAsync(TenantB, groupA.Id)).IsNull();
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.SetCustomIconAsync(TenantB, groupA.Id, "image/png", pngBytes));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.DeleteCustomIconAsync(TenantB, groupA.Id));

		// Replace with WebP icon.
		byte[] webpBytes = [0x52, 0x49, 0x46, 0x46, 0x10, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];
		var expectedWebpHash = ProjectGroupContract.ComputeCustomIconHash(webpBytes);
		clock.Advance(TimeSpan.FromMinutes(3));
		var withWebp = await store.SetCustomIconAsync(TenantA, groupA.Id, "image/webp", webpBytes);
		await Assert.That(withWebp.CustomIconHash).IsEqualTo(expectedWebpHash);

		var storedWebp = await store.GetCustomIconAsync(TenantA, groupA.Id);
		await Assert.That(storedWebp!.ContentType).IsEqualTo("image/webp");
		await Assert.That(storedWebp.Bytes).IsEquivalentTo(webpBytes);

		// ListAsync and GetAsync expose CustomIconHash.
		await Assert.That((await store.GetAsync(TenantA, groupA.Id))!.CustomIconHash).IsEqualTo(expectedWebpHash);
		await Assert.That((await store.ListAsync(TenantA)).Single().CustomIconHash).IsEqualTo(expectedWebpHash);

		// Deleting clears the custom icon and returns Removed = true; a repeat delete is a no-op with Removed = false.
		clock.Advance(TimeSpan.FromMinutes(4));
		var deleted = await store.DeleteCustomIconAsync(TenantA, groupA.Id);
		await Assert.That(deleted.Removed).IsTrue();
		await Assert.That(deleted.Group.CustomIconHash).IsNull();
		await Assert.That(deleted.Group.UpdatedAt).IsEqualTo("2026-12-20T12:09:00.000Z");
		await Assert.That(await store.GetCustomIconAsync(TenantA, groupA.Id)).IsNull();

		clock.Advance(TimeSpan.FromMinutes(5));
		var deletedAgain = await store.DeleteCustomIconAsync(TenantA, groupA.Id);
		await Assert.That(deletedAgain.Removed).IsFalse();
		await Assert.That(deletedAgain.Group.CustomIconHash).IsNull();
		await Assert.That(deletedAgain.Group.UpdatedAt).IsEqualTo("2026-12-20T12:09:00.000Z");

		// Invalid MIME types, empty data, and > 1 MB are rejected.
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.SetCustomIconAsync(TenantA, groupA.Id, "image/svg+xml", pngBytes));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.SetCustomIconAsync(TenantA, groupA.Id, "image/png", []));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.SetCustomIconAsync(TenantA, groupA.Id, "image/png", new byte[ProjectGroupContract.MaxCustomIconBytes + 1]));
	}

	[Test]
	public async Task Nested_project_groups_enforce_tenant_isolation_acyclicity_reparenting_and_delete_promotion()
	{
		var (_, runtime) = await StartAsync();
		await using var _ = runtime;
		var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 20, 14, 0, 0, TimeSpan.Zero));
		var store = new PostgresProjectGroupStore(runtime, clock);
		var projectInMiddle = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "MiddleProject");
		var projectInLeaf = await WorkspaceInitializer.CreateProjectAsync(runtime, TenantA, "LeafProject");

		var root = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Shipyard" });
		var middle = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Runtime", ParentGroupId = root.Id });
		var leaf = await store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "Sandboxes", ParentGroupId = middle.Id });
		var otherTenantRoot = await store.CreateAsync(TenantB, new CreateProjectGroupRequest { Name = "Shipyard" });

		await store.AssignProjectAsync(TenantA, middle.Id, projectInMiddle.Project.Id);
		await store.AssignProjectAsync(TenantA, leaf.Id, projectInLeaf.Project.Id);

		await Assert.That(root.ParentGroupId).IsNull();
		await Assert.That(middle.ParentGroupId).IsEqualTo(root.Id);
		await Assert.That(leaf.ParentGroupId).IsEqualTo(middle.Id);

		// Reject missing parent, invalid UUID, cross-tenant parent, self-parenting, direct/indirect cycles, and conflicting clear+set.
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "MissingParent", ParentGroupId = "00000000-0000-4000-8000-000000000000" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "BadUuid", ParentGroupId = "not-a-uuid" }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.CreateAsync(TenantA, new CreateProjectGroupRequest { Name = "CrossTenant", ParentGroupId = otherTenantRoot.Id }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, root.Id, new EditProjectGroupRequest { ParentGroupId = root.Id }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, root.Id, new EditProjectGroupRequest { ParentGroupId = middle.Id }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, root.Id, new EditProjectGroupRequest { ParentGroupId = leaf.Id }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, middle.Id, new EditProjectGroupRequest { ParentGroupId = otherTenantRoot.Id }));
		await Assert.ThrowsAsync<ProjectGroupException>(() =>
			store.EditAsync(TenantA, middle.Id, new EditProjectGroupRequest { ParentGroupId = root.Id, ClearParentGroup = true }));

		// ClearParentGroup moves leaf to root, then re-parent it back under middle.
		var promotedToRoot = await store.EditAsync(TenantA, leaf.Id, new EditProjectGroupRequest { ClearParentGroup = true });
		await Assert.That(promotedToRoot.ParentGroupId).IsNull();
		var reparented = await store.EditAsync(TenantA, leaf.Id, new EditProjectGroupRequest { ParentGroupId = middle.Id });
		await Assert.That(reparented.ParentGroupId).IsEqualTo(middle.Id);

		// Deleting middle re-parents its direct child (leaf) to middle's parent (root), keeping leaf and projects intact.
		clock.Advance(TimeSpan.FromMinutes(3));
		await Assert.That(await store.DeleteAsync(TenantA, middle.Id)).IsTrue();
		var leafAfterMiddleDelete = await store.GetAsync(TenantA, leaf.Id);
		await Assert.That(leafAfterMiddleDelete).IsNotNull();
		await Assert.That(leafAfterMiddleDelete!.ParentGroupId).IsEqualTo(root.Id);
		await Assert.That(leafAfterMiddleDelete.ProjectIds).IsEquivalentTo([projectInLeaf.Project.Id]);
		await Assert.That(leafAfterMiddleDelete.UpdatedAt).IsEqualTo("2026-12-20T14:03:00.000Z");

		// Deleting root re-parents its direct child (leaf) to root (null).
		clock.Advance(TimeSpan.FromMinutes(2));
		await Assert.That(await store.DeleteAsync(TenantA, root.Id)).IsTrue();
		var leafAfterRootDelete = await store.GetAsync(TenantA, leaf.Id);
		await Assert.That(leafAfterRootDelete).IsNotNull();
		await Assert.That(leafAfterRootDelete!.ParentGroupId).IsNull();
		await Assert.That(leafAfterRootDelete.ProjectIds).IsEquivalentTo([projectInLeaf.Project.Id]);
	}
}
