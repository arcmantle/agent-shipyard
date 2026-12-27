using System.Globalization;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace AgentLogbook.Storage.Postgres.Synchronize;

/// <summary>
/// Reads and restores the tenant-level data of the Git mirror (<see cref="TenantContent"/>) in one transaction: the Theme Studio rows of one owner
/// (the theme tables hold no tenant column, and the owner is <c>&lt;tenant-id&gt;:&lt;user-name&gt;</c>, as in the web routes) and the tenant-level context chains.
/// </summary>
public static class TenantContentStore
{
	/// <summary>The theme rows of the owner and the tenant-level context chains. A read does not seed the default themes.</summary>
	public static Task<TenantArchiveContent> ExportAsync(NpgsqlDataSource dataSource, string tenantId, string userName, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) =>
			{
				var chains = await CanonicalChainStore.ExportAsync(connection, transaction, tenantId, cancellationToken);
				var rows = await ReadRowsAsync(connection, transaction, TenantContent.ThemeOwnerId(tenantId, userName), cancellationToken);
				var groups = await ProjectGroupStore.ListInTransactionAsync(connection, transaction, tenantId, cancellationToken);
				var groupIcons = (await ProjectGroupStore.ListCustomIconsInTransactionAsync(connection, transaction, tenantId, cancellationToken))
					.Select(entry => new ArchiveProjectGroupCustomIcon(entry.GroupId, entry.Icon.ContentType, entry.Icon.Hash, entry.Icon.Bytes))
					.ToList();
				return TenantContent.Select(chains, rows, groups, groupIcons);
			},
			cancellationToken);

	/// <summary>
	/// Writes the tenant-level data into a tenant that has none: no theme, canvas script or background image that the owner made, and no tenant-level context.
	/// Seeded system themes and scripts of the owner are replaced by the archive rows (the IDs of the archive stay). A failure writes nothing.
	/// </summary>
	/// <exception cref="SynchronizeException">The tenant already has tenant-level data, or the content breaks a rule of the tenant section or a limit of the tables.</exception>
	public static Task<TenantContentCounts> RestoreAsync(
		NpgsqlDataSource dataSource, string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken = default)
	{
		var owner = Prepare(tenantId, userName, tenant);
		return TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => WriteAsync(connection, transaction, tenantId, owner, tenant, cancellationToken), cancellationToken);
	}

	/// <summary>
	/// A dry run of <see cref="RestoreAsync"/>: it runs every check and every write of the restore in a transaction, and then rolls the transaction back.
	/// It throws the error that the restore would throw, and it leaves nothing in the store. The rules live in one place: <see cref="WriteAsync"/>.
	/// </summary>
	public static async Task<TenantContentCounts> CheckAsync(
		NpgsqlDataSource dataSource, string tenantId, string userName, TenantArchiveContent tenant, CancellationToken cancellationToken = default)
	{
		var owner = Prepare(tenantId, userName, tenant);
		try
		{
			await TenantTransaction.RunAsync<TenantContentCounts>(
				dataSource,
				tenantId,
				async (connection, transaction) => throw new DryRunDone(await WriteAsync(connection, transaction, tenantId, owner, tenant, cancellationToken)),
				cancellationToken);
		}
		catch (DryRunDone done)
		{
			return done.Counts;
		}

		throw new InvalidOperationException("The dry run did not finish.");
	}

	private sealed class DryRunDone(TenantContentCounts counts) : Exception("The dry run is done and is rolled back.")
	{
		public TenantContentCounts Counts { get; } = counts;
	}

	private static string Prepare(string tenantId, string userName, TenantArchiveContent tenant)
	{
		ArgumentNullException.ThrowIfNull(tenant);
		try
		{
			// The section check also holds the size limits of the images and the scripts, as the tables do.
			_ = TenantArchive.Files(tenant);
		}
		catch (ArchiveException exception)
		{
			throw new SynchronizeException(exception.Message);
		}

		var owner = TenantContent.ThemeOwnerId(tenantId, userName);
		if (owner.Length > Arcmantle.ThemeStudio.ThemeLimits.MaxOwnerIdLength)
		{
			throw new SynchronizeException($"The owner ID of the login is longer than {Arcmantle.ThemeStudio.ThemeLimits.MaxOwnerIdLength} characters.");
		}

		return owner;
	}

	private static async Task<TenantContentCounts> WriteAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string owner, TenantArchiveContent tenant, CancellationToken cancellationToken)
	{
		await connection.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtext(@key))", new { key = $"tenant-content:{tenantId}" }, transaction, cancellationToken: cancellationToken));
		var existing = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
			"""
			SELECT
				(SELECT count(*) FROM theme_studio_themes WHERE owner_id = @owner AND NOT is_system) +
				(SELECT count(*) FROM theme_studio_canvas_scripts WHERE owner_id = @owner AND NOT is_system) +
				(SELECT count(*) FROM theme_studio_backgrounds WHERE owner_id = @owner) +
				(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId AND scope_entity_id IS NULL) +
				(SELECT count(*) FROM project_groups WHERE tenant_id = @tenantId)
			""",
			new { owner, tenantId }, transaction, cancellationToken: cancellationToken));
		if (existing > 0)
		{
			throw new SynchronizeException("The tenant already has tenant-level data (themes, canvas scripts, background images, shared contexts or project groups). Restore it only into a tenant that has none.");
		}

		if (!await TryWriteThemeRowsAsync(connection, transaction, owner, new TenantThemeRows(tenant.Themes, tenant.CanvasScripts, tenant.BackgroundImages), cancellationToken))
		{
			throw new SynchronizeException("A theme, canvas script or background image of the archive has the same ID as a row of another login in this database. Restore the tenant-level data into a database that does not hold the live rows.");
		}

		await WriteProjectGroupsAsync(connection, transaction, tenantId, tenant.ProjectGroups, tenant.ProjectGroupCustomIcons, cancellationToken);
		await CanonicalChainStore.ImportAsync(connection, transaction, tenantId, TenantContent.Chains(tenant), null, cancellationToken);
		return TenantContentCounts.Of(tenant);
	}

	private static string Format(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

	private static DateTimeOffset Parse(string time) => DateTimeOffset.Parse(time, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

	/// <summary>
	/// Writes the theme rows for <paramref name="owner"/>. The rows that a first visit of the web UI seeds have new random IDs, so the new rows replace them.
	/// Returns false, and writes nothing, when an ID is taken by a row of another owner: the ID is the key of its table in the whole database.
	/// </summary>
	internal static async Task<bool> TryWriteThemeRowsAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string owner, TenantThemeRows rows, CancellationToken cancellationToken)
	{
		var themeIds = rows.Themes.Select(item => Guid.Parse(item.Id)).ToArray();
		var scriptIds = rows.CanvasScripts.Select(item => Guid.Parse(item.Id)).ToArray();
		var imageIds = rows.BackgroundImages.Select(item => Guid.Parse(item.Id)).ToArray();
		var taken = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
			"""
			SELECT
				(SELECT count(*) FROM theme_studio_themes WHERE id = ANY(@themeIds) AND owner_id <> @owner) +
				(SELECT count(*) FROM theme_studio_canvas_scripts WHERE id = ANY(@scriptIds) AND owner_id <> @owner) +
				(SELECT count(*) FROM theme_studio_backgrounds WHERE id = ANY(@imageIds) AND owner_id <> @owner)
			""",
			new { themeIds, scriptIds, imageIds, owner }, transaction, cancellationToken: cancellationToken));
		if (taken > 0)
		{
			return false;
		}

		if (rows.Themes.Count > 0)
		{
			await connection.ExecuteAsync(new CommandDefinition("DELETE FROM theme_studio_themes WHERE owner_id = @owner AND is_system", new { owner }, transaction, cancellationToken: cancellationToken));
		}

		if (rows.CanvasScripts.Count > 0)
		{
			await connection.ExecuteAsync(new CommandDefinition("DELETE FROM theme_studio_canvas_scripts WHERE owner_id = @owner AND is_system", new { owner }, transaction, cancellationToken: cancellationToken));
		}

		await WriteRowsAsync(connection, transaction, owner, rows, cancellationToken);
		return true;
	}

	internal static async Task<TenantThemeRows> ReadRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string owner, CancellationToken cancellationToken)
	{
		var images = new List<ArchiveBackgroundImage>();
		await using (var command = new NpgsqlCommand("SELECT id, file_name, content_type, created_at, data FROM theme_studio_backgrounds WHERE owner_id = $1 ORDER BY id", connection, transaction))
		{
			command.Parameters.AddWithValue(owner);
			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken))
			{
				images.Add(new ArchiveBackgroundImage(reader.GetGuid(0).ToString("D"), reader.GetString(1), reader.GetString(2), Format(reader.GetFieldValue<DateTimeOffset>(3)), reader.GetFieldValue<byte[]>(4)));
			}
		}

		var scripts = new List<ArchiveCanvasScript>();
		await using (var command = new NpgsqlCommand("SELECT id, name, slug, description, source_ts, is_system, created_at, updated_at FROM theme_studio_canvas_scripts WHERE owner_id = $1 ORDER BY id", connection, transaction))
		{
			command.Parameters.AddWithValue(owner);
			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken))
			{
				scripts.Add(new ArchiveCanvasScript(
					reader.GetGuid(0).ToString("D"), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetBoolean(5),
					Format(reader.GetFieldValue<DateTimeOffset>(6)), Format(reader.GetFieldValue<DateTimeOffset>(7))));
			}
		}

		var themes = new List<ArchiveTheme>();
		await using (var command = new NpgsqlCommand(
			"""
			SELECT id, name, slug, base_mode, is_system, is_active, tokens_json::text, background_mode, background_image_id, canvas_script_id, canvas_script_params_json::text,
				background_opacity, background_blur_px, surface_opacity, surface_blur_px, created_at, updated_at, background_image_fit, background_image_crop_json::text
			FROM theme_studio_themes WHERE owner_id = $1 ORDER BY id
			""", connection, transaction))
		{
			command.Parameters.AddWithValue(owner);
			await using var reader = await command.ExecuteReaderAsync(cancellationToken);
			while (await reader.ReadAsync(cancellationToken))
			{
				themes.Add(new ArchiveTheme(
					reader.GetGuid(0).ToString("D"), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.GetString(6),
					reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetGuid(8).ToString("D"), reader.IsDBNull(9) ? null : reader.GetGuid(9).ToString("D"), reader.GetString(10),
					reader.GetDouble(11), reader.GetInt32(12), reader.GetDouble(13), reader.GetInt32(14), Format(reader.GetFieldValue<DateTimeOffset>(15)), Format(reader.GetFieldValue<DateTimeOffset>(16)),
					reader.GetString(17), reader.IsDBNull(18) ? null : reader.GetString(18)));
			}
		}

		return new TenantThemeRows(themes, scripts, images);
	}

	private static async Task WriteRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string owner, TenantThemeRows tenant, CancellationToken cancellationToken)
	{
		foreach (var image in tenant.BackgroundImages)
		{
			var extension = Arcmantle.ThemeStudio.ThemeLimits.AllowedImageTypes[image.ContentType];
			await using var command = new NpgsqlCommand(
				"INSERT INTO theme_studio_backgrounds (id, owner_id, file_name, stored_file_name, content_type, size_bytes, data, created_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8)", connection, transaction);
			command.Parameters.AddWithValue(Guid.Parse(image.Id));
			command.Parameters.AddWithValue(owner);
			command.Parameters.AddWithValue(image.FileName);
			command.Parameters.AddWithValue($"{Guid.Parse(image.Id):N}{extension}");
			command.Parameters.AddWithValue(image.ContentType.ToLowerInvariant());
			command.Parameters.AddWithValue((long)image.Data.Length);
			command.Parameters.AddWithValue(image.Data);
			command.Parameters.AddWithValue(Parse(image.CreatedAt));
			await command.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var script in tenant.CanvasScripts)
		{
			await using var command = new NpgsqlCommand(
				"INSERT INTO theme_studio_canvas_scripts (id, owner_id, name, slug, description, source_ts, is_system, created_at, updated_at) VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9)", connection, transaction);
			command.Parameters.AddWithValue(Guid.Parse(script.Id));
			command.Parameters.AddWithValue(owner);
			command.Parameters.AddWithValue(script.Name);
			command.Parameters.AddWithValue(script.Slug);
			command.Parameters.AddWithValue(script.Description);
			command.Parameters.AddWithValue(script.SourceTs);
			command.Parameters.AddWithValue(script.IsSystem);
			command.Parameters.AddWithValue(Parse(script.CreatedAt));
			command.Parameters.AddWithValue(Parse(script.UpdatedAt));
			await command.ExecuteNonQueryAsync(cancellationToken);
		}

		foreach (var theme in tenant.Themes)
		{
			await using var command = new NpgsqlCommand(
				"""
				INSERT INTO theme_studio_themes (id, owner_id, name, slug, base_mode, is_system, is_active, tokens_json, background_mode, background_image_id, canvas_script_id,
					canvas_script_params_json, background_opacity, background_blur_px, surface_opacity, surface_blur_px, created_at, updated_at, background_image_fit, background_image_crop_json)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, $15, $16, $17, $18, $19, $20)
				""", connection, transaction);
			command.Parameters.AddWithValue(Guid.Parse(theme.Id));
			command.Parameters.AddWithValue(owner);
			command.Parameters.AddWithValue(theme.Name);
			command.Parameters.AddWithValue(theme.Slug);
			command.Parameters.AddWithValue(theme.BaseMode);
			command.Parameters.AddWithValue(theme.IsSystem);
			command.Parameters.AddWithValue(theme.IsActive);
			command.Parameters.Add(new NpgsqlParameter { Value = theme.TokensJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
			command.Parameters.AddWithValue(theme.BackgroundMode);
			command.Parameters.AddWithValue(theme.BackgroundImageId is null ? DBNull.Value : Guid.Parse(theme.BackgroundImageId));
			command.Parameters.AddWithValue(theme.CanvasScriptId is null ? DBNull.Value : Guid.Parse(theme.CanvasScriptId));
			command.Parameters.Add(new NpgsqlParameter { Value = theme.CanvasScriptParamsJson, NpgsqlDbType = NpgsqlDbType.Jsonb });
			command.Parameters.AddWithValue(theme.BackgroundOpacity);
			command.Parameters.AddWithValue(theme.BackgroundBlurPx);
			command.Parameters.AddWithValue(theme.SurfaceOpacity);
			command.Parameters.AddWithValue(theme.SurfaceBlurPx);
			command.Parameters.AddWithValue(Parse(theme.CreatedAt));
			command.Parameters.AddWithValue(Parse(theme.UpdatedAt));
			command.Parameters.AddWithValue(theme.BackgroundImageFit);
			command.Parameters.Add(new NpgsqlParameter { Value = (object?)theme.BackgroundImageCropJson ?? DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb });
			await command.ExecuteNonQueryAsync(cancellationToken);
		}
	}

	/// <summary>Writes the groups, parents first, with their custom icons, and then the members whose project exists.</summary>
	internal static async Task WriteProjectGroupsAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		IReadOnlyList<ProjectGroupRecord> groups,
		IReadOnlyList<ArchiveProjectGroupCustomIcon> customIcons,
		CancellationToken cancellationToken)
	{
		if (groups.Count == 0)
		{
			return;
		}

		var iconsByGroupId = customIcons.ToDictionary(icon => icon.GroupId, StringComparer.Ordinal);
		var orderedGroups = OrderProjectGroupsTopologically(groups);
		foreach (var group in orderedGroups)
		{
			iconsByGroupId.TryGetValue(group.Id, out var icon);
			await using var insertGroup = new NpgsqlCommand(
				"""
				INSERT INTO project_groups (
					tenant_id, id, name, description, color, icon, sort_order, created_at, updated_at,
					custom_icon_content_type, custom_icon_bytes, custom_icon_hash, parent_group_id)
				VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13)
				""",
				connection,
				transaction);
			insertGroup.Parameters.AddWithValue(tenantId);
			insertGroup.Parameters.AddWithValue(Guid.Parse(group.Id));
			insertGroup.Parameters.AddWithValue(group.Name.Trim());
			insertGroup.Parameters.AddWithValue(group.Description is null ? DBNull.Value : group.Description);
			insertGroup.Parameters.AddWithValue(group.Color);
			insertGroup.Parameters.AddWithValue(group.Icon);
			insertGroup.Parameters.AddWithValue(group.SortOrder);
			insertGroup.Parameters.AddWithValue(group.CreatedAt);
			insertGroup.Parameters.AddWithValue(group.UpdatedAt);
			insertGroup.Parameters.AddWithValue(icon is null ? DBNull.Value : icon.ContentType.ToLowerInvariant());
			insertGroup.Parameters.AddWithValue(icon is null ? DBNull.Value : icon.Data);
			insertGroup.Parameters.AddWithValue(icon is null ? DBNull.Value : icon.Hash);
			insertGroup.Parameters.AddWithValue(group.ParentGroupId is null ? DBNull.Value : Guid.Parse(group.ParentGroupId));
			await insertGroup.ExecuteNonQueryAsync(cancellationToken);
		}

		var candidateProjectIds = groups
			.SelectMany(group => group.ProjectIds)
			.Select(Guid.Parse)
			.Distinct()
			.ToArray();
		if (candidateProjectIds.Length == 0)
		{
			return;
		}

		var existingProjectIds = (await connection.QueryAsync<Guid>(new CommandDefinition(
			"""
			SELECT id
			FROM entities
			WHERE tenant_id = @tenantId AND kind = 'project' AND tombstone = false AND id = ANY(@candidateProjectIds)
			""",
			new { tenantId, candidateProjectIds },
			transaction,
			cancellationToken: cancellationToken))).ToHashSet();

		foreach (var group in groups)
		{
			var groupId = Guid.Parse(group.Id);
			foreach (var projectIdText in group.ProjectIds)
			{
				var projectId = Guid.Parse(projectIdText);
				if (!existingProjectIds.Contains(projectId))
				{
					continue;
				}

				await using var insertMember = new NpgsqlCommand(
					"""
					INSERT INTO project_group_members (tenant_id, group_id, project_id, created_at)
					VALUES ($1, $2, $3, $4)
					""",
					connection,
					transaction);
				insertMember.Parameters.AddWithValue(tenantId);
				insertMember.Parameters.AddWithValue(groupId);
				insertMember.Parameters.AddWithValue(projectId);
				insertMember.Parameters.AddWithValue(group.CreatedAt);
				await insertMember.ExecuteNonQueryAsync(cancellationToken);
			}
		}
	}

	private static List<ProjectGroupRecord> OrderProjectGroupsTopologically(IReadOnlyList<ProjectGroupRecord> groups)
	{
		var byId = groups.ToDictionary(group => group.Id, StringComparer.Ordinal);
		var visited = new HashSet<string>(StringComparer.Ordinal);
		var visiting = new HashSet<string>(StringComparer.Ordinal);
		var ordered = new List<ProjectGroupRecord>(groups.Count);

		void Visit(ProjectGroupRecord group)
		{
			if (visited.Contains(group.Id))
			{
				return;
			}

			if (!visiting.Add(group.Id))
			{
				throw new SynchronizeException($"The tenant archive project groups contain a parent cycle involving {group.Id}.");
			}

			if (group.ParentGroupId is not null && byId.TryGetValue(group.ParentGroupId, out var parent))
			{
				Visit(parent);
			}

			visiting.Remove(group.Id);
			visited.Add(group.Id);
			ordered.Add(group);
		}

		foreach (var group in groups.OrderBy(item => item.Id, StringComparer.Ordinal))
		{
			Visit(group);
		}

		return ordered;
	}
}
