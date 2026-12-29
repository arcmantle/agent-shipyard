using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Arcmantle.ThemeStudio;

/// <summary>Custom default theme preset supplied by a host application.</summary>
public sealed class ThemePresetOptions
{
	public required string Name { get; init; }

	public required string Slug { get; init; }

	public string BaseMode { get; init; } = "dark";

	public bool IsActive { get; init; }

	public IReadOnlyDictionary<string, string>? Tokens { get; init; }

	public string? TokensJson { get; init; }

	public string? BackgroundMode { get; init; }

	public string? CanvasScriptSlug { get; init; }

	public double BackgroundOpacity { get; init; } = 0.85;

	public int BackgroundBlurPx { get; init; }

	public double SurfaceOpacity { get; init; } = 0.74;

	public int SurfaceBlurPx { get; init; } = 14;
}

/// <summary>Host-configurable overrides for seeded default themes and tokens.</summary>
public sealed class ThemeDefaultsOptions
{
	public string DarkThemeName { get; set; } = ThemeDefaults.DefaultDarkThemeName;

	public string LightThemeName { get; set; } = ThemeDefaults.DefaultLightThemeName;

	public IReadOnlyDictionary<string, string>? DarkTokens { get; set; }

	public IReadOnlyDictionary<string, string>? LightTokens { get; set; }

	public string? DefaultCanvasScriptSlug { get; set; } = ThemeDefaults.DefaultCanvasScriptSlug;

	public IReadOnlyList<ThemePresetOptions>? CustomDefaultThemes { get; set; }
}

/// <summary>Neutral default themes, built-in canvas script sources, and validation helpers.</summary>
public static partial class ThemeDefaults
{
	public const string DefaultDarkThemeName = "Default Dark";
	private const double MinBackgroundCropSize = 0.05;
	public const string DefaultLightThemeName = "Default Light";

	public const string DefaultCanvasScriptSlug = "constellation-mesh";

	public const string MilkyWayConstellationsSlug = "milky-way-constellations";
	public const string TopographicContoursSlug = "topographic-contours";
	public const string SlimeSimulationSlug = "slime-simulation";
	public const string SolarSystemSlug = "solar-system";
	public const string SupernovaClashSlug = "supernova-clash";
	public const string FirefliesSlug = "fireflies";
	public const string MatrixRainSlug = "matrix-rain";
	public const string SnowfallSlug = "snowfall";
	public const string GustsOfWindSlug = "gusts-of-wind";
	public const string ArrakisSandwormSlug = "arrakis-sandworm";

	public static readonly IReadOnlyList<string> RetiredSystemScriptSlugs =
	[
		"aurora-drift",
		"curl-flow-ribbons",
		"liquid-silk",
		"ocean-caustics",
		"voronoi-glass",
	];

	private const string BuiltInCanvasResourcePrefix = "Arcmantle.ThemeStudio.BuiltInCanvases.";

	public static string ConstellationMeshSourceTs { get; } = LoadBuiltInCanvasSource(DefaultCanvasScriptSlug);
	public static string MilkyWayConstellationsSourceTs { get; } = LoadBuiltInCanvasSource(MilkyWayConstellationsSlug);
	public static string TopographicContoursSourceTs { get; } = LoadBuiltInCanvasSource(TopographicContoursSlug);
	public static string SlimeSimulationSourceTs { get; } = LoadBuiltInCanvasSource(SlimeSimulationSlug);
	public static string SolarSystemSourceTs { get; } = LoadBuiltInCanvasSource(SolarSystemSlug);
	public static string SupernovaClashSourceTs { get; } = LoadBuiltInCanvasSource(SupernovaClashSlug);
	public static string FirefliesSourceTs { get; } = LoadBuiltInCanvasSource(FirefliesSlug);
	public static string MatrixRainSourceTs { get; } = LoadBuiltInCanvasSource(MatrixRainSlug);
	public static string SnowfallSourceTs { get; } = LoadBuiltInCanvasSource(SnowfallSlug);
	public static string GustsOfWindSourceTs { get; } = LoadBuiltInCanvasSource(GustsOfWindSlug);
	public static string ArrakisSandwormSourceTs { get; } = LoadBuiltInCanvasSource(ArrakisSandwormSlug);

