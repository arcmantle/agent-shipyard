using System.Text.Json;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Arcmantle.ThemeStudio.Sqlite.Tests;

public sealed class SqliteThemeStoreTests
{
	[Fact]
	public async Task Schema_initialization_and_per_owner_seeding_are_idempotent_under_concurrency()
	{
		await using var db = TempSqliteDatabase.Create();
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);
		await using (var connection = new SqliteConnection(db.ConnectionString))
		{
			await SqliteThemeSchema.EnsureSchemaAsync(connection);
		}

		var storeA = new SqliteThemeStore(db.ConnectionString);
		var storeB = new SqliteThemeStore(db.ConnectionString);

		await Task.WhenAll(
			storeA.EnsureSeededAsync("alice"),
			storeB.EnsureSeededAsync("alice"),
			storeA.EnsureSeededAsync("bob"),
			storeB.EnsureSeededAsync("bob"));

		var aliceThemes = await storeA.ListThemesAsync("alice");
		var aliceScripts = await storeA.ListCanvasScriptsAsync("alice");
		var bobThemes = await storeB.ListThemesAsync("bob");
		var bobScripts = await storeB.ListCanvasScriptsAsync("bob");

		Assert.Equal(2, aliceThemes.Count);
		Assert.Equal(10, aliceScripts.Count);
		Assert.Equal(2, bobThemes.Count);
		Assert.Equal(10, bobScripts.Count);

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
	public async Task Sqlite_store_applies_custom_theme_defaults_options_when_seeding()
	{
		await using var db = TempSqliteDatabase.Create();
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);

		var store = new SqliteThemeStore(
			db.ConnectionString,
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

		var presetStore = new SqliteThemeStore(
			db.ConnectionString,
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
	public async Task Sqlite_store_upgrades_old_tables_and_persists_layered_background_settings()
	{
		await using var db = TempSqliteDatabase.Create();
		await using (var connection = new SqliteConnection(db.ConnectionString))
		{
			await connection.OpenAsync();
			await using var createOldTables = new SqliteCommand(SqliteThemeSchema.CreateSchemaSql, connection);
			await createOldTables.ExecuteNonQueryAsync();
		}

		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);

		var store = new SqliteThemeStore(db.ConnectionString);
		var image = await store.CreateBackgroundAsync(
			"alice",
			new BackgroundAssetRecord(Guid.NewGuid(), "alice", "a.png", "a.png", "image/png", 3, DateTimeOffset.UtcNow, [1, 2, 3]));
		var script = (await store.ListCanvasScriptsAsync("alice"))[0];
		var input = new ThemeUpsertInput(
			"Layered", "dark", [], "image-canvas", image.Id, script.Id, 0.8, 0, 0.9, 10,
			BackgroundImageFit: "tile",
			BackgroundImageCrop: new BackgroundImageCrop(0.75, 0.1, 0.5, 0.5));

		var created = await store.CreateThemeAsync("alice", input);
		Assert.Equal("image-canvas", created.BackgroundMode);
		Assert.Equal("tile", created.BackgroundImageFit);
		Assert.Equal(new BackgroundImageCrop(0.5, 0.1, 0.5, 0.5), ThemeDefaults.ParseBackgroundImageCrop(created.BackgroundImageCropJson));

		// A client that does not know these fields keeps them.
		var renamed = await store.UpdateThemeAsync(
			"alice", created.Id, input with { Name = "Renamed", BackgroundImageFit = null, BackgroundImageCrop = null });
		Assert.Equal("tile", renamed!.BackgroundImageFit);
		Assert.Equal(created.BackgroundImageCropJson, renamed.BackgroundImageCropJson);

		await store.DeleteBackgroundAsync("alice", image.Id);
		var withoutImage = await store.GetThemeAsync("alice", created.Id);
		Assert.Equal("canvas", withoutImage!.BackgroundMode);
		Assert.Null(withoutImage.BackgroundImageCropJson);
	}

	[Fact]
	public async Task Sqlite_store_persists_theme_crud_activation_and_active_delete_fallback()
	{
		await using var db = TempSqliteDatabase.Create();
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);
		var store = new SqliteThemeStore(db.ConnectionString);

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
		Assert.Equal(ThemeDeleteOutcome.NotFound, await store.DeleteThemeAsync("alice", Guid.NewGuid()));
		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteThemeAsync("alice", created.Id));

