using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Http;

namespace AgentLogbook.Api.Tenants;

/// <summary>What a request says about its tenant. Every <see cref="ITenantRouter"/> reads it here.</summary>
internal static class TenantRequest
{
	private const string AccessibleTenantsPath = "/api/tenants";
	private const string AccessRequestPath = "/api/access-request";
	private const string AccessRequestNotePath = "/api/access-request/note";
	private const string EventsPath = "/events";
	private const string SiteConfigPath = "/site-config.json";

	/// <summary>The kind of the path. It matches as the routing of the host does: without case and with an optional trailing slash.</summary>
	public static TenantPath PathOf(HttpRequest request)
	{
		var path = NormalizePath(request);
		bool Is(string route) => path.Equals(route, StringComparison.OrdinalIgnoreCase);

		return Is(RpcWire.Path) ? TenantPath.Rpc
			: Is(EventsPath) ? TenantPath.Events
			: Is(DirectQuery.Path) ? TenantPath.DirectQuery
			: Is(SiteConfigPath) || request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase) ? TenantPath.Site
			: TenantPath.Other;
	}

	/// <summary>True for <c>GET /api/tenants</c>, which lists the user's active tenants from the control database without a data-database route.</summary>
	public static bool IsAccessibleTenantsRequest(HttpRequest request) =>
		HttpMethods.IsGet(request.Method)
		&& NormalizePath(request).Equals(AccessibleTenantsPath, StringComparison.OrdinalIgnoreCase);

	/// <summary>
	/// True for authenticated self-service access-request routes (<c>GET /api/access-request</c> and
	/// <c>POST /api/access-request/note</c>), which only touch the control database and are allowed for Pending/Denied users.
	/// </summary>
	public static bool IsAccessRequestSelfServiceRequest(HttpRequest request)
	{
		var path = NormalizePath(request);
		return (HttpMethods.IsGet(request.Method) && path.Equals(AccessRequestPath, StringComparison.OrdinalIgnoreCase))
			|| (HttpMethods.IsPost(request.Method) && path.Equals(AccessRequestNotePath, StringComparison.OrdinalIgnoreCase));
	}

	private static string NormalizePath(HttpRequest request)
	{
		var rawPath = request.Path.Value ?? string.Empty;
		return rawPath.Length > 1 ? rawPath.TrimEnd('/') : rawPath;
	}

	/// <summary>
	/// The tenant that the request names in <see cref="RpcWire.TenantHeader"/>, or null when it names none. A blank or repeated
	/// value is the empty text, which names no tenant, so it never selects the default. <c>/events</c> may name the tenant in
	/// the <c>tenant</c> query parameter, because <c>EventSource</c> cannot send headers.
	/// </summary>
	public static string? ReadTenant(HttpRequest request, TenantPath path)
	{
		if (!request.Headers.TryGetValue(RpcWire.TenantHeader, out var values)
			&& !(path == TenantPath.Events && request.Query.TryGetValue("tenant", out values)))
		{
			return null;
		}

		return values.Count == 1 && !string.IsNullOrWhiteSpace(values[0]) ? values[0]!.Trim() : string.Empty;
	}
}
