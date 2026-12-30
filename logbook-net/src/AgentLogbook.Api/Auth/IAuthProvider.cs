using AgentLogbook.Storage.ControlDatabase;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Auth;

/// <summary>
/// The tenant and the user that a request acts as. A provider that knows the display name of the user sets it, and the host then
/// registers the name in the user directory of the tenant.
/// </summary>
/// <param name="TenantId">The tenant ID of the rows that the request reads and writes.</param>
/// <param name="UserName">The external subject identity of the user.</param>
/// <param name="DisplayName">The display name of the user, when the login has one.</param>
/// <param name="Role">
/// The role of the user in the tenant of the request. It limits the RPC methods that the request may call (see
/// <see cref="Rpc.RpcMethodAccess"/>). Null does not limit the request: only a host without tenant roles gives null.
/// </param>
/// <param name="Email">The email claim of the login.</param>
/// <param name="Upn">The user principal name claim of the login.</param>
/// <param name="IsInstanceAdmin">True when the login may administer the instance. It gives no access to the data of a tenant.</param>
public sealed record ApiIdentity(
	string TenantId,
	string UserName,
	string? DisplayName = null,
	TenantRole? Role = null,
	string? Email = null,
	string? Upn = null,
	bool IsInstanceAdmin = false)
{
	/// <summary>The OIDC issuer of the login, when available.</summary>
	public string? Issuer { get; init; }

	/// <summary>The tenant of the request in the control database. Only a routed hosted request has it.</summary>
	public ControlTenant? Tenant { get; init; }

	/// <summary>The ID of the user in the control database. Only a routed hosted request has it.</summary>
	public Guid? ControlUserId { get; init; }

	/// <summary>The recorded control-database user for this request. Only a routed hosted request has it.</summary>
	public ControlUser? ControlUser { get; init; }

	/// <summary>The ID of the own personal tenant of the user. Only a routed hosted request has it.</summary>
	public Guid? PersonalTenantId { get; init; }
}

/// <summary>
/// The one place where the API host learns who a request acts as. The production host uses generic OIDC.
/// The Local API host uses <see cref="LocalLoopbackAuthProvider"/>.
/// </summary>
public interface IAuthProvider
{
	/// <summary>The content of the <c>auth</c> field of the discovery document. It names the provider.</summary>
	object Metadata { get; }

	/// <summary>True when the provider accepts requests without a login. The host then listens on loopback addresses only.</summary>
	bool RequiresLoopback { get; }

	/// <summary>The external browser authentication origin allowed by the site Content-Security-Policy, or null in local mode.</summary>
	string? BrowserAuthOrigin => null;

	/// <summary>The identity of the request, or null when the request is not allowed.</summary>
	ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context);
}
