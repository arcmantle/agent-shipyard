using System.Globalization;
using System.Text.Json;
using AgentLogbook.Api.Auth;
using AgentLogbook.Core.Rpc;
using Arcmantle.ThemeStudio;
using Microsoft.AspNetCore.Routing;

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
		endpoints.MapCanvasScriptEditorEndpoints(
			bridge,
			new CanvasScriptEditorEndpointOptions
			{
				ResolveOwnerAsync = async context =>
				{
					var identity = await authProvider.AuthenticateAsync(context);
					return identity is null ? null : $"{identity.TenantId}:{identity.UserName}";
				},
				ResolveNotifyKeyAsync = async context =>
				{
					var identity = await authProvider.AuthenticateAsync(context);
					return identity is null ? null : LocalTenantRouter.ScopeKey(tenantRouter, identity);
				},
			});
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
}
