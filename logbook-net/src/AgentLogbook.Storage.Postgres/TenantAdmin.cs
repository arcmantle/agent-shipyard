using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>
/// Tenant administration: list, delete and rename. A call acts only on the tenant of the
/// login: row-level security shows one tenant, so another tenant is refused with a message instead of an empty result. Rename briefly points
/// row-level security at the new tenant, because one statement cannot read the old tenant and write the new one.
/// </summary>
public static partial class TenantAdmin
{
	// Parent tables come before the tables that have a foreign key to them. Every table is copied with all its columns.
	private static readonly string[] CopyOrder =
	[
		"entities", "contexts", "relations", "context_terms", "issue_comments", "issue_comment_references", "plan_entries",
		"plan_entry_references", "plan_entry_supersessions", "project_groups", "project_group_members", "project_settings",
		"completion_observations", "issue_breakdown_drafts", "external_tracker_links", "revision_entries", "counters",
	];

	// Children come before the tables that they reference.
	private static readonly string[] DeleteOrder =
	[
		"revision_entries", "plan_entry_references", "plan_entry_supersessions", "plan_entries", "issue_comment_references", "issue_comments",
		"context_terms", "relations", "contexts", "completion_observations", "issue_breakdown_drafts", "external_tracker_links",
		"project_group_members", "project_groups", "project_settings", "entities", "counters",
	];

	private static readonly string[] ExistenceTables =
	[
		"counters", "entities", "relations", "contexts", "context_terms", "revision_entries", "plan_entries", "plan_entry_references",
		"plan_entry_supersessions", "project_groups",
	];

