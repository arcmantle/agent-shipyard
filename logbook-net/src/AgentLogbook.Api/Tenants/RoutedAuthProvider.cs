using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The login that the endpoints of a routed host use: the identity of the route of the request. A request without a route has
/// no identity, so an endpoint that the router does not cover answers as for a request without a login.
/// </summary>
internal sealed class RoutedAuthProvider(IAuthProvider login) : IAuthProvider
{
	public object Metadata => login.Metadata;

	public bool RequiresLoopback => login.RequiresLoopback;

	public string? BrowserAuthOrigin => login.BrowserAuthOrigin;

	public ValueTask<ApiIdentity?> AuthenticateAsync(HttpContext context) =>
		ValueTask.FromResult(context.Features.Get<TenantRoute>()?.Identity);
}
