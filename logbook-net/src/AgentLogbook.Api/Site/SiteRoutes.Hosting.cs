using System.Globalization;
using System.Text.Json.Nodes;
using AgentLogbook.Api.Auth;
using AgentLogbook.Api.Rpc;
using AgentLogbook.Api.Tenants;
using AgentLogbook.Core.Rpc;
using AgentLogbook.SiteAssets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using AgentLogbook.Storage;

namespace AgentLogbook.Api.Site;

/// <summary>
/// What the website needs besides <c>/api</c>: its files, <c>GET /site-config.json</c> and the stream <c>GET /events</c>. A route that reads data answers a request without a login as HTTP 401 and sets the security headers of the hosted site.
/// The files are the embedded build of <c>web/site</c> (<see cref="EmbeddedSite"/>); each has its own route, so a path that names no file keeps the
/// answer of the host for an unknown path.
/// </summary>
internal static partial class SiteRoutes
{
	private const string EventStreamContentType = "text/event-stream; charset=utf-8";

	private static (string Name, string Value)[] BuildSecurityHeaders(string? browserAuthOrigin)
	{
		var connectSrc = string.IsNullOrWhiteSpace(browserAuthOrigin)
			? "connect-src 'self'"
			: $"connect-src 'self' {browserAuthOrigin}";
		var frameSrc = string.IsNullOrWhiteSpace(browserAuthOrigin)
			? "frame-src 'none'"
			: $"frame-src {browserAuthOrigin}";
		var formAction = string.IsNullOrWhiteSpace(browserAuthOrigin)
			? "form-action 'self'"
			: $"form-action 'self' {browserAuthOrigin}";

		return
		[
			("Content-Security-Policy", string.Join("; ",
				"default-src 'self'",
				// Allow the static @arcmantle/theme-studio opaque-origin canvas sandbox iframe bridge script and in-iframe WebGPU blob scripts.
				"script-src 'self' 'sha256-y1rzLuEP7Yrz9+XdsFe+365mYw5RyD8tSA++jJPf1Qo=' blob:",
				"worker-src 'self' blob:",
				"style-src 'self' 'unsafe-inline'",
				"img-src 'self' data: blob:",
				"font-src 'self' data:",
				connectSrc,
				frameSrc,
				formAction,
				"frame-ancestors 'none'",
				"base-uri 'self'",
				"object-src 'none'")),
			("Referrer-Policy", "no-referrer"),
			("Strict-Transport-Security", "max-age=31536000"),
			("X-Content-Type-Options", "nosniff"),
		];
	}

	public static void MapHosting(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, ILogbookStores stores, RpcMethodRegistry registry)
	{
		var logger = endpoints.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLogbook.Api.Site");
		var changeEvents = ChangeEventBroadcaster.From(endpoints);
		var securityHeaders = BuildSecurityHeaders(authProvider.BrowserAuthOrigin);

		foreach (var asset in EmbeddedSite.All)
		{
			var served = asset;
			Func<HttpContext, Task> handler = async context =>
			{
				ApplySecurityHeaders(context.Response, securityHeaders);
				context.Response.ContentType = served.ContentType;
				context.Response.Headers.CacheControl = served.CacheControl;
				context.Response.ContentLength = served.Content.Length;
				await context.Response.Body.WriteAsync(served.Content, context.RequestAborted);
			};
			endpoints.MapGet($"/{served.Path}", handler);
			if (served.Path == EmbeddedSite.EntryPath)
			{
				endpoints.MapGet("/", handler);
			}
		}

		Func<HttpContext, Task> siteConfig = async context =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				await WriteUnauthorizedAsync(context, securityHeaders);
				return;
			}

