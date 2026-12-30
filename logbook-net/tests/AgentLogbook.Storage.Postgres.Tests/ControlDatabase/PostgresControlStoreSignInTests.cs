using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStoreSignInTests
{
	[Test]
	public async Task First_sign_ins_that_run_together_create_one_user_and_one_personal_tenant_with_the_admin_role()
	{
		var control = await ControlTestStore.CreateAsync();

		var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => control.Store.SignInAsync(ControlTestStore.Identity("ada"))));

		var user = (await control.Store.ListUsersAsync()).Single();
		var tenant = (await control.Store.ListTenantsAsync()).Single();
		await Assert.That(results.Select(result => result.User.Id).Distinct()).IsEquivalentTo([user.Id]);
		await Assert.That(results.Select(result => result.PersonalTenant!.Id).Distinct()).IsEquivalentTo([tenant.Id]);
		await Assert.That(tenant.Slug).IsEqualTo(TenantSlug.PersonalSlug(tenant.Id));
		await Assert.That(tenant).IsEqualTo(new ControlTenant(tenant.Id, tenant.Slug, "ada", TenantKind.Personal, TenantStatus.Active, DedicatedDatabase: null));
		await Assert.That(await control.Store.ResolveAccessAsync(user.Id, null)).IsEqualTo(new TenantAccess(tenant, TenantRole.Admin));
	}

	[Test]
	public async Task Same_subject_under_different_issuers_creates_distinct_users_while_same_issuer_and_subject_updates_one_user()
	{
		var control = await ControlTestStore.CreateAsync();

		var first = await control.Store.SignInAsync(new SignInIdentity("https://idp-a.example.com", "sub-42", "Ada A", "Ada@Example.com", "ada@upn.example.com"));
		var secondIssuer = await control.Store.SignInAsync(new SignInIdentity("https://idp-b.example.com", "sub-42", "Ada B", "ada-b@example.com"));
		var repeatFirst = await control.Store.SignInAsync(new SignInIdentity("https://idp-a.example.com", "sub-42", "Ada Lovelace"));

		await Assert.That(secondIssuer.User.Id).IsNotEqualTo(first.User.Id);
		await Assert.That(secondIssuer.PersonalTenant!.Id).IsNotEqualTo(first.PersonalTenant!.Id);
		await Assert.That(repeatFirst.User).IsEqualTo(new ControlUser(
			first.User.Id,
			"https://idp-a.example.com",
			"sub-42",
			"Ada Lovelace",
			"ada@example.com",
			"ada@upn.example.com",
			IsInstanceAdmin: false,
			ApprovalStatus.Approved,
			RequestNote: null));
		await Assert.That(repeatFirst.PersonalTenant).IsEqualTo(first.PersonalTenant);
		await Assert.That(await control.Store.ListUsersAsync()).Count().IsEqualTo(2);
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task Users_who_swap_an_email_or_a_user_principal_name_can_sign_in_at_the_same_time(bool swapsUpn)
	{
		var control = await ControlTestStore.CreateAsync();
		SignInIdentity Identity(string name, string value) =>
			swapsUpn
				? new(ControlTestStore.DefaultIssuer, $"oid-{name}", name, Upn: value)
				: new(ControlTestStore.DefaultIssuer, $"oid-{name}", name, value);
		await control.Store.SignInAsync(Identity("ada", "one@corp.com"));
		await control.Store.SignInAsync(Identity("bob", "two@corp.com"));

		// Without one lock order the sign-ins deadlock in most rounds, so some round fails.
		for (var round = 0; round < 30; round++)
		{
			var (ada, bob) = round % 2 == 0 ? ("two@corp.com", "one@corp.com") : ("one@corp.com", "two@corp.com");

			await Task.WhenAll(control.Store.SignInAsync(Identity("ada", ada)), control.Store.SignInAsync(Identity("bob", bob)));
		}

		var values = (await control.Store.ListUsersAsync()).Select(user => swapsUpn ? user.Upn : user.Email);
		await Assert.That(values.SequenceEqual(["one@corp.com", "two@corp.com"])).IsTrue();
	}

	[Test]
	public async Task A_user_cannot_resolve_the_tenant_of_another_user_or_an_unknown_tenant()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.Store.SignInAsync(ControlTestStore.Identity("ada"));
		var bob = await control.SignInAsync("bob");

		await Assert.That(await control.Store.ResolveAccessAsync(bob.Id, ada.PersonalTenant!.Slug)).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(bob.Id, ada.PersonalTenant.Id.ToString())).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(ada.User.Id, "unknown")).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(ada.User.Id, "")).IsNull();
		await Assert.That((await control.Store.ResolveAccessAsync(ada.User.Id, ada.PersonalTenant.Slug))!.Tenant).IsEqualTo(ada.PersonalTenant);
		await Assert.That((await control.Store.ResolveAccessAsync(ada.User.Id, ada.PersonalTenant.Id.ToString()))!.Tenant).IsEqualTo(ada.PersonalTenant);
	}

	[Test]
	public async Task Under_required_mode_unapproved_first_sign_in_is_pending_without_personal_tenant_while_bootstrap_admin_and_preassigned_users_auto_approve()
	{
		var control = await ControlTestStore.CreateAsync(new ControlStoreOptions(
			AccessApprovalMode.Required,
			BootstrapAdminEmail: "admin@example.com",
			BootstrapAdminSubject: "sub-bootstrap-subject"));

		var adminByEmail = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-admin-email", "Admin Email", "ADMIN@example.com"));
		var adminBySubject = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-bootstrap-subject", "Admin Subject", "other@example.com"));

		await Assert.That(adminByEmail.User.IsInstanceAdmin).IsTrue();
		await Assert.That(adminByEmail.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Approved);
		await Assert.That(adminByEmail.PersonalTenant).IsNotNull();

		await Assert.That(adminBySubject.User.IsInstanceAdmin).IsTrue();
		await Assert.That(adminBySubject.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Approved);
		await Assert.That(adminBySubject.PersonalTenant).IsNotNull();

		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "Team", MemberSelector.User(adminByEmail.User.Id)));
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "invited@example.com"), TenantRole.Writer);
		await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.EmailOrUpn, "unverified@example.com"), TenantRole.Reader);

		var invited = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-invited", "Invited", "invited@example.com"));
		await Assert.That(invited.User.IsInstanceAdmin).IsFalse();
		await Assert.That(invited.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Approved);
		await Assert.That(invited.PersonalTenant).IsNotNull();
		await Assert.That((await control.Store.ResolveAccessAsync(invited.User.Id, "team"))!.Role).IsEqualTo(TenantRole.Writer);

		// A user whose unverified UPN matches a pre-assignment (with Email: null) must stay Pending with no Personal tenant.
		var unverifiedUpn = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-unverified-upn", "Unverified UPN", Email: null, Upn: "unverified@example.com"));
		await Assert.That(unverifiedUpn.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Pending);
		await Assert.That(unverifiedUpn.PersonalTenant).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(unverifiedUpn.User.Id, "team")).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(unverifiedUpn.User.Id, null)).IsNull();

		// A stranger (including one with an unverified/null email) waits in Pending with no Personal tenant.
		var stranger = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-stranger", "Stranger", Email: null));
		var strangerRepeat = await control.Store.SignInAsync(new SignInIdentity(
			ControlTestStore.DefaultIssuer, "sub-stranger", "Stranger Updated", "stranger@example.com"));

		await Assert.That(stranger.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Pending);
		await Assert.That(stranger.PersonalTenant).IsNull();
		await Assert.That(strangerRepeat.User.Id).IsEqualTo(stranger.User.Id);
		await Assert.That(strangerRepeat.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Pending);
		await Assert.That(strangerRepeat.PersonalTenant).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(stranger.User.Id, null)).IsNull();
		await Assert.That(await control.Store.ListTenantsForUserAsync(stranger.User.Id)).IsEmpty();
	}

	[Test]
	public async Task Access_request_note_approve_with_optional_shared_tenant_and_deny_lifecycle_works_atomically()
	{
		var control = await ControlTestStore.CreateAsync(new ControlStoreOptions(
			AccessApprovalMode.Required,
			BootstrapAdminEmail: "admin@example.com"));

		var admin = await control.Store.SignInAsync(new SignInIdentity(ControlTestStore.DefaultIssuer, "sub-admin", "Admin", "admin@example.com"));
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "Team", MemberSelector.User(admin.User.Id)));
		var archived = await control.Store.CreateSharedTenantAsync(new NewTenant("archived", "Archived", MemberSelector.User(admin.User.Id)));
		await control.Store.ArchiveTenantAsync(archived.Id);

		var pendingA = (await control.Store.SignInAsync(ControlTestStore.Identity("alice"))).User;
		var pendingB = (await control.Store.SignInAsync(ControlTestStore.Identity("bob"))).User;

		var noted = await control.Store.UpdateAccessRequestNoteAsync(pendingA.Id, "  Please grant access for Q1  ");
		await Assert.That(noted.RequestNote).IsEqualTo("Please grant access for Q1");

		// Rejects invalid note, promoting an unapproved user, and atomic rollback on archived shared tenant.
		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.UpdateAccessRequestNoteAsync(pendingA.Id, new string('x', ControlUser.MaxRequestNoteLength + 1)));
		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.SetInstanceAdminAsync(pendingA.Id, true));
		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.ApproveUserAsync(pendingA.Id, archived.Id, TenantRole.Writer));

		// Failed approval left user Pending with no Personal tenant.
		var stillPending = (await control.Store.ListAccessRequestsAsync(ApprovalStatus.Pending)).Single(u => u.Id == pendingA.Id);
		await Assert.That(stillPending.ApprovalStatus).IsEqualTo(ApprovalStatus.Pending);
		await Assert.That(await control.Store.ResolveAccessAsync(pendingA.Id, null)).IsNull();

		// Deny pendingB: stays without Personal tenant and appears under Denied requests.
		var deniedB = await control.Store.DenyUserAsync(pendingB.Id);
		await Assert.That(deniedB.ApprovalStatus).IsEqualTo(ApprovalStatus.Denied);
		await Assert.That(await control.Store.ResolveAccessAsync(pendingB.Id, null)).IsNull();
		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.UpdateAccessRequestNoteAsync(pendingB.Id, "Too late"));

		var allRequests = await control.Store.ListAccessRequestsAsync();
		await Assert.That(allRequests.Select(u => (u.Id, u.ApprovalStatus))).IsEquivalentTo([
			(pendingA.Id, ApprovalStatus.Pending),
			(pendingB.Id, ApprovalStatus.Denied),
		]);

		// Approve pendingA with shared tenant role atomically.
		var approvedA = await control.Store.ApproveUserAsync(pendingA.Id, team.Id, TenantRole.Writer);
		await Assert.That(approvedA.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Approved);
		await Assert.That(approvedA.PersonalTenant).IsNotNull();
		await Assert.That((await control.Store.ResolveAccessAsync(pendingA.Id, null))!.Tenant).IsEqualTo(approvedA.PersonalTenant);
		await Assert.That((await control.Store.ResolveAccessAsync(pendingA.Id, "team"))!.Role).IsEqualTo(TenantRole.Writer);

		// Re-approving an already approved user is refused.
		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.ApproveUserAsync(pendingA.Id));

		// Previously denied user can still be approved later without a shared tenant.
		var approvedB = await control.Store.ApproveUserAsync(pendingB.Id);
		await Assert.That(approvedB.User.ApprovalStatus).IsEqualTo(ApprovalStatus.Approved);
		await Assert.That(approvedB.PersonalTenant).IsNotNull();
		await Assert.That((await control.Store.ResolveAccessAsync(pendingB.Id, null))!.Tenant).IsEqualTo(approvedB.PersonalTenant);
		await Assert.That(await control.Store.ListAccessRequestsAsync()).IsEmpty();
	}

	[Test]
	[Arguments(null, AccessApprovalMode.Required)]
	[Arguments("", AccessApprovalMode.Required)]
	[Arguments("required", AccessApprovalMode.Required)]
	[Arguments("REQUIRED", AccessApprovalMode.Required)]
	[Arguments("auto", AccessApprovalMode.Auto)]
	[Arguments(" Auto ", AccessApprovalMode.Auto)]
	public async Task ParseApprovalMode_parses_valid_values_and_defaults_to_required(string? raw, AccessApprovalMode expected)
	{
		await Assert.That(ControlStoreOptions.ParseApprovalMode(raw)).IsEqualTo(expected);
	}

	[Test]
	public async Task ParseApprovalMode_rejects_unknown_value()
	{
		await Assert.ThrowsAsync<ArgumentException>(() => Task.FromResult(ControlStoreOptions.ParseApprovalMode("open")));
	}
}
