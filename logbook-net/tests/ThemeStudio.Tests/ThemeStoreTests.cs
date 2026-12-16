using System.Text.Json;

namespace ThemeStudio.Tests;

public class ThemeStoreTests
{
	[Test]
	public async Task EnsureSeeded_seeds_quartermaster_themes_and_all_ten_builtin_scripts_idempotently()
	{
		var store = new InMemoryThemeStore();

		await store.EnsureSeededAsync("alice");
		await store.EnsureSeededAsync("alice");

		var themes = await store.ListThemesAsync("alice");
		var scripts = await store.ListCanvasScriptsAsync("alice");
		var active = await store.GetActiveThemeAsync("alice");

		await Assert.That(themes.Count).IsEqualTo(2);
		await Assert.That(scripts.Count).IsEqualTo(10);
		await Assert.That(active).IsNotNull();
		await Assert.That(active!.Slug).IsEqualTo("dark");
		await Assert.That(active.Name).IsEqualTo("Quartermaster Dark");
		await Assert.That(active.IsSystem).IsTrue();
		await Assert.That(active.IsActive).IsTrue();
		await Assert.That(active.BackgroundMode).IsEqualTo("canvas");

		var constellation = scripts.Single(script => script.Slug == ThemeDefaults.DefaultCanvasScriptSlug);
		await Assert.That(active.CanvasScriptId).IsEqualTo(constellation.Id);

		var light = themes.Single(theme => theme.Slug == "light");
		await Assert.That(light.Name).IsEqualTo("Quartermaster Light");
		await Assert.That(light.BaseMode).IsEqualTo("light");
		await Assert.That(light.IsSystem).IsTrue();
		await Assert.That(light.IsActive).IsFalse();
		await Assert.That(light.CanvasScriptId).IsEqualTo(constellation.Id);

		var darkTokens = ThemeDefaults.ParseTokens(active.TokensJson);
		var lightTokens = ThemeDefaults.ParseTokens(light.TokensJson);
		await Assert.That(darkTokens.Count).IsEqualTo(16);
		await Assert.That(lightTokens.Count).IsEqualTo(16);
		await Assert.That(darkTokens["--bg-canvas"]).IsEqualTo("#0f141d");
		await Assert.That(lightTokens["--bg-canvas"]).IsEqualTo("#f0f4f9");

		string[] expectedSlugs =
		[
			"aurora-drift",
			"constellation-mesh",
			"curl-flow-ribbons",
			"liquid-silk",
			"milky-way-constellations",
			"ocean-caustics",
			"slime-simulation",
			"solar-system",
			"topographic-contours",
			"voronoi-glass",
		];
		await Assert.That(scripts.Select(script => script.Slug).Order().ToArray()).IsEquivalentTo(expectedSlugs);
		await Assert.That(scripts.All(script => script.IsSystem && !string.IsNullOrWhiteSpace(script.SourceTs))).IsTrue();
	}

	[Test]
	public async Task Theme_crud_clamping_activation_system_protection_and_active_delete_fallback()
	{
		var store = new InMemoryThemeStore();
		var seeded = await store.ListThemesAsync("alice");
		var dark = seeded.Single(theme => theme.Slug == "dark");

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
				["showOrbits"] = JsonSerializer.SerializeToElement(true),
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

		await Assert.That(created.Name).IsEqualTo("Midnight Glass");
		await Assert.That(created.Slug).IsEqualTo("midnight-glass");
		await Assert.That(duplicate.Slug).IsEqualTo("midnight-glass-2");
		await Assert.That(created.BaseMode).IsEqualTo("light");
		await Assert.That(created.BackgroundMode).IsEqualTo("none");
		await Assert.That(ThemeDefaults.ClampBackgroundOpacity(double.NaN)).IsEqualTo(0.85);
		await Assert.That(ThemeDefaults.ClampSurfaceOpacity(double.PositiveInfinity)).IsEqualTo(0.88);
		await Assert.That(created.BackgroundOpacity).IsEqualTo(1.0);
		await Assert.That(created.BackgroundBlurPx).IsEqualTo(40);
		await Assert.That(created.SurfaceOpacity).IsEqualTo(0.35);
		await Assert.That(created.SurfaceBlurPx).IsEqualTo(0);
		await Assert.That(ThemeDefaults.ParseTokens(created.TokensJson)).ContainsKey("--accent");
		await Assert.That(ThemeDefaults.ParseTokens(created.TokensJson).ContainsKey("invalid-key")).IsFalse();
		await Assert.That(ThemeDefaults.ParseCanvasScriptParams(created.CanvasScriptParamsJson)["speed"]).IsEqualTo(1.5d);

		var updated = await store.UpdateThemeAsync("alice", created.Id, new ThemeUpsertInput(
			Name: "Midnight Updated",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string> { ["--accent"] = "#123456" },
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: dark.CanvasScriptId,
			BackgroundOpacity: 0.65,
			BackgroundBlurPx: 6,
			SurfaceOpacity: 0.82,
			SurfaceBlurPx: 12));

		await Assert.That(updated).IsNotNull();
		await Assert.That(updated!.Name).IsEqualTo("Midnight Updated");
		await Assert.That(updated.BackgroundMode).IsEqualTo("canvas");
		await Assert.That(updated.CanvasScriptId).IsEqualTo(dark.CanvasScriptId);

		var activated = await store.ActivateThemeAsync("alice", created.Id);
		await Assert.That(activated).IsNotNull();
		await Assert.That(activated!.IsActive).IsTrue();
		await Assert.That((await store.GetActiveThemeAsync("alice"))!.Id).IsEqualTo(created.Id);
		await Assert.That((await store.GetThemeAsync("alice", dark.Id))!.IsActive).IsFalse();

		await Assert.That(await store.DeleteThemeAsync("alice", dark.Id)).IsEqualTo(ThemeDeleteOutcome.SystemProtected);
		await Assert.That(await store.DeleteThemeAsync("alice", Guid.NewGuid())).IsEqualTo(ThemeDeleteOutcome.NotFound);
		await Assert.That(await store.DeleteThemeAsync("alice", created.Id)).IsEqualTo(ThemeDeleteOutcome.Deleted);

		var fallback = await store.GetActiveThemeAsync("alice");
		await Assert.That(fallback).IsNotNull();
		await Assert.That(fallback!.Id).IsEqualTo(dark.Id);
		await Assert.That(fallback.IsActive).IsTrue();
	}

