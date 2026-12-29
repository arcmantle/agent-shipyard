using System.Text.Json;
using Xunit;

namespace Arcmantle.ThemeStudio.Tests;

public sealed class InMemoryThemeStoreTests
{
	[Fact]
	public async Task EnsureSeeded_seeds_neutral_themes_and_all_eleven_builtin_scripts_idempotently()
	{
		var store = new InMemoryThemeStore();

		await store.EnsureSeededAsync("alice");
		await store.EnsureSeededAsync("alice");

		var themes = await store.ListThemesAsync("alice");
		var scripts = await store.ListCanvasScriptsAsync("alice");
		var active = await store.GetActiveThemeAsync("alice");

		Assert.Equal(2, themes.Count);
		Assert.Equal(11, scripts.Count);
		Assert.NotNull(active);
		Assert.Equal("dark", active!.Slug);
		Assert.Equal("Default Dark", active.Name);
		Assert.True(active.IsSystem);
		Assert.True(active.IsActive);
		Assert.Equal("canvas", active.BackgroundMode);

		var constellation = Assert.Single(scripts, s => s.Slug == ThemeDefaults.DefaultCanvasScriptSlug);
		Assert.Equal(constellation.Id, active.CanvasScriptId);

		var light = Assert.Single(themes, t => t.Slug == "light");
		Assert.Equal("Default Light", light.Name);
		Assert.Equal("light", light.BaseMode);
		Assert.True(light.IsSystem);
		Assert.False(light.IsActive);
		Assert.Equal(constellation.Id, light.CanvasScriptId);

		string[] expectedSlugs =
		[
			"arrakis-sandworm",
			"constellation-mesh",
			"fireflies",
			"gusts-of-wind",
			"matrix-rain",
			"milky-way-constellations",
			"slime-simulation",
			"snowfall",
			"solar-system",
			"supernova-clash",
			"topographic-contours",
		];
		Assert.Equal(expectedSlugs, scripts.Select(s => s.Slug).Order().ToArray());
		Assert.All(scripts, s =>
		{
			Assert.True(s.IsSystem);
			Assert.Equal(string.Empty, s.SourceTs);
		});

		var fullScript = await store.GetCanvasScriptAsync("alice", scripts[0].Id);
		Assert.NotNull(fullScript);
		Assert.False(string.IsNullOrWhiteSpace(fullScript.SourceTs));
	}

	[Fact]
	public async Task Store_respects_host_ThemeDefaultsOptions()
	{
		var options = new ThemeDefaultsOptions
		{
			DarkThemeName = "Host Dark",
			LightThemeName = "Host Light",
			DefaultCanvasScriptSlug = ThemeDefaults.SolarSystemSlug,
			DarkTokens = new Dictionary<string, string> { ["--accent"] = "#00ff88" },
		};
		var store = new InMemoryThemeStore(defaultsOptions: options);

		var active = await store.GetActiveThemeAsync("bob");
		var scripts = await store.ListCanvasScriptsAsync("bob");
		var solar = Assert.Single(scripts, s => s.Slug == ThemeDefaults.SolarSystemSlug);

		Assert.NotNull(active);
		Assert.Equal("Host Dark", active!.Name);
		Assert.Equal(solar.Id, active.CanvasScriptId);
		Assert.Equal("#00ff88", ThemeDefaults.ParseTokens(active.TokensJson)["--accent"]);
	}

