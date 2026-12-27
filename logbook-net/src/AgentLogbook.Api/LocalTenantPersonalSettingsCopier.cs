using Npgsql;
using NpgsqlTypes;

namespace AgentLogbook.Api;

/// <summary>
/// Copies personal settings (themes, backgrounds, canvas scripts, and instruction overrides, personal fragments, and history)
/// from the <c>default</c> tenant database into a newly created local tenant database.
/// </summary>
internal static class LocalTenantPersonalSettingsCopier
{
	public static async Task CopyAsync(
		NpgsqlDataSource source,
		NpgsqlDataSource target,
		string tenantId,
		string ownerId,
		CancellationToken cancellationToken)
	{
		await CopyThemeSettingsAsync(source, target, cancellationToken);
		await CopyInstructionSettingsAsync(source, target, tenantId, ownerId, cancellationToken);
	}

	private static async Task CopyThemeSettingsAsync(
		NpgsqlDataSource source,
		NpgsqlDataSource target,
		CancellationToken cancellationToken)
	{
		var backgrounds = new List<(Guid Id, string OwnerId, string FileName, string StoredFileName, string ContentType, long SizeBytes, byte[] Data, DateTimeOffset CreatedAt)>();
		var scripts = new List<(Guid Id, string OwnerId, string Name, string Slug, string Description, string SourceTs, bool IsSystem, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)>();
		var themes = new List<(Guid Id, string OwnerId, string Name, string Slug, string BaseMode, bool IsSystem, bool IsActive, string TokensJson, string BackgroundMode, Guid? BackgroundImageId, Guid? CanvasScriptId, string CanvasScriptParamsJson, double BackgroundOpacity, int BackgroundBlurPx, double SurfaceOpacity, int SurfaceBlurPx, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string BackgroundImageFit, string? BackgroundImageCropJson)>();

		await using (var sourceConn = await source.OpenConnectionAsync(cancellationToken))
		{
			await using (var cmd = new NpgsqlCommand(
				"SELECT id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at FROM theme_studio_backgrounds",
				sourceConn))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					backgrounds.Add((
						reader.GetGuid(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetString(3),
						reader.GetString(4),
						reader.GetInt64(5),
						reader.GetFieldValue<byte[]>(6),
						reader.GetFieldValue<DateTimeOffset>(7)));
				}
			}

			await using (var cmd = new NpgsqlCommand(
				"SELECT id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at FROM theme_studio_canvas_scripts",
				sourceConn))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					scripts.Add((
						reader.GetGuid(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetString(3),
						reader.GetString(4),
						reader.GetString(5),
						reader.GetBoolean(6),
						reader.GetFieldValue<DateTimeOffset>(7),
						reader.GetFieldValue<DateTimeOffset>(8)));
				}
			}

