using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Auth;

/// <summary>
/// The tenant and the user that a request acts as. A provider that knows the display name of the user sets it, and the host then
/// registers the name in the user directory of the tenant. <paramref name="Roles"/> are the app roles of a deployment login; they limit the RPC
/// methods that the login may call (see <see cref="Rpc.RpcMethodAccess"/>). A provider that gives no role list (null) does not limit the login.
/// </summary>
public sealed record ApiIdentity(string TenantId, string UserName, string? DisplayName = null, IReadOnlyList<string>? Roles = null);

/// <summary>
/// The one place where the API host learns who a request acts as. The production host uses Entra ID.
/// The Local API host uses <see cref="LocalNoAuthProvider"/>.
/// </summary>
public interface IAuthProvider
{
	/// <summary>The content of the <c>auth</c> field of the discovery document. It names the provider.</summary>
	object Metadata { get; }

	/// <summary>True when the provider accepts requests without a login. The host then listens on loopback addresses only.</summary>
	bool RequiresLoopback { get; }

	/// <summary>The identity of the request, or null when the request is not allowed.</summary>
	ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context);
}
