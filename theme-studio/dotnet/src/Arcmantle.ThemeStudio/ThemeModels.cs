using System.Text.Json;

namespace Arcmantle.ThemeStudio;

/// <summary>Size and content-type limits enforced for theme assets and scripts.</summary>
public static class ThemeLimits
{
	public const long MaxBackgroundImageBytes = 5 * 1024 * 1024;
	public const long MaxCanvasScriptBytes = 512 * 1024;
	public const int MaxOwnerIdLength = 256;

	public static IReadOnlyDictionary<string, string> AllowedImageTypes { get; } =
		new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
		{
			["image/png"] = ".png",
			["image/jpeg"] = ".jpg",
			["image/webp"] = ".webp",
			["image/gif"] = ".gif",
			["image/avif"] = ".avif",
		};
}

/// <summary>Stored definition for a theme owned by a specific owner.</summary>
public sealed record ThemeDefinitionRecord(
	Guid Id,
	string OwnerId,
	string Name,
	string Slug,
	string BaseMode,
	bool IsSystem,
	bool IsActive,
	string TokensJson,
	string BackgroundMode,
	Guid? BackgroundImageId,
	Guid? CanvasScriptId,
	double BackgroundOpacity,
	int BackgroundBlurPx,
	double SurfaceOpacity,
	int SurfaceBlurPx,
	DateTimeOffset CreatedAt,
	DateTimeOffset UpdatedAt,
	string CanvasScriptParamsJson = "{}",
	string BackgroundImageFit = "cover",
	string? BackgroundImageCropJson = null);

/// <summary>Visible part of a background image, as fractions (0 to 1) of the source image.</summary>
public sealed record BackgroundImageCrop(double X, double Y, double Width, double Height);

/// <summary>Stored metadata and optional binary payload for an uploaded background image.</summary>
public sealed record BackgroundAssetRecord(
	Guid Id,
	string OwnerId,
	string FileName,
	string StoredFileName,
	string ContentType,
	long SizeBytes,
	DateTimeOffset CreatedAt,
	byte[]? Data = null);

/// <summary>Stored definition for a canvas backdrop TypeScript script.</summary>
public sealed record CanvasScriptRecord(
	Guid Id,
	string OwnerId,
	string Name,
	string Slug,
	string Description,
	string SourceTs,
	bool IsSystem,
	DateTimeOffset CreatedAt,
	DateTimeOffset UpdatedAt);

/// <summary>Input payload for creating or updating a theme.</summary>
public sealed record ThemeUpsertInput(
	string Name,
	string BaseMode,
	Dictionary<string, string> Tokens,
	string BackgroundMode,
	Guid? BackgroundImageId,
	Guid? CanvasScriptId,
	double BackgroundOpacity,
	int BackgroundBlurPx,
	double SurfaceOpacity,
	int SurfaceBlurPx,
	Dictionary<string, JsonElement>? CanvasScriptParams = null,
	string? BackgroundImageFit = null,
	BackgroundImageCrop? BackgroundImageCrop = null);

/// <summary>Input payload for creating or updating a canvas backdrop script.</summary>
public sealed record CanvasScriptUpsertInput(
	string Name,
	string? Description,
	string SourceTs);

/// <summary>Outcome of deleting a theme or canvas script.</summary>
public enum ThemeDeleteOutcome
{
	Deleted,
	NotFound,
	SystemProtected,
}

/// <summary>Thrown when theme, background asset, or canvas script input fails validation.</summary>
public sealed class ThemeValidationException : Exception
{
	public ThemeValidationException()
	{
	}

	public ThemeValidationException(string message)
		: base(message)
	{
	}

	public ThemeValidationException(string message, Exception innerException)
		: base(message, innerException)
	{
	}
}

/// <summary>Persistence contract for themes, background image assets, and canvas backdrop scripts.</summary>
public interface IThemeStore
{
	Task EnsureSeededAsync(string ownerId, CancellationToken cancellationToken = default);
	Task<ThemeDefinitionRecord?> GetActiveThemeAsync(string ownerId, CancellationToken cancellationToken = default);
	Task<IReadOnlyList<ThemeDefinitionRecord>> ListThemesAsync(string ownerId, CancellationToken cancellationToken = default);
	Task<ThemeDefinitionRecord?> GetThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);
	Task<ThemeDefinitionRecord> CreateThemeAsync(string ownerId, ThemeUpsertInput input, CancellationToken cancellationToken = default);
	Task<ThemeDefinitionRecord?> UpdateThemeAsync(string ownerId, Guid id, ThemeUpsertInput input, CancellationToken cancellationToken = default);
	Task<ThemeDefinitionRecord?> ActivateThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);
	Task<ThemeDeleteOutcome> DeleteThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);

	Task<IReadOnlyList<BackgroundAssetRecord>> ListBackgroundsAsync(string ownerId, CancellationToken cancellationToken = default);
	Task<BackgroundAssetRecord?> GetBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);
	Task<BackgroundAssetRecord> CreateBackgroundAsync(string ownerId, BackgroundAssetRecord asset, CancellationToken cancellationToken = default);
	Task<BackgroundAssetRecord?> DeleteBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);

	Task<IReadOnlyList<CanvasScriptRecord>> ListCanvasScriptsAsync(string ownerId, CancellationToken cancellationToken = default);
	Task<CanvasScriptRecord?> GetCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);
	Task<CanvasScriptRecord> CreateCanvasScriptAsync(string ownerId, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default);
	Task<CanvasScriptRecord?> UpdateCanvasScriptAsync(string ownerId, Guid id, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default);
	Task<ThemeDeleteOutcome> DeleteCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default);
}
