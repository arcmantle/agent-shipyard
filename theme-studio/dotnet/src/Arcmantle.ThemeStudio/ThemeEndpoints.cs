using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Arcmantle.ThemeStudio;

/// <summary>Resolves the owner identifier for an incoming theme API request, or returns <c>null</c> when unauthenticated.</summary>
public delegate ValueTask<string?> ThemeOwnerResolver(HttpContext context);

/// <summary>Configuration options for <see cref="ThemeEndpoints.MapThemeEndpoints(IEndpointRouteBuilder, IThemeStore, ThemeOwnerResolver, ThemeEndpointOptions?)"/>.</summary>
public sealed class ThemeEndpointOptions
{
	public const string DefaultRoutePrefix = "/api/themes";

	public string RoutePrefix { get; set; } = DefaultRoutePrefix;

	/// <summary>
	/// Optional public URL prefix used when building response URLs (such as <see cref="ThemeItemDto.BackgroundImageUrl"/>,
	/// <see cref="BackgroundAssetDto.Url"/>, and <c>Location</c> headers) when endpoints sit behind a reverse proxy.
	/// Defaults to <see cref="RoutePrefix"/> when null or blank.
	/// </summary>
	public string? PublicUrlPrefix { get; set; }

	public TimeProvider? TimeProvider { get; set; }
}

public sealed record ThemeItemDto(
	Guid Id,
	string Name,
	string Slug,
	string BaseMode,
	bool IsSystem,
	bool IsActive,
	Dictionary<string, string> Tokens,
	string BackgroundMode,
	Guid? BackgroundImageId,
	string? BackgroundImageUrl,
	Guid? CanvasScriptId,
	string? CanvasScriptName,
	string? CanvasScriptSource,
	Dictionary<string, object> CanvasScriptParams,
	double BackgroundOpacity,
	int BackgroundBlurPx,
	double SurfaceOpacity,
	int SurfaceBlurPx,
	DateTimeOffset UpdatedAt,
	string BackgroundImageFit = "cover",
	BackgroundImageCrop? BackgroundImageCrop = null);

public sealed record UpsertThemePayload(
	string Name,
	string BaseMode,
	Dictionary<string, string>? Tokens,
	string BackgroundMode,
	Guid? BackgroundImageId,
	Guid? CanvasScriptId,
	Dictionary<string, JsonElement>? CanvasScriptParams,
	double BackgroundOpacity,
	int BackgroundBlurPx,
	double SurfaceOpacity,
	int SurfaceBlurPx,
	string? BackgroundImageFit = null,
	BackgroundImageCrop? BackgroundImageCrop = null);

public sealed record BackgroundAssetDto(
	Guid Id,
	string FileName,
	string ContentType,
	long SizeBytes,
	string Url,
	DateTimeOffset CreatedAt);

public sealed record CanvasScriptDto(
	Guid Id,
	string Name,
	string Slug,
	string Description,
	string SourceTs,
	bool IsSystem,
	DateTimeOffset CreatedAt,
	DateTimeOffset UpdatedAt);

public sealed record UpsertCanvasScriptPayload(
	string Name,
	string? Description,
	string SourceTs);

public sealed record ThemeErrorDto(string Error);

/// <summary>ASP.NET Core minimal API endpoints for themes, background images, and canvas scripts.</summary>
public static class ThemeEndpoints
{
	private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

	public static RouteGroupBuilder MapThemeEndpoints(
		this IEndpointRouteBuilder endpoints,
		IThemeStore store,
		ThemeOwnerResolver resolveOwner,
		ThemeEndpointOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(endpoints);
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(resolveOwner);

		return MapThemeEndpointsCore(endpoints, _ => store, resolveOwner, options);
	}

	public static RouteGroupBuilder MapThemeEndpoints(
		this IEndpointRouteBuilder endpoints,
		ThemeOwnerResolver resolveOwner,
		ThemeEndpointOptions? options = null)
	{
		ArgumentNullException.ThrowIfNull(endpoints);
		ArgumentNullException.ThrowIfNull(resolveOwner);

		return MapThemeEndpointsCore(
			endpoints,
			static context => context.RequestServices.GetRequiredService<IThemeStore>(),
			resolveOwner,
			options);
	}