	/// <summary>The tenant of the login with its record counts, or no item when it has no rows.</summary>
	public static Task<IReadOnlyList<TenantSummary>> ListAsync(NpgsqlDataSource dataSource, string tenantId, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync<IReadOnlyList<TenantSummary>>(dataSource, tenantId, async (connection, transaction) =>
		{
			var counts = await CountRecordsAsync(connection, transaction, tenantId, cancellationToken);
			return counts.IsEmpty() ? [] : [new TenantSummary(counts, TenantAdminRpc.FormatDisplayName(tenantId), tenantId)];
		}, cancellationToken);

	/// <exception cref="TenantAdminException">The ID is not the tenant of the login.</exception>
	public static Task<DeleteTenantResult> DeleteAsync(
		NpgsqlDataSource dataSource, string ownTenantId, string? tenantId, CancellationToken cancellationToken = default)
	{
		RequireOwnTenant(ownTenantId, tenantId, "deleteTenant");
		return TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			var counts = await CountRecordsAsync(connection, transaction, ownTenantId, cancellationToken);
			var counters = 0;
			foreach (var table in DeleteOrder)
			{
				var removedRows = await DeleteRowsAsync(connection, transaction, table, ownTenantId, cancellationToken);
				counters = table == "counters" ? removedRows : counters;
			}

			return new DeleteTenantResult(counters, counts, TenantAdminRpc.FormatDisplayName(ownTenantId), counters > 0 || !counts.IsEmpty(), ownTenantId);
		}, cancellationToken);
	}

	/// <exception cref="TenantAdminException">The previous ID is not the tenant of the login, the IDs are equal, or the new tenant has rows.</exception>
	public static Task<RenameTenantResult> RenameAsync(
		NpgsqlDataSource dataSource, string ownTenantId, string? previousTenantId, string? newTenantId, CancellationToken cancellationToken = default)
	{
		RequireOwnTenant(ownTenantId, previousTenantId, "renameTenant");
		if (string.IsNullOrEmpty(newTenantId))
		{
			throw new TenantAdminException("Invalid parameters for renameTenant.");
		}

		if (previousTenantId == newTenantId)
		{
			throw new TenantAdminException("Source and destination tenant ids are the same.");
		}

		return TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			// The destination is outside the scope of the old tenant, so the check points the scope at it for a moment.
			await SetSessionTenantAsync(connection, transaction, newTenantId, cancellationToken);
			var targetHasRows = await HasAnyRowsAsync(connection, transaction, newTenantId, cancellationToken);
			await SetSessionTenantAsync(connection, transaction, ownTenantId, cancellationToken);
			if (targetHasRows)
			{
				throw new TenantAdminException($"Target tenant already exists: {newTenantId}");
			}

			var counts = await CountRecordsAsync(connection, transaction, ownTenantId, cancellationToken);
			var counters = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
				"SELECT COUNT(*)::int FROM counters WHERE tenant_id = @tenantId", new { tenantId = ownTenantId }, transaction, cancellationToken: cancellationToken));
			var result = new RenameTenantResult(
				counters, counts, TenantAdminRpc.FormatDisplayName(newTenantId), newTenantId, TenantAdminRpc.FormatDisplayName(ownTenantId), ownTenantId, Renamed: true);
			if (counters == 0 && counts.IsEmpty() && !await HasAnyRowsAsync(connection, transaction, ownTenantId, cancellationToken))
			{
				return result with { Renamed = false };
			}

			var rows = new List<(string Table, List<string> Json)>();
			foreach (var table in CopyOrder)
			{
				// to_jsonb keeps every column, so a column that the schema adds later moves with the row. The table name comes from the list above.
				var json = (await connection.QueryAsync<string>(new CommandDefinition(
					$"SELECT to_jsonb(t)::text FROM {table} t WHERE tenant_id = @tenantId", new { tenantId = ownTenantId }, transaction, cancellationToken: cancellationToken))).AsList();
				rows.Add((table, json));
			}

			await SetSessionTenantAsync(connection, transaction, newTenantId, cancellationToken);
			foreach (var (table, json) in rows)
			{
				foreach (var row in json)
				{
					await connection.ExecuteAsync(new CommandDefinition(
						$"INSERT INTO {table} SELECT (jsonb_populate_record(NULL::{table}, @row::jsonb || jsonb_build_object('tenant_id', @newTenantId::text))).*",
						new { row, newTenantId }, transaction, cancellationToken: cancellationToken));
				}
			}

			await SetSessionTenantAsync(connection, transaction, ownTenantId, cancellationToken);
			foreach (var table in DeleteOrder)
			{
				await DeleteRowsAsync(connection, transaction, table, ownTenantId, cancellationToken);
			}

			return result;
		}, cancellationToken);
	}

	private static void RequireOwnTenant(string ownTenantId, string? requestedTenantId, string operation)
	{
		if (requestedTenantId != ownTenantId)
		{
			throw new TenantAdminException($"{operation} may only act on this store's own tenant ({ownTenantId}), not {requestedTenantId ?? "undefined"}.");
		}
	}

	private static readonly Guid SeededProjectId = Guid.Parse(StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId);

	private sealed record ProjectTarget(Guid Id, string Reference, string Title);

	/// <summary>Counts all records of one project in the tenant database without modifying anything.</summary>
	/// <exception cref="TenantAdminException">The project selector is empty, not found, or ambiguous.</exception>
	public static Task<ProjectDeletePreview> InspectProjectDeleteAsync(
		NpgsqlDataSource dataSource, string ownTenantId, string? project, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			var target = await ResolveProjectAsync(connection, transaction, ownTenantId, project, cancellationToken);
			var (counts, _, _) = await CountProjectRecordsAsync(connection, transaction, ownTenantId, target.Id, cancellationToken);
			return new ProjectDeletePreview(target.Id.ToString(), target.Reference, target.Title, counts);
		}, cancellationToken);

	/// <summary>Deletes all records of one project in the tenant database inside a single transaction.</summary>
	/// <exception cref="TenantAdminException">The project selector is empty, not found, or ambiguous.</exception>
	public static Task<DeleteProjectResult> DeleteProjectAsync(
		NpgsqlDataSource dataSource, string ownTenantId, string? project, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, ownTenantId, async (connection, transaction) =>
		{
			var target = await ResolveProjectAsync(connection, transaction, ownTenantId, project, cancellationToken);
			var (counts, entityIds, contextKeys) = await CountProjectRecordsAsync(connection, transaction, ownTenantId, target.Id, cancellationToken);
			var parameters = new { tenantId = ownTenantId, projectId = target.Id, entityIds, contextKeys };

			await connection.ExecuteAsync(new CommandDefinition(
				"""
				DELETE FROM revision_entries WHERE tenant_id = @tenantId AND project_id = @projectId;
				DELETE FROM orchestration_sub_runs WHERE tenant_id = @tenantId AND run_id IN (SELECT id FROM orchestration_runs WHERE tenant_id = @tenantId AND project_id = @projectId);
				DELETE FROM orchestration_runs WHERE tenant_id = @tenantId AND project_id = @projectId;
				DELETE FROM plan_entry_references WHERE tenant_id = @tenantId AND (entity_id = ANY(@entityIds) OR plan_entry_id IN (SELECT id FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds)));
				DELETE FROM plan_entry_supersessions WHERE tenant_id = @tenantId AND (plan_entry_id IN (SELECT id FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds)) OR superseded_entry_id IN (SELECT id FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds)));
				DELETE FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds);
				DELETE FROM issue_comment_references WHERE tenant_id = @tenantId AND (issue_id = ANY(@entityIds) OR comment_id IN (SELECT id FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds)));
				DELETE FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds);
				DELETE FROM context_terms WHERE tenant_id = @tenantId AND context_key = ANY(@contextKeys);
				DELETE FROM contexts WHERE tenant_id = @tenantId AND key = ANY(@contextKeys);
				DELETE FROM relations WHERE tenant_id = @tenantId AND (from_id = ANY(@entityIds) OR to_id = ANY(@entityIds));
				DELETE FROM completion_observations WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds);
				DELETE FROM issue_breakdown_drafts WHERE tenant_id = @tenantId AND target_id = ANY(@entityIds);
				DELETE FROM project_settings WHERE tenant_id = @tenantId AND project_id = @projectId;
				DELETE FROM entities WHERE tenant_id = @tenantId AND id = ANY(@entityIds);
				""",
				parameters, transaction, cancellationToken: cancellationToken));

			return new DeleteProjectResult(target.Id.ToString(), target.Reference, target.Title, counts, Removed: true);
		}, cancellationToken);

	private static async Task<ProjectTarget> ResolveProjectAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string? selector, CancellationToken cancellationToken)
	{
		var trimmed = selector?.Trim() ?? string.Empty;
		if (trimmed.Length == 0)
		{
			throw new TenantAdminException("Project name must not be empty.");
		}

		var matches = (await connection.QueryAsync<ProjectTarget>(new CommandDefinition(
			"""
			SELECT id AS Id, reference AS Reference, title AS Title
			FROM entities
			WHERE tenant_id = @tenantId
				AND kind = 'project'
				AND NOT tombstone
				AND (
					lower(title) = lower(@selector)
					OR lower(reference) = lower(@selector)
					OR lower(coalesce(short_reference, '')) = lower(@selector)
					OR lower(id::text) = lower(@selector)
				)
			ORDER BY id
			""",
			new { tenantId, selector = trimmed }, transaction, cancellationToken: cancellationToken))).AsList();

		return matches.Count switch
		{
			0 => throw new TenantAdminException($"Project \"{trimmed}\" was not found in this tenant."),
			1 => matches[0],
			_ => throw new TenantAdminException(
				$"Project \"{trimmed}\" matches more than one project ({string.Join(", ", matches.Select(match => match.Reference))}). Use a project reference instead."),
		};
	}

	private static async Task<(ProjectDeleteCounts Counts, Guid[] EntityIds, string[] ContextKeys)> CountProjectRecordsAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, Guid projectId, CancellationToken cancellationToken)
	{
		var entityIds = (await connection.QueryAsync<Guid>(new CommandDefinition(
			"SELECT id FROM entities WHERE tenant_id = @tenantId AND (id = @projectId OR project_id = @projectId)",
			new { tenantId, projectId }, transaction, cancellationToken: cancellationToken))).ToArray();

		var projectContextKey = $"{ContextRpc.DefaultKey}:{projectId}";
		var extraKeys = projectId == SeededProjectId
			? new[] { projectContextKey, ContextRpc.DefaultKey, $"{ContextRpc.DefaultKey}:PROJ0" }
			: new[] { projectContextKey };

		var contextKeys = (await connection.QueryAsync<string>(new CommandDefinition(
			"""
			SELECT key
			FROM contexts
			WHERE tenant_id = @tenantId
				AND (scope_entity_id = ANY(@entityIds) OR key = ANY(@extraKeys))
			""",
			new { tenantId, entityIds, extraKeys }, transaction, cancellationToken: cancellationToken))).ToArray();

		var row = await connection.QuerySingleAsync<(long Relations, long ContextTerms, long IssueComments, long PlanEntries, long CompletionObservations, long RevisionEntries, long IssueBreakdownDrafts, long ProjectSettings, long OrchestrationRuns)>(
			new CommandDefinition(
				"""
				SELECT
					(SELECT COUNT(*) FROM relations WHERE tenant_id = @tenantId AND (from_id = ANY(@entityIds) OR to_id = ANY(@entityIds))) AS Relations,
					(SELECT COUNT(*) FROM context_terms WHERE tenant_id = @tenantId AND context_key = ANY(@contextKeys)) AS ContextTerms,
					(SELECT COUNT(*) FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds)) AS IssueComments,
					(SELECT COUNT(*) FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds)) AS PlanEntries,
					(SELECT COUNT(*) FROM completion_observations WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds)) AS CompletionObservations,
					(SELECT COUNT(*) FROM revision_entries WHERE tenant_id = @tenantId AND project_id = @projectId) AS RevisionEntries,
					(SELECT COUNT(*) FROM issue_breakdown_drafts WHERE tenant_id = @tenantId AND target_id = ANY(@entityIds)) AS IssueBreakdownDrafts,
					(SELECT COUNT(*) FROM project_settings WHERE tenant_id = @tenantId AND project_id = @projectId) AS ProjectSettings,
					(SELECT COUNT(*) FROM orchestration_runs WHERE tenant_id = @tenantId AND project_id = @projectId) AS OrchestrationRuns
				""",
				new { tenantId, projectId, entityIds, contextKeys }, transaction, cancellationToken: cancellationToken));

		var counts = new ProjectDeleteCounts(
			entityIds.Length,
			(int)row.Relations,
			contextKeys.Length,
			(int)row.ContextTerms,
			(int)row.IssueComments,
			(int)row.PlanEntries,
			(int)row.CompletionObservations,
			(int)row.RevisionEntries,
			(int)row.IssueBreakdownDrafts,
			(int)row.ProjectSettings,
			(int)row.OrchestrationRuns);

		return (counts, entityIds, contextKeys);
	}

	private static async Task<TenantRecordCounts> CountRecordsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken)
	{
		var row = await connection.QuerySingleAsync<(long Contexts, long ContextTerms, long Entities, long History, long Relations)>(new CommandDefinition(
			"""
			SELECT
				(SELECT COUNT(*) FROM contexts WHERE tenant_id = @tenantId) AS Contexts,
				(SELECT COUNT(*) FROM context_terms WHERE tenant_id = @tenantId) AS ContextTerms,
				(SELECT COUNT(*) FROM entities WHERE tenant_id = @tenantId) AS Entities,
				(SELECT COALESCE(SUM(revision), 0)::bigint FROM entities WHERE tenant_id = @tenantId) AS History,
				(SELECT COUNT(*) FROM relations WHERE tenant_id = @tenantId) AS Relations
			""",
			new { tenantId }, transaction, cancellationToken: cancellationToken));
		return new TenantRecordCounts((int)row.Contexts, (int)row.ContextTerms, (int)row.Entities, (int)row.History, (int)row.Relations);
	}

	private static Task<bool> HasAnyRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken)
	{
		var union = string.Join(" UNION ALL ", ExistenceTables.Select(table => $"SELECT 1 FROM {table} WHERE tenant_id = @tenantId"));
		return connection.ExecuteScalarAsync<bool>(new CommandDefinition($"SELECT EXISTS({union})", new { tenantId }, transaction, cancellationToken: cancellationToken));
	}

	private static Task<int> DeleteRowsAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string table, string tenantId, CancellationToken cancellationToken) =>
		connection.ExecuteAsync(new CommandDefinition($"DELETE FROM {table} WHERE tenant_id = @tenantId", new { tenantId }, transaction, cancellationToken: cancellationToken));

	private static Task<int> SetSessionTenantAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken) =>
		connection.ExecuteAsync(new CommandDefinition("SELECT set_config('app.tenant_id', @tenantId, true)", new { tenantId }, transaction, cancellationToken: cancellationToken));
}