			await using (var cmd = new NpgsqlCommand("""
				SELECT id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json::text,
					background_mode, background_image_id, canvas_script_id, canvas_script_params_json::text,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, background_image_fit, background_image_crop_json::text
				FROM theme_studio_themes
				""", sourceConn))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					themes.Add((
						reader.GetGuid(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetString(3),
						reader.GetString(4),
						reader.GetBoolean(5),
						reader.GetBoolean(6),
						reader.GetString(7),
						reader.GetString(8),
						reader.IsDBNull(9) ? null : reader.GetGuid(9),
						reader.IsDBNull(10) ? null : reader.GetGuid(10),
						reader.GetString(11),
						reader.GetDouble(12),
						reader.GetInt32(13),
						reader.GetDouble(14),
						reader.GetInt32(15),
						reader.GetFieldValue<DateTimeOffset>(16),
						reader.GetFieldValue<DateTimeOffset>(17),
						reader.GetString(18),
						reader.IsDBNull(19) ? null : reader.GetString(19)));
				}
			}
		}

		if (backgrounds.Count == 0 && scripts.Count == 0 && themes.Count == 0)
		{
			return;
		}

		await using var targetConn = await target.OpenConnectionAsync(cancellationToken);
		await using var transaction = await targetConn.BeginTransactionAsync(cancellationToken);

		foreach (var bg in backgrounds)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
				""", targetConn, transaction);
			cmd.Parameters.AddWithValue(bg.Id);
			cmd.Parameters.AddWithValue(bg.OwnerId);
			cmd.Parameters.AddWithValue(bg.FileName);
			cmd.Parameters.AddWithValue(bg.StoredFileName);
			cmd.Parameters.AddWithValue(bg.ContentType);
			cmd.Parameters.AddWithValue(bg.SizeBytes);
			cmd.Parameters.AddWithValue(bg.Data);
			cmd.Parameters.AddWithValue(bg.CreatedAt);
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var script in scripts)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO theme_studio_canvas_scripts (id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
				""", targetConn, transaction);
			cmd.Parameters.AddWithValue(script.Id);
			cmd.Parameters.AddWithValue(script.OwnerId);
			cmd.Parameters.AddWithValue(script.Name);
			cmd.Parameters.AddWithValue(script.Slug);
			cmd.Parameters.AddWithValue(script.Description);
			cmd.Parameters.AddWithValue(script.SourceTs);
			cmd.Parameters.AddWithValue(script.IsSystem);
			cmd.Parameters.AddWithValue(script.CreatedAt);
			cmd.Parameters.AddWithValue(script.UpdatedAt);
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var theme in themes)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO theme_studio_themes (
					id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json,
					background_mode, background_image_id, canvas_script_id, canvas_script_params_json,
					background_opacity, background_blur_px, surface_opacity, surface_blur_px,
					created_at, updated_at, background_image_fit, background_image_crop_json)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20)
				""", targetConn, transaction);
			cmd.Parameters.AddWithValue(theme.Id);
			cmd.Parameters.AddWithValue(theme.OwnerId);
			cmd.Parameters.AddWithValue(theme.Name);
			cmd.Parameters.AddWithValue(theme.Slug);
			cmd.Parameters.AddWithValue(theme.BaseMode);
			cmd.Parameters.AddWithValue(theme.IsSystem);
			cmd.Parameters.AddWithValue(theme.IsActive);
			cmd.Parameters.Add(new NpgsqlParameter { Value = theme.TokensJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
			cmd.Parameters.AddWithValue(theme.BackgroundMode);
			cmd.Parameters.AddWithValue((object?)theme.BackgroundImageId ?? DBNull.Value);
			cmd.Parameters.AddWithValue((object?)theme.CanvasScriptId ?? DBNull.Value);
			cmd.Parameters.Add(new NpgsqlParameter { Value = theme.CanvasScriptParamsJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
			cmd.Parameters.AddWithValue(theme.BackgroundOpacity);
			cmd.Parameters.AddWithValue(theme.BackgroundBlurPx);
			cmd.Parameters.AddWithValue(theme.SurfaceOpacity);
			cmd.Parameters.AddWithValue(theme.SurfaceBlurPx);
			cmd.Parameters.AddWithValue(theme.CreatedAt);
			cmd.Parameters.AddWithValue(theme.UpdatedAt);
			cmd.Parameters.AddWithValue(theme.BackgroundImageFit);
			cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)theme.BackgroundImageCropJson ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb });
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		await transaction.CommitAsync(cancellationToken);
	}

	private static async Task CopyInstructionSettingsAsync(
		NpgsqlDataSource source,
		NpgsqlDataSource target,
		string tenantId,
		string ownerId,
		CancellationToken cancellationToken)
	{
		var overrides = new List<(string TenantId, string UserId, string ItemKey, string Kind, string Body, int Revision, string ContentHash, string DefaultVersion)>();
		var fragments = new List<(string TenantId, string UserId, string ItemKey, int Revision, string Body, string ContentHash, bool Removed)>();
		var history = new List<(string TenantId, string UserId, string ItemKey, int Revision, string Kind, string Body, string ContentHash, string DefaultVersion, bool IsDefault)>();

		await using (var sourceConn = await source.OpenConnectionAsync(cancellationToken))
		await using (var tx = await sourceConn.BeginTransactionAsync(cancellationToken))
		{
			await SetInstructionScopeAsync(sourceConn, tx, tenantId, ownerId, cancellationToken);

			await using (var cmd = new NpgsqlCommand(
				"SELECT tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version FROM instruction_overrides",
				sourceConn,
				tx))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					overrides.Add((
						reader.GetString(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetString(3),
						reader.GetString(4),
						reader.GetInt32(5),
						reader.GetString(6),
						reader.GetString(7)));
				}
			}

			await using (var cmd = new NpgsqlCommand(
				"SELECT tenant_id, user_id, item_key, revision, body, content_hash, removed FROM instruction_personal_fragments",
				sourceConn,
				tx))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					fragments.Add((
						reader.GetString(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetInt32(3),
						reader.GetString(4),
						reader.GetString(5),
						reader.GetBoolean(6)));
				}
			}

			await using (var cmd = new NpgsqlCommand(
				"SELECT tenant_id, user_id, item_key, revision, kind, body, content_hash, default_version, is_default FROM instruction_history",
				sourceConn,
				tx))
			await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
			{
				while (await reader.ReadAsync(cancellationToken))
				{
					history.Add((
						reader.GetString(0),
						reader.GetString(1),
						reader.GetString(2),
						reader.GetInt32(3),
						reader.GetString(4),
						reader.GetString(5),
						reader.GetString(6),
						reader.GetString(7),
						reader.GetBoolean(8)));
				}
			}

			await tx.CommitAsync(cancellationToken);
		}

		if (overrides.Count == 0 && fragments.Count == 0 && history.Count == 0)
		{
			return;
		}

		await using var targetConn = await target.OpenConnectionAsync(cancellationToken);
		await using var targetTx = await targetConn.BeginTransactionAsync(cancellationToken);
		await SetInstructionScopeAsync(targetConn, targetTx, tenantId, ownerId, cancellationToken);

		foreach (var item in overrides)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8)
				""", targetConn, targetTx);
			cmd.Parameters.AddWithValue(item.TenantId);
			cmd.Parameters.AddWithValue(item.UserId);
			cmd.Parameters.AddWithValue(item.ItemKey);
			cmd.Parameters.AddWithValue(item.Kind);
			cmd.Parameters.AddWithValue(item.Body);
			cmd.Parameters.AddWithValue(item.Revision);
			cmd.Parameters.AddWithValue(item.ContentHash);
			cmd.Parameters.AddWithValue(item.DefaultVersion);
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var item in fragments)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed)
				VALUES ($1, $2, $3, $4, $5, $6, $7)
				""", targetConn, targetTx);
			cmd.Parameters.AddWithValue(item.TenantId);
			cmd.Parameters.AddWithValue(item.UserId);
			cmd.Parameters.AddWithValue(item.ItemKey);
			cmd.Parameters.AddWithValue(item.Revision);
			cmd.Parameters.AddWithValue(item.Body);
			cmd.Parameters.AddWithValue(item.ContentHash);
			cmd.Parameters.AddWithValue(item.Removed);
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var item in history)
		{
			await using var cmd = new NpgsqlCommand("""
				INSERT INTO instruction_history (tenant_id, user_id, item_key, revision, kind, body, content_hash, default_version, is_default)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)
				""", targetConn, targetTx);
			cmd.Parameters.AddWithValue(item.TenantId);
			cmd.Parameters.AddWithValue(item.UserId);
			cmd.Parameters.AddWithValue(item.ItemKey);
			cmd.Parameters.AddWithValue(item.Revision);
			cmd.Parameters.AddWithValue(item.Kind);
			cmd.Parameters.AddWithValue(item.Body);
			cmd.Parameters.AddWithValue(item.ContentHash);
			cmd.Parameters.AddWithValue(item.DefaultVersion);
			cmd.Parameters.AddWithValue(item.IsDefault);
			await cmd.ExecuteNonQueryAsync(cancellationToken);
		}

		await targetTx.CommitAsync(cancellationToken);
	}

	private static async Task SetInstructionScopeAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		string ownerId,
		CancellationToken cancellationToken)
	{
		await using var cmd = new NpgsqlCommand(
			"SELECT set_config('app.tenant_id', $1, true), set_config('app.instruction_user_id', $2, true)",
			connection,
			transaction);
		cmd.Parameters.AddWithValue(tenantId);
		cmd.Parameters.AddWithValue(ownerId);
		await cmd.ExecuteNonQueryAsync(cancellationToken);
	}
}
