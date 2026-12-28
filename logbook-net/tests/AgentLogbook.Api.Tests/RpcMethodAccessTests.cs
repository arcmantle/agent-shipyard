using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Storage.ControlDatabase;

namespace AgentLogbook.Api.Tests;

public class RpcMethodAccessTests
{
	[Test]
	public async Task Every_method_of_this_release_has_an_access_level()
	{
		var unclassified = RpcMethodRegistry.CreateDefault().Names.Where(name => !RpcMethodAccess.ClassifiedMethods.Contains(name)).Order().ToArray();

		await Assert.That(unclassified).IsEmpty();
	}

	[Test]
	public async Task A_tenant_role_grants_its_own_level_and_the_levels_below_and_an_identity_without_a_role_is_not_limited()
	{
		await Assert.That(RpcMethodAccess.Granted(TenantRole.Reader)).IsEqualTo(RpcAccess.Read);
		await Assert.That(RpcMethodAccess.Granted(TenantRole.Writer)).IsEqualTo(RpcAccess.Write);
		await Assert.That(RpcMethodAccess.Granted(TenantRole.Admin)).IsEqualTo(RpcAccess.Admin);

		RpcMethodAccess.Require(new ApiIdentity("t", "u"), "saveInstructionSource");
		await Assert.That(() => RpcMethodAccess.Require(new ApiIdentity("t", "u", Role: TenantRole.Writer), "unknownNewMethod")).Throws<RpcAccessDeniedException>();
	}

	[Test]
	public async Task The_tenant_level_restore_and_the_dry_runs_need_the_admin_level_and_the_export_needs_only_the_read_level()
	{
		var reader = new ApiIdentity("t", "u", Role: TenantRole.Reader);
		var writer = new ApiIdentity("t", "u", Role: TenantRole.Writer);
		var admin = new ApiIdentity("t", "u", Role: TenantRole.Admin);

		foreach (var method in new[] { "restoreTenantContent", "checkTenantContent", "checkMigrationTarget" })
		{
			await Assert.That(() => RpcMethodAccess.Require(reader, method)).Throws<RpcAccessDeniedException>();
			await Assert.That(() => RpcMethodAccess.Require(writer, method)).Throws<RpcAccessDeniedException>();
			RpcMethodAccess.Require(admin, method);
		}

		RpcMethodAccess.Require(reader, "exportTenantContent");
	}
}
