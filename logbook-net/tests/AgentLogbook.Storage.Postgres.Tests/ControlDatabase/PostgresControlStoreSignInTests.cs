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
		await Assert.That(results.Select(result => result.PersonalTenant.Id).Distinct()).IsEquivalentTo([tenant.Id]);
		await Assert.That(tenant.Slug).IsEqualTo(TenantSlug.PersonalSlug(tenant.Id));
		await Assert.That(tenant).IsEqualTo(new ControlTenant(tenant.Id, tenant.Slug, "ada", TenantKind.Personal, TenantStatus.Active, DedicatedDatabase: null));
		await Assert.That(await control.Store.ResolveAccessAsync(user.Id, null)).IsEqualTo(new TenantAccess(tenant, TenantRole.Admin));
	}

	[Test]
	public async Task A_later_sign_in_updates_the_profile_and_keeps_the_claims_that_it_does_not_carry()
	{
		var control = await ControlTestStore.CreateAsync();
		var first = await control.Store.SignInAsync(new SignInIdentity("OID-Ada", "Ada", "Ada@Example.com", "ada@upn.example.com"));

		var later = await control.Store.SignInAsync(new SignInIdentity("oid-ada", "Ada Lovelace"));

		await Assert.That(later.User).IsEqualTo(new ControlUser(first.User.Id, "oid-ada", "Ada Lovelace", "ada@example.com", "ada@upn.example.com"));
		await Assert.That(later.PersonalTenant).IsEqualTo(first.PersonalTenant);
	}

	[Test]
	[Arguments(false)]
	[Arguments(true)]
	public async Task Users_who_swap_an_email_or_a_user_principal_name_can_sign_in_at_the_same_time(bool swapsUpn)
	{
		var control = await ControlTestStore.CreateAsync();
		SignInIdentity Identity(string name, string value) =>
			swapsUpn ? new($"oid-{name}", name, Upn: value) : new($"oid-{name}", name, value);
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

		await Assert.That(await control.Store.ResolveAccessAsync(bob.Id, ada.PersonalTenant.Slug)).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(bob.Id, ada.PersonalTenant.Id.ToString())).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(ada.User.Id, "unknown")).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(ada.User.Id, "")).IsNull();
		await Assert.That((await control.Store.ResolveAccessAsync(ada.User.Id, ada.PersonalTenant.Slug))!.Tenant).IsEqualTo(ada.PersonalTenant);
		await Assert.That((await control.Store.ResolveAccessAsync(ada.User.Id, ada.PersonalTenant.Id.ToString()))!.Tenant).IsEqualTo(ada.PersonalTenant);
	}
}
