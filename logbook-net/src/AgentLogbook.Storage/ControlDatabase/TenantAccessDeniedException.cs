using AgentLogbook.Core.Rpc;

namespace AgentLogbook.Storage.ControlDatabase;

/// <summary>The user is not an active admin of the tenant. The message is safe to show to the caller.</summary>
public sealed class TenantAccessDeniedException : RpcDomainException
{
	private TenantAccessDeniedException(string message)
		: base(message)
	{
	}

	/// <summary>One answer for an unknown, an archived and a foreign tenant, so it does not say which tenants exist.</summary>
	public static TenantAccessDeniedException NoAccess() => new("The tenant does not exist, or you do not have access to it.");

	public static TenantAccessDeniedException NotAdmin() => new("This operation requires the admin role in this tenant.");
}
