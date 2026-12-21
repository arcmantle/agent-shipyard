using AgentLogbook.Api.Auth;
using Arcmantle.ThemeStudio;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace AgentLogbook.Api.Site;

/// <summary>
/// Thin adapter that maps <see cref="ThemeEndpoints"/> under <c>/api/themes/*</c> using the active
/// <see cref="IAuthProvider"/> login identity and registers <see cref="SiteOperation"/> metadata for OpenAPI generation.
/// </summary>
internal static partial class SiteRoutes
{
	internal static void MapThemes(IEndpointRouteBuilder endpoints, IAuthProvider authProvider, IThemeStore themeStore)
	{
		var group = endpoints.MapThemeEndpoints(
			themeStore,
			async context =>
			{
				var identity = await authProvider.AuthenticateAsync(context);
				return identity is null ? null : $"{identity.TenantId}:{identity.UserName}";
			});

		((IEndpointConventionBuilder)group).Finally(AttachThemeOpenApiMetadata);
	}

	private static void AttachThemeOpenApiMetadata(EndpointBuilder builder)
	{
		if (builder is not RouteEndpointBuilder routeBuilder)
		{
			return;
		}

		var rawPath = routeBuilder.RoutePattern.RawText ?? string.Empty;
		var normalizedPath = rawPath.TrimEnd('/');
		var method = builder.Metadata
			.OfType<HttpMethodMetadata>()
			.SelectMany(metadata => metadata.HttpMethods)
			.FirstOrDefault() ?? HttpMethods.Get;

		var (operation, accepts) = (method, normalizedPath) switch
		{
			("GET", "/api/themes/active") => (
				ThemeOp("Reads the active theme and linked canvas script source.", typeof(ThemeItemDto), "GET"),
				null),
			("GET", "/api/themes") => (
				ThemeOp("Lists all themes for the authenticated login.", typeof(List<ThemeItemDto>), "GET"),
				null),
			("POST", "/api/themes") => (
				ThemeOp("Creates a custom theme.", typeof(ThemeItemDto), "POST", body: typeof(UpsertThemePayload)),
				new ThemeAcceptsMetadata(typeof(UpsertThemePayload), ["application/json"])),
			("PUT", "/api/themes/{id:guid}") => (
				ThemeOp("Updates an existing theme.", typeof(ThemeItemDto), "PUT", body: typeof(UpsertThemePayload)),
				new ThemeAcceptsMetadata(typeof(UpsertThemePayload), ["application/json"])),
			("POST", "/api/themes/{id:guid}/activate") => (
				ThemeOp("Activates a theme for the authenticated login.", typeof(ThemeItemDto), "POST"),
				null),
			("DELETE", "/api/themes/{id:guid}") => (
				ThemeOp("Deletes a custom theme.", typeof(void), "DELETE"),
				null),
			("GET", "/api/themes/backgrounds") => (
				ThemeOp("Lists uploaded background images.", typeof(List<BackgroundAssetDto>), "GET"),
				null),
			("POST", "/api/themes/backgrounds") => (
				ThemeOp("Uploads a custom background image (max 5 MB).", typeof(BackgroundAssetDto), "POST"),
				new ThemeAcceptsMetadata(typeof(IFormFile), ["multipart/form-data"])),
			("GET", "/api/themes/backgrounds/{id:guid}") => (
				ThemeOp("Streams an uploaded background image.", typeof(byte[]), "GET", contentType: "application/octet-stream"),
				null),
			("DELETE", "/api/themes/backgrounds/{id:guid}") => (
				ThemeOp("Deletes an uploaded background image.", typeof(void), "DELETE"),
				null),
			("GET", "/api/themes/scripts") => (
				ThemeOp("Lists canvas animation scripts.", typeof(List<CanvasScriptDto>), "GET"),
				null),
			("GET", "/api/themes/scripts/{id:guid}") => (
				ThemeOp("Reads a canvas animation script by ID.", typeof(CanvasScriptDto), "GET"),
				null),
			("POST", "/api/themes/scripts") => (
				ThemeOp("Creates a canvas animation script from JSON or an uploaded file.", typeof(CanvasScriptDto), "POST", body: typeof(UpsertCanvasScriptPayload)),
				new ThemeAcceptsMetadata(typeof(UpsertCanvasScriptPayload), ["application/json", "multipart/form-data"])),
			("PUT", "/api/themes/scripts/{id:guid}") => (
				ThemeOp("Updates a canvas animation script.", typeof(CanvasScriptDto), "PUT", body: typeof(UpsertCanvasScriptPayload)),
				new ThemeAcceptsMetadata(typeof(UpsertCanvasScriptPayload), ["application/json"])),
			("DELETE", "/api/themes/scripts/{id:guid}") => (
				ThemeOp("Deletes a custom canvas animation script.", typeof(void), "DELETE"),
				null),
			_ => throw new InvalidOperationException($"Unmapped Theme Studio endpoint for OpenAPI: {method} {rawPath}"),
		};

		builder.Metadata.Add(operation);
		if (accepts is not null)
		{
			builder.Metadata.Add(accepts);
		}
	}

	private static SiteOperation ThemeOp(
		string summary,
		Type result,
		string method,
		Type? body = null,
		string contentType = "application/json") =>
		new(
			Summary: summary,
			Result: result,
			Alternatives: [],
			Query: [],
			Body: body,
			Method: method,
			Failure: null,
			ContentType: contentType,
			IncludeCommonQuery: false);

	private sealed class ThemeAcceptsMetadata(Type requestType, IReadOnlyList<string> contentTypes) : IAcceptsMetadata
	{
		public IReadOnlyList<string> ContentTypes { get; } = contentTypes;

		public Type? RequestType { get; } = requestType;

		public bool IsOptional => false;
	}
}
