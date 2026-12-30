using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStoreSharedTenantTests
{
	[Test]
	public async Task A_shared_tenant_lives_in_the_shared_data_database_with_its_first_admin()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");

		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		await Assert.That(team).IsEqualTo(new ControlTenant(team.Id, "team", "The team", TenantKind.Shared, TenantStatus.Active, DedicatedDatabase: null));
		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, "team")).IsEqualTo(new TenantAccess(team, TenantRole.Admin));
	}

	[Test]
	[Arguments("team")]
	[Arguments("default")]
	[Arguments("Team")]
	[Arguments("-team")]
	[Arguments("team_a")]
	[Arguments("0b0e9f6c-44b4-4c52-9f0e-2f2a3c1d9e11")]
	[Arguments("a234567890123456789012345678901234567890123")]
	public async Task A_shared_tenant_is_refused_for_a_taken_or_invalid_slug(string slug)
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.CreateSharedTenantAsync(new NewTenant(slug, "Other", MemberSelector.User(ada.Id))));

		await Assert.That((await control.Store.ListTenantsAsync()).Count(tenant => tenant.Kind == TenantKind.Shared)).IsEqualTo(1);
	}

	[Test]
	public async Task Pre_assignments_by_email_user_principal_name_or_object_id_activate_at_the_first_sign_in()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "Bob@Example.com"), TenantRole.Reader);
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "cy@upn.example.com"), TenantRole.Writer);
		var pending = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.ObjectId, "OID-dee"), TenantRole.Admin);

		await Assert.That(pending.Member).IsNull();
		await Assert.That(pending.Preassignment).IsEqualTo(
			new TenantPreassignment(pending.Preassignment!.Id, team.Id, new MemberSelector(MemberKey.ObjectId, "oid-dee"), TenantRole.Admin));

		var bob = await control.SignInAsync("bob");
		var cy = await control.SignInAsync("cy");
		var dee = await control.SignInAsync("dee");

		await Assert.That((await control.Store.ResolveAccessAsync(bob.Id, "team"))!.Role).IsEqualTo(TenantRole.Reader);
		await Assert.That((await control.Store.ResolveAccessAsync(cy.Id, "team"))!.Role).IsEqualTo(TenantRole.Writer);
		await Assert.That((await control.Store.ResolveAccessAsync(dee.Id, "team"))!.Role).IsEqualTo(TenantRole.Admin);
		await Assert.That((await control.Store.ListMembersAsync(team.Id)).Preassignments).IsEmpty();
	}

	[Test]
	public async Task The_object_id_pre_assignment_wins_over_an_email_pre_assignment_of_the_same_user()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.ObjectId, "oid-bob"), TenantRole.Reader);
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "bob@example.com"), TenantRole.Admin);

		var bob = await control.SignInAsync("bob");

		await Assert.That((await control.Store.ResolveAccessAsync(bob.Id, "team"))!.Role).IsEqualTo(TenantRole.Reader);
		await Assert.That((await control.Store.ListMembersAsync(team.Id)).Preassignments).IsEmpty();
	}

	[Test]
	public async Task A_known_user_becomes_a_member_at_once_by_any_key()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var bob = await control.SignInAsync("bob");
		var cy = await control.SignInAsync("cy");
		var dee = await control.SignInAsync("dee");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		var added = await control.Store.AddMemberAsync(team.Id, MemberSelector.User(bob.Id), TenantRole.Reader);
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "CY@upn.example.com"), TenantRole.Writer);
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.ObjectId, "oid-dee"), TenantRole.Admin);

		await Assert.That(added).IsEqualTo(new MemberGrant(new TenantMember(bob, TenantRole.Reader), Preassignment: null));
		var members = await control.Store.ListMembersAsync(team.Id);
		await Assert.That(members.Members).IsEquivalentTo([
			new TenantMember(ada, TenantRole.Admin),
			new TenantMember(bob, TenantRole.Reader),
			new TenantMember(cy, TenantRole.Writer),
			new TenantMember(dee, TenantRole.Admin),
		]);
		await Assert.That(members.Preassignments).IsEmpty();
	}

	[Test]
	public async Task A_user_principal_name_wins_over_an_email_claim_of_a_later_sign_in()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		// The guest record is first in the table, so only the match rule can put the victim before it.
		var guest = new SignInIdentity(ControlTestStore.DefaultIssuer, "oid-guest", "Guest", "victim@corp.com", "guest@other.com");
		await control.Store.SignInAsync(guest);
		var victim = (await control.Store.SignInAsync(new SignInIdentity(ControlTestStore.DefaultIssuer, "oid-victim", "Victim", Upn: "victim@corp.com"))).User;
		await control.Store.SignInAsync(guest);
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		var grant = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "victim@corp.com"), TenantRole.Admin);

		await Assert.That(grant.Member!.User.Id).IsEqualTo(victim.Id);
	}

	[Test]
	public async Task A_reused_email_or_user_principal_name_selects_the_user_who_signed_in_with_it_last()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var former = new SignInIdentity(ControlTestStore.DefaultIssuer, "oid-former", "Former", "shared@corp.com", "reused@corp.com");
		await control.Store.SignInAsync(former);
		var current = (await control.Store.SignInAsync(former with { Subject = "oid-current", DisplayName = "Current" })).User;
		// A later token without these claims must not bring the old values back.
		await control.Store.SignInAsync(new SignInIdentity(ControlTestStore.DefaultIssuer, "oid-former"));
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		var byUpn = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "reused@corp.com"), TenantRole.Reader);
		var byEmail = await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "shared@corp.com"), TenantRole.Writer);

		await Assert.That(byUpn.Member!.User).IsEqualTo(current);
		await Assert.That(byEmail.Member!.User).IsEqualTo(current);
	}

	[Test]
	public async Task An_unknown_user_id_is_refused()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.AddMemberAsync(team.Id, MemberSelector.User(Guid.NewGuid()), TenantRole.Reader));

		await Assert.That((await control.Store.ListMembersAsync(team.Id)).Members).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_pre_assignment_does_not_change_the_role_of_an_existing_member()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "ada.new@example.com"), TenantRole.Reader);

		await control.Store.SignInAsync(ControlTestStore.Identity("ada") with { Email = "ada.new@example.com" });

		await Assert.That((await control.Store.ResolveAccessAsync(ada.Id, "team"))!.Role).IsEqualTo(TenantRole.Admin);
		await Assert.That((await control.Store.ListMembersAsync(team.Id)).Preassignments).IsEmpty();
	}
}
