using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace Arcmantle.ThemeStudio;

/// <summary>PostgreSQL implementation of <see cref="IThemeStore"/> backed by <see cref="NpgsqlDataSource"/>.</summary>
public sealed class PostgresThemeStore(
	NpgsqlDataSource source,
	TimeProvider? clock = null,
	ThemeDefaultsOptions? defaultsOptions = null) : IThemeStore
{
	private const string ThemeColumnsSql = """
		id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json::text,
		background_mode, background_image_id, canvas_script_id,
		background_opacity, background_blur_px, surface_opacity, surface_blur_px,
		created_at, updated_at, canvas_script_params_json::text
		""";

	private const int MaxSeededOwnerCacheSize = 4096;

	private readonly NpgsqlDataSource dataSource = source ?? throw new ArgumentNullException(nameof(source));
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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await using (var advisoryLock = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext('theme_studio_seed'), hashtext($1))",
			connection,
			transaction))
		{
			advisoryLock.Parameters.AddWithValue(normalizedOwner);
			await advisoryLock.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var script in ThemeDefaults.CreateDefaultScripts(normalizedOwner, now))
		{
			await InsertScriptAsync(connection, transaction, script, ignoreConflict: true, cancellationToken);

			if (ThemeDefaults.HasLegacyDefaultSource(script.Slug))
			{
				string? existingSource = null;
				await using (var selectExisting = new NpgsqlCommand(
					"SELECT source_ts FROM theme_studio_canvas_scripts WHERE owner_id = $1 AND slug = $2 AND is_system = true LIMIT 1",
					connection,
					transaction))
				{
					selectExisting.Parameters.AddWithValue(normalizedOwner);
					selectExisting.Parameters.AddWithValue(script.Slug);
					existingSource = await selectExisting.ExecuteScalarAsync(cancellationToken) as string;
				}

				if (existingSource is not null && ThemeDefaults.MatchesLegacyDefaultSource(script.Slug, existingSource))
				{
					await using var upgrade = new NpgsqlCommand("""
						UPDATE theme_studio_canvas_scripts
						SET source_ts = $3,
							updated_at = $4
						WHERE owner_id = $1 AND slug = $2 AND is_system = true
						""", connection, transaction);
					upgrade.Parameters.AddWithValue(normalizedOwner);
					upgrade.Parameters.AddWithValue(script.Slug);
					upgrade.Parameters.AddWithValue(script.SourceTs);
					upgrade.Parameters.AddWithValue(now);
					await upgrade.ExecuteNonQueryAsync(cancellationToken);
				}
			}
		}

		if (ThemeDefaults.RetiredSystemScriptSlugs.Count > 0)
		{
			var retiredSlugs = ThemeDefaults.RetiredSystemScriptSlugs.ToArray();
			await using (var reassignThemes = new NpgsqlCommand("""
				UPDATE theme_studio_themes
				SET canvas_script_id = (
					SELECT id FROM theme_studio_canvas_scripts
					WHERE owner_id = $1 AND slug = $3
					LIMIT 1
				),
					updated_at = $4
				WHERE owner_id = $1
					AND canvas_script_id IN (
						SELECT id FROM theme_studio_canvas_scripts
						WHERE owner_id = $1 AND is_system = true AND slug = ANY($2)
					)
				""", connection, transaction))
			{
				reassignThemes.Parameters.AddWithValue(normalizedOwner);
				reassignThemes.Parameters.AddWithValue(retiredSlugs);
				reassignThemes.Parameters.AddWithValue(ThemeDefaults.DefaultCanvasScriptSlug);
				reassignThemes.Parameters.AddWithValue(now);
				await reassignThemes.ExecuteNonQueryAsync(cancellationToken);
			}

			await using var deleteRetired = new NpgsqlCommand("""
				DELETE FROM theme_studio_canvas_scripts
				WHERE owner_id = $1 AND is_system = true AND slug = ANY($2)
				""", connection, transaction);
			deleteRetired.Parameters.AddWithValue(normalizedOwner);
			deleteRetired.Parameters.AddWithValue(retiredSlugs);
			await deleteRetired.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var checkThemes = new NpgsqlCommand(
			"SELECT COUNT(*) FROM theme_studio_themes WHERE owner_id = $1",
			connection,
			transaction))
		{
			checkThemes.Parameters.AddWithValue(normalizedOwner);
			var themeCount = Convert.ToInt64(await checkThemes.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
			if (themeCount == 0)
			{
				var ownerScriptsBySlug = new Dictionary<string, Guid>(StringComparer.Ordinal);
				await using (var findScripts = new NpgsqlCommand(
					"SELECT slug, id FROM theme_studio_canvas_scripts WHERE owner_id = $1",
					connection,
					transaction))
				{
					findScripts.Parameters.AddWithValue(normalizedOwner);
					await using var scriptReader = await findScripts.ExecuteReaderAsync(cancellationToken);
					while (await scriptReader.ReadAsync(cancellationToken))
					{
						ownerScriptsBySlug[scriptReader.GetString(0)] = scriptReader.GetGuid(1);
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
			await using (var selectTokens = new NpgsqlCommand(
				"SELECT tokens_json::text FROM theme_studio_themes WHERE owner_id = $1 AND slug = $2 AND is_system = true LIMIT 1",
				connection,
				transaction))
			{
				selectTokens.Parameters.AddWithValue(normalizedOwner);
				selectTokens.Parameters.AddWithValue(slug);
				storedTokens = await selectTokens.ExecuteScalarAsync(cancellationToken) as string;
			}

			if (storedTokens is not null && ThemeDefaults.UpgradeLegacyAccentTokens(slug, storedTokens) is { } upgradedTokens)
			{
				await using var upgradeTokens = new NpgsqlCommand("""
					UPDATE theme_studio_themes
					SET tokens_json = $3,
						updated_at = $4
					WHERE owner_id = $1 AND slug = $2 AND is_system = true
					""", connection, transaction);
				upgradeTokens.Parameters.AddWithValue(normalizedOwner);
				upgradeTokens.Parameters.AddWithValue(slug);
				upgradeTokens.Parameters.Add(new NpgsqlParameter { Value = upgradedTokens, NpgsqlDbType = NpgsqlDbType.Jsonb });
				upgradeTokens.Parameters.AddWithValue(now);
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
		await using var command = dataSource.CreateCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = $1
			ORDER BY is_active DESC, created_at ASC
			LIMIT 1
			""");
		command.Parameters.AddWithValue(normalizedOwner);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadTheme(reader) : null;
	}

	public async Task<IReadOnlyList<ThemeDefinitionRecord>> ListThemesAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var command = dataSource.CreateCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = $1
			ORDER BY is_system DESC, name ASC
			""");
		command.Parameters.AddWithValue(normalizedOwner);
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
		await using var command = dataSource.CreateCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = $1 AND id = $2
			""");
		command.Parameters.AddWithValue(normalizedOwner);
		command.Parameters.AddWithValue(id);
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

		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await using (var advisoryLock = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext('theme_studio_theme_slug'), hashtext($1))",
			connection,
			transaction))
		{
			advisoryLock.Parameters.AddWithValue(normalizedOwner);
			await advisoryLock.ExecuteNonQueryAsync(cancellationToken);
		}

		var slug = await AllocateUniqueSlugAsync(
			connection,
			transaction,
			"SELECT 1 FROM theme_studio_themes WHERE owner_id = $1 AND slug = $2",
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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		ThemeDefinitionRecord? existing = null;
		await using (var select = new NpgsqlCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = $1 AND id = $2
			FOR UPDATE
			""", connection, transaction))
		{
			select.Parameters.AddWithValue(normalizedOwner);
			select.Parameters.AddWithValue(id);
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
		await using (var command = new NpgsqlCommand($"""
			UPDATE theme_studio_themes
			SET name = $3,
				base_mode = $4,
				tokens_json = $5,
				background_mode = $6,
				background_image_id = $7,
				canvas_script_id = $8,
				background_opacity = $9,
				background_blur_px = $10,
				surface_opacity = $11,
				surface_blur_px = $12,
				updated_at = $13,
				canvas_script_params_json = $14
			WHERE owner_id = $1 AND id = $2
			RETURNING {ThemeColumnsSql}
			""", connection, transaction))
		{
			command.Parameters.AddWithValue(normalizedOwner);
			command.Parameters.AddWithValue(id);
			command.Parameters.AddWithValue(name);
			command.Parameters.AddWithValue(baseMode);
			command.Parameters.Add(new NpgsqlParameter { Value = tokensJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
			command.Parameters.AddWithValue(backgroundMode);
			command.Parameters.Add(new NpgsqlParameter { Value = (object?)input.BackgroundImageId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
			command.Parameters.Add(new NpgsqlParameter { Value = (object?)input.CanvasScriptId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
			command.Parameters.AddWithValue(backgroundOpacity);
			command.Parameters.AddWithValue(backgroundBlurPx);
			command.Parameters.AddWithValue(surfaceOpacity);
			command.Parameters.AddWithValue(surfaceBlurPx);
			command.Parameters.AddWithValue(now);
			command.Parameters.Add(new NpgsqlParameter { Value = canvasScriptParamsJson, NpgsqlDbType = NpgsqlDbType.Jsonb });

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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await AcquireOwnerThemeLockAsync(connection, transaction, normalizedOwner, cancellationToken);

		await using (var check = new NpgsqlCommand(
			"SELECT 1 FROM theme_studio_themes WHERE owner_id = $1 AND id = $2",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue(normalizedOwner);
			check.Parameters.AddWithValue(id);
			if (await check.ExecuteScalarAsync(cancellationToken) is null)
			{
				return null;
			}
		}

		await using (var update = new NpgsqlCommand(
			"UPDATE theme_studio_themes SET is_active = (id = $2) WHERE owner_id = $1",
			connection,
			transaction))
		{
			update.Parameters.AddWithValue(normalizedOwner);
			update.Parameters.AddWithValue(id);
			await update.ExecuteNonQueryAsync(cancellationToken);
		}

		ThemeDefinitionRecord? result = null;
		await using (var select = new NpgsqlCommand($"""
			SELECT {ThemeColumnsSql}
			FROM theme_studio_themes
			WHERE owner_id = $1 AND id = $2
			""", connection, transaction))
		{
			select.Parameters.AddWithValue(normalizedOwner);
			select.Parameters.AddWithValue(id);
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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await AcquireOwnerThemeLockAsync(connection, transaction, normalizedOwner, cancellationToken);

		bool isSystem;
		bool wasActive;
		await using (var check = new NpgsqlCommand(
			"SELECT is_system, is_active FROM theme_studio_themes WHERE owner_id = $1 AND id = $2",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue(normalizedOwner);
			check.Parameters.AddWithValue(id);
			await using var reader = await check.ExecuteReaderAsync(cancellationToken);
			if (!await reader.ReadAsync(cancellationToken))
			{
				return ThemeDeleteOutcome.NotFound;
			}

			isSystem = reader.GetBoolean(0);
			wasActive = reader.GetBoolean(1);
		}

		if (isSystem)
		{
			return ThemeDeleteOutcome.SystemProtected;
		}

		await using (var delete = new NpgsqlCommand(
			"DELETE FROM theme_studio_themes WHERE owner_id = $1 AND id = $2",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue(normalizedOwner);
			delete.Parameters.AddWithValue(id);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		if (wasActive)
		{
			await using var fallback = new NpgsqlCommand("""
				UPDATE theme_studio_themes
				SET is_active = true
				WHERE id = (
					SELECT id FROM theme_studio_themes
					WHERE owner_id = $1
					ORDER BY (slug = 'dark') DESC, is_system DESC, created_at ASC
					LIMIT 1
				)
				""", connection, transaction);
			fallback.Parameters.AddWithValue(normalizedOwner);
			await fallback.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return ThemeDeleteOutcome.Deleted;
	}

	public async Task<IReadOnlyList<BackgroundAssetRecord>> ListBackgroundsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await using var command = dataSource.CreateCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at
			FROM theme_studio_backgrounds
			WHERE owner_id = $1
			ORDER BY created_at DESC
			""");
		command.Parameters.AddWithValue(normalizedOwner);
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
		await using var command = dataSource.CreateCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at, data
			FROM theme_studio_backgrounds
			WHERE owner_id = $1 AND id = $2
			""");
		command.Parameters.AddWithValue(normalizedOwner);
		command.Parameters.AddWithValue(id);
		await using var reader = await command.ExecuteReaderAsync(cancellationToken);
		return await reader.ReadAsync(cancellationToken) ? ReadBackground(reader, includeData: true) : null;
	}

	public async Task<BackgroundAssetRecord> CreateBackgroundAsync(string ownerId, BackgroundAssetRecord asset, CancellationToken cancellationToken = default)
	{
		var validated = ThemeDefaults.ValidateBackgroundAsset(ownerId, asset);
		await using var command = dataSource.CreateCommand("""
			INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
			VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
			""");
		command.Parameters.AddWithValue(validated.Id);
		command.Parameters.AddWithValue(validated.OwnerId);
		command.Parameters.AddWithValue(validated.FileName);
		command.Parameters.AddWithValue(validated.StoredFileName);
		command.Parameters.AddWithValue(validated.ContentType);
		command.Parameters.AddWithValue(validated.SizeBytes);
		command.Parameters.Add(new NpgsqlParameter { Value = validated.Data!, NpgsqlDbType = NpgsqlDbType.Bytea });
		command.Parameters.AddWithValue(validated.CreatedAt);
		await command.ExecuteNonQueryAsync(cancellationToken);
		return validated;
	}

	public async Task<BackgroundAssetRecord?> DeleteBackgroundAsync(string ownerId, Guid id, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		BackgroundAssetRecord? existing = null;
		await using (var select = new NpgsqlCommand("""
			SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, created_at
			FROM theme_studio_backgrounds
			WHERE owner_id = $1 AND id = $2
			FOR UPDATE
			""", connection, transaction))
		{
			select.Parameters.AddWithValue(normalizedOwner);
			select.Parameters.AddWithValue(id);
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

		await using (var clearRefs = new NpgsqlCommand("""
			UPDATE theme_studio_themes
			SET background_image_id = NULL,
				background_mode = CASE WHEN background_mode = 'image' THEN 'none' ELSE background_mode END,
				updated_at = $3
			WHERE owner_id = $1 AND background_image_id = $2
			""", connection, transaction))
		{
			clearRefs.Parameters.AddWithValue(normalizedOwner);
			clearRefs.Parameters.AddWithValue(id);
			clearRefs.Parameters.AddWithValue(time.GetUtcNow());
			await clearRefs.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var delete = new NpgsqlCommand(
			"DELETE FROM theme_studio_backgrounds WHERE owner_id = $1 AND id = $2",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue(normalizedOwner);
			delete.Parameters.AddWithValue(id);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return existing;
	}

	public async Task<IReadOnlyList<CanvasScriptRecord>> ListCanvasScriptsAsync(string ownerId, CancellationToken cancellationToken = default)
	{
		var normalizedOwner = ThemeDefaults.NormalizeOwnerId(ownerId);
		await EnsureSeededAsync(normalizedOwner, cancellationToken);
		await using var command = dataSource.CreateCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = $1
			ORDER BY is_system DESC, name ASC
			""");
		command.Parameters.AddWithValue(normalizedOwner);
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
		await using var command = dataSource.CreateCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = $1 AND id = $2
			""");
		command.Parameters.AddWithValue(normalizedOwner);
		command.Parameters.AddWithValue(id);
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

		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		await using (var advisoryLock = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext('theme_studio_script_slug'), hashtext($1))",
			connection,
			transaction))
		{
			advisoryLock.Parameters.AddWithValue(normalizedOwner);
			await advisoryLock.ExecuteNonQueryAsync(cancellationToken);
		}

		var slug = await AllocateUniqueSlugAsync(
			connection,
			transaction,
			"SELECT 1 FROM theme_studio_canvas_scripts WHERE owner_id = $1 AND slug = $2",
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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		CanvasScriptRecord? existing = null;
		await using (var select = new NpgsqlCommand("""
			SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			FROM theme_studio_canvas_scripts
			WHERE owner_id = $1 AND id = $2
			FOR UPDATE
			""", connection, transaction))
		{
			select.Parameters.AddWithValue(normalizedOwner);
			select.Parameters.AddWithValue(id);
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
		await using (var command = new NpgsqlCommand("""
			UPDATE theme_studio_canvas_scripts
			SET name = $3,
				description = $4,
				source_ts = $5,
				updated_at = $6
			WHERE owner_id = $1 AND id = $2
			RETURNING id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at
			""", connection, transaction))
		{
			command.Parameters.AddWithValue(normalizedOwner);
			command.Parameters.AddWithValue(id);
			command.Parameters.AddWithValue(name);
			command.Parameters.AddWithValue(description);
			command.Parameters.AddWithValue(sourceTs);
			command.Parameters.AddWithValue(now);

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
		await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
		await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

		bool isSystem;
		await using (var check = new NpgsqlCommand(
			"SELECT is_system FROM theme_studio_canvas_scripts WHERE owner_id = $1 AND id = $2 FOR UPDATE",
			connection,
			transaction))
		{
			check.Parameters.AddWithValue(normalizedOwner);
			check.Parameters.AddWithValue(id);
			var scalar = await check.ExecuteScalarAsync(cancellationToken);
			if (scalar is null)
			{
				return ThemeDeleteOutcome.NotFound;
			}

			isSystem = Convert.ToBoolean(scalar, CultureInfo.InvariantCulture);
		}

		if (isSystem)
		{
			return ThemeDeleteOutcome.SystemProtected;
		}

		await using (var clearRefs = new NpgsqlCommand("""
			UPDATE theme_studio_themes
			SET canvas_script_id = NULL,
				canvas_script_params_json = '{}'::jsonb,
				background_mode = CASE WHEN background_mode = 'canvas' THEN 'none' ELSE background_mode END,
				updated_at = $3
			WHERE owner_id = $1 AND canvas_script_id = $2
			""", connection, transaction))
		{
			clearRefs.Parameters.AddWithValue(normalizedOwner);
			clearRefs.Parameters.AddWithValue(id);
			clearRefs.Parameters.AddWithValue(time.GetUtcNow());
			await clearRefs.ExecuteNonQueryAsync(cancellationToken);
		}

		await using (var delete = new NpgsqlCommand(
			"DELETE FROM theme_studio_canvas_scripts WHERE owner_id = $1 AND id = $2",
			connection,
			transaction))
		{
			delete.Parameters.AddWithValue(normalizedOwner);
			delete.Parameters.AddWithValue(id);
			await delete.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
		return ThemeDeleteOutcome.Deleted;
	}

	private static async Task AcquireOwnerThemeLockAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string ownerId,
		CancellationToken cancellationToken)
	{
		await using var advisoryLock = new NpgsqlCommand(
			"SELECT pg_advisory_xact_lock(hashtext('theme_studio_theme_owner'), hashtext($1))",
			connection,
			transaction);
		advisoryLock.Parameters.AddWithValue(ownerId);
		await advisoryLock.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task InsertThemeAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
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
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18)
				ON CONFLICT (owner_id, slug) DO NOTHING
				"""
			: """
				INSERT INTO theme_studio_themes (
					id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
					background_mode, background_image_id, canvas_script_id,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, canvas_script_params_json)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18)
				""";

		await using var insert = new NpgsqlCommand(sql, connection, transaction);
		insert.Parameters.AddWithValue(theme.Id);
		insert.Parameters.AddWithValue(theme.OwnerId);
		insert.Parameters.AddWithValue(theme.Name);
		insert.Parameters.AddWithValue(theme.Slug);
		insert.Parameters.AddWithValue(theme.BaseMode);
		insert.Parameters.AddWithValue(theme.IsSystem);
		insert.Parameters.AddWithValue(theme.IsActive);
		insert.Parameters.Add(new NpgsqlParameter { Value = theme.TokensJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
		insert.Parameters.AddWithValue(theme.BackgroundMode);
		insert.Parameters.Add(new NpgsqlParameter { Value = (object?)theme.BackgroundImageId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
		insert.Parameters.Add(new NpgsqlParameter { Value = (object?)theme.CanvasScriptId ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
		insert.Parameters.AddWithValue(theme.BackgroundOpacity);
		insert.Parameters.AddWithValue(theme.BackgroundBlurPx);
		insert.Parameters.AddWithValue(theme.SurfaceOpacity);
		insert.Parameters.AddWithValue(theme.SurfaceBlurPx);
		insert.Parameters.AddWithValue(theme.CreatedAt);
		insert.Parameters.AddWithValue(theme.UpdatedAt);
		insert.Parameters.Add(new NpgsqlParameter { Value = theme.CanvasScriptParamsJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
		await insert.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task InsertScriptAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		CanvasScriptRecord script,
		bool ignoreConflict,
		CancellationToken cancellationToken)
	{
		var sql = ignoreConflict
			? """
				INSERT INTO theme_studio_canvas_scripts (
					id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
				ON CONFLICT (owner_id, slug) DO NOTHING
				"""
			: """
				INSERT INTO theme_studio_canvas_scripts (
					id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
				""";

		await using var insert = new NpgsqlCommand(sql, connection, transaction);
		insert.Parameters.AddWithValue(script.Id);
		insert.Parameters.AddWithValue(script.OwnerId);
		insert.Parameters.AddWithValue(script.Name);
		insert.Parameters.AddWithValue(script.Slug);
		insert.Parameters.AddWithValue(script.Description);
		insert.Parameters.AddWithValue(script.SourceTs);
		insert.Parameters.AddWithValue(script.IsSystem);
		insert.Parameters.AddWithValue(script.CreatedAt);
		insert.Parameters.AddWithValue(script.UpdatedAt);
		await insert.ExecuteNonQueryAsync(cancellationToken);
	}

	private static async Task<string> AllocateUniqueSlugAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string existsSql,
		string ownerId,
		string baseSlug,
		CancellationToken cancellationToken)
	{
		var slug = baseSlug;
		var suffix = 2;
		while (true)
		{
			await using var check = new NpgsqlCommand(existsSql, connection, transaction);
			check.Parameters.AddWithValue(ownerId);
			check.Parameters.AddWithValue(slug);
			if (await check.ExecuteScalarAsync(cancellationToken) is null)
			{
				return slug;
			}

			slug = $"{baseSlug}-{suffix++}";
		}
	}

	private static ThemeDefinitionRecord ReadTheme(NpgsqlDataReader reader) =>
		new(
			Id: reader.GetGuid(0),
			OwnerId: reader.GetString(1),
			Name: reader.GetString(2),
			Slug: reader.GetString(3),
			BaseMode: reader.GetString(4),
			IsSystem: reader.GetBoolean(5),
			IsActive: reader.GetBoolean(6),
			TokensJson: reader.GetString(7),
			BackgroundMode: reader.GetString(8),
			BackgroundImageId: reader.IsDBNull(9) ? null : reader.GetGuid(9),
			CanvasScriptId: reader.IsDBNull(10) ? null : reader.GetGuid(10),
			BackgroundOpacity: reader.GetDouble(11),
			BackgroundBlurPx: reader.GetInt32(12),
			SurfaceOpacity: reader.GetDouble(13),
			SurfaceBlurPx: reader.GetInt32(14),
			CreatedAt: reader.GetFieldValue<DateTimeOffset>(15),
			UpdatedAt: reader.GetFieldValue<DateTimeOffset>(16),
			CanvasScriptParamsJson: reader.IsDBNull(17) ? "{}" : reader.GetString(17));

	private static BackgroundAssetRecord ReadBackground(NpgsqlDataReader reader, bool includeData = false) =>
		new(
			Id: reader.GetGuid(0),
			OwnerId: reader.GetString(1),
			FileName: reader.GetString(2),
			StoredFileName: reader.GetString(3),
			ContentType: reader.GetString(4),
			SizeBytes: reader.GetInt64(5),
			CreatedAt: reader.GetFieldValue<DateTimeOffset>(6),
			Data: includeData && !reader.IsDBNull(7) ? (byte[])reader[7] : null);

	private static CanvasScriptRecord ReadCanvasScript(NpgsqlDataReader reader) =>
		new(
			Id: reader.GetGuid(0),
			OwnerId: reader.GetString(1),
			Name: reader.GetString(2),
			Slug: reader.GetString(3),
			Description: reader.GetString(4),
			SourceTs: reader.GetString(5),
			IsSystem: reader.GetBoolean(6),
			CreatedAt: reader.GetFieldValue<DateTimeOffset>(7),
			UpdatedAt: reader.GetFieldValue<DateTimeOffset>(8));
}
