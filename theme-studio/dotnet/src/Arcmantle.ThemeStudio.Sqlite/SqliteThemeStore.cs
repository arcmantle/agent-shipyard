using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Arcmantle.ThemeStudio;

/// <summary>SQLite implementation of <see cref="IThemeStore"/> backed by <see cref="SqliteConnection"/>.</summary>
public sealed class SqliteThemeStore(
	string connectionString,
	TimeProvider? clock = null,
	ThemeDefaultsOptions? defaultsOptions = null) : IThemeStore
{
	private const string ThemeColumnsSql = """
		id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
		background_mode, background_image_id, canvas_script_id,
		background_opacity, background_blur_px, surface_opacity, surface_blur_px,
		created_at, updated_at, canvas_script_params_json
		""";

	private const int MaxSeededOwnerCacheSize = 4096;

	private readonly string connectionString = !string.IsNullOrWhiteSpace(connectionString)
		? connectionString
		: throw new ArgumentException("Connection string is required.", nameof(connectionString));
	private readonly TimeProvider time = clock ?? TimeProvider.System;
	private readonly ConcurrentDictionary<string, byte> seededOwners = new(StringComparer.Ordinal);

	public async Task EnsureSeededAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		if (seededOwners.ContainsKey(normalizedOwner))
		{
			return;
		}

		var now = time.GetUtcNow();
		var nowText = FormatTimestamp(now);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		foreach (var script in ThemeDefaults.CreateDefaultScripts(normalizedOwner, now))
		{
			await InsertScriptAsync(connection, transaction, script, ignoreConflict: true, cancellationToken);

			if (ThemeDefaults.HasLegacyDefaultSource(script.Slug))
			{
				string? existingSource = null;
				await using (var selectExisting = new SqliteCommand(
					"SELECT source_ts FROM theme_studio_canvas_scripts WHERE owner_id = @ownerId AND slug = @slug AND is_system = 1 LIMIT 1",
					connection,
					transaction))
				{
					selectExisting.Parameters.AddWithValue("@ownerId", normalizedOwner);
					selectExisting.Parameters.AddWithValue("@slug", script.Slug);
					existingSource = await selectExisting.ExecuteScalarAsync(cancellationToken) as string;
				}

				if (existingSource is not null && ThemeDefaults.MatchesLegacyDefaultSource(script.Slug, existingSource))
				{
					await using var upgrade = new SqliteCommand("""
						UPDATE theme_studio_canvas_scripts
						SET source_ts = @sourceTs,
							updated_at = @updatedAt
						WHERE owner_id = @ownerId AND slug = @slug AND is_system = 1
						""", connection, transaction);
					upgrade.Parameters.AddWithValue("@ownerId", normalizedOwner);
					upgrade.Parameters.AddWithValue("@slug", script.Slug);
					upgrade.Parameters.AddWithValue("@sourceTs", script.SourceTs);
					upgrade.Parameters.AddWithValue("@updatedAt", nowText);
					await upgrade.ExecuteNonQueryAsync(cancellationToken);
				}
			}
		}

		if (ThemeDefaults.RetiredSystemScriptSlugs.Count > 0)
		{
			var retiredSlugsJson = JsonSerializer.Serialize(ThemeDefaults.RetiredSystemScriptSlugs);
			await using (var reassignThemes = new SqliteCommand("""
				UPDATE theme_studio_themes
				SET canvas_script_id = (
					SELECT id FROM theme_studio_canvas_scripts
					WHERE owner_id = @ownerId AND slug = @defaultSlug
					LIMIT 1
				),
					updated_at = @updatedAt
				WHERE owner_id = @ownerId
					AND canvas_script_id IN (
						SELECT id FROM theme_studio_canvas_scripts
						WHERE owner_id = @ownerId
							AND is_system = 1
							AND slug IN (SELECT value FROM json_each(@retiredSlugsJson))
					)
				""", connection, transaction))
			{
				reassignThemes.Parameters.AddWithValue("@ownerId", normalizedOwner);
				reassignThemes.Parameters.AddWithValue("@retiredSlugsJson", retiredSlugsJson);
				reassignThemes.Parameters.AddWithValue("@defaultSlug", ThemeDefaults.DefaultCanvasScriptSlug);
				reassignThemes.Parameters.AddWithValue("@updatedAt", nowText);
				await reassignThemes.ExecuteNonQueryAsync(cancellationToken);
			}

			await using var deleteRetired = new SqliteCommand("""
				DELETE FROM theme_studio_canvas_scripts
				WHERE owner_id = @ownerId
					AND is_system = 1
					AND slug IN (SELECT value FROM json_each(@retiredSlugsJson))
				""", connection, transaction);
			deleteRetired.Parameters.AddWithValue("@ownerId", normalizedOwner);
			deleteRetired.Parameters.AddWithValue("@retiredSlugsJson", retiredSlugsJson);
			await deleteRetired.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var checkThemes = new SqliteCommand(
			"SELECT COUNT(*) FROM theme_studio_themes WHERE owner_id = @ownerId",
			connection,
			transaction))
		{
			checkThemes.Parameters.AddWithValue("@ownerId", normalizedOwner);
			var themeCount = Convert.ToInt64(await checkThemes.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
			if (themeCount == 0)
			{
				var ownerScriptsBySlug = new Dictionary<string, Guid>(StringComparer.Ordinal);
				await using (var findScripts = new SqliteCommand(
					"SELECT slug, id FROM theme_studio_canvas_scripts WHERE owner_id = @ownerId",
					connection,
					transaction))
				{
					findScripts.Parameters.AddWithValue("@ownerId", normalizedOwner);
					await using var scriptReader = await findScripts.ExecuteReaderAsync(cancellationToken);
					while (await scriptReader.ReadAsync(cancellationToken))
					{
						ownerScriptsBySlug[scriptReader.GetString(0)] = ParseGuid(scriptReader.GetString(1));
					}
				}

				var targetScriptSlug = defaultsOptions is null
					? ThemeDefaults.DefaultCanvasScriptSlug
					: defaultsOptions.DefaultCanvasScriptSlug;

				Guid? defaultCanvasScriptId = !string.IsNullOrWhiteSpace(targetScriptSlug)
					&& ownerScriptsBySlug.TryGetValue(targetScriptSlug.Trim(), out var matchedScriptId)
						? matchedScriptId
						: null;

				foreach (var theme in ThemeDefaults.CreateDefaultThemes(normalizedOwner, now, defaultCanvasScriptId, defaultsOptions, ownerScriptsBySlug))
				{
					await InsertThemeAsync(connection, transaction, theme, ignoreConflict: true, cancellationToken);
				}
			}
		}

		foreach (var slug in new[] { "dark", "light" })
		{
			string? storedTokens = null;
			await using (var selectTokens = new SqliteCommand(
				"SELECT tokens_json FROM theme_studio_themes WHERE owner_id = @ownerId AND slug = @slug AND is_system = 1 LIMIT 1",
				connection,
				transaction))
			{
				selectTokens.Parameters.AddWithValue("@ownerId", normalizedOwner);
				selectTokens.Parameters.AddWithValue("@slug", slug);
				storedTokens = await selectTokens.ExecuteScalarAsync(cancellationToken) as string;
			}

			if (storedTokens is not null && ThemeDefaults.UpgradeLegacyAccentTokens(slug, storedTokens) is { } upgradedTokens)
			{
				await using var upgradeTokens = new SqliteCommand("""
					UPDATE theme_studio_themes
					SET tokens_json = @tokensJson,
						updated_at = @updatedAt
					WHERE owner_id = @ownerId AND slug = @slug AND is_system = 1
					""", connection, transaction);
				upgradeTokens.Parameters.AddWithValue("@ownerId", normalizedOwner);
				upgradeTokens.Parameters.AddWithValue("@slug", slug);
				upgradeTokens.Parameters.AddWithValue("@tokensJson", upgradedTokens);
				upgradeTokens.Parameters.AddWithValue("@updatedAt", nowText);
				await upgradeTokens.ExecuteNonQueryAsync(cancellationToken);
			}
		}

		await transaction.CommitAsync(cancellationToken);
		if (seededOwners.Count >= MaxSeededOwnerCacheSize)
		{
			seededOwners.Clear();
		}

		seededOwners[normalizedOwner] = 0;
	}

	public async Task<ThemeDefinitionRecord?> GetActiveThemeAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = @ownerId
			ORDER BY is_active DESC, created_at ASC
			LIMIT 1
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadTheme(reader) : null;
	}

	public async Task<IReadOnlyList<ThemeDefinitionRecord>> ListThemesAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = @ownerId
			ORDER BY is_system DESC, name ASC
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var results = new List<ThemeDefinitionRecord>();
		while (await reader.ReadAsync(cancellationToken))
		{
			results.Add(ReadTheme(reader));
		}

		return results;
	}

	public async Task<ThemeDefinitionRecord?> GetThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = @ownerId AND id = @id
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		command.Parameters.AddWithValue("@id", FormatGuid(id));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadTheme(reader) : null;
	}

	public async Task<ThemeDefinitionRecord> CreateThemeAsync(string ownerId, ThemeUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		if (string.IsNullOrWhiteSpace(input.Name))
		{
			throw new ThemeValidationException("Theme name is required.");
		}

		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		var now = time.GetUtcNow();
		var id = Guid.NewGuid();
		var baseSlug = ThemeDefaults.Slugify(input.Name);
		if (string.IsNullOrWhiteSpace(baseSlug))
		{
			baseSlug = $"theme-{id:N}"[..16];
		}

		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var slug = await AllocateUniqueSlugAsync(
			connection,
			transaction,
			"SELECT 1 FROM theme_studio_themes WHERE owner_id = @ownerId AND slug = @slug",
			normalizedOwner,
			baseSlug,
			cancellationToken);
		var tokensJson = JsonSerializer.Serialize(ThemeDefaults.SanitizeTokens(input.Tokens));
		var canvasScriptParamsJson = JsonSerializer.Serialize(ThemeDefaults.SanitizeCanvasScriptParams(input.CanvasScriptParams));
		var theme = new ThemeDefinitionRecord(
			Id: id,
			OwnerId: normalizedOwner,
			Name: input.Name.Trim(),
			Slug: slug,
			BaseMode: ThemeDefaults.SanitizeBaseMode(input.BaseMode),
			IsSystem: false,
			IsActive: false,
			TokensJson: tokensJson,
			BackgroundMode: ThemeDefaults.SanitizeBackgroundMode(input.BackgroundMode),
			BackgroundImageId: input.BackgroundImageId,
			CanvasScriptId: input.CanvasScriptId,
			BackgroundOpacity: ThemeDefaults.ClampBackgroundOpacity(input.BackgroundOpacity),
			BackgroundBlurPx: ThemeDefaults.ClampBackgroundBlurPx(input.BackgroundBlurPx),
			SurfaceOpacity: ThemeDefaults.ClampSurfaceOpacity(input.SurfaceOpacity),
			SurfaceBlurPx: ThemeDefaults.ClampSurfaceBlurPx(input.SurfaceBlurPx),
			CreatedAt: now,
			UpdatedAt: now,
			CanvasScriptParamsJson: canvasScriptParamsJson);

		await InsertThemeAsync(connection, transaction, theme, ignoreConflict: false, cancellationToken);

		await transaction.CommitAsync(cancellationToken);
		return theme;
	}

	public async Task<ThemeDefinitionRecord?> UpdateThemeAsync(string ownerId, Guid id, ThemeUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		ThemeDefinitionRecord? existing = null;
		await using (var select = new SqliteCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = @ownerId AND id = @id
			""", connection, transaction))
		{
			select.Parameters.AddWithValue("@ownerId", normalizedOwner);
			select.Parameters.AddWithValue("@id", idText);
			await using var selectReader = await select.ExecuteReaderAsync(cancellationToken);
			if (await selectReader.ReadAsync(cancellationToken))
			{
				existing = ReadTheme(selectReader);
			}
		}

		if (existing is null)
		{
			return null;
		}

		var now = time.GetUtcNow();
		var name = string.IsNullOrWhiteSpace(input.Name) ? existing.Name : input.Name.Trim();
		var baseMode = ThemeDefaults.SanitizeBaseMode(input.BaseMode);
		var tokensJson = JsonSerializer.Serialize(ThemeDefaults.SanitizeTokens(input.Tokens));
		var backgroundMode = ThemeDefaults.SanitizeBackgroundMode(input.BackgroundMode);
		var backgroundOpacity = ThemeDefaults.ClampBackgroundOpacity(input.BackgroundOpacity);
		var backgroundBlurPx = ThemeDefaults.ClampBackgroundBlurPx(input.BackgroundBlurPx);
		var surfaceOpacity = ThemeDefaults.ClampSurfaceOpacity(input.SurfaceOpacity);
		var surfaceBlurPx = ThemeDefaults.ClampSurfaceBlurPx(input.SurfaceBlurPx);
		var canvasScriptParamsJson = input.CanvasScriptParams is not null
			? JsonSerializer.Serialize(ThemeDefaults.SanitizeCanvasScriptParams(input.CanvasScriptParams))
			: (input.CanvasScriptId == existing.CanvasScriptId ? existing.CanvasScriptParamsJson : "{}");

		ThemeDefinitionRecord? updated = null;
		await using (var command = new SqliteCommand($"""
			UPDATE theme_studio_themes
			SET name = @name,
				base_mode = @baseMode,
				tokens_json = @tokensJson,
				background_mode = @backgroundMode,
				background_image_id = @backgroundImageId,
				canvas_script_id = @canvasScriptId,
				background_opacity = @backgroundOpacity,
				background_blur_px = @backgroundBlurPx,
				surface_opacity = @surfaceOpacity,
				surface_blur_px = @surfaceBlurPx,
				updated_at = @updatedAt,
				canvas_script_params_json = @canvasScriptParamsJson
			WHERE owner_id = @ownerId AND id = @id
			RETURNING {ThemeColumnsSql}
			""", connection, transaction))
		{
			command.Parameters.AddWithValue("@ownerId", normalizedOwner);
			command.Parameters.AddWithValue("@id", idText);
			command.Parameters.AddWithValue("@name", name);
			command.Parameters.AddWithValue("@baseMode", baseMode);
			command.Parameters.AddWithValue("@tokensJson", tokensJson);
			command.Parameters.AddWithValue("@backgroundMode", backgroundMode);
			command.Parameters.AddWithValue("@backgroundImageId", (object?)FormatNullableGuid(input.BackgroundImageId) ?? DBNull.Value);
			command.Parameters.AddWithValue("@canvasScriptId", (object?)FormatNullableGuid(input.CanvasScriptId) ?? DBNull.Value);
			command.Parameters.AddWithValue("@backgroundOpacity", backgroundOpacity);
			command.Parameters.AddWithValue("@backgroundBlurPx", backgroundBlurPx);
			command.Parameters.AddWithValue("@surfaceOpacity", surfaceOpacity);
			command.Parameters.AddWithValue("@surfaceBlurPx", surfaceBlurPx);
			command.Parameters.AddWithValue("@updatedAt", FormatTimestamp(now));
			command.Parameters.AddWithValue("@canvasScriptParamsJson", canvasScriptParamsJson);

			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			if (await reader.ReadAsync(cancellationToken))
			{
				updated = ReadTheme(reader);
			}
		}

		await transaction.CommitAsync(cancellationToken);
		return updated;
	}

	public async Task<ThemeDefinitionRecord?> ActivateThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		await using (var check = new SqliteCommand(
			"SELECT 1 FROM theme_studio_themes WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue("@ownerId", normalizedOwner);
			check.Parameters.AddWithValue("@id", idText);
			if (await check.ExecuteScalarAsync(cancellationToken) is null)
			{
				return null;
			}
		}

		await using (var update = new SqliteCommand(
			"UPDATE theme_studio_themes SET is_active = CASE WHEN id = @id THEN 1 ELSE 0 END WHERE owner_id = @ownerId",
			connection,
			transaction))
		{
			update.Parameters.AddWithValue("@ownerId", normalizedOwner);
			update.Parameters.AddWithValue("@id", idText);
			await update.ExecuteNonQueryAsync(cancellationToken);
		}

		ThemeDefinitionRecord? result = null;
		await using (var select = new SqliteCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = @ownerId AND id = @id
			""", connection, transaction))
		{
			select.Parameters.AddWithValue("@ownerId", normalizedOwner);
			select.Parameters.AddWithValue("@id", idText);
			await using var reader = await select.ExecuteReaderAsync(cancellationToken);
			if (await reader.ReadAsync(cancellationToken))
			{
				result = ReadTheme(reader);
			}
		}

		await transaction.CommitAsync(cancellationToken);
		return result;
	}

	public async Task<ThemeDeleteOutcome> DeleteThemeAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		bool isSystem;
		bool wasActive;
		await using (var check = new SqliteCommand(
			"SELECT is_system, is_active FROM theme_studio_themes WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue("@ownerId", normalizedOwner);
			check.Parameters.AddWithValue("@id", idText);
			await using var reader = await check.ExecuteReaderAsync(cancellationToken);
			if (!await reader.ReadAsync(cancellationToken))
			{
				return ThemeDeleteOutcome.NotFound;
			}

			isSystem = reader.GetInt64(0) != 0;
			wasActive = reader.GetInt64(1) != 0;
		}

		if (isSystem)
		{
			return ThemeDeleteOutcome.SystemProtected;
		}

		await using (var delete = new SqliteCommand(
			"DELETE FROM theme_studio_themes WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue("@ownerId", normalizedOwner);
			delete.Parameters.AddWithValue("@id", idText);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		if (wasActive)
		{
			await using var fallback = new SqliteCommand("""
				UPDATE theme_studio_themes
				SET is_active = 1
				WHERE id = (
					SELECT id FROM theme_studio_themes
					WHERE owner_id = @ownerId
					ORDER BY (slug = 'dark') DESC, is_system DESC, created_at ASC
					LIMIT 1
				)
				""", connection, transaction);
			fallback.Parameters.AddWithValue("@ownerId", normalizedOwner);
			await fallback.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return ThemeDeleteOutcome.Deleted;
	}

	public async Task<IReadOnlyList<BackgroundAssetRecord>> ListBackgroundsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at
			FROM theme_studio_backgrounds
			WHERE owner_id = @ownerId
			ORDER BY created_at DESC
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var results = new List<BackgroundAssetRecord>();
		while (await reader.ReadAsync(cancellationToken))
		{
			results.Add(ReadBackground(reader));
		}

		return results;
	}

	public async Task<BackgroundAssetRecord?> GetBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at, data
			FROM theme_studio_backgrounds
			WHERE owner_id = @ownerId AND id = @id
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		command.Parameters.AddWithValue("@id", FormatGuid(id));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadBackground(reader, includeData: true) : null;
	}

	public async Task<BackgroundAssetRecord> CreateBackgroundAsync(string ownerId, BackgroundAssetRecord asset, CancellationToken cancellationToken = default)
	{
		var validated = ThemeDefaults.ValidateBackgroundAsset(ownerId, asset);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand("""
			INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
			VALUES (@id, @ownerId, @fileName, @storedFileName, @contentType, @sizeBytes, @data, @createdAt)
			""", connection);
		command.Parameters.AddWithValue("@id", FormatGuid(validated.Id));
		command.Parameters.AddWithValue("@ownerId", validated.OwnerId);
		command.Parameters.AddWithValue("@fileName", validated.FileName);
		command.Parameters.AddWithValue("@storedFileName", validated.StoredFileName);
		command.Parameters.AddWithValue("@contentType", validated.ContentType);
		command.Parameters.AddWithValue("@sizeBytes", validated.SizeBytes);
		command.Parameters.Add(new SqliteParameter("@data", SqliteType.Blob) { Value = validated.Data! });
		command.Parameters.AddWithValue("@createdAt", FormatTimestamp(validated.CreatedAt));
		await command.ExecuteNonQueryAsync(cancellationToken);
		return validated;
	}

	public async Task<BackgroundAssetRecord?> DeleteBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		BackgroundAssetRecord? existing = null;
		await using (var select = new SqliteCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at
			FROM theme_studio_backgrounds
			WHERE owner_id = @ownerId AND id = @id
			""", connection, transaction))
		{
			select.Parameters.AddWithValue("@ownerId", normalizedOwner);
			select.Parameters.AddWithValue("@id", idText);
			await using var reader = await select.ExecuteReaderAsync(cancellationToken);
			if (await reader.ReadAsync(cancellationToken))
			{
				existing = ReadBackground(reader);
			}
		}

		if (existing is null)
		{
			return null;
		}

		await using (var clearRefs = new SqliteCommand("""
			UPDATE theme_studio_themes
			SET background_image_id = NULL,
				background_mode = CASE WHEN background_mode = 'image' THEN 'none' ELSE background_mode END,
				updated_at = @updatedAt
			WHERE owner_id = @ownerId AND background_image_id = @id
			""", connection, transaction))
		{
			clearRefs.Parameters.AddWithValue("@ownerId", normalizedOwner);
			clearRefs.Parameters.AddWithValue("@id", idText);
			clearRefs.Parameters.AddWithValue("@updatedAt", FormatTimestamp(time.GetUtcNow()));
			await clearRefs.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var delete = new SqliteCommand(
			"DELETE FROM theme_studio_backgrounds WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue("@ownerId", normalizedOwner);
			delete.Parameters.AddWithValue("@id", idText);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return existing;
	}

	public async Task<IReadOnlyList<CanvasScriptRecord>> ListCanvasScriptsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = @ownerId
			ORDER BY is_system DESC, name ASC
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		var results = new List<CanvasScriptRecord>();
		while (await reader.ReadAsync(cancellationToken))
		{
			results.Add(ReadCanvasScript(reader));
		}

		return results;
	}

	public async Task<CanvasScriptRecord?> GetCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var command = new SqliteCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = @ownerId AND id = @id
			""", connection);
		command.Parameters.AddWithValue("@ownerId", normalizedOwner);
		command.Parameters.AddWithValue("@id", FormatGuid(id));
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadCanvasScript(reader) : null;
	}

	public async Task<CanvasScriptRecord> CreateCanvasScriptAsync(string ownerId, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		if (string.IsNullOrWhiteSpace(input.Name))
		{
			throw new ThemeValidationException("Script name is required.");
		}

		var sourceTs = ThemeDefaults.ValidateCanvasScriptSource(input.SourceTs);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		var now = time.GetUtcNow();
		var id = Guid.NewGuid();
		var baseSlug = ThemeDefaults.Slugify(input.Name);
		if (string.IsNullOrWhiteSpace(baseSlug))
		{
			baseSlug = $"script-{id:N}"[..16];
		}

		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var slug = await AllocateUniqueSlugAsync(
			connection,
			transaction,
			"SELECT 1 FROM theme_studio_canvas_scripts WHERE owner_id = @ownerId AND slug = @slug",
			normalizedOwner,
			baseSlug,
			cancellationToken);
		var script = new CanvasScriptRecord(
			Id: id,
			OwnerId: normalizedOwner,
			Name: input.Name.Trim(),
			Slug: slug,
			Description: input.Description?.Trim() ?? "",
			SourceTs: sourceTs,
			IsSystem: false,
			CreatedAt: now,
			UpdatedAt: now);

		await InsertScriptAsync(connection, transaction, script, ignoreConflict: false, cancellationToken);

		await transaction.CommitAsync(cancellationToken);
		return script;
	}

	public async Task<CanvasScriptRecord?> UpdateCanvasScriptAsync(string ownerId, Guid id, CanvasScriptUpsertInput input, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(input);
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		var sourceTs = ThemeDefaults.ValidateCanvasScriptSource(input.SourceTs);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		CanvasScriptRecord? existing = null;
		await using (var select = new SqliteCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = @ownerId AND id = @id
			""", connection, transaction))
		{
			select.Parameters.AddWithValue("@ownerId", normalizedOwner);
			select.Parameters.AddWithValue("@id", idText);
			await using var selectReader = await select.ExecuteReaderAsync(cancellationToken);
			if (await selectReader.ReadAsync(cancellationToken))
			{
				existing = ReadCanvasScript(selectReader);
			}
		}

		if (existing is null)
		{
			return null;
		}

		var name = string.IsNullOrWhiteSpace(input.Name) ? existing.Name : input.Name.Trim();
		var description = input.Description is not null ? input.Description.Trim() : existing.Description;
		var now = time.GetUtcNow();

		CanvasScriptRecord? updated = null;
		await using (var command = new SqliteCommand("""
			UPDATE theme_studio_canvas_scripts
			SET name = @name,
				description = @description,
				source_ts = @sourceTs,
				updated_at = @updatedAt
			WHERE owner_id = @ownerId AND id = @id
			RETURNING id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			""", connection, transaction))
		{
			command.Parameters.AddWithValue("@ownerId", normalizedOwner);
			command.Parameters.AddWithValue("@id", idText);
			command.Parameters.AddWithValue("@name", name);
			command.Parameters.AddWithValue("@description", description);
			command.Parameters.AddWithValue("@sourceTs", sourceTs);
			command.Parameters.AddWithValue("@updatedAt", FormatTimestamp(now));

			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			if (await reader.ReadAsync(cancellationToken))
			{
				updated = ReadCanvasScript(reader);
			}
		}

		await transaction.CommitAsync(cancellationToken);
		return updated;
	}

	public async Task<ThemeDeleteOutcome> DeleteCanvasScriptAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var connection = await OpenConnectionAsync(cancellationToken);
		await using var transaction = connection.BeginTransaction(deferred: false);

		var idText = FormatGuid(id);
		bool isSystem;
		await using (var check = new SqliteCommand(
			"SELECT is_system FROM theme_studio_canvas_scripts WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue("@ownerId", normalizedOwner);
			check.Parameters.AddWithValue("@id", idText);
			var scalar = await check.ExecuteScalarAsync(cancellationToken);
			if (scalar is null)
			{
				return ThemeDeleteOutcome.NotFound;
			}

			isSystem = Convert.ToInt64(scalar, CultureInfo.InvariantCulture) != 0;
		}

		if (isSystem)
		{
			return ThemeDeleteOutcome.SystemProtected;
		}

		await using (var clearRefs = new SqliteCommand("""
			UPDATE theme_studio_themes
			SET canvas_script_id = NULL,
				canvas_script_params_json = '{}',
				background_mode = CASE WHEN background_mode = 'canvas' THEN 'none' ELSE background_mode END,
				updated_at = @updatedAt
			WHERE owner_id = @ownerId AND canvas_script_id = @id
			""", connection, transaction))
		{
			clearRefs.Parameters.AddWithValue("@ownerId", normalizedOwner);
			clearRefs.Parameters.AddWithValue("@id", idText);
			clearRefs.Parameters.AddWithValue("@updatedAt", FormatTimestamp(time.GetUtcNow()));
			await clearRefs.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var delete = new SqliteCommand(
			"DELETE FROM theme_studio_canvas_scripts WHERE owner_id = @ownerId AND id = @id",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue("@ownerId", normalizedOwner);
			delete.Parameters.AddWithValue("@id", idText);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return ThemeDeleteOutcome.Deleted;
	}

	private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
	{
		var connection = new SqliteConnection(connectionString);
		try
		{
			await connection.OpenAsync(cancellationToken);
			await SqliteThemeSchema.ConfigureConnectionAsync(connection, cancellationToken);
			return connection;
		}
		catch
		{
			await connection.DisposeAsync();
			throw;
		}
	}

	private static async Task InsertThemeAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		ThemeDefinitionRecord theme,
		bool ignoreConflict,
		CancellationToken cancellationToken)
	{
		var sql = ignoreConflict
			? """
				INSERT INTO theme_studio_themes (
					id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
					background_mode, background_image_id, canvas_script_id,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, canvas_script_params_json)
				VALUES (
					@id, @ownerId, @name, @slug, @baseMode, @isSystem, @isActive, @tokensJson,
					@backgroundMode, @backgroundImageId, @canvasScriptId,
					@backgroundOpacity, @backgroundBlurPx, @surfaceOpacity, @surfaceBlurPx,
					@createdAt, @updatedAt, @canvasScriptParamsJson)
				ON CONFLICT (owner_id, slug) DO NOTHING
				"""
			: """
				INSERT INTO theme_studio_themes (
					id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
					background_mode, background_image_id, canvas_script_id,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, canvas_script_params_json)
				VALUES (
					@id, @ownerId, @name, @slug, @baseMode, @isSystem, @isActive, @tokensJson,
					@backgroundMode, @backgroundImageId, @canvasScriptId,
					@backgroundOpacity, @backgroundBlurPx, @surfaceOpacity, @surfaceBlurPx,
					@createdAt, @updatedAt, @canvasScriptParamsJson)
				""";

		await using var insert = new SqliteCommand(sql, connection, transaction);
		insert.Parameters.AddWithValue("@id", FormatGuid(theme.Id));
		insert.Parameters.AddWithValue("@ownerId", theme.OwnerId);
		insert.Parameters.AddWithValue("@name", theme.Name);
		insert.Parameters.AddWithValue("@slug", theme.Slug);
		insert.Parameters.AddWithValue("@baseMode", theme.BaseMode);
		insert.Parameters.AddWithValue("@isSystem", theme.IsSystem ? 1 : 0);
		insert.Parameters.AddWithValue("@isActive", theme.IsActive ? 1 : 0);
		insert.Parameters.AddWithValue("@tokensJson", theme.TokensJson);
		insert.Parameters.AddWithValue("@backgroundMode", theme.BackgroundMode);
		insert.Parameters.AddWithValue("@backgroundImageId", (object?)FormatNullableGuid(theme.BackgroundImageId) ?? DBNull.Value);
		insert.Parameters.AddWithValue("@canvasScriptId", (object?)FormatNullableGuid(theme.CanvasScriptId) ?? DBNull.Value);
		insert.Parameters.AddWithValue("@backgroundOpacity", theme.BackgroundOpacity);
		insert.Parameters.AddWithValue("@backgroundBlurPx", theme.BackgroundBlurPx);
		insert.Parameters.AddWithValue("@surfaceOpacity", theme.SurfaceOpacity);
		insert.Parameters.AddWithValue("@surfaceBlurPx", theme.SurfaceBlurPx);
		insert.Parameters.AddWithValue("@createdAt", FormatTimestamp(theme.CreatedAt));
		insert.Parameters.AddWithValue("@updatedAt", FormatTimestamp(theme.UpdatedAt));
		insert.Parameters.AddWithValue("@canvasScriptParamsJson", theme.CanvasScriptParamsJson);
		await insert.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task InsertScriptAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		CanvasScriptRecord script,
		bool ignoreConflict,
		CancellationToken cancellationToken)
	{
		var sql = ignoreConflict
			? """
				INSERT INTO theme_studio_canvas_scripts (
					id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at)
				VALUES (@id, @ownerId, @name, @slug, @description, @sourceTs, @isSystem, @createdAt, @updatedAt)
				ON CONFLICT (owner_id, slug) DO NOTHING
				"""
			: """
				INSERT INTO theme_studio_canvas_scripts (
					id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at)
				VALUES (@id, @ownerId, @name, @slug, @description, @sourceTs, @isSystem, @createdAt, @updatedAt)
				""";

		await using var insert = new SqliteCommand(sql, connection, transaction);
		insert.Parameters.AddWithValue("@id", FormatGuid(script.Id));
		insert.Parameters.AddWithValue("@ownerId", script.OwnerId);
		insert.Parameters.AddWithValue("@name", script.Name);
		insert.Parameters.AddWithValue("@slug", script.Slug);
		insert.Parameters.AddWithValue("@description", script.Description);
		insert.Parameters.AddWithValue("@sourceTs", script.SourceTs);
		insert.Parameters.AddWithValue("@isSystem", script.IsSystem ? 1 : 0);
		insert.Parameters.AddWithValue("@createdAt", FormatTimestamp(script.CreatedAt));
		insert.Parameters.AddWithValue("@updatedAt", FormatTimestamp(script.UpdatedAt));
		await insert.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task<string> AllocateUniqueSlugAsync(
		SqliteConnection connection,
		SqliteTransaction transaction,
		string existsSql,
		string ownerId,
		string baseSlug,
		CancellationToken cancellationToken)
	{
		var slug = baseSlug;
		var suffix = 2;
		while (true)
		{
			await using var check = new SqliteCommand(existsSql, connection, transaction);
			check.Parameters.AddWithValue("@ownerId", ownerId);
			check.Parameters.AddWithValue("@slug", slug);
			if (await check.ExecuteScalarAsync(cancellationToken) is null)
			{
				return slug;
			}

			slug = $"{baseSlug}-{suffix++}";
		}
	}

	private static string FormatGuid(Guid value) =>
		value.ToString("D", CultureInfo.InvariantCulture);

	private static string? FormatNullableGuid(Guid? value) =>
		value.HasValue ? FormatGuid(value.Value) : null;

	private static Guid ParseGuid(string value) =>
		Guid.Parse(value, CultureInfo.InvariantCulture);

	private static string FormatTimestamp(DateTimeOffset value) =>
		value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

	private static DateTimeOffset ParseTimestamp(string value) =>
		DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

	private static ThemeDefinitionRecord ReadTheme(SqliteDataReader reader) =>
		new(
			Id: ParseGuid(reader.GetString(0)),
			OwnerId: reader.GetString(1),
			Name: reader.GetString(2),
			Slug: reader.GetString(3),
			BaseMode: reader.GetString(4),
			IsSystem: reader.GetInt64(5) != 0,
			IsActive: reader.GetInt64(6) != 0,
			TokensJson: reader.GetString(7),
			BackgroundMode: reader.GetString(8),
			BackgroundImageId: reader.IsDBNull(9) ? null : ParseGuid(reader.GetString(9)),
			CanvasScriptId: reader.IsDBNull(10) ? null : ParseGuid(reader.GetString(10)),
			BackgroundOpacity: reader.GetDouble(11),
			BackgroundBlurPx: reader.GetInt32(12),
			SurfaceOpacity: reader.GetDouble(13),
			SurfaceBlurPx: reader.GetInt32(14),
			CreatedAt: ParseTimestamp(reader.GetString(15)),
			UpdatedAt: ParseTimestamp(reader.GetString(16)),
			CanvasScriptParamsJson: reader.IsDBNull(17) ? "{}" : reader.GetString(17));

	private static BackgroundAssetRecord ReadBackground(SqliteDataReader reader, bool includeData = false) =>
		new(
			Id: ParseGuid(reader.GetString(0)),
			OwnerId: reader.GetString(1),
			FileName: reader.GetString(2),
			StoredFileName: reader.GetString(3),
			ContentType: reader.GetString(4),
			SizeBytes: reader.GetInt64(5),
			CreatedAt: ParseTimestamp(reader.GetString(6)),
			Data: includeData && !reader.IsDBNull(7) ? reader.GetFieldValue<byte[]>(7) : null);

	private static CanvasScriptRecord ReadCanvasScript(SqliteDataReader reader) =>
		new(
			Id: ParseGuid(reader.GetString(0)),
			OwnerId: reader.GetString(1),
			Name: reader.GetString(2),
			Slug: reader.GetString(3),
			Description: reader.GetString(4),
			SourceTs: reader.GetString(5),
			IsSystem: reader.GetInt64(6) != 0,
			CreatedAt: ParseTimestamp(reader.GetString(7)),
			UpdatedAt: ParseTimestamp(reader.GetString(8)));
}