	private static string LoadBuiltInCanvasSource(string slug)
	{
		var resourceName = $"{BuiltInCanvasResourcePrefix}{slug}.ts";
		using var stream = typeof(ThemeDefaults).Assembly.GetManifestResourceStream(resourceName)
			?? throw new InvalidOperationException($"Missing built-in canvas resource: {resourceName}");
		using var reader = new StreamReader(stream, Encoding.UTF8);
		return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
	}

	public const string DefaultDarkTokensJson = """
		{
		  "--bg-canvas": "#0f141d",
		  "--bg-surface": "#1b2433",
		  "--bg-elevated": "#243145",
		  "--bg-hover": "#2e3d55",
		  "--bg-active": "#1b314e",
		  "--border-subtle": "#202b3c",
		  "--border-strong": "#4d6280",
		  "--text-primary": "#edf2f8",
		  "--text-secondary": "#9aaac0",
		  "--text-muted": "#7b8ea9",
		  "--accent": "#d6ad4f",
		  "--accent-soft": "rgba(214, 173, 79, 0.16)",
		  "--accent-hover": "#e8c46a",
		  "--success": "#6ee7a8",
		  "--warning": "#f3cb74",
		  "--danger": "#ff9b91"
		}
		""";

	public const string DefaultLightTokensJson = """
		{
		  "--bg-canvas": "#f0f4f9",
		  "--bg-surface": "#ffffff",
		  "--bg-elevated": "#f6f9fc",
		  "--bg-hover": "#e8eff8",
		  "--bg-active": "#e2edfc",
		  "--border-subtle": "#dfe7f1",
		  "--border-strong": "#94a7c0",
		  "--text-primary": "#0f1c2e",
		  "--text-secondary": "#465870",
		  "--text-muted": "#556882",
		  "--accent": "#8a6410",
		  "--accent-soft": "rgba(138, 100, 16, 0.14)",
		  "--accent-hover": "#755309",
		  "--success": "#186342",
		  "--warning": "#85550e",
		  "--danger": "#b42b2b"
		}
		""";

