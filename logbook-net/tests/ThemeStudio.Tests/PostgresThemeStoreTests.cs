using System.Text.Json;
using Npgsql;

namespace ThemeStudio.Tests;

public class PostgresThemeStoreTests
{
	[Test]
	public async Task Schema_initialization_and_per_owner_seeding_are_idempotent_under_concurrency()
	{
		await using var dataSource = await PostgresFixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(dataSource);
		await ThemeSchema.EnsureSchemaAsync(dataSource);

		var storeA = new PostgresThemeStore(dataSource);
		var storeB = new PostgresThemeStore(dataSource);

		await Task.WhenAll(
			storeA.EnsureSeededAsync("alice"),
			storeB.EnsureSeededAsync("alice"),
			storeA.EnsureSeededAsync("bob"));

		var aliceThemes = await storeA.ListThemesAsync("alice");
		var aliceScripts = await storeA.ListCanvasScriptsAsync("alice");
		var bobThemes = await storeB.ListThemesAsync("bob");
		var bobScripts = await storeB.ListCanvasScriptsAsync("bob");

		await Assert.That(aliceThemes.Count).IsEqualTo(2);
		await Assert.That(aliceScripts.Count).IsEqualTo(10);
		await Assert.That(bobThemes.Count).IsEqualTo(2);
		await Assert.That(bobScripts.Count).IsEqualTo(10);

		var aliceActive = await storeA.GetActiveThemeAsync("alice");
		await Assert.That(aliceActive).IsNotNull();
		await Assert.That(aliceActive!.Slug).IsEqualTo("dark");
		await Assert.That(aliceActive.BackgroundMode).IsEqualTo("canvas");
		await Assert.That(aliceActive.CanvasScriptId)
			.IsEqualTo(aliceScripts.Single(script => script.Slug == ThemeDefaults.DefaultCanvasScriptSlug).Id);
	}

	[Test]
	public async Task Postgres_store_persists_theme_crud_activation_and_active_delete_fallback()
	{
		await using var dataSource = await PostgresFixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(dataSource);
		var store = new PostgresThemeStore(dataSource);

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

		await Assert.That(created.Slug).IsEqualTo("ocean-frosted");
		await Assert.That(duplicate.Slug).IsEqualTo("ocean-frosted-2");
		await Assert.That(ThemeDefaults.ParseCanvasScriptParams(created.CanvasScriptParamsJson)["speed"]).IsEqualTo(1.4d);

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

		await Assert.That(updated).IsNotNull();
		await Assert.That(updated!.Name).IsEqualTo("Ocean Frosted v2");
		await Assert.That(ThemeDefaults.ParseCanvasScriptParams(updated.CanvasScriptParamsJson)["speed"]).IsEqualTo(1.4d);

		var activated = await store.ActivateThemeAsync("alice", created.Id);
		await Assert.That(activated!.IsActive).IsTrue();
		await Assert.That((await store.GetActiveThemeAsync("alice"))!.Id).IsEqualTo(created.Id);

		await Assert.That(await store.DeleteThemeAsync("alice", dark.Id)).IsEqualTo(ThemeDeleteOutcome.SystemProtected);
		await Assert.That(await store.DeleteThemeAsync("alice", created.Id)).IsEqualTo(ThemeDeleteOutcome.Deleted);

		var fallback = await store.GetActiveThemeAsync("alice");
		await Assert.That(fallback!.Id).IsEqualTo(dark.Id);
		await Assert.That(fallback.IsActive).IsTrue();
	}