	private static RouteGroupBuilder MapThemeEndpointsCore(
		IEndpointRouteBuilder endpoints,
		Func<HttpContext, IThemeStore> resolveStore,
		ThemeOwnerResolver resolveOwner,
		ThemeEndpointOptions? options)
	{
		var prefix = NormalizeRoutePrefix(options?.RoutePrefix);
		var publicPrefix = string.IsNullOrWhiteSpace(options?.PublicUrlPrefix)
			? prefix
			: NormalizeRoutePrefix(options.PublicUrlPrefix);
		var urlPrefix = publicPrefix == "/" ? "" : publicPrefix;
		var group = endpoints.MapGroup(prefix);

		group.MapGet("/active", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var theme = await store.GetActiveThemeAsync(ownerId, context.RequestAborted);
				if (theme is null)
				{
					return Results.NotFound();
				}

				var (scriptSource, scriptName) = await LoadScriptMetadataAsync(store, ownerId, theme.CanvasScriptId, context.RequestAborted);
				return JsonOk(ToThemeDto(theme, urlPrefix, scriptSource, scriptName));
			}))
			.Produces<ThemeItemDto>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Read the active theme and linked canvas script source.");

		group.MapGet("/", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var themes = await store.ListThemesAsync(ownerId, context.RequestAborted);
				return JsonOk(themes.Select(theme => ToThemeDto(theme, urlPrefix, null, null)).ToList());
			}))
			.Produces<List<ThemeItemDto>>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.WithSummary("List all themes for the resolved owner.");

		group.MapPost("/", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var (payload, invalidJson) = await ReadJsonAsync<UpsertThemePayload>(context.Request, context.RequestAborted);
				if (invalidJson || payload is null)
				{
					return JsonError(StatusCodes.Status400BadRequest, "Invalid JSON request body.");
				}

				if (string.IsNullOrWhiteSpace(payload.Name))
				{
					return JsonError(StatusCodes.Status400BadRequest, "Theme name is required.");
				}

				try
				{
					var store = resolveStore(context);
					var created = await store.CreateThemeAsync(ownerId, ToUpsertInput(payload), context.RequestAborted);
					return JsonCreated(context, $"{urlPrefix}/{created.Id}", ToThemeDto(created, urlPrefix, null, null));
				}
				catch (ThemeValidationException ex)
				{
					return JsonError(StatusCodes.Status400BadRequest, ex.Message);
				}
			}))
			.Produces<ThemeItemDto>(StatusCodes.Status201Created)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.WithSummary("Create a custom theme.");

		group.MapPut("/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var (payload, invalidJson) = await ReadJsonAsync<UpsertThemePayload>(context.Request, context.RequestAborted);
				if (invalidJson || payload is null)
				{
					return JsonError(StatusCodes.Status400BadRequest, "Invalid JSON request body.");
				}

				try
				{
					var store = resolveStore(context);
					var updated = await store.UpdateThemeAsync(ownerId, id, ToUpsertInput(payload), context.RequestAborted);
					if (updated is null)
					{
						return Results.NotFound();
					}

					var (scriptSource, scriptName) = await LoadScriptMetadataAsync(store, ownerId, updated.CanvasScriptId, context.RequestAborted);
					return JsonOk(ToThemeDto(updated, urlPrefix, scriptSource, scriptName));
				}
				catch (ThemeValidationException ex)
				{
					return JsonError(StatusCodes.Status400BadRequest, ex.Message);
				}
			}))
			.Produces<ThemeItemDto>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Update an existing theme.");

		group.MapPost("/{id:guid}/activate", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var activated = await store.ActivateThemeAsync(ownerId, id, context.RequestAborted);
				if (activated is null)
				{
					return Results.NotFound();
				}

				var (scriptSource, scriptName) = await LoadScriptMetadataAsync(store, ownerId, activated.CanvasScriptId, context.RequestAborted);
				return JsonOk(ToThemeDto(activated, urlPrefix, scriptSource, scriptName));
			}))
			.Produces<ThemeItemDto>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Set a theme as active.");

		group.MapDelete("/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var outcome = await store.DeleteThemeAsync(ownerId, id, context.RequestAborted);
				return outcome switch
				{
					ThemeDeleteOutcome.NotFound => Results.NotFound(),
					ThemeDeleteOutcome.SystemProtected => JsonError(StatusCodes.Status400BadRequest, "Built-in Dark and Light themes cannot be deleted."),
					_ => Results.NoContent(),
				};
			}))
			.Produces(StatusCodes.Status204NoContent)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Delete a custom theme.");

		group.MapGet("/backgrounds", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var assets = await store.ListBackgroundsAsync(ownerId, context.RequestAborted);
				return JsonOk(assets.Select(asset => ToBackgroundDto(asset, urlPrefix)).ToList());
			}))
			.Produces<List<BackgroundAssetDto>>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.WithSummary("List uploaded background images.");

		group.MapPost("/backgrounds", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, ownerId =>
				HandleBackgroundUploadAsync(context, resolveStore(context), ownerId, urlPrefix, options)))
			.DisableAntiforgery()
			.Produces<BackgroundAssetDto>(StatusCodes.Status201Created)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces<ThemeErrorDto>(StatusCodes.Status413PayloadTooLarge)
			.WithSummary("Upload a custom background image (max 5 MB).");

		group.MapGet("/backgrounds/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var asset = await store.GetBackgroundAsync(ownerId, id, context.RequestAborted);
				if (asset?.Data is not { Length: > 0 } data)
				{
					context.Response.Headers.CacheControl = "no-store";
					return Results.NotFound();
				}

				context.Response.Headers.CacheControl = "private, max-age=31536000, immutable";
				context.Response.StatusCode = StatusCodes.Status200OK;
				context.Response.ContentType = asset.ContentType;
				context.Response.ContentLength = data.Length;
				await context.Response.Body.WriteAsync(data, context.RequestAborted);
				return Results.Empty;
			}, setNoStore: false))
			.Produces(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Stream an uploaded background image.");

		group.MapDelete("/backgrounds/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var deleted = await store.DeleteBackgroundAsync(ownerId, id, context.RequestAborted);
				return deleted is null ? Results.NotFound() : Results.NoContent();
			}))
			.Produces(StatusCodes.Status204NoContent)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Delete an uploaded background image.");

		group.MapGet("/scripts", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var scripts = await store.ListCanvasScriptsAsync(ownerId, context.RequestAborted);
				return JsonOk(scripts.Select(ToCanvasScriptDto).ToList());
			}))
			.Produces<List<CanvasScriptDto>>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.WithSummary("List canvas animation scripts.");

		group.MapGet("/scripts/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var script = await store.GetCanvasScriptAsync(ownerId, id, context.RequestAborted);
				return script is null ? Results.NotFound() : JsonOk(ToCanvasScriptDto(script));
			}))
			.Produces<CanvasScriptDto>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Get a canvas animation script by ID.");

		group.MapPost("/scripts", Task<IResult> (HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var (input, parseError) = await ParseCanvasScriptCreateAsync(context.Request, context.RequestAborted);
				if (parseError is not null)
				{
					return parseError;
				}

				try
				{
					var store = resolveStore(context);
					var created = await store.CreateCanvasScriptAsync(ownerId, input!, context.RequestAborted);
					return JsonCreated(context, $"{urlPrefix}/scripts/{created.Id}", ToCanvasScriptDto(created));
				}
				catch (ThemeValidationException ex)
				{
					return JsonError(StatusCodes.Status400BadRequest, ex.Message);
				}
			}))
			.DisableAntiforgery()
			.Produces<CanvasScriptDto>(StatusCodes.Status201Created)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces<ThemeErrorDto>(StatusCodes.Status413PayloadTooLarge)
			.WithSummary("Create a canvas animation script from JSON or an uploaded .ts/.js file.");

		group.MapPut("/scripts/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var (payload, invalidJson) = await ReadJsonAsync<UpsertCanvasScriptPayload>(context.Request, context.RequestAborted);
				if (invalidJson || payload is null)
				{
					return JsonError(StatusCodes.Status400BadRequest, "Invalid JSON request body.");
				}

				var sourceTs = payload.SourceTs ?? "";
				if (Encoding.UTF8.GetByteCount(sourceTs) > ThemeLimits.MaxCanvasScriptBytes)
				{
					return JsonError(StatusCodes.Status413PayloadTooLarge, "Script exceeds 512 KB limit.");
				}

				try
				{
					var store = resolveStore(context);
					var updated = await store.UpdateCanvasScriptAsync(
						ownerId,
						id,
						new CanvasScriptUpsertInput(payload.Name, payload.Description, sourceTs),
						context.RequestAborted);
					return updated is null ? Results.NotFound() : JsonOk(ToCanvasScriptDto(updated));
				}
				catch (ThemeValidationException ex)
				{
					return JsonError(StatusCodes.Status400BadRequest, ex.Message);
				}
			}))
			.Produces<CanvasScriptDto>(StatusCodes.Status200OK)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.Produces<ThemeErrorDto>(StatusCodes.Status413PayloadTooLarge)
			.WithSummary("Update a canvas animation script.");

		group.MapDelete("/scripts/{id:guid}", (Guid id, HttpContext context) =>
			WithOwnerAsync(context, resolveOwner, async ownerId =>
			{
				var store = resolveStore(context);
				var outcome = await store.DeleteCanvasScriptAsync(ownerId, id, context.RequestAborted);
				return outcome switch
				{
					ThemeDeleteOutcome.NotFound => Results.NotFound(),
					ThemeDeleteOutcome.SystemProtected => JsonError(StatusCodes.Status400BadRequest, "Built-in starter scripts cannot be deleted (you can edit or duplicate them)."),
					_ => Results.NoContent(),
				};
			}))
			.Produces(StatusCodes.Status204NoContent)
			.Produces<ThemeErrorDto>(StatusCodes.Status400BadRequest)
			.Produces<ThemeErrorDto>(StatusCodes.Status401Unauthorized)
			.Produces(StatusCodes.Status404NotFound)
			.WithSummary("Delete a custom canvas animation script.");

		return group;
	}

	private static async Task<IResult> WithOwnerAsync(
		HttpContext context,
		ThemeOwnerResolver resolveOwner,
		Func<string, Task<IResult>> action,
		bool setNoStore = true)
	{
		if (setNoStore)
		{
			context.Response.Headers.CacheControl = "no-store";
		}

		var rawOwner = await resolveOwner(context);
		if (string.IsNullOrWhiteSpace(rawOwner))
		{
			context.Response.Headers.CacheControl = "no-store";
			return JsonError(StatusCodes.Status401Unauthorized, "Authentication is required.");
		}

		string ownerId;
		try
		{
			ownerId = ThemeDefaults.NormalizeOwnerId(rawOwner);
		}
		catch (ThemeValidationException ex)
		{
			context.Response.Headers.CacheControl = "no-store";
			return JsonError(StatusCodes.Status400BadRequest, ex.Message);
		}

		return await action(ownerId);
	}

	private static async Task<IResult> HandleBackgroundUploadAsync(
		HttpContext context,
		IThemeStore store,
		string ownerId,
		string urlPrefix,
		ThemeEndpointOptions? options)
	{
		if (!context.Request.HasFormContentType)
		{
			return JsonError(StatusCodes.Status400BadRequest, "Expected multipart/form-data upload with an image file.");
		}

		IFormCollection form;
		try
		{
			form = await context.Request.ReadFormAsync(context.RequestAborted);
		}
		catch (InvalidDataException ex) when (ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase))
		{
			return JsonError(StatusCodes.Status413PayloadTooLarge, "Image exceeds maximum allowed size (5 MB).");
		}
		catch (InvalidDataException)
		{
			return JsonError(StatusCodes.Status400BadRequest, "Invalid multipart form upload.");
		}

		var file = form.Files.Count > 0 ? form.Files[0] : null;
		if (file is null || file.Length == 0)
		{
			return JsonError(StatusCodes.Status400BadRequest, "No image file provided.");
		}

		if (file.Length > ThemeLimits.MaxBackgroundImageBytes)
		{
			return JsonError(StatusCodes.Status413PayloadTooLarge, "Image exceeds maximum allowed size (5 MB).");
		}

		var mediaType = ThemeDefaults.NormalizeMediaType(file.ContentType);
		if (!ThemeLimits.AllowedImageTypes.TryGetValue(mediaType, out var extension))
		{
			return JsonError(StatusCodes.Status400BadRequest, "Unsupported image format. Use PNG, JPEG, WebP, GIF, or AVIF.");
		}

		await using var uploadStream = file.OpenReadStream();
		var (payloadBytes, tooLarge) = await ReadBoundedAsync(uploadStream, ThemeLimits.MaxBackgroundImageBytes, context.RequestAborted);
		if (tooLarge)
		{
			return JsonError(StatusCodes.Status413PayloadTooLarge, "Image exceeds maximum allowed size (5 MB).");
		}

		if (payloadBytes is null || payloadBytes.Length == 0)
		{
			return JsonError(StatusCodes.Status400BadRequest, "No image file provided.");
		}

		var clock = ResolveTimeProvider(context, options);
		var id = Guid.NewGuid();
		var asset = new BackgroundAssetRecord(
			Id: id,
			OwnerId: ownerId,
			FileName: Path.GetFileName(file.FileName ?? ""),
			StoredFileName: $"{id:N}{extension}",
			ContentType: mediaType,
			SizeBytes: payloadBytes.Length,
			CreatedAt: clock.GetUtcNow(),
			Data: payloadBytes);

		try
		{
			var created = await store.CreateBackgroundAsync(ownerId, asset, context.RequestAborted);
			var dto = ToBackgroundDto(created, urlPrefix);
			return JsonCreated(context, dto.Url, dto);
		}
		catch (ThemeValidationException ex)
		{
			return JsonError(StatusCodes.Status400BadRequest, ex.Message);
		}
	}

	private static async Task<(CanvasScriptUpsertInput? Input, IResult? Error)> ParseCanvasScriptCreateAsync(
		HttpRequest request,
		CancellationToken cancellationToken)
	{
		if (request.HasFormContentType)
		{
			IFormCollection form;
			try
			{
				form = await request.ReadFormAsync(cancellationToken);
			}
			catch (InvalidDataException ex) when (ex.Message.Contains("length limit", StringComparison.OrdinalIgnoreCase))
			{
				return (null, JsonError(StatusCodes.Status413PayloadTooLarge, "Script exceeds 512 KB limit."));
			}
			catch (InvalidDataException)
			{
				return (null, JsonError(StatusCodes.Status400BadRequest, "Invalid multipart form upload."));
			}

			var file = form.Files.Count > 0 ? form.Files[0] : null;
			if (file is null || file.Length == 0)
			{
				return (null, JsonError(StatusCodes.Status400BadRequest, "Provide a .ts or .js script file."));
			}

			if (file.Length > ThemeLimits.MaxCanvasScriptBytes)
			{
				return (null, JsonError(StatusCodes.Status413PayloadTooLarge, "Script exceeds 512 KB limit."));
			}

			await using var stream = file.OpenReadStream();
			var (scriptBytes, tooLarge) = await ReadBoundedAsync(stream, ThemeLimits.MaxCanvasScriptBytes, cancellationToken);
			if (tooLarge)
			{
				return (null, JsonError(StatusCodes.Status413PayloadTooLarge, "Script exceeds 512 KB limit."));
			}

			if (scriptBytes is null || scriptBytes.Length == 0)
			{
				return (null, JsonError(StatusCodes.Status400BadRequest, "Provide a .ts or .js script file."));
			}

			var sourceTs = Encoding.UTF8.GetString(scriptBytes).TrimStart('\uFEFF');
			if (string.IsNullOrWhiteSpace(sourceTs))
			{
				return (null, JsonError(StatusCodes.Status400BadRequest, "Script source cannot be empty."));
			}

			var formName = form["name"].FirstOrDefault()?.Trim();
			var fileName = Path.GetFileName(file.FileName ?? "");
			var name = !string.IsNullOrWhiteSpace(formName)
				? formName
				: Path.GetFileNameWithoutExtension(fileName);
			if (string.IsNullOrWhiteSpace(name))
			{
				return (null, JsonError(StatusCodes.Status400BadRequest, "Script name is required."));
			}

			var formDescription = form["description"].FirstOrDefault()?.Trim();
			var description = !string.IsNullOrWhiteSpace(formDescription)
				? formDescription
				: $"Uploaded from {fileName}";

			return (new CanvasScriptUpsertInput(name, description, sourceTs), null);
		}

		var (payload, invalidJson) = await ReadJsonAsync<UpsertCanvasScriptPayload>(request, cancellationToken);
		if (invalidJson || payload is null)
		{
			return (null, JsonError(StatusCodes.Status400BadRequest, "Invalid JSON request body."));
		}

		if (string.IsNullOrWhiteSpace(payload.Name) || string.IsNullOrWhiteSpace(payload.SourceTs))
		{
			return (null, JsonError(StatusCodes.Status400BadRequest, "Name and sourceTs are required."));
		}

		if (Encoding.UTF8.GetByteCount(payload.SourceTs) > ThemeLimits.MaxCanvasScriptBytes)
		{
			return (null, JsonError(StatusCodes.Status413PayloadTooLarge, "Script exceeds 512 KB limit."));
		}

		return (new CanvasScriptUpsertInput(payload.Name.Trim(), payload.Description?.Trim() ?? "", payload.SourceTs), null);
	}

	private static async Task<(T? Value, bool InvalidJson)> ReadJsonAsync<T>(
		HttpRequest request,
		CancellationToken cancellationToken)
	{
		try
		{
			var value = await JsonSerializer.DeserializeAsync<T>(request.Body, JsonOptions, cancellationToken);
			return (value, false);
		}
		catch (JsonException)
		{
			return (default, true);
		}
		catch (NotSupportedException)
		{
			return (default, true);
		}
	}

	private static async Task<(byte[]? Bytes, bool TooLarge)> ReadBoundedAsync(
		Stream stream,
		long maxBytes,
		CancellationToken cancellationToken)
	{
		using var buffer = new MemoryStream();
		var chunk = new byte[(int)Math.Min(maxBytes, 65536)];
		long total = 0;
		while (true)
		{
			var read = await stream.ReadAsync(chunk, cancellationToken);
			if (read == 0)
			{
				break;
			}

			total += read;
			if (total > maxBytes)
			{
				return (null, true);
			}

			buffer.Write(chunk, 0, read);
		}

		return (buffer.ToArray(), false);
	}

	private static async Task<(string? SourceTs, string? Name)> LoadScriptMetadataAsync(
		IThemeStore store,
		string ownerId,
		Guid? scriptId,
		CancellationToken cancellationToken)
	{
		if (scriptId is not Guid id)
		{
			return (null, null);
		}

		var script = await store.GetCanvasScriptAsync(ownerId, id, cancellationToken);
		return (script?.SourceTs, script?.Name);
	}

	private static TimeProvider ResolveTimeProvider(HttpContext context, ThemeEndpointOptions? options) =>
		options?.TimeProvider
		?? context.RequestServices.GetService<TimeProvider>()
		?? TimeProvider.System;

	internal static string NormalizeRoutePrefix(string? rawPrefix)
	{
		if (string.IsNullOrWhiteSpace(rawPrefix))
		{
			return ThemeEndpointOptions.DefaultRoutePrefix;
		}

		var trimmed = rawPrefix.Trim().TrimEnd('/');
		if (trimmed.Length == 0)
		{
			return "/";
		}

		return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
	}

	private static ThemeUpsertInput ToUpsertInput(UpsertThemePayload payload) =>
		new(
			Name: payload.Name,
			BaseMode: payload.BaseMode,
			Tokens: payload.Tokens ?? new Dictionary<string, string>(StringComparer.Ordinal),
			BackgroundMode: payload.BackgroundMode,
			BackgroundImageId: payload.BackgroundImageId,
			CanvasScriptId: payload.CanvasScriptId,
			BackgroundOpacity: payload.BackgroundOpacity,
			BackgroundBlurPx: payload.BackgroundBlurPx,
			SurfaceOpacity: payload.SurfaceOpacity,
			SurfaceBlurPx: payload.SurfaceBlurPx,
			CanvasScriptParams: payload.CanvasScriptParams,
			BackgroundImageFit: payload.BackgroundImageFit,
			BackgroundImageCrop: payload.BackgroundImageCrop);

	private static ThemeItemDto ToThemeDto(
		ThemeDefinitionRecord theme,
		string urlPrefix,
		string? scriptSource,
		string? scriptName) =>
		new(
			Id: theme.Id,
			Name: theme.Name,
			Slug: theme.Slug,
			BaseMode: theme.BaseMode,
			IsSystem: theme.IsSystem,
			IsActive: theme.IsActive,
			Tokens: ThemeDefaults.ParseTokens(theme.TokensJson),
			BackgroundMode: theme.BackgroundMode,
			BackgroundImageId: theme.BackgroundImageId,
			BackgroundImageUrl: theme.BackgroundImageId is Guid backgroundId
				? $"{urlPrefix}/backgrounds/{backgroundId}"
				: null,
			CanvasScriptId: theme.CanvasScriptId,
			CanvasScriptName: scriptName,
			CanvasScriptSource: scriptSource,
			CanvasScriptParams: ThemeDefaults.ParseCanvasScriptParams(theme.CanvasScriptParamsJson),
			BackgroundOpacity: theme.BackgroundOpacity,
			BackgroundBlurPx: theme.BackgroundBlurPx,
			SurfaceOpacity: theme.SurfaceOpacity,
			SurfaceBlurPx: theme.SurfaceBlurPx,
			UpdatedAt: theme.UpdatedAt,
			BackgroundImageFit: theme.BackgroundImageFit,
			BackgroundImageCrop: ThemeDefaults.ParseBackgroundImageCrop(theme.BackgroundImageCropJson));

	private static BackgroundAssetDto ToBackgroundDto(BackgroundAssetRecord asset, string urlPrefix) =>
		new(
			Id: asset.Id,
			FileName: asset.FileName,
			ContentType: asset.ContentType,
			SizeBytes: asset.SizeBytes,
			Url: $"{urlPrefix}/backgrounds/{asset.Id}",
			CreatedAt: asset.CreatedAt);

	private static CanvasScriptDto ToCanvasScriptDto(CanvasScriptRecord script) =>
		new(
			Id: script.Id,
			Name: script.Name,
			Slug: script.Slug,
			Description: script.Description,
			SourceTs: script.SourceTs,
			IsSystem: script.IsSystem,
			CreatedAt: script.CreatedAt,
			UpdatedAt: script.UpdatedAt);

	private static IResult JsonOk<T>(T value) =>
		Results.Json(value, JsonOptions, statusCode: StatusCodes.Status200OK);

	private static IResult JsonCreated<T>(HttpContext context, string location, T value)
	{
		context.Response.Headers.Location = location;
		return Results.Json(value, JsonOptions, statusCode: StatusCodes.Status201Created);
	}

	private static IResult JsonError(int statusCode, string message) =>
		Results.Json(new ThemeErrorDto(message), JsonOptions, statusCode: statusCode);
}
