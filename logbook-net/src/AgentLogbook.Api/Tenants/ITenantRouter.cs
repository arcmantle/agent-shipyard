using AgentLogbook.Api.Auth;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tenants;

/// <summary>
/// The tenant-routing seam of the API host. The Local API host routes by the registered tenant name, and the production host
/// by the control database. Both hosts have the same endpoints, and their stores are <see cref="TenantRoutedStores"/>.
/// </summary>
internal interface ITenantRouter
{
	/// <summary>Decides the tenant of one request, before the endpoint runs.</summary>
	/// <param name="context">The request.</param>
	/// <param name="path">The kind of endpoint that the path names.</param>
	/// <param name="login">The login of the host.</param>
	ValueTask<TenantDecision> RouteAsync(HttpContext context, TenantPath path, IAuthProvider login);
}

/// <summary>The kind of endpoint of a request, as far as tenant routing is concerned.</summary>
internal enum TenantPath
{
	/// <summary>A route without tenant data: discovery, probes, the files of the website and the control routes of the local host.</summary>
	Other,
	Rpc,
	Events,
	DirectQuery,

	/// <summary>A route under <c>/api</c>, or <c>/site-config.json</c>.</summary>
	Site,
}

/// <summary>The tenant of one request.</summary>
/// <param name="Key">The key of the stores (<see cref="Storage.TenantRouteContext"/>), the live events and the in-memory caches.</param>
/// <param name="Identity">What the endpoint acts as. Null answers the request as one without a login.</param>
/// <param name="IsStillAllowed">False when the user lost the tenant after the request started. Null means that access does not change.</param>
internal sealed record TenantRoute(string Key, ApiIdentity? Identity, Func<CancellationToken, ValueTask<bool>>? IsStillAllowed = null);

/// <summary>A request that gets no tenant. No endpoint runs.</summary>
internal sealed record TenantRejection(int StatusCode, string Message, string? ApprovalStatus = null);

/// <summary>A route, a rejection, or neither: a request without a route has no tenant data.</summary>
internal readonly record struct TenantDecision(TenantRoute? Route, TenantRejection? Rejection)
{
	public static TenantDecision To(TenantRoute route) => new(route, null);

	public static TenantDecision Reject(int statusCode, string message, string? approvalStatus = null) =>
		new(null, new TenantRejection(statusCode, message, approvalStatus));
}
