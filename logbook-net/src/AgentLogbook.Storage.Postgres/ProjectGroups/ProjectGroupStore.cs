using System.Globalization;
using AgentLogbook.Core.ProjectGroups;
using AgentLogbook.Storage.Postgres.Workspaces;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.ProjectGroups;

/// <summary>
/// Tenant-scoped project groups and single-group project memberships stored in PostgreSQL
/// outside the single-project entity relations table.
/// </summary>
public static class ProjectGroupStore
{
	public static Task<IReadOnlyList<ProjectGroupRecord>> ListAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, timeProvider, session => session.ListAsync(), cancellationToken);

	internal static Task<IReadOnlyList<ProjectGroupRecord>> ListInTransactionAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		CancellationToken cancellationToken) =>
		new Session(connection, transaction, tenantId, TimeProvider.System, cancellationToken).ListAsync();

	internal static Task<IReadOnlyList<(string GroupId, ProjectGroupCustomIcon Icon)>> ListCustomIconsInTransactionAsync(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		CancellationToken cancellationToken) =>
		new Session(connection, transaction, tenantId, TimeProvider.System, cancellationToken).ListCustomIconsAsync();

	public static Task<ProjectGroupRecord?> GetAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, timeProvider, session => session.GetAsync(groupId), cancellationToken);

	public static Task<ProjectGroupRecord> CreateAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		CreateProjectGroupRequest request,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var name = ProjectGroupContract.NormalizeName(request.Name);
		var description = ProjectGroupContract.NormalizeDescription(request.Description);
		var color = ProjectGroupContract.NormalizeColor(request.Color);
		var icon = ProjectGroupContract.NormalizeIcon(request.Icon);
		var parentGroupId = ProjectGroupContract.NormalizeParentGroupId(request.ParentGroupId);
		return RunAsync(
			dataSource,
			tenantId,
			timeProvider,
			session => session.CreateAsync(name, description, color, icon, request.SortOrder, parentGroupId),
			cancellationToken);
	}

	public static Task<ProjectGroupRecord> EditAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		EditProjectGroupRequest request,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		if (request.ClearParentGroup && request.ParentGroupId is not null)
		{
			throw new ProjectGroupException("Cannot set both parentGroupId and clearParentGroup.");
		}

		var normalizedName = request.Name is null ? null : ProjectGroupContract.NormalizeName(request.Name);
		var normalizedColor = request.Color is null ? null : ProjectGroupContract.NormalizeColor(request.Color);
		var normalizedIcon = request.Icon is null ? null : ProjectGroupContract.NormalizeIcon(request.Icon);
		var normalizedParentGroupId = ProjectGroupContract.NormalizeParentGroupId(request.ParentGroupId);
		return RunAsync(
			dataSource,
			tenantId,
			timeProvider,
			session => session.EditAsync(
				groupId,
				normalizedName,
				request.Description,
				request.ClearDescription,
				normalizedColor,
				normalizedIcon,
				request.SortOrder,
				normalizedParentGroupId,
				request.ClearParentGroup),
			cancellationToken);
	}

	public static Task<bool> DeleteAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, timeProvider, session => session.DeleteAsync(groupId), cancellationToken);

	public static Task<ProjectGroupRecord> AssignProjectAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		string projectIdentity,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(projectIdentity))
		{
			throw new ProjectGroupException("Project identity is required.");
		}

		return RunAsync(
			dataSource,
			tenantId,
			timeProvider,
			session => session.AssignProjectAsync(groupId, projectIdentity),
			cancellationToken);
	}

	public static Task<bool> UnassignProjectAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string projectIdentity,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrWhiteSpace(projectIdentity))
		{
			throw new ProjectGroupException("Project identity is required.");
		}

		return RunAsync(
			dataSource,
			tenantId,
			timeProvider,
			session => session.UnassignProjectAsync(projectIdentity),
			cancellationToken);
	}

	public static Task<ProjectGroupCustomIcon?> GetCustomIconAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, timeProvider, session => session.GetCustomIconAsync(groupId), cancellationToken);

	public static Task<ProjectGroupRecord> SetCustomIconAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		string contentType,
		byte[] bytes,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default)
	{
		var validated = ProjectGroupContract.ValidateCustomIcon(contentType, bytes);
		return RunAsync(
			dataSource,
			tenantId,
			timeProvider,
			session => session.SetCustomIconAsync(groupId, validated),
			cancellationToken);
	}

	public static Task<ProjectGroupCustomIconDeleteResult> DeleteCustomIconAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string groupId,
		TimeProvider? timeProvider = null,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, timeProvider, session => session.DeleteCustomIconAsync(groupId), cancellationToken);

	private static Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		TimeProvider? timeProvider,
		Func<Session, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		var clock = timeProvider ?? TimeProvider.System;
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			(connection, transaction) => work(new Session(connection, transaction, tenantId, clock, cancellationToken)),
			cancellationToken);
	}

	private sealed class GroupRow
	{
		public string Id { get; init; } = "";
		public string Name { get; init; } = "";
		public string? Description { get; init; }
		public string Color { get; init; } = ProjectGroupContract.DefaultColor;
		public string Icon { get; init; } = ProjectGroupContract.DefaultIcon;
		public int SortOrder { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
		public string? CustomIconHash { get; init; }
		public string? ParentGroupId { get; init; }

		public ProjectGroupRecord ToRecord(IReadOnlyList<string> projectIds) =>
			new(Id, Name, Description, Color, Icon, SortOrder, projectIds, CreatedAt, UpdatedAt, CustomIconHash, ParentGroupId);
	}

	private sealed class CustomIconRow
	{
		public string GroupId { get; init; } = "";
		public string ContentType { get; init; } = "";
		public byte[] Bytes { get; init; } = [];
		public string Hash { get; init; } = "";

		public ProjectGroupCustomIcon ToIcon() => new(ContentType, Bytes, Hash);
	}

	private sealed class MemberRow
	{
		public string GroupId { get; init; } = "";
		public string ProjectId { get; init; } = "";
	}

	private sealed class Session(
		NpgsqlConnection connection,
		NpgsqlTransaction transaction,
		string tenantId,
		TimeProvider clock,
		CancellationToken cancellationToken)
	{
		private const string GroupColumns = """
			id::text AS Id,
			name AS Name,
			description AS Description,
			color AS Color,
			icon AS Icon,
			sort_order AS SortOrder,
			created_at AS CreatedAt,
			updated_at AS UpdatedAt,
			custom_icon_hash AS CustomIconHash,
			parent_group_id::text AS ParentGroupId
			""";

		public async Task<IReadOnlyList<ProjectGroupRecord>> ListAsync()
		{
			var groups = (await QueryAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId
				ORDER BY sort_order ASC, lower(name) ASC, id ASC
				""",
				new { tenantId })).ToList();

			if (groups.Count == 0)
			{
				return [];
			}

			var members = await QueryAsync<MemberRow>(
				"""
				SELECT m.group_id::text AS GroupId, m.project_id::text AS ProjectId
				FROM project_group_members m
				JOIN entities e ON e.tenant_id = m.tenant_id AND e.id = m.project_id
				WHERE m.tenant_id = @tenantId AND e.kind = 'project' AND e.tombstone = false
				ORDER BY m.created_at ASC, m.project_id ASC
				""",
				new { tenantId });

			var membersByGroup = members
				.GroupBy(row => row.GroupId, StringComparer.Ordinal)
				.ToDictionary(group => group.Key, group => (IReadOnlyList<string>)[.. group.Select(item => item.ProjectId)], StringComparer.Ordinal);

			return [.. groups.Select(group => group.ToRecord(membersByGroup.GetValueOrDefault(group.Id, [])))];
		}

		public async Task<ProjectGroupRecord?> GetAsync(string groupId)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				return null;
			}

			var group = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				""",
				new { tenantId, groupId = normalizedId });

			if (group is null)
			{
				return null;
			}

			var projectIds = await ListGroupProjectIdsAsync(normalizedId);
			return group.ToRecord(projectIds);
		}

		public async Task<ProjectGroupRecord> CreateAsync(
			string name,
			string? description,
			string color,
			string icon,
			int sortOrder,
			string? parentGroupId)
		{
			await LockTenantProjectGroupsAsync();
			if (parentGroupId is not null)
			{
				await ValidateParentGroupAsync(groupId: null, parentGroupId);
			}

			var id = Guid.CreateVersion7().ToString("D");
			var nowText = FormatTimestamp(clock.GetUtcNow());

			try
			{
				var created = await QuerySingleAsync<GroupRow>(
					$"""
					INSERT INTO project_groups (tenant_id, id, name, description, color, icon, sort_order, created_at, updated_at, parent_group_id)
					VALUES (@tenantId, @id::uuid, @name, @description, @color, @icon, @sortOrder, @nowText, @nowText, @parentGroupId::uuid)
					RETURNING {GroupColumns}
					""",
					new { tenantId, id, name, description, color, icon, sortOrder, nowText, parentGroupId });

				return created.ToRecord([]);
			}
			catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
			{
				throw new ProjectGroupException($"A project group named \"{name}\" already exists in this tenant.");
			}
		}

		public async Task<ProjectGroupRecord> EditAsync(
			string groupId,
			string? normalizedName,
			string? rawDescription,
			bool clearDescription,
			string? normalizedColor,
			string? normalizedIcon,
			int? sortOrder,
			string? normalizedParentGroupId,
			bool clearParentGroup)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			await LockTenantProjectGroupsAsync();
			var existing = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				FOR UPDATE
				""",
				new { tenantId, groupId = normalizedId });

			if (existing is null)
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			string? nextParentGroupId;
			if (clearParentGroup)
			{
				nextParentGroupId = null;
			}
			else if (normalizedParentGroupId is not null)
			{
				await ValidateParentGroupAsync(normalizedId, normalizedParentGroupId);
				nextParentGroupId = normalizedParentGroupId;
			}
			else
			{
				nextParentGroupId = existing.ParentGroupId;
			}

			var nextName = normalizedName ?? existing.Name;
			var nextDescription = clearDescription
				? null
				: rawDescription is not null
					? ProjectGroupContract.NormalizeDescription(rawDescription)
					: existing.Description;
			var nextColor = normalizedColor ?? existing.Color;
			var nextIcon = normalizedIcon ?? existing.Icon;
			var nextSortOrder = sortOrder ?? existing.SortOrder;
			var nowText = FormatTimestamp(clock.GetUtcNow());

			try
			{
				var updated = await QuerySingleAsync<GroupRow>(
					$"""
					UPDATE project_groups
					SET name = @nextName,
						description = @nextDescription,
						color = @nextColor,
						icon = @nextIcon,
						sort_order = @nextSortOrder,
						parent_group_id = @nextParentGroupId::uuid,
						updated_at = @nowText
					WHERE tenant_id = @tenantId AND id = @groupId::uuid
					RETURNING {GroupColumns}
					""",
					new
					{
						tenantId,
						groupId = normalizedId,
						nextName,
						nextDescription,
						nextColor,
						nextIcon,
						nextSortOrder,
						nextParentGroupId,
						nowText,
					});

				var projectIds = await ListGroupProjectIdsAsync(normalizedId);
				return updated.ToRecord(projectIds);
			}
			catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
			{
				throw new ProjectGroupException($"A project group named \"{nextName}\" already exists in this tenant.");
			}
		}

		public async Task<bool> DeleteAsync(string groupId)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				return false;
			}

			await LockTenantProjectGroupsAsync();
			var existing = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				FOR UPDATE
				""",
				new { tenantId, groupId = normalizedId });

			if (existing is null)
			{
				return false;
			}

			var nowText = FormatTimestamp(clock.GetUtcNow());
			await ExecuteAsync(
				"""
				UPDATE project_groups
				SET parent_group_id = @grandParentId::uuid,
					updated_at = @nowText
				WHERE tenant_id = @tenantId AND parent_group_id = @groupId::uuid
				""",
				new { tenantId, groupId = normalizedId, grandParentId = existing.ParentGroupId, nowText });

			var deleted = await ExecuteAsync(
				"""
				DELETE FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				""",
				new { tenantId, groupId = normalizedId });

			return deleted > 0;
		}

		private Task<int> LockTenantProjectGroupsAsync() =>
			ExecuteAsync(
				"SELECT pg_advisory_xact_lock(hashtext(@tenantId), hashtext('project-groups'))",
				new { tenantId });

		private async Task ValidateParentGroupAsync(string? groupId, string parentGroupId)
		{
			if (groupId is not null && string.Equals(groupId, parentGroupId, StringComparison.Ordinal))
			{
				throw new ProjectGroupException("A project group cannot be its own parent.");
			}

			var ancestors = (await QueryAsync<string>(
				"""
				WITH RECURSIVE ancestors(id, parent_group_id, depth) AS (
					SELECT id, parent_group_id, 1
					FROM project_groups
					WHERE tenant_id = @tenantId AND id = @parentGroupId::uuid
					UNION ALL
					SELECT g.id, g.parent_group_id, a.depth + 1
					FROM project_groups g
					JOIN ancestors a ON g.tenant_id = @tenantId AND g.id = a.parent_group_id
					WHERE a.depth < 1024
				)
				SELECT id::text FROM ancestors
				""",
				new { tenantId, parentGroupId })).ToList();

			if (ancestors.Count == 0)
			{
				throw new ProjectGroupException($"Parent project group \"{parentGroupId}\" was not found.");
			}

			if (groupId is not null && ancestors.Contains(groupId, StringComparer.Ordinal))
			{
				throw new ProjectGroupException("Cannot set parent project group because it would create a cycle.");
			}
		}

		public async Task<ProjectGroupRecord> AssignProjectAsync(string groupId, string projectIdentity)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var group = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				""",
				new { tenantId, groupId = normalizedId });

			if (group is null)
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
			var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);
			var nowText = FormatTimestamp(clock.GetUtcNow());

			await ExecuteAsync(
				"""
				INSERT INTO project_group_members (tenant_id, group_id, project_id, created_at)
				VALUES (@tenantId, @groupId::uuid, @projectId::uuid, @nowText)
				ON CONFLICT (tenant_id, project_id) DO UPDATE
				SET group_id = EXCLUDED.group_id,
					created_at = EXCLUDED.created_at
				""",
				new { tenantId, groupId = normalizedId, projectId, nowText });

			var projectIds = await ListGroupProjectIdsAsync(normalizedId);
			return group.ToRecord(projectIds);
		}

		public async Task<bool> UnassignProjectAsync(string projectIdentity)
		{
			var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
			var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);

			var deleted = await ExecuteAsync(
				"""
				DELETE FROM project_group_members
				WHERE tenant_id = @tenantId AND project_id = @projectId::uuid
				""",
				new { tenantId, projectId });

			return deleted > 0;
		}

		public async Task<IReadOnlyList<(string GroupId, ProjectGroupCustomIcon Icon)>> ListCustomIconsAsync()
		{
			var rows = await QueryAsync<CustomIconRow>(
				"""
				SELECT id::text AS GroupId,
					custom_icon_content_type AS ContentType,
					custom_icon_bytes AS Bytes,
					custom_icon_hash AS Hash
				FROM project_groups
				WHERE tenant_id = @tenantId AND custom_icon_hash IS NOT NULL
				ORDER BY id ASC
				""",
				new { tenantId });
			return [.. rows.Select(row => (row.GroupId, row.ToIcon()))];
		}

		public async Task<ProjectGroupCustomIcon?> GetCustomIconAsync(string groupId)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				return null;
			}

			var row = await QuerySingleOrDefaultAsync<CustomIconRow>(
				"""
				SELECT id::text AS GroupId,
					custom_icon_content_type AS ContentType,
					custom_icon_bytes AS Bytes,
					custom_icon_hash AS Hash
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid AND custom_icon_hash IS NOT NULL
				""",
				new { tenantId, groupId = normalizedId });

			return row?.ToIcon();
		}

		public async Task<ProjectGroupRecord> SetCustomIconAsync(string groupId, ProjectGroupCustomIcon icon)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var nowText = FormatTimestamp(clock.GetUtcNow());
			var updated = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				UPDATE project_groups
				SET custom_icon_content_type = @contentType,
					custom_icon_bytes = @bytes,
					custom_icon_hash = @hash,
					updated_at = @nowText
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				RETURNING {GroupColumns}
				""",
				new
				{
					tenantId,
					groupId = normalizedId,
					contentType = icon.ContentType,
					bytes = icon.Bytes,
					hash = icon.Hash,
					nowText,
				});

			if (updated is null)
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var projectIds = await ListGroupProjectIdsAsync(normalizedId);
			return updated.ToRecord(projectIds);
		}

		public async Task<ProjectGroupCustomIconDeleteResult> DeleteCustomIconAsync(string groupId)
		{
			if (!TryNormalizeUuid(groupId, out var normalizedId))
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var existing = await QuerySingleOrDefaultAsync<GroupRow>(
				$"""
				SELECT {GroupColumns}
				FROM project_groups
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				FOR UPDATE
				""",
				new { tenantId, groupId = normalizedId });

			if (existing is null)
			{
				throw new ProjectGroupException($"Project group \"{groupId}\" was not found.");
			}

			var projectIds = await ListGroupProjectIdsAsync(normalizedId);
			if (existing.CustomIconHash is null)
			{
				return new ProjectGroupCustomIconDeleteResult(existing.ToRecord(projectIds), Removed: false);
			}

			var nowText = FormatTimestamp(clock.GetUtcNow());
			var updated = await QuerySingleAsync<GroupRow>(
				$"""
				UPDATE project_groups
				SET custom_icon_content_type = NULL,
					custom_icon_bytes = NULL,
					custom_icon_hash = NULL,
					updated_at = @nowText
				WHERE tenant_id = @tenantId AND id = @groupId::uuid
				RETURNING {GroupColumns}
				""",
				new { tenantId, groupId = normalizedId, nowText });

			return new ProjectGroupCustomIconDeleteResult(updated.ToRecord(projectIds), Removed: true);
		}

		private async Task<IReadOnlyList<string>> ListGroupProjectIdsAsync(string groupId)
		{
			var ids = await QueryAsync<string>(
				"""
				SELECT m.project_id::text
				FROM project_group_members m
				JOIN entities e ON e.tenant_id = m.tenant_id AND e.id = m.project_id
				WHERE m.tenant_id = @tenantId AND m.group_id = @groupId::uuid AND e.kind = 'project' AND e.tombstone = false
				ORDER BY m.created_at ASC, m.project_id ASC
				""",
				new { tenantId, groupId });
			return [.. ids];
		}

		private Task<IEnumerable<T>> QueryAsync<T>(string sql, object parameters) =>
			connection.QueryAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object parameters) =>
			connection.QuerySingleOrDefaultAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private Task<T> QuerySingleAsync<T>(string sql, object parameters) =>
			connection.QuerySingleAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private Task<int> ExecuteAsync(string sql, object parameters) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private static bool TryNormalizeUuid(string? value, out string normalized)
		{
			if (Guid.TryParse(value?.Trim(), out var parsed))
			{
				normalized = parsed.ToString("D");
				return true;
			}

			normalized = "";
			return false;
		}

		private static string FormatTimestamp(DateTimeOffset value) =>
			value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
	}
}
