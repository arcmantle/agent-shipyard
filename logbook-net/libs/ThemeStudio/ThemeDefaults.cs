using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ThemeStudio;

public static partial class ThemeDefaults
{
	public const string DefaultCanvasScriptSlug = "constellation-mesh";

	public const string MilkyWayConstellationsSlug = "milky-way-constellations";
	public const string TopographicContoursSlug = "topographic-contours";
	public const string SlimeSimulationSlug = "slime-simulation";
	public const string SolarSystemSlug = "solar-system";

	public static readonly IReadOnlyList<string> RetiredSystemScriptSlugs =
	[
		"aurora-drift",
		"curl-flow-ribbons",
		"liquid-silk",
		"ocean-caustics",
		"voronoi-glass",
	];

	private const string BuiltInCanvasResourcePrefix = "ThemeStudio.BuiltInCanvases.";

	public static string ConstellationMeshSourceTs { get; } = LoadBuiltInCanvasSource(DefaultCanvasScriptSlug);
	public static string MilkyWayConstellationsSourceTs { get; } = LoadBuiltInCanvasSource(MilkyWayConstellationsSlug);
	public static string TopographicContoursSourceTs { get; } = LoadBuiltInCanvasSource(TopographicContoursSlug);
	public static string SlimeSimulationSourceTs { get; } = LoadBuiltInCanvasSource(SlimeSimulationSlug);
	public static string SolarSystemSourceTs { get; } = LoadBuiltInCanvasSource(SolarSystemSlug);

	private static string LoadBuiltInCanvasSource(string slug)
	{
		var resourceName = $"{BuiltInCanvasResourcePrefix}{slug}.ts";
		using var stream = typeof(ThemeDefaults).Assembly.GetManifestResourceStream(resourceName)
			?? throw new InvalidOperationException($"Missing built-in canvas resource: {resourceName}");
		using var reader = new StreamReader(stream, Encoding.UTF8);
		return reader.ReadToEnd().Replace("\r\n", "\n").TrimEnd('\n');
	}

	public const string QuartermasterDarkTokensJson = """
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

	public const string QuartermasterLightTokensJson = """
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
		];
	}

	public static IReadOnlyList<ThemeDefinitionRecord> CreateDefaultThemes(
		string ownerId,
		DateTimeOffset now,
		Guid? defaultCanvasScriptId = null)
	{
		var normalizedOwner = NormalizeOwnerId(ownerId);
		var backgroundMode = defaultCanvasScriptId is not null ? "canvas" : "none";
		return
		[
			new ThemeDefinitionRecord(
				Id: Guid.NewGuid(),
				OwnerId: normalizedOwner,
				Name: "Quartermaster Dark",
				Slug: "dark",
				BaseMode: "dark",
				IsSystem: true,
				IsActive: true,
				TokensJson: QuartermasterDarkTokensJson,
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
				Name: "Quartermaster Light",
				Slug: "light",
				BaseMode: "light",
				IsSystem: true,
				IsActive: false,
				TokensJson: QuartermasterLightTokensJson,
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

	public static Dictionary<string, string> SanitizeTokens(Dictionary<string, string>? tokens)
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
			_ => "none",
		};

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

private static readonly Dictionary<string, Dictionary<string, string>> LegacyAccentTokens = new(StringComparer.Ordinal)
	{
		["dark"] = new(StringComparer.Ordinal)
		{
			["--accent"] = "#2e70e5",
			["--accent-soft"] = "rgba(108, 180, 255, 0.16)",
			["--accent-hover"] = "#4285f4",
		},
		["light"] = new(StringComparer.Ordinal)
		{
			["--accent"] = "#1d58c4",
			["--accent-soft"] = "rgba(29, 88, 196, 0.14)",
			["--accent-hover"] = "#1a4db0",
		},
	};

	/// <summary>
	/// Returns the stored tokens of a built-in theme with its accent keys moved to the current defaults, or <c>null</c> when nothing changes.
	/// A key moves only when it still has the value of an earlier built-in theme, so a color that the user chose stays. Other keys are never touched.
	/// </summary>
	public static string? UpgradeLegacyAccentTokens(string slug, string tokensJson)
	{
		if (!LegacyAccentTokens.TryGetValue(slug, out var legacy))
		{
			return null;
		}

		Dictionary<string, string>? stored;
		Dictionary<string, string>? current;
		try
		{
			stored = JsonSerializer.Deserialize<Dictionary<string, string>>(tokensJson);
			current = JsonSerializer.Deserialize<Dictionary<string, string>>(slug == "dark" ? QuartermasterDarkTokensJson : QuartermasterLightTokensJson);
		}
		catch (JsonException)
		{
			return null;
		}

		if (stored is null || current is null)
		{
			return null;
		}

		var changed = false;
		foreach (var (key, legacyValue) in legacy)
		{
			if (stored.TryGetValue(key, out var value) && string.Equals(value, legacyValue, StringComparison.OrdinalIgnoreCase) && current.TryGetValue(key, out var next))
			{
				stored[key] = next;
				changed = true;
			}
		}

		return changed ? JsonSerializer.Serialize(stored) : null;
	}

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