			// The host registers the bridge only for the local login, so it is the sign of a local editor.
			var localEditor = endpoints.ServiceProvider.GetService<Arcmantle.ThemeStudio.CanvasScriptEditorBridge>() is not null;
			IResult result;
			try
			{
				if (identity.Tenant is { } hostedTenant)
				{
					result = Json(new JsonObject
					{
						["availableTenants"] = new JsonArray(new JsonObject { ["id"] = identity.TenantId, ["displayName"] = hostedTenant.DisplayName }),
						["currentTenant"] = identity.TenantId,
						["dbPath"] = "",
						["localEditor"] = localEditor,
					});
				}
				else
				{
					var tenants = (JsonArray)(await new SiteRequest(identity, null, context.Request.Query, stores, registry, context.RequestAborted).CallAsync(TenantAdminRpc.ListMethod, null))!;
					var currentTenant = tenants.Any(tenant => tenant!["id"]!.GetValue<string>() == identity.TenantId)
						? identity.TenantId
						: tenants.FirstOrDefault()?["id"]?.GetValue<string>() ?? identity.TenantId;
					result = Json(new JsonObject { ["availableTenants"] = tenants, ["currentTenant"] = currentTenant, ["dbPath"] = "", ["localEditor"] = localEditor });
				}
			}
			catch (Exception exception) when (exception is not OperationCanceledException)
			{
				LogRouteFailed(logger, exception, "/site-config.json");
				result = Results.Text("Internal Server Error", "text/plain; charset=utf-8", statusCode: StatusCodes.Status500InternalServerError);
			}

			ApplySecurityHeaders(context.Response, securityHeaders);
			context.Response.Headers.CacheControl = "no-store";
			await result.ExecuteAsync(context);
		};
		endpoints.MapGet("/site-config.json", siteConfig).Describe(new SiteOperation(
			"Reads the tenants of the login and the current tenant for the website.", typeof(SiteConfig), [], []));

		Func<HttpContext, Task> events = async context =>
		{
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				await WriteUnauthorizedAsync(context, securityHeaders);
				return;
			}

			var isStillAllowed = context.Features.Get<TenantRoute>()?.IsStillAllowed;
			var lifetime = context.RequestServices.GetService<IHostApplicationLifetime>();
			using var stopped = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime?.ApplicationStopping ?? CancellationToken.None);
			using var subscription = changeEvents.Subscribe(identity.TenantId);
			ApplySecurityHeaders(context.Response, securityHeaders);
			context.Response.StatusCode = StatusCodes.Status200OK;
			context.Response.ContentType = EventStreamContentType;
			context.Response.Headers.CacheControl = "no-cache, no-transform";
			var connected = new JsonObject { ["type"] = "connected", ["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
			try
			{
				await context.Response.WriteAsync($"retry: 1000\ndata: {connected.ToJsonString(RpcWire.JsonOptions)}\n\n", stopped.Token);
				await context.Response.Body.FlushAsync(stopped.Token);
				await foreach (var payload in subscription.Reader.ReadAllAsync(stopped.Token))
				{
					// A user who lost the tenant gets no more of its events. The client connects again and is then refused.
					if (isStillAllowed is not null && !await isStillAllowed(stopped.Token))
					{
						break;
					}

					await context.Response.WriteAsync($"data: {payload}\n\n", stopped.Token);
					await context.Response.Body.FlushAsync(stopped.Token);
				}
			}
			catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
			{
				// The client closed the stream or the host stops: the stream ends without an error.
			}
		};
		endpoints.MapGet("/events", events).Describe(new SiteOperation(
			"Opens a stream of server-sent events: one connected event, then the change events of the tenant of the login.",
			typeof(SiteConnectedEvent),
			[typeof(ProjectChangeEvent), typeof(CanvasScriptChangedEvent)],
			[],
			ContentType: "text/event-stream"));
	}

	private static void ApplySecurityHeaders(HttpResponse response, (string Name, string Value)[] securityHeaders)
	{
		foreach (var (name, value) in securityHeaders)
		{
			response.Headers[name] = value;
		}
	}

	private static Task WriteUnauthorizedAsync(HttpContext context, (string Name, string Value)[] securityHeaders)
	{
		ApplySecurityHeaders(context.Response, securityHeaders);
		return Results.Json(new { error = "Invalid or expired bearer token." }, statusCode: StatusCodes.Status401Unauthorized).ExecuteAsync(context);
	}
}