	[Fact]
	public async Task Theme_crud_activation_system_protection_and_active_delete_fallback()
	{
		var store = new InMemoryThemeStore();
		var seeded = await store.ListThemesAsync("alice");
		var dark = Assert.Single(seeded, t => t.Slug == "dark");

		var created = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "  Midnight Glass  ",
			BaseMode: "LIGHT",
			Tokens: new Dictionary<string, string>
			{
				["--accent"] = " #2e70e5 ",
				["invalid-key"] = "#ffffff",
				["--empty"] = "   ",
			},
			BackgroundMode: "unknown",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 5.0,
			BackgroundBlurPx: 99,
			SurfaceOpacity: 0.1,
			SurfaceBlurPx: -4,
			CanvasScriptParams: new Dictionary<string, JsonElement>
			{
				["speed"] = JsonSerializer.SerializeToElement(1.5),
			}));

		var duplicate = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Midnight Glass",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));

		Assert.Equal("Midnight Glass", created.Name);
		Assert.Equal("midnight-glass", created.Slug);
		Assert.Equal("midnight-glass-2", duplicate.Slug);
		Assert.Equal("light", created.BaseMode);
		Assert.Equal("none", created.BackgroundMode);
		Assert.Equal(1.0, created.BackgroundOpacity);
		Assert.Equal(40, created.BackgroundBlurPx);
		Assert.Equal(0.35, created.SurfaceOpacity);
		Assert.Equal(0, created.SurfaceBlurPx);
		Assert.Equal("#2e70e5", ThemeDefaults.ParseTokens(created.TokensJson)["--accent"]);
		Assert.False(ThemeDefaults.ParseTokens(created.TokensJson).ContainsKey("invalid-key"));
		Assert.Equal(1.5d, ThemeDefaults.ParseCanvasScriptParams(created.CanvasScriptParamsJson)["speed"]);

		var activated = await store.ActivateThemeAsync("alice", created.Id);
		Assert.NotNull(activated);
		Assert.True(activated!.IsActive);
		Assert.Equal(created.Id, (await store.GetActiveThemeAsync("alice"))?.Id);

		Assert.Equal(ThemeDeleteOutcome.SystemProtected, await store.DeleteThemeAsync("alice", dark.Id));
		Assert.Equal(ThemeDeleteOutcome.NotFound, await store.DeleteThemeAsync("bob", created.Id));
		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteThemeAsync("alice", created.Id));

		var fallbackActive = await store.GetActiveThemeAsync("alice");
		Assert.NotNull(fallbackActive);
		Assert.Equal(dark.Id, fallbackActive!.Id);
	}

	[Fact]
	public async Task Deleting_background_or_script_clears_theme_references()
	{
		var store = new InMemoryThemeStore();
		var now = DateTimeOffset.UtcNow;

		var bgId = Guid.NewGuid();
		var bytes = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
		var bg = await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			bgId, "alice", "sky.png", $"{bgId:N}.png", "image/png", bytes.Length, now, bytes));
		bytes[0] = 0x00;

		var fetchedBg = await store.GetBackgroundAsync("alice", bg.Id);
		Assert.NotNull(fetchedBg?.Data);
		Assert.Equal((byte)0x89, fetchedBg!.Data![0]);

		var listedBgs = await store.ListBackgroundsAsync("alice");
		Assert.Single(listedBgs);
		Assert.Null(listedBgs[0].Data);

		var script = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			"Custom Wave", "desc", "export default class {}"));

		var imageTheme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			"Image Theme", "dark", new Dictionary<string, string>(), "image", bg.Id, null, 0.8, 0, 0.8, 10));
		var scriptTheme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			"Script Theme", "dark", new Dictionary<string, string>(), "canvas", null, script.Id, 0.8, 0, 0.8, 10));

		Assert.NotNull(await store.DeleteBackgroundAsync("alice", bg.Id));
		var updatedImageTheme = await store.GetThemeAsync("alice", imageTheme.Id);
		Assert.Null(updatedImageTheme!.BackgroundImageId);
		Assert.Equal("none", updatedImageTheme.BackgroundMode);

		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteCanvasScriptAsync("alice", script.Id));
		var updatedScriptTheme = await store.GetThemeAsync("alice", scriptTheme.Id);
		Assert.Null(updatedScriptTheme!.CanvasScriptId);
		Assert.Equal("{}", updatedScriptTheme.CanvasScriptParamsJson);
		Assert.Equal("none", updatedScriptTheme.BackgroundMode);
	}
}