	[Test]
	public async Task Background_crud_enforces_five_megabyte_bound_and_clears_theme_references()
	{
		var store = new InMemoryThemeStore();
		var now = DateTimeOffset.UtcNow;

		var exactLimitBytes = new byte[ThemeLimits.MaxBackgroundImageBytes];
		exactLimitBytes[0] = 0x89;
		exactLimitBytes[^1] = 0x42;

		var exactAsset = await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "exact-5mb.png",
			StoredFileName: "exact.png",
			ContentType: "image/png",
			SizeBytes: exactLimitBytes.Length,
			CreatedAt: now,
			Data: exactLimitBytes));

		var fetched = await store.GetBackgroundAsync("alice", exactAsset.Id);
		await Assert.That(fetched).IsNotNull();
		await Assert.That(fetched!.SizeBytes).IsEqualTo(ThemeLimits.MaxBackgroundImageBytes);
		await Assert.That(fetched.Data!.Length).IsEqualTo(ThemeLimits.MaxBackgroundImageBytes);
		await Assert.That(fetched.Data[0]).IsEqualTo((byte)0x89);
		await Assert.That(fetched.Data[^1]).IsEqualTo((byte)0x42);

		var list = await store.ListBackgroundsAsync("alice");
		await Assert.That(list.Count).IsEqualTo(1);
		await Assert.That(list[0].Data).IsNull();

		var oversized = new byte[ThemeLimits.MaxBackgroundImageBytes + 1];
		await Assert.That(async () => await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "too-big.png",
			StoredFileName: "too-big.png",
			ContentType: "image/png",
			SizeBytes: oversized.Length,
			CreatedAt: now,
			Data: oversized))).Throws<ThemeValidationException>();

		var zeroSizeEx = await Assert.That(async () => await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "zero.png",
			StoredFileName: "zero.png",
			ContentType: "image/png",
			SizeBytes: 0,
			CreatedAt: now,
			Data: [1, 2, 3]))).Throws<ThemeValidationException>();
		await Assert.That(zeroSizeEx!.Message).DoesNotContain("5 MB");

		await Assert.That(async () => await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "bad.svg",
			StoredFileName: "bad.svg",
			ContentType: "image/svg+xml",
			SizeBytes: 10,
			CreatedAt: now,
			Data: new byte[10]))).Throws<ThemeValidationException>();

		var theme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Photo Theme",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "image",
			BackgroundImageId: exactAsset.Id,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 4,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));

		var deleted = await store.DeleteBackgroundAsync("alice", exactAsset.Id);
		await Assert.That(deleted).IsNotNull();
		await Assert.That(await store.GetBackgroundAsync("alice", exactAsset.Id)).IsNull();

		var updatedTheme = await store.GetThemeAsync("alice", theme.Id);
		await Assert.That(updatedTheme!.BackgroundImageId).IsNull();
		await Assert.That(updatedTheme.BackgroundMode).IsEqualTo("none");
	}

	[Test]
	public async Task Canvas_script_crud_enforces_size_limit_system_protection_and_clears_theme_references()
	{
		var store = new InMemoryThemeStore();
		var seededScripts = await store.ListCanvasScriptsAsync("alice");
		var systemScript = seededScripts.First(script => script.IsSystem);

		var custom = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			Name: "Wave Field",
			Description: "Custom wave animation",
			SourceTs: "export function render() {}"));

		var updated = await store.UpdateCanvasScriptAsync("alice", custom.Id, new CanvasScriptUpsertInput(
			Name: "Wave Field v2",
			Description: "Updated wave animation",
			SourceTs: "export function render() { /* v2 */ }"));

		await Assert.That(updated).IsNotNull();
		await Assert.That(updated!.Name).IsEqualTo("Wave Field v2");
		await Assert.That(updated.Description).IsEqualTo("Updated wave animation");
		await Assert.That(updated.SourceTs).Contains("v2");

		var oversizedSource = new string('a', (int)ThemeLimits.MaxCanvasScriptBytes + 1);
		await Assert.That(async () => await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			Name: "Oversized",
			Description: null,
			SourceTs: oversizedSource))).Throws<ThemeValidationException>();

		var theme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Canvas Theme",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: custom.Id,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14,
			CanvasScriptParams: new Dictionary<string, JsonElement>
			{
				["waves"] = JsonSerializer.SerializeToElement(5),
			}));

		await Assert.That(await store.DeleteCanvasScriptAsync("alice", systemScript.Id))
			.IsEqualTo(ThemeDeleteOutcome.SystemProtected);
		await Assert.That(await store.DeleteCanvasScriptAsync("alice", Guid.NewGuid()))
			.IsEqualTo(ThemeDeleteOutcome.NotFound);
		await Assert.That(await store.DeleteCanvasScriptAsync("alice", custom.Id))
			.IsEqualTo(ThemeDeleteOutcome.Deleted);

		var clearedTheme = await store.GetThemeAsync("alice", theme.Id);
		await Assert.That(clearedTheme!.CanvasScriptId).IsNull();
		await Assert.That(clearedTheme.BackgroundMode).IsEqualTo("none");
		await Assert.That(ThemeDefaults.ParseCanvasScriptParams(clearedTheme.CanvasScriptParamsJson)).IsEmpty();
	}

	[Test]
	public async Task Store_isolates_themes_backgrounds_and_scripts_per_owner()
	{
		var store = new InMemoryThemeStore();
		var aliceTheme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Shared Name",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));
		await store.ActivateThemeAsync("alice", aliceTheme.Id);

		var aliceBg = await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "alice.png",
			StoredFileName: "alice.png",
			ContentType: "image/png",
			SizeBytes: 4,
			CreatedAt: DateTimeOffset.UtcNow,
			Data: [1, 2, 3, 4]));

		var aliceScript = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			Name: "Alice Script",
			Description: "Private",
			SourceTs: "export function render() {}"));

		var bobTheme = await store.CreateThemeAsync("bob", new ThemeUpsertInput(
			Name: "Shared Name",
			BaseMode: "light",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));

		await Assert.That(bobTheme.Slug).IsEqualTo("shared-name");
		await Assert.That((await store.GetActiveThemeAsync("bob"))!.Slug).IsEqualTo("dark");
		await Assert.That(await store.GetThemeAsync("bob", aliceTheme.Id)).IsNull();
		await Assert.That(await store.UpdateThemeAsync("bob", aliceTheme.Id, new ThemeUpsertInput(
			Name: "Hijack",
			BaseMode: "light",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14))).IsNull();
		await Assert.That(await store.ActivateThemeAsync("bob", aliceTheme.Id)).IsNull();
		await Assert.That(await store.DeleteThemeAsync("bob", aliceTheme.Id)).IsEqualTo(ThemeDeleteOutcome.NotFound);

		await Assert.That(await store.GetBackgroundAsync("bob", aliceBg.Id)).IsNull();
		await Assert.That(await store.DeleteBackgroundAsync("bob", aliceBg.Id)).IsNull();
		await Assert.That(await store.ListBackgroundsAsync("bob")).IsEmpty();

		await Assert.That(await store.GetCanvasScriptAsync("bob", aliceScript.Id)).IsNull();
		await Assert.That(await store.UpdateCanvasScriptAsync("bob", aliceScript.Id, new CanvasScriptUpsertInput("Hijack", null, "x"))).IsNull();
		await Assert.That(await store.DeleteCanvasScriptAsync("bob", aliceScript.Id)).IsEqualTo(ThemeDeleteOutcome.NotFound);
		await Assert.That(await store.GetActiveThemeAsync("alice")).IsNotNull();
		await Assert.That((await store.GetActiveThemeAsync("alice"))!.Id).IsEqualTo(aliceTheme.Id);
		await Assert.That(async () => await store.ListThemesAsync("   ")).Throws<ThemeValidationException>();
	}
}
