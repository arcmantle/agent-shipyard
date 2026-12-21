using System.Text.Json;
using Xunit;

namespace Arcmantle.ThemeStudio.Tests;

public sealed class ThemeDefaultsAndModelsTests
{
	[Fact]
	public void Default_themes_use_neutral_names_and_16_tokens()
	{
		var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var scriptId = Guid.NewGuid();
		var themes = ThemeDefaults.CreateDefaultThemes("owner-1", now, scriptId);

		Assert.Equal(2, themes.Count);

		var dark = Assert.Single(themes, t => t.Slug == "dark");
		Assert.Equal("Default Dark", dark.Name);
		Assert.Equal("dark", dark.BaseMode);
		Assert.True(dark.IsSystem);
		Assert.True(dark.IsActive);
		Assert.Equal("canvas", dark.BackgroundMode);
		Assert.Equal(scriptId, dark.CanvasScriptId);

		var light = Assert.Single(themes, t => t.Slug == "light");
		Assert.Equal("Default Light", light.Name);
		Assert.Equal("light", light.BaseMode);
		Assert.True(light.IsSystem);
		Assert.False(light.IsActive);
		Assert.Equal("canvas", light.BackgroundMode);
		Assert.Equal(scriptId, light.CanvasScriptId);

		var darkTokens = ThemeDefaults.ParseTokens(dark.TokensJson);
		var lightTokens = ThemeDefaults.ParseTokens(light.TokensJson);
		Assert.Equal(16, darkTokens.Count);
		Assert.Equal(16, lightTokens.Count);
		Assert.Equal("#0f141d", darkTokens["--bg-canvas"]);
		Assert.Equal("#f0f4f9", lightTokens["--bg-canvas"]);

		Assert.DoesNotContain("Quartermaster", dark.Name, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("Quartermaster", light.Name, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("Agent Logbook", dark.Name, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("Agent Logbook", light.Name, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public void Host_options_override_default_theme_names_and_merge_tokens()
	{
		var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var options = new ThemeDefaultsOptions
		{
			DarkThemeName = "  Obsidian Night  ",
			LightThemeName = "Paper Day",
			DarkTokens = new Dictionary<string, string>
			{
				["--accent"] = "#ff5500",
				["not-a-css-var"] = "ignored",
			},
			LightTokens = new Dictionary<string, string>
			{
				["--accent"] = "#0055ff",
			},
		};

		var themes = ThemeDefaults.CreateDefaultThemes("owner-1", now, defaultCanvasScriptId: null, options: options);
		var dark = Assert.Single(themes, t => t.Slug == "dark");
		var light = Assert.Single(themes, t => t.Slug == "light");

		Assert.Equal("Obsidian Night", dark.Name);
		Assert.Equal("Paper Day", light.Name);
		Assert.Equal("none", dark.BackgroundMode);
		Assert.Equal("none", light.BackgroundMode);

		var darkTokens = ThemeDefaults.ParseTokens(dark.TokensJson);
		Assert.Equal("#ff5500", darkTokens["--accent"]);
		Assert.Equal("#0f141d", darkTokens["--bg-canvas"]);
		Assert.False(darkTokens.ContainsKey("not-a-css-var"));

		var lightTokens = ThemeDefaults.ParseTokens(light.TokensJson);
		Assert.Equal("#0055ff", lightTokens["--accent"]);
		Assert.Equal("#f0f4f9", lightTokens["--bg-canvas"]);
	}

	[Fact]
	public void Host_options_support_custom_default_theme_presets()
	{
		var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
		var solarId = Guid.NewGuid();
		var options = new ThemeDefaultsOptions
		{
			CustomDefaultThemes =
			[
				new ThemePresetOptions
				{
					Name = "Midnight",
					Slug = "midnight",
					BaseMode = "dark",
					CanvasScriptSlug = ThemeDefaults.SolarSystemSlug,
					Tokens = new Dictionary<string, string> { ["--accent"] = "#22d3ee" },
					BackgroundOpacity = 2.0,
					SurfaceBlurPx = 100,
				},
				new ThemePresetOptions
				{
					Name = "Daylight",
					Slug = "midnight",
					BaseMode = "light",
					BackgroundMode = "none",
				},
			],
		};

		var themes = ThemeDefaults.CreateDefaultThemes(
			"owner-1",
			now,
			defaultCanvasScriptId: null,
			options: options,
			scriptIdsBySlug: new Dictionary<string, Guid> { [ThemeDefaults.SolarSystemSlug] = solarId });

		Assert.Equal(2, themes.Count);
		Assert.Equal("midnight", themes[0].Slug);
		Assert.True(themes[0].IsActive);
		Assert.True(themes[0].IsSystem);
		Assert.Equal("canvas", themes[0].BackgroundMode);
		Assert.Equal(solarId, themes[0].CanvasScriptId);
		Assert.Equal(1.0, themes[0].BackgroundOpacity);
		Assert.Equal(32, themes[0].SurfaceBlurPx);
		Assert.Equal("#22d3ee", ThemeDefaults.ParseTokens(themes[0].TokensJson)["--accent"]);

		Assert.Equal("midnight-2", themes[1].Slug);
		Assert.False(themes[1].IsActive);
		Assert.Equal("light", themes[1].BaseMode);
		Assert.Equal("none", themes[1].BackgroundMode);
		Assert.Null(themes[1].CanvasScriptId);
	}

	[Fact]
	public void Embedded_builtin_scripts_match_shared_animations_directory()
	{
		var animationsDir = ResolveAnimationsDirectory();
		var expected = new (string Slug, string Source)[]
		{
			(ThemeDefaults.DefaultCanvasScriptSlug, ThemeDefaults.ConstellationMeshSourceTs),
			(ThemeDefaults.MilkyWayConstellationsSlug, ThemeDefaults.MilkyWayConstellationsSourceTs),
			(ThemeDefaults.TopographicContoursSlug, ThemeDefaults.TopographicContoursSourceTs),
			(ThemeDefaults.SlimeSimulationSlug, ThemeDefaults.SlimeSimulationSourceTs),
			(ThemeDefaults.SolarSystemSlug, ThemeDefaults.SolarSystemSourceTs),
		};

		foreach (var (slug, embeddedSource) in expected)
		{
			var filePath = Path.Combine(animationsDir, $"{slug}.ts");
			Assert.True(File.Exists(filePath), $"Expected animation file at {filePath}");
			var diskSource = File.ReadAllText(filePath).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
			Assert.Equal(diskSource, embeddedSource);
		}
	}

	[Fact]
	public void Validation_and_clamping_helpers_enforce_bounds()
	{
		Assert.Throws<ThemeValidationException>(() => ThemeDefaults.NormalizeOwnerId("   "));
		Assert.Throws<ThemeValidationException>(() => ThemeDefaults.NormalizeOwnerId(new string('a', ThemeLimits.MaxOwnerIdLength + 1)));
		Assert.Equal("alice", ThemeDefaults.NormalizeOwnerId("  alice  "));

		Assert.Equal("light", ThemeDefaults.SanitizeBaseMode("LIGHT"));
		Assert.Equal("dark", ThemeDefaults.SanitizeBaseMode("unknown"));

		Assert.Equal("image", ThemeDefaults.SanitizeBackgroundMode("IMAGE"));
		Assert.Equal("canvas", ThemeDefaults.SanitizeBackgroundMode("canvas"));
		Assert.Equal("none", ThemeDefaults.SanitizeBackgroundMode("invalid"));

		Assert.Equal(0.85, ThemeDefaults.ClampBackgroundOpacity(double.NaN));
		Assert.Equal(0.05, ThemeDefaults.ClampBackgroundOpacity(-1));
		Assert.Equal(1.0, ThemeDefaults.ClampBackgroundOpacity(5));
		Assert.Equal(0, ThemeDefaults.ClampBackgroundBlurPx(-3));
		Assert.Equal(40, ThemeDefaults.ClampBackgroundBlurPx(99));

		Assert.Equal(0.88, ThemeDefaults.ClampSurfaceOpacity(double.PositiveInfinity));
		Assert.Equal(0.35, ThemeDefaults.ClampSurfaceOpacity(0.1));
		Assert.Equal(1.0, ThemeDefaults.ClampSurfaceOpacity(2.0));
		Assert.Equal(0, ThemeDefaults.ClampSurfaceBlurPx(-1));
		Assert.Equal(32, ThemeDefaults.ClampSurfaceBlurPx(100));

		Assert.Equal("hello-world-2", ThemeDefaults.Slugify("  Hello, World! 2  "));
		Assert.Equal("image/png", ThemeDefaults.NormalizeMediaType("IMAGE/PNG; charset=utf-8"));

		var oversized = new string('x', (int)ThemeLimits.MaxCanvasScriptBytes + 1);
		Assert.Throws<ThemeValidationException>(() => ThemeDefaults.ValidateCanvasScriptSource(oversized));

		var rawParams = new Dictionary<string, JsonElement>
		{
			["enabled"] = JsonSerializer.SerializeToElement(true),
			["disabled"] = JsonSerializer.SerializeToElement(false),
			["speed"] = JsonSerializer.SerializeToElement(1.5),
			["label"] = JsonSerializer.SerializeToElement("fast"),
			["nested"] = JsonSerializer.SerializeToElement(new { a = 1 }),
			[""] = JsonSerializer.SerializeToElement("ignored"),
		};
		var sanitized = ThemeDefaults.SanitizeCanvasScriptParams(rawParams);
		Assert.Equal(4, sanitized.Count);
		Assert.Equal(true, sanitized["enabled"]);
		Assert.Equal(false, sanitized["disabled"]);
		Assert.Equal(1.5d, sanitized["speed"]);
		Assert.Equal("fast", sanitized["label"]);
	}

	[Fact]
	public void ValidateBackgroundAsset_checks_data_size_and_media_type()
	{
		var now = DateTimeOffset.UtcNow;
		var valid = new BackgroundAssetRecord(
			Guid.NewGuid(),
			"alice",
			"../photo.png",
			"",
			"IMAGE/PNG; charset=binary",
			4,
			now,
			[1, 2, 3, 4]);

		var normalized = ThemeDefaults.ValidateBackgroundAsset("  alice  ", valid);
		Assert.Equal("alice", normalized.OwnerId);
		Assert.Equal("photo.png", normalized.FileName);
		Assert.Equal($"{valid.Id:N}.png", normalized.StoredFileName);
		Assert.Equal("image/png", normalized.ContentType);
		Assert.Equal(4, normalized.SizeBytes);

		Assert.Throws<ThemeValidationException>(() =>
			ThemeDefaults.ValidateBackgroundAsset("alice", valid with { Data = [] }));
		Assert.Throws<ThemeValidationException>(() =>
			ThemeDefaults.ValidateBackgroundAsset("alice", valid with { ContentType = "application/pdf" }));
		Assert.Throws<ThemeValidationException>(() =>
			ThemeDefaults.ValidateBackgroundAsset("alice", valid with { SizeBytes = ThemeLimits.MaxBackgroundImageBytes + 1 }));
	}

	[Fact]
	public void UpgradeLegacyAccentTokens_upgrades_legacy_values_only()
	{
		var legacyDark = """{"--accent":"#2e70e5","--accent-soft":"rgba(108, 180, 255, 0.16)","--accent-hover":"#4285f4","--bg-canvas":"#0f141d"}""";
		var upgraded = ThemeDefaults.UpgradeLegacyAccentTokens("dark", legacyDark);
		Assert.NotNull(upgraded);
		var tokens = ThemeDefaults.ParseTokens(upgraded!);
		Assert.Equal("#d6ad4f", tokens["--accent"]);
		Assert.Equal("#0f141d", tokens["--bg-canvas"]);

		var customDark = """{"--accent":"#112233","--bg-canvas":"#0f141d"}""";
		Assert.Null(ThemeDefaults.UpgradeLegacyAccentTokens("dark", customDark));
	}

	internal static string ResolveAnimationsDirectory()
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir is not null)
		{
			var candidate = Path.Combine(dir.FullName, "animations", "canvas-types.d.ts");
			if (File.Exists(candidate))
			{
				return Path.Combine(dir.FullName, "animations");
			}

			dir = dir.Parent;
		}

		throw new InvalidOperationException("Could not locate theme-studio/animations directory.");
	}
}
