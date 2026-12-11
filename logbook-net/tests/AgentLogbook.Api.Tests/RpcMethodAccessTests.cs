using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;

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
	public async Task A_login_with_roles_gets_the_highest_level_that_its_roles_grant_and_a_login_without_roles_is_not_limited()
	{
		await Assert.That(RpcMethodAccess.Granted([])).IsEqualTo(RpcAccess.Read);
		await Assert.That(RpcMethodAccess.Granted(["Logbook.Reader"])).IsEqualTo(RpcAccess.Read);
		await Assert.That(RpcMethodAccess.Granted(["Logbook.Writer", "Logbook.Reader"])).IsEqualTo(RpcAccess.Write);
		await Assert.That(RpcMethodAccess.Granted(["Logbook.Reader", "Logbook.Admin"])).IsEqualTo(RpcAccess.Admin);

		RpcMethodAccess.Require(new ApiIdentity("t", "u"), "saveInstructionSource");
		await Assert.That(() => RpcMethodAccess.Require(new ApiIdentity("t", "u", Roles: ["Logbook.Writer"]), "unknownNewMethod")).Throws<RpcAccessDeniedException>();
	}
}
