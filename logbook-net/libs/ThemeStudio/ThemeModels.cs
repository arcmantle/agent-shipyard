using System.Text.Json;

namespace ThemeStudio;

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
	string CanvasScriptParamsJson = "{}");

public sealed record BackgroundAssetRecord(
	Guid Id,
	string OwnerId,
	string FileName,
	string StoredFileName,
	string ContentType,
	long SizeBytes,
	DateTimeOffset CreatedAt,
	byte[]? Data = null);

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
	Dictionary<string, JsonElement>? CanvasScriptParams = null);

public sealed record CanvasScriptUpsertInput(
	string Name,
	string? Description,
	string SourceTs);

public enum ThemeDeleteOutcome
{
	Deleted,
	NotFound,
	SystemProtected,
}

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
