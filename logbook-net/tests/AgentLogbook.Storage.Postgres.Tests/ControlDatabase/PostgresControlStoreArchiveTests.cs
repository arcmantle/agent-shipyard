using AgentLogbook.Storage.ControlDatabase;
using AgentLogbook.Storage.Postgres.ControlDatabase;

namespace AgentLogbook.Storage.Postgres.Tests.ControlDatabase;

public class PostgresControlStoreArchiveTests
{
	[Test]
	public async Task An_archived_tenant_gives_no_access_until_it_is_enabled_again()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));

		var archived = await control.Store.ArchiveTenantAsync(team.Id);

		await Assert.That(archived).IsEqualTo(team with { Status = TenantStatus.Archived });
		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, "team")).IsNull();
		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, team.Id.ToString())).IsNull();
		await Assert.That((await control.Store.ListTenantsForUserAsync(ada.Id)).Select(access => access.Tenant.Id)).DoesNotContain(team.Id);
		await Assert.That(await control.Store.ListTenantsAsync(TenantStatus.Archived)).IsEquivalentTo([archived]);
		await Assert.That((await control.Store.ListTenantsAsync(TenantStatus.Active)).Select(tenant => tenant.Id)).DoesNotContain(team.Id);
		await Assert.ThrowsAsync<ControlStoreException>(async () =>
			await control.Store.AddMemberAsync(team.Id, new MemberSelector(MemberKey.ObjectId, "oid-bob"), TenantRole.Reader));

		await control.Store.ReenableTenantAsync(team.Id);

		await Assert.That(await control.Store.ResolveAccessAsync(ada.Id, "team")).IsEqualTo(new TenantAccess(team, TenantRole.Admin));
	}

	[Test]
	public async Task A_sign_in_does_not_replace_an_archived_personal_tenant()
	{
		var control = await ControlTestStore.CreateAsync();
		var first = await control.Store.SignInAsync(ControlTestStore.Identity("ada"));
		await control.Store.ArchiveTenantAsync(first.PersonalTenant!.Id);

		var later = await control.Store.SignInAsync(ControlTestStore.Identity("ada"));

		await Assert.That(later.PersonalTenant).IsEqualTo(first.PersonalTenant with { Status = TenantStatus.Archived });
		await Assert.That(await control.Store.ResolveAccessAsync(first.User.Id, null)).IsNull();
		await Assert.That(await control.Store.ListTenantsAsync()).Count().IsEqualTo(1);
	}

	[Test]
	public async Task A_purge_whose_data_delete_fails_keeps_the_archived_tenant_for_a_second_run()
	{
		var control = await ControlTestStore.CreateAsync();
		var ada = await control.SignInAsync("ada");
		var team = await control.Store.CreateSharedTenantAsync(new NewTenant("team", "The team", MemberSelector.User(ada.Id)));
		var archived = await control.Store.ArchiveTenantAsync(team.Id);
		await using var admin = control.Database.Admin();
		var store = new PostgresControlStore(admin);

		await Assert.ThrowsAsync<InvalidOperationException>(async () =>
			await store.PurgeArchivedTenantAsync(team.Id, _ => throw new InvalidOperationException("The data delete failed.")));

		await Assert.That(await store.ListTenantsAsync(TenantStatus.Archived)).IsEquivalentTo([archived]);

		await store.PurgeArchivedTenantAsync(team.Id, _ => Task.CompletedTask);

		await Assert.That(await store.ListTenantsAsync(TenantStatus.Archived)).IsEmpty();
	}

	[Test]
	public async Task Archiving_an_unknown_tenant_is_refused()
	{
		var control = await ControlTestStore.CreateAsync();

		await Assert.ThrowsAsync<ControlStoreException>(async () => await control.Store.ArchiveTenantAsync(Guid.NewGuid()));
	}
}