		var fallback = await store.GetActiveThemeAsync("alice");
		Assert.NotNull(fallback);
		Assert.Equal(dark.Id, fallback.Id);
		Assert.True(fallback.IsActive);
	}

	[Fact]
	public async Task Sqlite_store_persists_backgrounds_enforces_five_megabyte_bound_and_clears_references()
	{
		await using var db = TempSqliteDatabase.Create();
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);
		var store = new SqliteThemeStore(db.ConnectionString);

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

		await using (var rawConnection = new SqliteConnection(db.ConnectionString))
		{
			await rawConnection.OpenAsync();
			await using var rawInsert = new SqliteCommand("""
				INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
				VALUES (@id, 'alice', 'raw-too-large.jpg', 'raw.jpg', 'image/jpeg', @sizeBytes, @data, @createdAt)
				""", rawConnection);
			rawInsert.Parameters.AddWithValue("@id", Guid.NewGuid().ToString("D"));
			rawInsert.Parameters.AddWithValue("@sizeBytes", (long)overLimit.Length);
			rawInsert.Parameters.Add(new SqliteParameter("@data", SqliteType.Blob) { Value = overLimit });
			rawInsert.Parameters.AddWithValue("@createdAt", DateTimeOffset.UtcNow.ToString("O"));
			var sqliteEx = await Assert.ThrowsAsync<SqliteException>(() => rawInsert.ExecuteNonQueryAsync());
			Assert.Equal(19, sqliteEx.SqliteErrorCode);
		}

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
	public async Task Sqlite_store_persists_scripts_and_isolates_owners_completely()
	{
		await using var db = TempSqliteDatabase.Create();
		await SqliteThemeSchema.EnsureSchemaAsync(db.ConnectionString);
		var store = new SqliteThemeStore(db.ConnectionString);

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

		var aliceSystemScriptMeta = (await store.ListCanvasScriptsAsync("alice")).First(script => script.IsSystem);
		Assert.Equal(string.Empty, aliceSystemScriptMeta.SourceTs);
		var aliceSystemScript = await store.GetCanvasScriptAsync("alice", aliceSystemScriptMeta.Id);
		Assert.NotNull(aliceSystemScript);
		Assert.False(string.IsNullOrWhiteSpace(aliceSystemScript.SourceTs));
		Assert.Equal(ThemeDeleteOutcome.SystemProtected, await store.DeleteCanvasScriptAsync("alice", aliceSystemScript.Id));
		await Assert.ThrowsAsync<ThemeValidationException>(() => store.UpdateCanvasScriptAsync(
			"alice",
			aliceSystemScript.Id,
			new CanvasScriptUpsertInput("Tampered", "Nope", "export function render() {}")));

		// Simulate an older built-in script stored in SQLite and verify a fresh store syncs it back on EnsureSeededAsync.
		await using (var conn = new Microsoft.Data.Sqlite.SqliteConnection(db.ConnectionString))
		{
			await conn.OpenAsync();
			await using var tamper = new Microsoft.Data.Sqlite.SqliteCommand(
				"UPDATE theme_studio_canvas_scripts SET source_ts = 'export function render() { /* old */ }' WHERE id = @id",
				conn);
			tamper.Parameters.AddWithValue("@id", aliceSystemScript.Id.ToString("D"));
			await tamper.ExecuteNonQueryAsync();
		}

		var freshStore = new SqliteThemeStore(db.ConnectionString);
		var syncedScript = await freshStore.GetCanvasScriptAsync("alice", aliceSystemScript.Id);
		Assert.NotNull(syncedScript);
		Assert.Equal(aliceSystemScript.SourceTs, syncedScript.SourceTs);

		Assert.Equal(ThemeDeleteOutcome.Deleted, await store.DeleteCanvasScriptAsync("alice", aliceScript.Id));

		var clearedAliceTheme = await store.GetThemeAsync("alice", aliceTheme.Id);
		Assert.NotNull(clearedAliceTheme);
		Assert.Null(clearedAliceTheme.CanvasScriptId);
		Assert.Equal("none", clearedAliceTheme.BackgroundMode);
		Assert.Empty(ThemeDefaults.ParseCanvasScriptParams(clearedAliceTheme.CanvasScriptParamsJson));
	}

	private sealed class TempSqliteDatabase : IAsyncDisposable
	{
		private readonly string directoryPath;

		private TempSqliteDatabase(string directoryPath, string connectionString)
		{
			this.directoryPath = directoryPath;
			ConnectionString = connectionString;
		}

		public string ConnectionString { get; }

		public static TempSqliteDatabase Create()
		{
			var directoryPath = Path.Combine(Path.GetTempPath(), $"theme-studio-sqlite-tests-{Guid.NewGuid():N}");
			Directory.CreateDirectory(directoryPath);
			var dbPath = Path.Combine(directoryPath, "theme-studio.db");
			return new TempSqliteDatabase(directoryPath, $"Data Source={dbPath}");
		}

		public ValueTask DisposeAsync()
		{
			using (var connection = new SqliteConnection(ConnectionString))
			{
				SqliteConnection.ClearPool(connection);
			}

			if (Directory.Exists(directoryPath))
			{
				Directory.Delete(directoryPath, recursive: true);
			}

			return ValueTask.CompletedTask;
		}
	}
}