	[Test]
	public async Task Postgres_store_persists_backgrounds_enforces_five_megabyte_bound_and_clears_references()
	{
		await using var dataSource = await PostgresFixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(dataSource);
		var store = new PostgresThemeStore(dataSource);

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
		await Assert.That(fetched).IsNotNull();
		await Assert.That(fetched!.SizeBytes).IsEqualTo(ThemeLimits.MaxBackgroundImageBytes);
		await Assert.That(fetched.Data!.Length).IsEqualTo(ThemeLimits.MaxBackgroundImageBytes);
		await Assert.That(fetched.Data[0]).IsEqualTo((byte)0xFF);
		await Assert.That(fetched.Data[^1]).IsEqualTo((byte)0xD9);

		var list = await store.ListBackgroundsAsync("alice");
		await Assert.That(list.Count).IsEqualTo(1);
		await Assert.That(list[0].Data).IsNull();

		var overLimit = new byte[ThemeLimits.MaxBackgroundImageBytes + 1];
		await Assert.That(async () => await store.CreateBackgroundAsync("alice", new BackgroundAssetRecord(
			Id: Guid.NewGuid(),
			OwnerId: "alice",
			FileName: "too-large.jpg",
			StoredFileName: "too-large.jpg",
			ContentType: "image/jpeg",
			SizeBytes: overLimit.Length,
			CreatedAt: DateTimeOffset.UtcNow,
			Data: overLimit))).Throws<ThemeValidationException>();

		await using var rawInsert = dataSource.CreateCommand("""
			INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
			VALUES ($1, 'alice', 'raw-too-large.jpg', 'raw.jpg', 'image/jpeg', $2, $3, $4)
			""");
		rawInsert.Parameters.AddWithValue(Guid.NewGuid());
		rawInsert.Parameters.AddWithValue((long)overLimit.Length);
		rawInsert.Parameters.AddWithValue(overLimit);
		rawInsert.Parameters.AddWithValue(DateTimeOffset.UtcNow);
		var pgEx = await Assert.That(async () => await rawInsert.ExecuteNonQueryAsync()).Throws<PostgresException>();
		await Assert.That(pgEx!.SqlState).IsEqualTo(PostgresErrorCodes.CheckViolation);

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
		await Assert.That(deleted).IsNotNull();
		await Assert.That(await store.GetBackgroundAsync("alice", asset.Id)).IsNull();

		var reloadedTheme = await store.GetThemeAsync("alice", theme.Id);
		await Assert.That(reloadedTheme!.BackgroundImageId).IsNull();
		await Assert.That(reloadedTheme.BackgroundMode).IsEqualTo("none");
	}

	[Test]
	public async Task Postgres_store_persists_scripts_and_isolates_owners_completely()
	{
		await using var dataSource = await PostgresFixture.CreateDatabaseAsync();
		await ThemeSchema.EnsureSchemaAsync(dataSource);
		var store = new PostgresThemeStore(dataSource);

		var aliceScript = await store.CreateCanvasScriptAsync("alice", new CanvasScriptUpsertInput(
			Name: "Pulse Grid",
			Description: "Alice custom grid",
			SourceTs: "export function render() { /* alice */ }"));

		var updatedScript = await store.UpdateCanvasScriptAsync("alice", aliceScript.Id, new CanvasScriptUpsertInput(
			Name: "Pulse Grid v2",
			Description: "Updated",
			SourceTs: "export function render() { /* alice v2 */ }"));
		await Assert.That(updatedScript!.Name).IsEqualTo("Pulse Grid v2");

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
		await Assert.That(bobScript.Slug).IsEqualTo("pulse-grid");

		// Bob cannot access, mutate, activate, or delete Alice's records.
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
		await Assert.That(await store.GetCanvasScriptAsync("bob", aliceScript.Id)).IsNull();
		await Assert.That(await store.UpdateCanvasScriptAsync("bob", aliceScript.Id, new CanvasScriptUpsertInput("Hijack", null, "x"))).IsNull();
		await Assert.That(await store.DeleteCanvasScriptAsync("bob", aliceScript.Id)).IsEqualTo(ThemeDeleteOutcome.NotFound);
		await Assert.That((await store.GetActiveThemeAsync("bob"))!.Slug).IsEqualTo("dark");

		var aliceSystemScript = (await store.ListCanvasScriptsAsync("alice")).First(script => script.IsSystem);
		await Assert.That(await store.DeleteCanvasScriptAsync("alice", aliceSystemScript.Id))
			.IsEqualTo(ThemeDeleteOutcome.SystemProtected);
		await Assert.That(await store.DeleteCanvasScriptAsync("alice", aliceScript.Id))
			.IsEqualTo(ThemeDeleteOutcome.Deleted);

		var clearedAliceTheme = await store.GetThemeAsync("alice", aliceTheme.Id);
		await Assert.That(clearedAliceTheme!.CanvasScriptId).IsNull();
		await Assert.That(clearedAliceTheme.BackgroundMode).IsEqualTo("none");
		await Assert.That(ThemeDefaults.ParseCanvasScriptParams(clearedAliceTheme.CanvasScriptParamsJson)).IsEmpty();
	}
}