	public static IReadOnlyList<CanvasScriptRecord> CreateDefaultScripts(string ownerId, DateTimeOffset now)
	{
		var normalizedOwner = NormalizeOwnerId(ownerId);
		return
		[
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Constellation Mesh",
				Slug: DefaultCanvasScriptSlug,
				Description: "Interactive floating particle constellation that responds subtly to pointer motion.",
				SourceTs: ConstellationMeshSourceTs,
				IsSystem: true,
				CreatedAt: now,
				UpdatedAt: now),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Milky Way Constellations",
				Slug: MilkyWayConstellationsSlug,
				Description: "Real Milky Way and famous night-sky constellations with accurate star patterns, subtle galactic drift, and interactive pointer highlights.",
				SourceTs: MilkyWayConstellationsSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(1),
				UpdatedAt: now.AddMilliseconds(1)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Topographic Contours",
				Slug: TopographicContoursSlug,
				Description: "Living nautical elevation contour lines drifting smoothly over shaded terrain bands with subtle pointer swells.",
				SourceTs: TopographicContoursSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(2),
				UpdatedAt: now.AddMilliseconds(2)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Slime Simulation",
				Slug: SlimeSimulationSlug,
				Description: "GPU-accelerated Physarum slime mold simulation weaving thin branching networks that continuously migrate toward a relocating food source.",
				SourceTs: SlimeSimulationSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(3),
				UpdatedAt: now.AddMilliseconds(3)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Solar System",
				Slug: SolarSystemSlug,
				Description: "Top-down heliocentric Solar System with elliptical Keplerian planet orbits, orbiting moons, Saturn's rings, asteroid belts, and interactive planet inspection.",
				SourceTs: SolarSystemSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(4),
				UpdatedAt: now.AddMilliseconds(4)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Supernova Clash",
				Slug: SupernovaClashSlug,
				Description: "Deep-space galaxy where supernova shockwaves radiate outward, consume nearby stars, and clash into luminous interference fronts with neighboring blasts.",
				SourceTs: SupernovaClashSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(5),
				UpdatedAt: now.AddMilliseconds(5)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Fireflies",
				Slug: FirefliesSlug,
				Description: "Glowing orbs drift and pulse across the screen using your theme accent colour.",
				SourceTs: FirefliesSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(6),
				UpdatedAt: now.AddMilliseconds(6)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Matrix Rain",
				Slug: MatrixRainSlug,
				Description: "Classic cascading katakana and binary characters tinted with your theme success colour.",
				SourceTs: MatrixRainSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(7),
				UpdatedAt: now.AddMilliseconds(7)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Snowfall",
				Slug: SnowfallSlug,
				Description: "Layered six-armed snow crystals fall slowly and drift sideways when your pointer brushes through them.",
				SourceTs: SnowfallSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(8),
				UpdatedAt: now.AddMilliseconds(8)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Gusts of Wind",
				Slug: GustsOfWindSlug,
				Description: "Long alpine wind ribbons sweep across the screen, bending with your pointer and fading into the backdrop.",
				SourceTs: GustsOfWindSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(9),
				UpdatedAt: now.AddMilliseconds(9)),
			new CanvasScriptRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Arrakis Sandworm",
				Slug: ArrakisSandwormSlug,
				Description: "Top-down view of Arrakis dunes where subterranean sandworms carve eroding trenches, breach with ringed armor, and hunt your pointer thumper.",
				SourceTs: ArrakisSandwormSourceTs,
				IsSystem: true,
				CreatedAt: now.AddMilliseconds(10),
				UpdatedAt: now.AddMilliseconds(10)),
		];
	}

	public static IReadOnlyList<ThemeDefinitionRecord> CreateDefaultThemes(
		string ownerId,
		DateTimeOffset now,
		Guid? defaultCanvasScriptId = null,
		ThemeDefaultsOptions? options = null,
		IReadOnlyDictionary<string, Guid>? scriptIdsBySlug = null)
	{
		var normalizedOwner = NormalizeOwnerId(ownerId);

		if (options?.CustomDefaultThemes is { Count: > 0 } customPresets)
		{
			return CreateCustomDefaultThemes(normalizedOwner, now, defaultCanvasScriptId, customPresets, scriptIdsBySlug);
		}

		var darkName = string.IsNullOrWhiteSpace(options?.DarkThemeName)
			? DefaultDarkThemeName
			: options.DarkThemeName.Trim();
		var lightName = string.IsNullOrWhiteSpace(options?.LightThemeName)
			? DefaultLightThemeName
			: options.LightThemeName.Trim();
		var darkTokensJson = MergeTokensJson(DefaultDarkTokensJson, options?.DarkTokens);
		var lightTokensJson = MergeTokensJson(DefaultLightTokensJson, options?.LightTokens);
		var backgroundMode = defaultCanvasScriptId is not null ? "canvas" : "none";

		return
		[
			new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: darkName,
				Slug: "dark",
				BaseMode: "dark",
				IsSystem: true,
				IsActive: true,
				TokensJson: darkTokensJson,
				BackgroundMode: backgroundMode,
				BackgroundImageId: null,
				CanvasScriptId: defaultCanvasScriptId,
				BackgroundOpacity: 0.85,
				BackgroundBlurPx: 0,
				SurfaceOpacity: 0.74,
				SurfaceBlurPx: 14,
				CreatedAt: now,
				UpdatedAt: now),
			new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: lightName,
				Slug: "light",
				BaseMode: "light",
				IsSystem: true,
				IsActive: false,
				TokensJson: lightTokensJson,
				BackgroundMode: backgroundMode,
				BackgroundImageId: null,
				CanvasScriptId: defaultCanvasScriptId,
				BackgroundOpacity: 0.75,
				BackgroundBlurPx: 0,
				SurfaceOpacity: 0.78,
				SurfaceBlurPx: 14,
				CreatedAt: now.AddMilliseconds(1),
				UpdatedAt: now.AddMilliseconds(1)),
		];
	}

	private static List<ThemeDefinitionRecord> CreateCustomDefaultThemes(
		string normalizedOwner,
		DateTimeOffset now,
		Guid? defaultCanvasScriptId,
		IReadOnlyList<ThemePresetOptions> customPresets,
		IReadOnlyDictionary<string, Guid>? scriptIdsBySlug)
	{
		var records = new List<ThemeDefinitionRecord>(customPresets.Count);
		var usedSlugs = new HashSet<string>(StringComparer.Ordinal);
		var hasActive = false;

		for (var i = 0; i < customPresets.Count; i++)
		{
			var preset = customPresets[i];
			var baseMode = SanitizeBaseMode(preset.BaseMode);
			var name = string.IsNullOrWhiteSpace(preset.Name)
				? (baseMode == "light" ? DefaultLightThemeName : DefaultDarkThemeName)
				: preset.Name.Trim();
			var slug = Slugify(preset.Slug);
			if (string.IsNullOrWhiteSpace(slug))
			{
				slug = Slugify(name);
			}

			if (string.IsNullOrWhiteSpace(slug))
			{
				slug = $"theme-{i + 1}";
			}

			var uniqueSlug = slug;
			var suffix = 2;
			while (!usedSlugs.Add(uniqueSlug))
			{
				uniqueSlug = $"{slug}-{suffix++}";
			}

			Guid? resolvedScriptId = defaultCanvasScriptId;
			if (!string.IsNullOrWhiteSpace(preset.CanvasScriptSlug)
				&& scriptIdsBySlug is not null
				&& scriptIdsBySlug.TryGetValue(preset.CanvasScriptSlug.Trim(), out var mappedScriptId))
			{
				resolvedScriptId = mappedScriptId;
			}

			var backgroundMode = preset.BackgroundMode is not null
				? SanitizeBackgroundMode(preset.BackgroundMode)
				: (resolvedScriptId is not null ? "canvas" : "none");

			var fallbackTokensJson = baseMode == "light" ? DefaultLightTokensJson : DefaultDarkTokensJson;
			var tokensJson = !string.IsNullOrWhiteSpace(preset.TokensJson)
				? JsonSerializer.Serialize(SanitizeTokens(ParseTokens(preset.TokensJson)))
				: MergeTokensJson(fallbackTokensJson, preset.Tokens);

			var isActive = preset.IsActive && !hasActive;
			if (isActive)
			{
				hasActive = true;
			}

			var timestamp = now.AddMilliseconds(i);
			records.Add(new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: name,
				Slug: uniqueSlug,
				BaseMode: baseMode,
				IsSystem: true,
				IsActive: isActive,
				TokensJson: tokensJson,
				BackgroundMode: backgroundMode,
				BackgroundImageId: null,
				CanvasScriptId: backgroundMode is "canvas" or "image-canvas" ? resolvedScriptId : null,
				BackgroundOpacity: ClampBackgroundOpacity(preset.BackgroundOpacity),
				BackgroundBlurPx: ClampBackgroundBlurPx(preset.BackgroundBlurPx),
				SurfaceOpacity: ClampSurfaceOpacity(preset.SurfaceOpacity),
				SurfaceBlurPx: ClampSurfaceBlurPx(preset.SurfaceBlurPx),
				CreatedAt: timestamp,
				UpdatedAt: timestamp));
		}

		if (!hasActive && records.Count > 0)
		{
			records[0] = records[0] with { IsActive = true };
		}

		return records;
	}

	private static string MergeTokensJson(string baseTokensJson, IReadOnlyDictionary<string, string>? overrides)
	{
		if (overrides is null || overrides.Count == 0)
		{
			return baseTokensJson;
		}

		var merged = ParseTokens(baseTokensJson);
		foreach (var (key, value) in SanitizeTokens(overrides))
		{
			merged[key] = value;
		}

		return JsonSerializer.Serialize(merged);
	}

	public static string NormalizeOwnerId(string? ownerId)
	{
		var normalized = ownerId?.Trim() ?? "";
		if (normalized.Length == 0 || normalized.Length > ThemeLimits.MaxOwnerIdLength)
		{
			throw new ThemeValidationException($"Owner ID must be between 1 and {ThemeLimits.MaxOwnerIdLength} characters.");
		}

		return normalized;
	}

	public static BackgroundAssetRecord ValidateBackgroundAsset(string ownerId, BackgroundAssetRecord asset)
	{
		ArgumentNullException.ThrowIfNull(asset);
		var normalizedOwner = NormalizeOwnerId(ownerId);
		var data = asset.Data;
		if (data is null || data.Length == 0)
		{
			throw new ThemeValidationException("Background image data is required.");
		}

		if (data.Length > ThemeLimits.MaxBackgroundImageBytes || asset.SizeBytes > ThemeLimits.MaxBackgroundImageBytes)
		{
			throw new ThemeValidationException("Image exceeds maximum allowed size (5 MB).");
		}

		if (asset.SizeBytes <= 0)
		{
			throw new ThemeValidationException("Background image size must be greater than zero.");
		}

		var mediaType = NormalizeMediaType(asset.ContentType);
		if (!ThemeLimits.AllowedImageTypes.TryGetValue(mediaType, out var extension))
		{
			throw new ThemeValidationException("Unsupported image format. Use PNG, JPEG, WebP, GIF, or AVIF.");
		}

		var fileName = Path.GetFileName(asset.FileName ?? "");
		if (string.IsNullOrWhiteSpace(fileName))
		{
			fileName = $"background-{asset.Id:N}";
		}

		var storedFileName = string.IsNullOrWhiteSpace(asset.StoredFileName)
			? $"{asset.Id:N}{extension}"
			: Path.GetFileName(asset.StoredFileName);

		return asset with
		{
			OwnerId = normalizedOwner,
			FileName = fileName,
			StoredFileName = storedFileName,
			ContentType = mediaType,
			SizeBytes = data.Length,
		};
	}

	public static string NormalizeMediaType(string? contentType)
	{
		if (string.IsNullOrWhiteSpace(contentType))
		{
			return "";
		}

		var semicolon = contentType.IndexOf(';', StringComparison.Ordinal);
		var raw = semicolon >= 0 ? contentType[..semicolon] : contentType;
		return raw.Trim().ToLowerInvariant();
	}

	public static string ValidateCanvasScriptSource(string? sourceTs)
	{
		var source = sourceTs ?? "";
		if (Encoding.UTF8.GetByteCount(source) > ThemeLimits.MaxCanvasScriptBytes)
		{
			throw new ThemeValidationException("Script exceeds 512 KB limit.");
		}

		return source;
	}

	public static Dictionary<string, string> ParseTokens(string json)
	{
		try
		{
			return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>(StringComparer.Ordinal);
		}
		catch (JsonException)
		{
			return new Dictionary<string, string>(StringComparer.Ordinal);
		}
	}

	public static Dictionary<string, string> SanitizeTokens(IReadOnlyDictionary<string, string>? tokens)
	{
		var clean = new Dictionary<string, string>(StringComparer.Ordinal);
		if (tokens is null)
		{
			return clean;
		}

		foreach (var (key, value) in tokens)
		{
			if (key.StartsWith("--", StringComparison.Ordinal)
				&& key.Length <= 64
				&& !string.IsNullOrWhiteSpace(value)
				&& value.Length <= 120)
			{
				clean[key.Trim()] = value.Trim();
			}
		}

		return clean;
	}

	public static Dictionary<string, object> SanitizeCanvasScriptParams(Dictionary<string, JsonElement>? raw)
	{
		var clean = new Dictionary<string, object>(StringComparer.Ordinal);
		if (raw is null)
		{
			return clean;
		}

		foreach (var (rawKey, value) in raw)
		{
			if (clean.Count >= 64)
			{
				break;
			}

			var key = (rawKey ?? "").Trim();
			if (key.Length == 0 || key.Length > 64)
			{
				continue;
			}

			switch (value.ValueKind)
			{
				case JsonValueKind.True:
					clean[key] = true;
					break;
				case JsonValueKind.False:
					clean[key] = false;
					break;
				case JsonValueKind.Number:
					if (value.TryGetDouble(out var number) && double.IsFinite(number))
					{
						clean[key] = number;
					}
					break;
				case JsonValueKind.String:
					var text = value.GetString();
					if (text is not null && text.Length <= 500)
					{
						clean[key] = text;
					}
					break;
			}
		}

		return clean;
	}

	public static Dictionary<string, object> ParseCanvasScriptParams(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return new Dictionary<string, object>(StringComparer.Ordinal);
		}

		try
		{
			var raw = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json);
			return SanitizeCanvasScriptParams(raw);
		}
		catch (JsonException)
		{
			return new Dictionary<string, object>(StringComparer.Ordinal);
		}
	}

	public static string SanitizeBaseMode(string? mode) =>
		string.Equals(mode?.Trim(), "light", StringComparison.OrdinalIgnoreCase) ? "light" : "dark";

	public static string SanitizeBackgroundMode(string? mode) =>
		(mode ?? "none").Trim().ToLowerInvariant() switch
		{
			"image" => "image",
			"canvas" => "canvas",
			"image-canvas" => "image-canvas",
			_ => "none",
		};

	public static string SanitizeBackgroundImageFit(string? fit) =>
		(fit ?? "cover").Trim().ToLowerInvariant() switch
		{
			"contain" => "contain",
			"stretch" => "stretch",
			"center" => "center",
			"tile" => "tile",
			_ => "cover",
		};

	/// <summary>Clamps a crop into the image bounds and returns its JSON, or null when there is nothing to crop.</summary>
	public static string? SerializeBackgroundImageCrop(BackgroundImageCrop? crop)
	{
		if (crop is null
			|| !double.IsFinite(crop.X) || !double.IsFinite(crop.Y)
			|| !double.IsFinite(crop.Width) || !double.IsFinite(crop.Height))
		{
			return null;
		}

		var width = Math.Round(Math.Clamp(crop.Width, MinBackgroundCropSize, 1), 4);
		var height = Math.Round(Math.Clamp(crop.Height, MinBackgroundCropSize, 1), 4);
		if (width >= 1 && height >= 1)
		{
			return null;
		}

		var x = Math.Round(Math.Clamp(crop.X, 0, 1 - width), 4);
		var y = Math.Round(Math.Clamp(crop.Y, 0, 1 - height), 4);
		return JsonSerializer.Serialize(new BackgroundImageCrop(x, y, width, height), JsonSerializerOptions.Web);
	}

	public static BackgroundImageCrop? ParseBackgroundImageCrop(string? json)
	{
		if (string.IsNullOrWhiteSpace(json))
		{
			return null;
		}

		try
		{
			return JsonSerializer.Deserialize<BackgroundImageCrop>(json, JsonSerializerOptions.Web);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	/// <summary>
	/// Resolves the stored image fit and crop for a theme update. A client that sends neither field
	/// keeps the stored crop as long as the image stays the same.
	/// </summary>
	public static (string Fit, string? CropJson) ResolveBackgroundImageLayout(
		ThemeUpsertInput input,
		ThemeDefinitionRecord existing)
	{
		ArgumentNullException.ThrowIfNull(input);
		ArgumentNullException.ThrowIfNull(existing);

		var fit = input.BackgroundImageFit is null
			? existing.BackgroundImageFit
			: SanitizeBackgroundImageFit(input.BackgroundImageFit);
		var keepCrop = input.BackgroundImageFit is null
			&& input.BackgroundImageCrop is null
			&& input.BackgroundImageId == existing.BackgroundImageId;
		return (fit, keepCrop ? existing.BackgroundImageCropJson : SerializeBackgroundImageCrop(input.BackgroundImageCrop));
	}

	public static double ClampBackgroundOpacity(double value) =>
		double.IsFinite(value) ? Math.Clamp(value, 0.05, 1.0) : 0.85;

	public static int ClampBackgroundBlurPx(int value) => Math.Clamp(value, 0, 40);

	public static double ClampSurfaceOpacity(double value) =>
		double.IsFinite(value) ? Math.Clamp(value, 0.35, 1.0) : 0.88;

	public static int ClampSurfaceBlurPx(int value) => Math.Clamp(value, 0, 32);

	private static readonly Dictionary<string, string[]> LegacySystemScriptHashes = new(StringComparer.Ordinal)
	{
		[DefaultCanvasScriptSlug] =
		[
			"7f185faeb07812d1cf7949a80837bc480e347c06a99d64b15f812e8b0bb46fcf",
			"8c29f9a6886e053ea90b76771c6c9928ea4d6c20cdc8bfa13795d6b3d64643ce",
			"1f329dfe88c0931f63151850e078d8928de2773d2235ca6da294542404c718e9",
			"8957a23f09fb7d91b5db9f3bec4442b15e83f8b399404da6461925d8a42c4576",
			"06cfc91371ea0fcd7498a10f26105d98ff0e80f1be1658b1837c673f044205bf",
		],
		[MilkyWayConstellationsSlug] =
		[
			"02118ac2a6975f8bf2a382e2ea3893dc00f60a2930eea4f259679a86f1a9cdb7",
			"519d16faf91b3232cc3692eee3ca0582ee8533756a1e42df5cb4ef3567ecbdd6",
			"4b7cef19946cbe71baba13eb58160431921cac3c864ba17a4fed10502f39c5a6",
		],
		[TopographicContoursSlug] =
		[
			"00a66127d21ae4c549e9f0a34fbea14646e9f5bd7ec9b5907a6a4c59ed5c11a9",
			"a02bbd89d1c4976b60a08b594dc68111b6ea47cd8279e1791ad3ae76df638619",
			"0d7c4bfe7c1ed3ff7d9db960cf03d03cc242fd6b8643cf4957d4a0ce02b8457f",
		],
		[SlimeSimulationSlug] =
		[
			"85569225e1427ca79609dc472bb68892715bdff499f948e6a9281b82432396a9",
			"ce229f9bbab4fc545feb438430c31bc282c8e05922d917118b9849da6288655b",
		],
		[SolarSystemSlug] =
		[
			"3503e4e55934c3805a714035e4eb3ff11e28bdb7a00b4d8acaed476a0107e095",
			"402267152f392257e3255a721b18ab6ccc5a333fe8b3e2df6e42396145eda838",
			"4800a26bf6b29bab6b0e53cee896610f90d495bc42e3189705552bf8654b54f9",
			"dcd4d4ea817e814dfa5a3166813e7aa333f108482ebc807e60b7ef49b17bfe72",
		],
	};

	public static bool HasLegacyDefaultSource(string slug) =>
		LegacySystemScriptHashes.ContainsKey(slug);

	public static bool MatchesLegacyDefaultSource(string slug, string sourceTs)
	{
		if (!LegacySystemScriptHashes.TryGetValue(slug, out var legacyHashes))
		{
			return false;
		}

		var normalized = (sourceTs ?? "").Replace("\r\n", "\n", StringComparison.Ordinal);
		var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
		return legacyHashes.Contains(hash, StringComparer.Ordinal);
	}

	public static string Slugify(string? input) =>
		NonSlugRegex().Replace((input ?? "").Trim().ToLowerInvariant(), "-").Trim('-');

	[GeneratedRegex(@"[^a-z0-9]+")]
	private static partial Regex NonSlugRegex();
}
