using System.Text.Json;
using Npgsql;
using Xunit;

namespace Arcmantle.ThemeStudio.Postgres.Tests;

public sealed class PostgresThemeStoreTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	[Fact]
	public async Task Schema_initialization_and_per_owner_seeding_are_idempotent_under_concurrency()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);

		var storeA = new PostgresThemeStore(db.DataSource);
		var storeB = new PostgresThemeStore(db.DataSource);

		await Task.WhenAll(
			storeA.EnsureSeededAsync("alice"),
			storeB.EnsureSeededAsync("alice"),
			storeA.EnsureSeededAsync("bob"));

		var aliceThemes = await storeA.ListThemesAsync("alice");
		var aliceScripts = await storeA.ListCanvasScriptsAsync("alice");
		var bobThemes = await storeB.ListThemesAsync("bob");
		var bobScripts = await storeB.ListCanvasScriptsAsync("bob");

		Assert.Equal(2, aliceThemes.Count);
		Assert.Equal(11, aliceScripts.Count);
		Assert.Equal(2, bobThemes.Count);
		Assert.Equal(11, bobScripts.Count);

		Assert.Contains(aliceThemes, theme => theme.Slug == "dark" && theme.Name == ThemeDefaults.DefaultDarkThemeName);
		Assert.Contains(aliceThemes, theme => theme.Slug == "light" && theme.Name == ThemeDefaults.DefaultLightThemeName);

		var aliceActive = await storeA.GetActiveThemeAsync("alice");
		Assert.NotNull(aliceActive);
		Assert.Equal("dark", aliceActive.Slug);
		Assert.Equal("canvas", aliceActive.BackgroundMode);
		Assert.Equal(
			aliceScripts.Single(script => script.Slug == ThemeDefaults.DefaultCanvasScriptSlug).Id,
			aliceActive.CanvasScriptId);
	}

	[Fact]
	public async Task Postgres_store_applies_custom_theme_defaults_options_when_seeding()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);

		var store = new PostgresThemeStore(
			db.DataSource,
			defaultsOptions: new ThemeDefaultsOptions
			{
				DarkThemeName = "Midnight",
				LightThemeName = "Daylight",
				DarkTokens = new Dictionary<string, string> { ["--accent"] = "#123456" },
				DefaultCanvasScriptSlug = ThemeDefaults.SolarSystemSlug,
			});

		var themes = await store.ListThemesAsync("alice");
		var scripts = await store.ListCanvasScriptsAsync("alice");
		var dark = themes.Single(theme => theme.Slug == "dark");
		var light = themes.Single(theme => theme.Slug == "light");

		Assert.Equal("Midnight", dark.Name);
		Assert.Equal("Daylight", light.Name);
		Assert.Equal("#123456", ThemeDefaults.ParseTokens(dark.TokensJson)["--accent"]);
		Assert.Equal(
			scripts.Single(script => script.Slug == ThemeDefaults.SolarSystemSlug).Id,
			dark.CanvasScriptId);

		var presetStore = new PostgresThemeStore(
			db.DataSource,
			defaultsOptions: new ThemeDefaultsOptions
			{
				CustomDefaultThemes =
				[
					new ThemePresetOptions
					{
						Name = "Studio Slate",
						Slug = "studio-slate",
						BaseMode = "dark",
						IsActive = true,
						CanvasScriptSlug = ThemeDefaults.TopographicContoursSlug,
					},
				],
			});

		var bobThemes = await presetStore.ListThemesAsync("bob");
		var bobScripts = await presetStore.ListCanvasScriptsAsync("bob");
		var preset = Assert.Single(bobThemes);
		Assert.Equal("studio-slate", preset.Slug);
		Assert.True(preset.IsActive);
		Assert.Equal(
			bobScripts.Single(script => script.Slug == ThemeDefaults.TopographicContoursSlug).Id,
			preset.CanvasScriptId);
	}

	[Fact]
	public async Task Postgres_store_persists_theme_crud_activation_and_active_delete_fallback()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);
		var store = new PostgresThemeStore(db.DataSource);

		var dark = (await store.ListThemesAsync("alice")).Single(theme => theme.Slug == "dark");
		var created = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Ocean Frosted",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string> { ["--accent"] = "#00aaff" },
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: dark.CanvasScriptId,
			BackgroundOpacity: 0.72,
			BackgroundBlurPx: 4,
			SurfaceOpacity: 0.80,
			SurfaceBlurPx: 16,
			CanvasScriptParams: new Dictionary<string, JsonElement>
			{
				["speed"] = JsonSerializer.SerializeToElement(1.4),
			}));

		var duplicate = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Ocean Frosted",
			BaseMode: "light",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));

		Assert.Equal("ocean-frosted", created.Slug);
		Assert.Equal("ocean-frosted-2", duplicate.Slug);
		Assert.Equal(1.4d, ThemeDefaults.ParseCanvasScriptParams(created.CanvasScriptParamsJson)["speed"]);

		var updated = await store.UpdateThemeAsync("alice", created.Id, new ThemeUpsertInput(
			Name: "Ocean Frosted v2",
			BaseMode: "light",
			Tokens: new Dictionary<string, string> { ["--accent"] = "#0088cc" },
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: dark.CanvasScriptId,
			BackgroundOpacity: 0.65,
			BackgroundBlurPx: 2,
			SurfaceOpacity: 0.9,
			SurfaceBlurPx: 10));

		Assert.NotNull(updated);
		Assert.Equal("Ocean Frosted v2", updated.Name);
		Assert.Equal(1.4d, ThemeDefaults.ParseCanvasScriptParams(updated.CanvasScriptParamsJson)["speed"]);

		var activated = await store.ActivateThemeAsync("alice", created.Id);
		Assert.NotNull(activated);
		Assert.True(activated.IsActive);
		Assert.Equal(created.Id, (await store.GetActiveThemeAsync("alice"))?.Id);

		Assert.Equal(ThemeDeleteOutcome.SystemProtected, await store.DeleteThemeAsync("alice", dark.Id));
		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteThemeAsync("alice", created.Id));

		var fallback = await store.GetActiveThemeAsync("alice");
		Assert.NotNull(fallback);
		Assert.Equal(dark.Id, fallback.Id);
		Assert.True(fallback.IsActive);
	}

	[Fact]
	public async Task Postgres_store_persists_backgrounds_enforces_five_megabyte_bound_and_clears_references()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);
		var store = new PostgresThemeStore(db.DataSource);

		var fiveMb = new byte[ThemeLimits.MaxBackgroundImageBytes];
		fiveMb[0] = 0xFF;
		fiveMb[^1] = 0xD9;

		var asset = await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "wallpaper.jpg",
			StoredFileName: "wallpaper.jpg",
			ContentType: "image/jpeg",
			SizeBytes: fiveMb.Length,
			CreatedAt: DateTimeOffset.UtcNow,
			Data: fiveMb));

		var fetched = await store.GetBackgroundAsync("alice", asset.Id);
		Assert.NotNull(fetched);
		Assert.Equal(ThemeLimits.MaxBackgroundImageBytes, fetched.SizeBytes);
		Assert.NotNull(fetched.Data);
		Assert.Equal(ThemeLimits.MaxBackgroundImageBytes, fetched.Data.Length);
		Assert.Equal((byte)0xFF, fetched.Data[0]);
		Assert.Equal((byte)0xD9, fetched.Data[^1]);

		var list = await store.ListBackgroundsAsync("alice");
		var listed = Assert.Single(list);
		Assert.Null(listed.Data);

		var overLimit = new byte[ThemeLimits.MaxBackgroundImageBytes + 1];
		await Assert.ThrowsAsync<ThemeValidationException>(() => store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "too-large.jpg",
			StoredFileName: "too-large.jpg",
			ContentType: "image/jpeg",
			SizeBytes: overLimit.Length,
			CreatedAt: DateTimeOffset.UtcNow,
			Data: overLimit)));

		await using var rawInsert = db.DataSource.CreateCommand("""
			INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
			VALUES ($1, 'alice', 'raw-too-large.jpg', 'raw.jpg', 'image/jpeg', $2, $3, $4)
			""");
		rawInsert.Parameters.AddWithValue(Guid.NewGuid());
		rawInsert.Parameters.AddWithValue((long)overLimit.Length);
		rawInsert.Parameters.AddWithValue(overLimit);
		rawInsert.Parameters.AddWithValue(DateTimeOffset.UtcNow);
		var pgEx = await Assert.ThrowsAsync<PostgresException>(() => rawInsert.ExecuteNonQueryAsync());
		Assert.Equal(PostgresErrorCodes.CheckViolation, pgEx.SqlState);

		var theme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Backdrop Theme",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "image",
			BackgroundImageId: asset.Id,
			CanvasScriptId: null,
			BackgroundOpacity: 0.85,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14));

		var deleted = await store.DeleteBackgroundAsync("alice", asset.Id);
		Assert.NotNull(deleted);
		Assert.Null(await store.GetBackgroundAsync("alice", asset.Id));

		var reloadedTheme = await store.GetThemeAsync("alice", theme.Id);
		Assert.NotNull(reloadedTheme);
		Assert.Null(reloadedTheme.BackgroundImageId);
		Assert.Equal("none", reloadedTheme.BackgroundMode);
	}

	[Fact]
	public async Task Postgres_store_persists_layered_background_settings_and_clears_them_with_the_image()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);
		var store = new PostgresThemeStore(db.DataSource);
		var image = await store.CreateBackgroundAsync(
			"alice",
			new BackgroundAssetRecord(Guid.NewGuid(), "alice", "a.png", "a.png", "image/png", 3, DateTimeOffset.UtcNow, [1, 2, 3]));
		var script = (await store.ListCanvasScriptsAsync("alice"))[0];
		var input = new ThemeUpsertInput(
			"Layered", "dark", [], "image-canvas", image.Id, script.Id, 0.8, 0, 0.9, 10,
			BackgroundImageFit: "contain",
			BackgroundImageCrop: new BackgroundImageCrop(0.1, 0.2, 0.5, 0.5));

		var created = await store.CreateThemeAsync("alice", input);
		var updated = await store.UpdateThemeAsync("alice", created.Id, input with { BackgroundImageFit = "tile" });
		Assert.Equal("tile", updated!.BackgroundImageFit);
		Assert.Equal(new BackgroundImageCrop(0.1, 0.2, 0.5, 0.5), ThemeDefaults.ParseBackgroundImageCrop(updated.BackgroundImageCropJson));

		await store.DeleteBackgroundAsync("alice", image.Id);
		var withoutImage = await store.GetThemeAsync("alice", created.Id);
		Assert.Equal("canvas", withoutImage!.BackgroundMode);
		Assert.Null(withoutImage.BackgroundImageCropJson);

		var custom = await store.CreateCanvasScriptAsync(
			"alice", new CanvasScriptUpsertInput("Mine", null, "export function render() {}"));
		var withoutScriptImage = await store.CreateThemeAsync("alice", input with { Name = "Other", CanvasScriptId = custom.Id });
		await store.DeleteCanvasScriptAsync("alice", custom.Id);
		Assert.Equal("image", (await store.GetThemeAsync("alice", withoutScriptImage.Id))!.BackgroundMode);
	}

	[Fact]
	public async Task Postgres_store_persists_scripts_and_isolates_owners_completely()
	{
		await using var db = await fixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(db.DataSource);
		var store = new PostgresThemeStore(db.DataSource);

		var aliceScript = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			Name: "Pulse Grid",
			Description: "Alice custom grid",
			SourceTs: "export function render() { /* alice */ }"));

		var updatedScript = await store.UpdateCanvasScriptAsync("alice", aliceScript.Id, new CanvasScriptUpsertInput(
			Name: "Pulse Grid v2",
			Description: "Updated",
			SourceTs: "export function render() { /* alice v2 */ }"));
		Assert.NotNull(updatedScript);
		Assert.Equal("Pulse Grid v2", updatedScript.Name);

		var aliceTheme = await store.CreateThemeAsync("alice", new ThemeUpsertInput(
			Name: "Pulse Theme",
			BaseMode: "dark",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "canvas",
			BackgroundImageId: null,
			CanvasScriptId: aliceScript.Id,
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
			SizeBytes: 8,
			CreatedAt: DateTimeOffset.UtcNow,
			Data: [1, 2, 3, 4, 5, 6, 7, 8]));

		var bobScript = await store.CreateCanvasScriptAsync("bob", new CanvasScriptUpsertInput(
			Name: "Pulse Grid",
			Description: "Bob custom grid",
			SourceTs: "export function render() { /* bob */ }"));
		Assert.Equal("pulse-grid", bobScript.Slug);

		Assert.Null(await store.GetThemeAsync("bob", aliceTheme.Id));
		Assert.Null(await store.UpdateThemeAsync("bob", aliceTheme.Id, new ThemeUpsertInput(
			Name: "Hijack",
			BaseMode: "light",
			Tokens: new Dictionary<string, string>(),
			BackgroundMode: "none",
			BackgroundImageId: null,
			CanvasScriptId: null,
			BackgroundOpacity: 0.8,
			BackgroundBlurPx: 0,
			SurfaceOpacity: 0.85,
			SurfaceBlurPx: 14)));
		Assert.Null(await store.ActivateThemeAsync("bob", aliceTheme.Id));
		Assert.Equal(ThemeDeleteOutcome.NotFound, await store.DeleteThemeAsync("bob", aliceTheme.Id));
		Assert.Null(await store.GetBackgroundAsync("bob", aliceBg.Id));
		Assert.Null(await store.DeleteBackgroundAsync("bob", aliceBg.Id));
		Assert.Null(await store.GetCanvasScriptAsync("bob", aliceScript.Id));
		Assert.Null(await store.UpdateCanvasScriptAsync("bob", aliceScript.Id, new CanvasScriptUpsertInput("Hijack", null, "x")));
		Assert.Equal(ThemeDeleteOutcome.NotFound, await store.DeleteCanvasScriptAsync("bob", aliceScript.Id));
		Assert.Equal("dark", (await store.GetActiveThemeAsync("bob"))?.Slug);

		var aliceSystemScript = (await store.ListCanvasScriptsAsync("alice")).First(script => script.IsSystem);
		Assert.Equal(ThemeDeleteOutcome.SystemProtected, await store.DeleteCanvasScriptAsync("alice", aliceSystemScript.Id));
		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteCanvasScriptAsync("alice", aliceScript.Id));

		var clearedAliceTheme = await store.GetThemeAsync("alice", aliceTheme.Id);
		Assert.NotNull(clearedAliceTheme);
		Assert.Null(clearedAliceTheme.CanvasScriptId);
		Assert.Equal("none", clearedAliceTheme.BackgroundMode);
		Assert.Empty(ThemeDefaults.ParseCanvasScriptParams(clearedAliceTheme.CanvasScriptParamsJson));
	}
}
