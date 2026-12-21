using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Arcmantle.ThemeStudio;

/// <summary>Resolves the notification key forwarded to <see cref="CanvasScriptEditorBridge.OpenAsync"/>.</summary>
public delegate ValueTask<string?> CanvasScriptNotifyKeyResolver(HttpContext context);

/// <summary>Configuration options for <see cref="CanvasScriptEditorEndpoints.MapCanvasScriptEditorEndpoints(IEndpointRouteBuilder, CanvasScriptEditorBridge, CanvasScriptEditorEndpointOptions)"/>.</summary>
public sealed class CanvasScriptEditorEndpointOptions
{
	public const string DefaultRoutePrefix = ThemeEndpointOptions.DefaultRoutePrefix;

	/// <summary>Base route prefix. Defaults to <c>/api/themes</c>.</summary>
	public string RoutePrefix { get; set; } = DefaultRoutePrefix;

	/// <summary>When <c>true</c> (default), rejects requests whose Host or Origin is not a loopback address matching the request Host.</summary>
	public bool RequireLoopbackOnly { get; set; } = true;

	/// <summary>Resolves the authenticated owner identifier for an incoming request, or returns <c>null</c> when unauthenticated.</summary>
	public required ThemeOwnerResolver ResolveOwnerAsync { get; set; }

	/// <summary>Optionally resolves the notification key forwarded to <see cref="CanvasScriptEditorBridge.OpenAsync"/>. Defaults to the normalized owner identifier.</summary>
	public CanvasScriptNotifyKeyResolver? ResolveNotifyKeyAsync { get; set; }
}

public sealed record OpenCanvasScriptEditorPayload(string Editor);

public sealed record OpenCanvasScriptEditorResponse(string Folder, string File);

/// <summary>Optional ASP.NET Core minimal API endpoints for the external Canvas Script Editor Bridge.</summary>
public static class CanvasScriptEditorEndpoints
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public static RouteGroupBuilder MapCanvasScriptEditorEndpoints(
		this IEndpointRouteBuilder endpoints,
		CanvasScriptEditorBridge bridge,
		CanvasScriptEditorEndpointOptions options)
	{
		ArgumentNullException.ThrowIfNull(endpoints);
		ArgumentNullException.ThrowIfNull(bridge);
		ArgumentNullException.ThrowIfNull(options);
		if (options.ResolveOwnerAsync is null)
		{
			throw new ArgumentException("ResolveOwnerAsync must be configured.", nameof(options));
		}

		return MapEndpointsCore(endpoints, _ => bridge, options);
	}

	public static RouteGroupBuilder MapCanvasScriptEditorEndpoints(
		this IEndpointRouteBuilder endpoints,
		CanvasScriptEditorEndpointOptions options)
	{
		ArgumentNullException.ThrowIfNull(endpoints);
		ArgumentNullException.ThrowIfNull(options);
		if (options.ResolveOwnerAsync is null)
		{
			throw new ArgumentException("ResolveOwnerAsync must be configured.", nameof(options));
		}

		return MapEndpointsCore(
			endpoints,
			static context => context.RequestServices.GetRequiredService<CanvasScriptEditorBridge>(),
			options);
	}

	private static RouteGroupBuilder MapEndpointsCore(
		IEndpointRouteBuilder endpoints,
		Func<HttpContext, CanvasScriptEditorBridge> resolveBridge,
		CanvasScriptEditorEndpointOptions options)
	{
		var prefix = ThemeEndpoints.NormalizeRoutePrefix(options.RoutePrefix);
		var group = endpoints.MapGroup(prefix);

		group.MapPost("/scripts/{id:guid}/open-editor", async Task<IResult> (Guid id, HttpContext context) =>
		{
			context.Response.Headers.CacheControl = "no-store";

			var rawOwner = await options.ResolveOwnerAsync(context);
			if (string.IsNullOrWhiteSpace(rawOwner))
			{
				return JsonError(StatusCodes.Status401Unauthorized, "Authentication is required.");
			}

			string ownerId;
			try
			{
				ownerId = ThemeDefaults.NormalizeOwnerId(rawOwner);
			}
			catch (ThemeValidationException ex)
			{
				return JsonError(StatusCodes.Status400BadRequest, ex.Message);
			}

			if (options.RequireLoopbackOnly && !IsAllowedLocalRequest(context.Request))
			{
				return JsonError(StatusCodes.Status403Forbidden, "The editor bridge accepts requests from the local site only.");
			}

			if (!context.Request.HasJsonContentType())
			{
				return JsonError(StatusCodes.Status400BadRequest, "Send the request as application/json.");
			}

			OpenCanvasScriptEditorPayload? payload;
			try
			{
				payload = await JsonSerializer.DeserializeAsync<OpenCanvasScriptEditorPayload>(
					context.Request.Body,
					JsonOptions,
					context.RequestAborted);
			}
			catch (Exception ex) when (ex is JsonException or NotSupportedException)
			{
				payload = null;
			}

			if (!TryParseEditor(payload?.Editor, out var editor))
			{
				return JsonError(StatusCodes.Status400BadRequest, "Editor must be 'zed' or 'vscode'.");
			}

			try
			{
				var notifyKey = options.ResolveNotifyKeyAsync is null
					? ownerId
					: await options.ResolveNotifyKeyAsync(context) ?? ownerId;
				var bridge = resolveBridge(context);
				var session = await bridge.OpenAsync(ownerId, id, editor, notifyKey, context.RequestAborted);
				return session is null
					? Results.NotFound()
					: Results.Json(new OpenCanvasScriptEditorResponse(session.Folder, session.ScriptFile), JsonOptions);
			}
			catch (CanvasEditorLaunchException ex)
			{
				return JsonError(StatusCodes.Status500InternalServerError, ex.Message);
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ThemeValidationException)
			{
				return JsonError(StatusCodes.Status500InternalServerError, $"Cannot prepare the script files: {ex.Message}");
			}
		})
		.Produces<OpenCanvasScriptEditorResponse>(StatusCodes.Status200OK)
		.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
		.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
		.Produces<ThemeErrorDto>(StatusCodes.Status403Forbidden)
		.Produces(StatusCodes.Status404NotFound)
		.Produces<ThemeErrorDto>(StatusCodes.Status500InternalServerError)
		.WithSummary("Open a canvas script in an external editor.");

		return group;
	}

	private static bool IsAllowedLocalRequest(HttpRequest request)
	{
		if (!IsLoopbackHost(request.Host.Host))
		{
			return false;
		}

		var origins = request.Headers.Origin;
		if (origins.Count == 0)
		{
			return true;
		}

		if (origins.Count > 1)
		{
			return false;
		}

		var origin = origins[0];
		if (string.IsNullOrEmpty(origin))
		{
			return true;
		}

		return Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
			&& IsLoopbackHost(originUri.Host)
			&& originUri.Authority.Equals(request.Host.Value, StringComparison.OrdinalIgnoreCase);
	}

	internal static bool IsLoopbackHost(string host) =>
		host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
		|| (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

	private static bool TryParseEditor(string? value, out CanvasEditorKind editor)
	{
		switch (value?.Trim().ToLowerInvariant())
		{
			case "zed":
				editor = CanvasEditorKind.Zed;
				return true;
			case "vscode" or "code":
				editor = CanvasEditorKind.VsCode;
				return true;
			default:
				editor = default;
				return false;
		}
	}

	private static IResult JsonError(int statusCode, string message) =>
		Results.Json(new ThemeErrorDto(message), JsonOptions, statusCode: statusCode);
}
