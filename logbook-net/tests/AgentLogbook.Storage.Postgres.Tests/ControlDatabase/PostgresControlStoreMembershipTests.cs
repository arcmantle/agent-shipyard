using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStoreMembershipTests
{
	private ControlTestStore control = null!;
	private ControlUser ada = null!;
	private ControlUser bob = null!;
	private ControlTenant team = null!;

	[Before(Test)]
	public async Task CreateTeamAsync()
	{
		control = await ControlTestStore.CreateAsync();
		ada = await control.SignInAsync("ada");
		bob = await control.SignInAsync("bob");
		team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));
		await control.Store.AddMemberAsync(team.Id, MemberSelector.User(bob.Id), TenantRole.Writer);
	}

	[Test]
	public async Task A_role_change_applies_to_the_next_resolve()
	{
		await control.Store.SetMemberRoleAsync(team.Id, bob.Id, TenantRole.Reader);

		await Assert.That(await control.Store.ResolveAccessAsync(bob.Id, "team")).IsEqualTo(new TenantAccess(team, TenantRole.Reader));
	}

	[Test]
	public async Task A_user_lists_the_personal_tenant_first_and_then_the_shared_tenants_with_their_roles()
	{
		var other = await control.Store.CreateSharedTenantAsync(new NewTenant("another", "Another", MemberSelector.User(ada.Id)));
		var personal = (await control.Store.ResolveAccessAsync(bob.Id, null))!;

		var tenants = await control.Store.ListTenantsForUserAsync(bob.Id);

		await Assert.That(tenants.SequenceEqual([personal, new TenantAccess(team, TenantRole.Writer)])).IsTrue();
		await Assert.That((await control.Store.ListTenantsForUserAsync(ada.Id)).Select(access => access.Tenant.Id))
			.Contains(other.Id);
	}

	[Test]
	public async Task Removal_revokes_access_at_once_and_a_later_sign_in_does_not_restore_it()
	{
		var pending = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "cy@example.com"), TenantRole.Writer);
		var cy = await control.SignInAsync("cy");

		var removed = await control.Store.RemoveMemberAsync(team.Id, cy.Id);
		var again = await control.Store.RemoveMemberAsync(team.Id, cy.Id);

		await Assert.That(pending.Preassignment).IsNotNull();
		await Assert.That(removed).IsTrue();
		await Assert.That(again).IsFalse();
		await Assert.That(await control.Store.ResolveAccessAsync(cy.Id, "team")).IsNull();
		await control.SignInAsync("cy");
		await Assert.That(await control.Store.ResolveAccessAsync(cy.Id, "team")).IsNull();
		await Assert.That(await control.Store.ListUsersAsync()).Contains(cy);
	}

	[Test]
	public async Task A_removed_pre_assignment_does_not_activate()
	{
		var pending = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "cy@example.com"), TenantRole.Writer);

		var removed = await control.Store.RemovePreassignmentAsync(team.Id, pending.Preassignment!.Id);
		var cy = await control.SignInAsync("cy");

		await Assert.That(removed).IsTrue();
		await Assert.That(await control.Store.ResolveAccessAsync(cy.Id, "team")).IsNull();
	}

	[Test]
	public async Task The_owner_of_a_personal_tenant_cannot_be_demoted_or_removed()
	{
		var personal = (await control.Store.ResolveAccessAsync(ada.Id, null))!.Tenant;
		await control.Store.AddMemberAsync(personal.Id, MemberSelector.User(bob.Id), TenantRole.Admin);

		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.RemoveMemberAsync(personal.Id, ada.Id));
		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.SetMemberRoleAsync(personal.Id, ada.Id, TenantRole.Writer));
		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.AddMemberAsync(personal.Id, MemberSelector.User(ada.Id), TenantRole.Reader));

		await Assert.That((await control.Store.ResolveAccessAsync(ada.Id, null))!.Role).IsEqualTo(TenantRole.Admin);
	}

	[Test]
	public async Task The_last_admin_of_a_shared_tenant_cannot_be_demoted_or_removed()
	{
		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.RemoveMemberAsync(team.Id, ada.Id));
		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.SetMemberRoleAsync(team.Id, ada.Id, TenantRole.Writer));

		await control.Store.SetMemberRoleAsync(team.Id, bob.Id, TenantRole.Admin);

		await Assert.That(await control.Store.RemoveMemberAsync(team.Id, ada.Id)).IsTrue();
	}

	[Test]
	public async Task Admins_who_demote_each_other_at_the_same_time_leave_one_admin()
	{
		await control.Store.SetMemberRoleAsync(team.Id, bob.Id, TenantRole.Admin);

		var demotions = new[] { ada.Id, bob.Id }.Select(userId => control.Store.SetMemberRoleAsync(team.Id, userId, TenantRole.Reader)).ToArray();
		await Assert.ThrowsAsync<ControlStoreException>(async () => await Task.WhenAll(demotions));

		var members = (await control.Store.ListMembersAsync(team.Id)).Members;
		await Assert.That(members.Count(member => member.Role == TenantRole.Admin)).IsEqualTo(1);
	}

	[Test]
	public async Task A_grant_that_runs_together_with_the_first_sign_in_of_its_user_gives_access_at_once()
	{
		for (var index = 0; index < 60; index++)
		{
			var name = $"user-{index}";

			var grant = control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, $"{name}@example.com"), TenantRole.Writer);
			var signIn = control.SignInAsync(name);
			await Task.WhenAll(grant, signIn);

			await Assert.That(await control.Store.ResolveAccessAsync((await signIn).Id, "team")).IsEqualTo(new TenantAccess(team, TenantRole.Writer));
		}
	}

	[Test]
	public async Task An_instance_admin_can_add_and_promote_members_on_an_active_shared_tenant_but_not_on_a_personal_or_archived_tenant()
	{
		var operatorUser = await control.SignInAsync("operator");
		var cy = await control.SignInAsync("cy");
		var personal = (await control.Store.ResolveAccessAsync(ada.Id, null))!.Tenant;

		var grant = await control.Store.AddMemberAsync(operatorUser.Id, team.Id, MemberSelector.User(cy.Id), TenantRole.Admin, actingIsInstanceAdmin: true);
		await control.Store.SetMemberRoleAsync(operatorUser.Id, team.Id, bob.Id, TenantRole.Admin, actingIsInstanceAdmin: true);

		await Assert.That(grant.Member!.Role).IsEqualTo(TenantRole.Admin);
		await Assert.That((await control.Store.ResolveAccessAsync(bob.Id, "team"))!.Role).IsEqualTo(TenantRole.Admin);
		await Assert.ThrowsAsync<TenantAccessDeniedException>(async () =>
			await control.Store.AddMemberAsync(operatorUser.Id, personal.Id, MemberSelector.User(cy.Id), TenantRole.Admin, actingIsInstanceAdmin: true));
		await Assert.ThrowsAsync<TenantAccessDeniedException>(async () =>
			await control.Store.SetMemberRoleAsync(operatorUser.Id, personal.Id, ada.Id, TenantRole.Writer, actingIsInstanceAdmin: true));

		await control.Store.ArchiveTenantAsync(team.Id);
		await Assert.ThrowsAsync<TenantAccessDeniedException>(async () =>
			await control.Store.AddMemberAsync(operatorUser.Id, team.Id, MemberSelector.User(cy.Id), TenantRole.Reader, actingIsInstanceAdmin: true));
	}

	[Test]
	public async Task A_role_change_of_a_user_who_is_not_a_member_is_refused()
	{
		var cy = await control.SignInAsync("cy");

		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.SetMemberRoleAsync(team.Id, cy.Id, TenantRole.Reader));
		await Assert.That(await control.Store.ResolveAccessAsync(cy.Id, "team")).IsNull();
	}

	[Test]
	public async Task The_last_instance_admin_cannot_be_removed_including_under_concurrent_demotion()
	{
		var promotedAda = await control.Store.SetInstanceAdminAsync(ada.Id, true);
		await Assert.That(promotedAda.IsInstanceAdmin).IsTrue();

		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.SetInstanceAdminAsync(ada.Id, false));

		var promotedBob = await control.Store.SetInstanceAdminAsync(bob.Id, true);
		await Assert.That(promotedBob.IsInstanceAdmin).IsTrue();

		var demotions = new[] { ada.Id, bob.Id }
			.Select(userId => control.Store.SetInstanceAdminAsync(userId, false))
			.ToArray();
		await Assert.ThrowsAsync<ControlStoreException>(async () => await Task.WhenAll(demotions));

		var users = await control.Store.ListUsersAsync();
		await Assert.That(users.Count(user => user.IsInstanceAdmin)).IsEqualTo(1);
	}
}
