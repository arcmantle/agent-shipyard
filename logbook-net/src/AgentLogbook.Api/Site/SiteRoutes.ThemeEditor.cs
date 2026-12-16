using System.Globalization;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using ThemeStudio;

namespace AgentLogbook.Api.Site;

/// <summary>
/// The external editor bridge for canvas scripts. Only the Local API host maps it: a host with another auth provider has no
/// <c>open-editor</c> route, so the answer there is HTTP 404.
/// </summary>
internal static partial class SiteRoutes
{
	internal const string CanvasScriptChangedType = "canvas-script-changed";

	internal static void MapCanvasScriptEditor(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, CanvasScriptEditorBridge bridge, LocalTenantRouter? tenantRouter = null)
	{
		endpoints.MapPost("/api/themes/scripts/{id:guid}/open-editor", async (Guid id, HttpContext context) =>
		{
			context.Response.Headers.CacheControl = "no-store";
			var identity = await authProvider.AuthenticateAsync(context);
			if (identity is null)
			{
				return EditorError(StatusCodes.Status401Unauthorized, "Authentication is required.");
			}

			// A page that rebinds a DNS name to this port sends another Host name or a foreign Origin: refuse both.
			if (!LocalHostControl.IsLoopbackHost(context.Request.Host.Host)
				|| (context.Request.Headers.Origin.FirstOrDefault() is { Length: > 0 } origin
					&& !(Uri.TryCreate(origin, UriKind.Absolute, out var originUri) && LocalHostControl.IsLoopbackHost(originUri.Host) && originUri.Authority.Equals(context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))))
			{
				return EditorError(StatusCodes.Status403Forbidden, "The editor bridge accepts requests from the local site only.");
			}

			// A JSON content type cannot come from a plain cross-site form, so a web page of another origin cannot start an editor.
			if (!context.Request.HasJsonContentType())
			{
				return EditorError(StatusCodes.Status400BadRequest, "Send the request as application/json.");
			}

			OpenCanvasEditorRequest? request;
			try
			{
				request = await JsonSerializer.DeserializeAsync<OpenCanvasEditorRequest>(context.Request.Body, RpcWire.JsonOptions, context.RequestAborted);
			}
			catch (JsonException)
			{
				request = null;
			}

			if (!TryParseEditor(request?.Editor, out var editor))
			{
				return EditorError(StatusCodes.Status400BadRequest, "Editor must be 'zed' or 'vscode'.");
			}

			try
			{
				var ownerId = ThemeDefaults.NormalizeOwnerId($"{identity.TenantId}:{identity.UserName}");
				var session = await bridge.OpenAsync(ownerId, id, editor, LocalTenantRouter.ScopeKey(tenantRouter, identity), context.RequestAborted);
				return session is null
					? Results.NotFound()
					: Results.Json(new OpenCanvasEditorResponse(session.Folder, session.ScriptFile), RpcWire.JsonOptions);
			}
			catch (CanvasEditorLaunchException exception)
			{
				return EditorError(StatusCodes.Status500InternalServerError, exception.Message);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ThemeValidationException)
			{
				return EditorError(StatusCodes.Status500InternalServerError, $"Cannot prepare the script files: {exception.Message}");
			}
		}).WithMetadata(new HttpMethodMetadata(["POST"]));
	}

	/// <summary>The callback that sends an <c>/events</c> message to the tenant of the editor session when a save was stored.</summary>
	internal static Action<CanvasScriptSaved> CanvasScriptSavedPublisher(ChangeEventBroadcaster broadcaster) =>
		saved => broadcaster.Publish(
			saved.NotifyKey,
			JsonSerializer.Serialize(
				new CanvasScriptChangedEvent(
					CanvasScriptChangedType,
					"canvas-script",
					saved.ScriptId.ToString(),
					saved.UpdatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture),
					DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)),
				RpcWire.JsonOptions));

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

	private static IResult EditorError(int statusCode, string message) =>
		Results.Json(new ThemeErrorDto(message), RpcWire.JsonOptions, statusCode: statusCode);
}
