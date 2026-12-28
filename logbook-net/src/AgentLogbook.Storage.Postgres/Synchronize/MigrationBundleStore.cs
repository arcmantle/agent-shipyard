using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using AgentLogbook.Storage.Postgres.ProjectGroups;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Synchronize;

/// <summary>
/// Exports, counts, imports and restores the migration bundle of a tenant in one transaction.
/// The import takes an empty tenant only; the
/// restore of a project replaces the default project and epic of a new tenant. The calls work on the whole tenant, not on one project.
/// </summary>
/// <remarks>
/// Personal instructions are rows of one owner, selected by <c>app.instruction_user_id</c>. A call without an owner reads and counts no
/// instruction row, and refuses to import one.
/// </remarks>
public static class MigrationBundleStore
{
	/// <summary>Every record of the tenant: the chains, the relations, the drafts, the project settings, and the instructions of the owner.</summary>
	public static Task<MigrationBundle> ExportAsync(NpgsqlDataSource dataSource, string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).ExportAsync(), cancellationToken);

	/// <summary>
	/// <see cref="ExportAsync"/> with the <see cref="MigrationTenantData"/> of the tenant, for a whole-tenant migration. The Theme Studio rows are those of
	/// <paramref name="instructionOwnerId"/>; without an owner there are none.
	/// </summary>
	public static Task<MigrationBundle> ExportTenantMigrationAsync(NpgsqlDataSource dataSource, string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).ExportTenantMigrationAsync(), cancellationToken);

	/// <summary>The record count of every feature.</summary>
	public static Task<MigrationRecordCounts> CountAsync(NpgsqlDataSource dataSource, string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).CountAsync(), cancellationToken);

	/// <summary>Writes every record of a bundle into an empty tenant and returns the counts. A second import fails, and a failure writes nothing.</summary>
	/// <exception cref="SynchronizeException">The tenant holds records, or the bundle breaks a rule.</exception>
	public static Task<MigrationRecordCounts> ImportAsync(
		NpgsqlDataSource dataSource, string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		return TenantTransaction.RunAsync(
			dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).ImportAsync(bundle, restoreProject: false), cancellationToken);
	}

	/// <summary>The rule of <see cref="ImportAsync"/> for an empty tenant, for a bundle with tenant data. It writes nothing.</summary>
	public static Task<MigrationTargetCheck> CheckTargetAsync(NpgsqlDataSource dataSource, string tenantId, string? instructionOwnerId = null, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) => new MigrationTargetCheck(await new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).IsEmptyTargetAsync(withTenantData: true)),
			cancellationToken);

	/// <summary>Replaces the default project and epic of an otherwise empty tenant with one project bundle, and verifies the counts.</summary>
	/// <exception cref="SynchronizeException">The tenant holds records, or the bundle is not one complete project.</exception>
	public static Task<MigrationRecordCounts> RestoreProjectAsync(
		NpgsqlDataSource dataSource, string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			async (connection, transaction) =>
			{
				MigrationBundles.Require(bundle);
				var projectId = bundle.Chains.Entities.FirstOrDefault(chain => chain.Head.Kind == "project")?.Head.Id ?? "";
				ProjectBundle.Validate(bundle, projectId);
				var counts = await new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).ImportAsync(bundle, restoreProject: true);
				ProjectBundle.VerifyRestoreCounts(bundle, counts);
				return counts;
			},
			cancellationToken);
	}

	/// <summary>
	/// Copies one project bundle, or a whole-tenant bundle, into a target local tenant that may already contain other projects or personal settings.
	/// Refuses when any target project or record conflicts, and returns the verified record counts of the copied scope in the target tenant.
	/// </summary>
	/// <exception cref="SynchronizeException">A target project or record already exists, or the bundle breaks a rule.</exception>
	public static Task<MigrationRecordCounts> CopyAsync(
		NpgsqlDataSource dataSource, string tenantId, MigrationBundle bundle, string? instructionOwnerId = null, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		return TenantTransaction.RunAsync(
			dataSource,
			tenantId,
			(connection, transaction) => new Session(connection, transaction, tenantId, instructionOwnerId, cancellationToken).CopyAsync(bundle),
			cancellationToken);
	}

	private sealed class RelationRow
	{
		public string FromId { get; init; } = "";
		public string ToId { get; init; } = "";
		public string Type { get; init; } = "";
		public string? CreatedBy { get; init; }
		public string CreatedAt { get; init; } = "";
	}

	private sealed class DraftRow
	{
		public string Id { get; init; } = "";
		public string TargetId { get; init; } = "";
		public string Status { get; init; } = "";
		public string SnapshotJson { get; init; } = "";
		public string SnapshotDigest { get; init; } = "";
		public string? ApprovedAt { get; init; }
		public string CreatedIssueReferences { get; init; } = "";
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed class SettingsRow
	{
		public string ProjectId { get; init; } = "";
		public string ProspectorSettings { get; init; } = "";
		public string Settings { get; init; } = "{}";
		public int Revision { get; init; }
		public string? UpdatedAt { get; init; }
	}

	private sealed class CountRow
	{
		public long Entities { get; init; }
		public long Relations { get; init; }
		public long Contexts { get; init; }
		public long ContextTerms { get; init; }
		public long IssueComments { get; init; }
		public long PlanEntries { get; init; }
		public long CompletionObservations { get; init; }
		public long RevisionEntries { get; init; }
		public long IssueBreakdownDrafts { get; init; }
		public long ProjectSettings { get; init; }
		public long InstructionOverrides { get; init; }
		public long InstructionPersonalFragments { get; init; }
		public long InstructionHistory { get; init; }
	}

	private sealed class TenantDataCountRow
	{
		public long ProjectGroups { get; init; }
		public long ProjectGroupMembers { get; init; }
		public long ExternalTrackerLinks { get; init; }
		public long Themes { get; init; }
		public long CanvasScripts { get; init; }
		public long BackgroundImages { get; init; }
	}

	private sealed class MigrationExternalTrackerLinkRow
	{
		public string Id { get; init; } = "";
		public string ProjectId { get; init; } = "";
		public string InitiativeId { get; init; } = "";
		public string Provider { get; init; } = "";
		public string ParentExternalId { get; init; } = "";
		public string? ManagedSubtaskId { get; init; }
		public string? LastPushAt { get; init; }
		public string? LastPushHash { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed class Session(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, string? instructionOwnerId, CancellationToken cancellationToken)
	{
		// The Theme Studio owner of the login, or empty (which owns no row) without a login.
		private string ThemeOwner => string.IsNullOrEmpty(instructionOwnerId) ? "" : TenantContent.ThemeOwnerId(tenantId, instructionOwnerId);

		private static readonly string SeededProject = StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId;
		private static readonly string SeededEpic = StableIdentity.DeriveEntity(ReferenceKind.Epic, "EPIC0").StableId;

		public async Task<MigrationBundle> ExportAsync()
		{
			var relations = await Query<RelationRow>(
				"SELECT from_id::text AS FromId, to_id::text AS ToId, type AS Type, created_by::text AS CreatedBy, created_at AS CreatedAt FROM relations WHERE tenant_id = @tenantId ORDER BY from_id, to_id, type",
				new { tenantId });
			var drafts = await Query<DraftRow>(
				"""
				SELECT id::text AS Id, target_id::text AS TargetId, status AS Status, snapshot_json AS SnapshotJson, snapshot_digest AS SnapshotDigest, approved_at AS ApprovedAt,
					created_issue_references AS CreatedIssueReferences, created_at AS CreatedAt, updated_at AS UpdatedAt
				FROM issue_breakdown_drafts WHERE tenant_id = @tenantId ORDER BY created_at, id
				""",
				new { tenantId });
			var settings = await Query<SettingsRow>(
				"""
				SELECT project_id::text AS ProjectId, prospector_settings AS ProspectorSettings,
					settings::text AS Settings, revision AS Revision, updated_at AS UpdatedAt
				FROM project_settings WHERE tenant_id = @tenantId ORDER BY project_id
				""",
				new { tenantId });
			return new MigrationBundle(
				await CanonicalChainStore.ExportAsync(connection, transaction, tenantId, cancellationToken),
				[.. relations.Select(row => new RelationRecord(row.FromId, row.ToId, row.Type, row.CreatedBy ?? "", row.CreatedAt))],
				[.. drafts.Select(row => new MigrationIssueBreakdownDraft(row.Id, row.TargetId, row.Status, row.SnapshotJson, row.SnapshotDigest, row.ApprovedAt, row.CreatedIssueReferences, row.CreatedAt, row.UpdatedAt))],
				[.. settings.Select(row => new MigrationProjectSettings(row.ProjectId, row.ProspectorSettings, row.Settings, row.Revision, row.UpdatedAt))],
				await ExportInstructionsAsync());
		}

		public async Task<MigrationBundle> ExportTenantMigrationAsync()
		{
			var bundle = await ExportAsync();
			var groups = await ProjectGroupStore.ListInTransactionAsync(connection, transaction, tenantId, cancellationToken);
			var icons = await ProjectGroupStore.ListCustomIconsInTransactionAsync(connection, transaction, tenantId, cancellationToken);
			var links = await Query<MigrationExternalTrackerLinkRow>(
				"""
				SELECT id::text AS Id, project_id::text AS ProjectId, initiative_id::text AS InitiativeId, provider AS Provider, parent_external_id AS ParentExternalId,
					managed_subtask_id AS ManagedSubtaskId, last_push_at AS LastPushAt, last_push_hash AS LastPushHash, created_at AS CreatedAt, updated_at AS UpdatedAt
				FROM external_tracker_links WHERE tenant_id = @tenantId ORDER BY id
				""",
				new { tenantId });
			var members = await Query<MigrationProjectGroupMember>(
				"SELECT project_id::text AS ProjectId, created_at AS CreatedAt FROM project_group_members WHERE tenant_id = @tenantId ORDER BY project_id",
				new { tenantId });
			var rows = ThemeOwner is { Length: > 0 } owner
				? await TenantContentStore.ReadRowsAsync(connection, transaction, owner, cancellationToken)
				: TenantThemeRows.Empty;
			return bundle with
			{
				TenantData = new MigrationTenantData(
					groups,
					[.. icons.Select(entry => new ArchiveProjectGroupCustomIcon(entry.GroupId, entry.Icon.ContentType, entry.Icon.Hash, entry.Icon.Bytes))],
					[.. members],
					[.. links.Select(row => new MigrationExternalTrackerLink(row.Id, row.ProjectId, row.InitiativeId, row.Provider, row.ParentExternalId, row.ManagedSubtaskId, row.LastPushAt, row.LastPushHash, row.CreatedAt, row.UpdatedAt))],
					rows.Themes,
					rows.CanvasScripts,
					rows.BackgroundImages),
			};
		}

		public async Task<MigrationRecordCounts> CountAsync() => await AddTenantDataCountsAsync(await CountBundleRecordsAsync(), sent: null);

		// The tenant data of the whole tenant, or only the rows of <paramref name="sent"/>: a target can hold theme rows that a first visit of the web UI seeded.
		private async Task<MigrationRecordCounts> AddTenantDataCountsAsync(MigrationRecordCounts counts, MigrationTenantData? sent)
		{
			static Guid[] Ids<T>(IReadOnlyList<T>? records, Func<T, string> id) => records is null ? [] : [.. records.Select(record => Guid.Parse(id(record)))];
			var row = (await Query<TenantDataCountRow>(
				"""
				SELECT
					(SELECT count(*) FROM project_groups WHERE tenant_id = @tenantId AND (@all OR id = ANY(@groupIds))) AS ProjectGroups,
					(SELECT count(*) FROM project_group_members m JOIN entities e ON e.tenant_id = m.tenant_id AND e.id = m.project_id
						WHERE m.tenant_id = @tenantId AND e.kind = 'project' AND e.tombstone = false AND (@all OR m.group_id = ANY(@groupIds))) AS ProjectGroupMembers,
					(SELECT count(*) FROM external_tracker_links WHERE tenant_id = @tenantId AND (@all OR id = ANY(@linkIds))) AS ExternalTrackerLinks,
					(SELECT count(*) FROM theme_studio_themes WHERE owner_id = @owner AND (@all OR id = ANY(@themeIds))) AS Themes,
					(SELECT count(*) FROM theme_studio_canvas_scripts WHERE owner_id = @owner AND (@all OR id = ANY(@scriptIds))) AS CanvasScripts,
					(SELECT count(*) FROM theme_studio_backgrounds WHERE owner_id = @owner AND (@all OR id = ANY(@imageIds))) AS BackgroundImages
				""",
				new
				{
					tenantId,
					owner = ThemeOwner,
					all = sent is null,
					groupIds = Ids(sent?.ProjectGroups, group => group.Id),
					linkIds = Ids(sent?.ExternalTrackerLinks, link => link.Id),
					themeIds = Ids(sent?.Themes, theme => theme.Id),
					scriptIds = Ids(sent?.CanvasScripts, script => script.Id),
					imageIds = Ids(sent?.BackgroundImages, image => image.Id),
				})).Single();
			return counts with
			{
				ProjectGroups = (int)row.ProjectGroups,
				ProjectGroupMembers = (int)row.ProjectGroupMembers,
				ExternalTrackerLinks = (int)row.ExternalTrackerLinks,
				Themes = (int)row.Themes,
				CanvasScripts = (int)row.CanvasScripts,
				BackgroundImages = (int)row.BackgroundImages,
			};
		}

		private async Task<MigrationRecordCounts> CountBundleRecordsAsync()
		{
			var owner = await SelectInstructionOwnerAsync() ? instructionOwnerId! : "";
			var row = (await Query<CountRow>(
				"""
				SELECT
					(SELECT count(*) FROM entities WHERE tenant_id = @tenantId) AS Entities,
					(SELECT count(*) FROM relations WHERE tenant_id = @tenantId) AS Relations,
					(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId) AS Contexts,
					(SELECT count(*) FROM context_terms WHERE tenant_id = @tenantId) AS ContextTerms,
					(SELECT count(*) FROM issue_comments WHERE tenant_id = @tenantId) AS IssueComments,
					(SELECT count(*) FROM plan_entries WHERE tenant_id = @tenantId) AS PlanEntries,
					(SELECT count(*) FROM completion_observations WHERE tenant_id = @tenantId) AS CompletionObservations,
					(SELECT count(*) FROM revision_entries WHERE tenant_id = @tenantId) AS RevisionEntries,
					(SELECT count(*) FROM issue_breakdown_drafts WHERE tenant_id = @tenantId) AS IssueBreakdownDrafts,
					(SELECT count(*) FROM project_settings WHERE tenant_id = @tenantId) AS ProjectSettings,
					(SELECT count(*) FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner) AS InstructionOverrides,
					(SELECT count(*) FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner) AS InstructionPersonalFragments,
					(SELECT count(*) FROM instruction_history WHERE tenant_id = @tenantId AND user_id = @owner) AS InstructionHistory
				""",
				new { tenantId, owner })).Single();
			return new MigrationRecordCounts(
				(int)row.Entities, (int)row.Relations, (int)row.Contexts, (int)row.ContextTerms, (int)row.IssueComments, (int)row.PlanEntries, (int)row.CompletionObservations,
				(int)row.RevisionEntries, (int)row.IssueBreakdownDrafts, (int)row.ProjectSettings, (int)row.InstructionOverrides, (int)row.InstructionPersonalFragments,
				(int)row.InstructionHistory);
		}

		public async Task<MigrationRecordCounts> ImportAsync(MigrationBundle bundle, bool restoreProject)
		{
			MigrationBundles.Require(bundle);
			await Execute("SELECT pg_advisory_xact_lock(hashtext(@key))", new { key = $"migration:{tenantId}" });
			if (!await IsEmptyTargetAsync(withTenantData: bundle.TenantData is not null))
			{
				throw new SynchronizeException("The migration target already contains records. Migrate only into an empty tenant.");
			}

			if (restoreProject)
			{
				var seededKeys = new[]
				{
					RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, SeededProject), RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, SeededEpic),
				};
				var extra = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
					"""
					SELECT
						(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId) +
						(SELECT count(*) FROM entities WHERE tenant_id = @tenantId AND (revision != 1 OR tombstone)) +
						(SELECT count(*) FROM relations WHERE tenant_id = @tenantId AND NOT (from_id = @seededProject::uuid AND to_id = @seededEpic::uuid AND type = 'contains')) +
						(SELECT count(*) FROM revision_entries WHERE tenant_id = @tenantId AND (record_kind != 'entity' OR revision != 1 OR NOT (record_key = ANY(@seededKeys))))
					""",
					new { tenantId, seededProject = SeededProject, seededEpic = SeededEpic, seededKeys }, transaction, cancellationToken: cancellationToken));
				if (extra > 0)
				{
					throw new SynchronizeException("The restore target already contains records. Restore only into an empty tenant.");
				}

				await Execute("DELETE FROM relations WHERE tenant_id = @tenantId", new { tenantId });
				await Execute("DELETE FROM revision_entries WHERE tenant_id = @tenantId", new { tenantId });
				await Execute("DELETE FROM entities WHERE tenant_id = @tenantId", new { tenantId });
			}

			await WriteBundleContentsAsync(bundle, restoreProject ? bundle.Chains.Entities.First(chain => chain.Head.Kind == "project").Head.Id : null, upsertInstructions: false);
			if (restoreProject)
			{
				// A project restore carries no tenant data.
				return await CountBundleRecordsAsync();
			}

			if (bundle.TenantData is { } tenant)
			{
				await WriteTenantDataAsync(tenant);
			}

			return await AddTenantDataCountsAsync(await CountBundleRecordsAsync(), bundle.TenantData);
		}

		// The one rule for an empty target: an import runs it before it writes, and a target check runs it alone.
		public async Task<bool> IsEmptyTargetAsync(bool withTenantData)
		{
			var owner = await SelectInstructionOwnerAsync() ? instructionOwnerId! : "";
			var existing = await connection.ExecuteScalarAsync<long>(new CommandDefinition(
				"""
				SELECT
					(SELECT count(*) FROM entities WHERE tenant_id = @tenantId AND id NOT IN (@seededProject::uuid, @seededEpic::uuid)) +
					(SELECT count(*) FROM context_terms WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM issue_comments WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM plan_entries WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM completion_observations WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM issue_breakdown_drafts WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM project_settings WHERE tenant_id = @tenantId) +
					(SELECT count(*) FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner) +
					(SELECT count(*) FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner) +
					(SELECT count(*) FROM instruction_history WHERE tenant_id = @tenantId AND user_id = @owner)
				""",
				new { tenantId, seededProject = SeededProject, seededEpic = SeededEpic, owner }, transaction, cancellationToken: cancellationToken));
			return existing == 0 && !(withTenantData && await HasTenantDataAsync());
		}

		// The tenant-level contexts and the rows of the owner that a person made. The rows that a first visit of the web UI seeds do not make a tenant non-empty.
		private async Task<bool> HasTenantDataAsync() => await connection.ExecuteScalarAsync<long>(new CommandDefinition(
			"""
			SELECT
				(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId) +
				(SELECT count(*) FROM project_groups WHERE tenant_id = @tenantId) +
				(SELECT count(*) FROM external_tracker_links WHERE tenant_id = @tenantId) +
				(SELECT count(*) FROM theme_studio_themes WHERE owner_id = @owner AND NOT is_system) +
				(SELECT count(*) FROM theme_studio_canvas_scripts WHERE owner_id = @owner AND NOT is_system) +
				(SELECT count(*) FROM theme_studio_backgrounds WHERE owner_id = @owner)
			""",
			new { tenantId, owner = ThemeOwner }, transaction, cancellationToken: cancellationToken)) > 0;

		// The entities are written before this: members and links refer to them.
		private async Task WriteTenantDataAsync(MigrationTenantData tenant)
		{
			foreach (var link in tenant.ExternalTrackerLinks)
			{
				await Execute(
					"""
					INSERT INTO external_tracker_links (
						tenant_id, id, project_id, initiative_id, provider, parent_external_id, managed_subtask_id, last_push_at, last_push_hash, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @projectId::uuid, @initiativeId::uuid, @provider, @parentExternalId, @managedSubtaskId, @lastPushAt, @lastPushHash, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = link.Id, projectId = link.ProjectId, initiativeId = link.InitiativeId, provider = link.Provider, parentExternalId = link.ParentExternalId,
						managedSubtaskId = link.ManagedSubtaskId, lastPushAt = link.LastPushAt, lastPushHash = link.LastPushHash, createdAt = link.CreatedAt, updatedAt = link.UpdatedAt,
					});
			}

			await TenantContentStore.WriteProjectGroupsAsync(connection, transaction, tenantId, tenant.ProjectGroups, tenant.ProjectGroupCustomIcons, cancellationToken);
			// The group writer gives each member the time of its group. The migration keeps the time of the member, which sets the member order.
			foreach (var member in tenant.ProjectGroupMembers)
			{
				await Execute(
					"UPDATE project_group_members SET created_at = @createdAt WHERE tenant_id = @tenantId AND project_id = @projectId::uuid",
					new { tenantId, projectId = member.ProjectId, createdAt = member.CreatedAt });
			}

			var rows = new TenantThemeRows(tenant.Themes, tenant.CanvasScripts, tenant.BackgroundImages);
			if (rows.Themes.Count + rows.CanvasScripts.Count + rows.BackgroundImages.Count == 0)
			{
				return;
			}

			if (ThemeOwner.Length == 0)
			{
				throw new SynchronizeException("Importing Theme Studio data requires an authenticated owner.");
			}

			if (ThemeOwner.Length > Arcmantle.ThemeStudio.ThemeLimits.MaxOwnerIdLength)
			{
				throw new SynchronizeException($"The owner ID of the login is longer than {Arcmantle.ThemeStudio.ThemeLimits.MaxOwnerIdLength} characters.");
			}

			if (!await TenantContentStore.TryWriteThemeRowsAsync(connection, transaction, ThemeOwner, rows, cancellationToken))
			{
				throw new SynchronizeException("A theme, canvas script or background image has the same ID as a row of another login in the target database.");
			}
		}

		public async Task<MigrationRecordCounts> CopyAsync(MigrationBundle bundle)
		{
			MigrationBundles.Require(bundle);
			await Execute("SELECT pg_advisory_xact_lock(hashtext(@key))", new { key = $"migration:{tenantId}" });
			var current = await ExportAsync();
			var conflicts = LocalTenantCopy.FindConflicts(bundle, current);
			if (conflicts.Count > 0)
			{
				throw new SynchronizeException(string.Join(" ", conflicts));
			}

			var incomingHasSeeded = bundle.Chains.Entities.Any(chain => chain.Head.Id == SeededProject);
			if (incomingHasSeeded
				&& LocalTenantCopy.IsUntouchedBootstrapProject(current, SeededProject)
				&& !LocalTenantCopy.IsUntouchedBootstrapProject(bundle, SeededProject))
			{
				var seededKeys = new[]
				{
					RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, SeededProject),
					RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, SeededEpic),
				};
				await Execute("DELETE FROM relations WHERE tenant_id = @tenantId AND from_id = @seededProject::uuid AND to_id = @seededEpic::uuid AND type = 'contains'", new { tenantId, seededProject = SeededProject, seededEpic = SeededEpic });
				await Execute("DELETE FROM revision_entries WHERE tenant_id = @tenantId AND record_kind = 'entity' AND record_key = ANY(@seededKeys)", new { tenantId, seededKeys });
				await Execute("DELETE FROM entities WHERE tenant_id = @tenantId AND id IN (@seededProject::uuid, @seededEpic::uuid)", new { tenantId, seededProject = SeededProject, seededEpic = SeededEpic });
			}

			var bundleToWrite = LocalTenantCopy.StripRedundantBootstrap(bundle, current);
			await WriteBundleContentsAsync(bundleToWrite, restoreProjectId: null, upsertInstructions: true);
			return await CountCopiedScopeAsync(bundleToWrite);
		}

		private async Task WriteBundleContentsAsync(MigrationBundle bundle, string? restoreProjectId, bool upsertInstructions)
		{
			await CanonicalChainStore.ImportAsync(connection, transaction, tenantId, bundle.Chains, restoreProjectId, cancellationToken);
			foreach (var relation in bundle.Relations)
			{
				var createdBy = IsUuid(relation.CreatedBy) ? relation.CreatedBy : null;
				await Execute(
					"""
					INSERT INTO relations (tenant_id, from_id, to_id, type, created_by, created_at)
					VALUES (@tenantId, @fromId::uuid, @toId::uuid, @type, @createdBy::uuid, @createdAt)
					ON CONFLICT (tenant_id, from_id, to_id, type) DO UPDATE SET created_by = excluded.created_by, created_at = excluded.created_at
					""",
					new { tenantId, fromId = relation.FromId, toId = relation.ToId, type = relation.Type, createdBy, createdAt = relation.CreatedAt });
			}

			foreach (var draft in bundle.IssueBreakdownDrafts)
			{
				await Execute(
					"""
					INSERT INTO issue_breakdown_drafts (tenant_id, id, target_id, status, snapshot_json, snapshot_digest, approved_at, created_issue_references, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @targetId::uuid, @status, @snapshotJson, @snapshotDigest, @approvedAt, @createdIssueReferences, @createdAt, @updatedAt)
					ON CONFLICT (tenant_id, id) DO NOTHING
					""",
					new { tenantId, id = draft.Id, targetId = draft.TargetId, status = draft.Status, snapshotJson = draft.SnapshotJson, snapshotDigest = draft.SnapshotDigest, approvedAt = draft.ApprovedAt, createdIssueReferences = draft.CreatedIssueReferences, createdAt = draft.CreatedAt, updatedAt = draft.UpdatedAt });
			}

			foreach (var settings in bundle.ProjectSettings)
			{
				await Execute(
					"""
					INSERT INTO project_settings (tenant_id, project_id, prospector_settings, settings, revision, updated_at)
					VALUES (@tenantId, @projectId::uuid, @prospectorSettings, @settings::jsonb, @revision, @updatedAt)
					ON CONFLICT (tenant_id, project_id) DO UPDATE SET
						prospector_settings = excluded.prospector_settings,
						settings = excluded.settings,
						revision = excluded.revision,
						updated_at = excluded.updated_at
					""",
					new
					{
						tenantId,
						projectId = settings.ProjectId,
						prospectorSettings = settings.ProspectorSettings,
						settings = string.IsNullOrWhiteSpace(settings.Settings) ? "{}" : settings.Settings,
						revision = settings.Revision,
						updatedAt = settings.UpdatedAt,
					});
			}

			await ImportInstructionsAsync(bundle.Instructions, upsertInstructions);
		}

		private async Task<MigrationRecordCounts> CountCopiedScopeAsync(MigrationBundle bundle)
		{
			var projectIds = bundle.Chains.Entities
				.Where(chain => chain.Head.Kind == "project")
				.Select(chain => Guid.Parse(chain.Head.Id))
				.Distinct()
				.ToArray();
			var contextKeys = bundle.Chains.Contexts
				.Select(chain => chain.Head.Key)
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			var entityIds = projectIds.Length == 0
				? Array.Empty<Guid>()
				: (await Query<Guid>(
					"SELECT id FROM entities WHERE tenant_id = @tenantId AND (id = ANY(@projectIds) OR project_id = ANY(@projectIds))",
					new { tenantId, projectIds })).ToArray();

			var entityRecordKeys = bundle.Chains.Entities
				.Select(chain => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, chain.Head.Id))
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			var contextRecordKeys = bundle.Chains.Contexts
				.Select(chain => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Context, chain.Head.Id))
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			var termRecordKeys = bundle.Chains.ContextTerms
				.Select(chain => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.ContextTerm, chain.Head.Id))
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			var commentRecordKeys = bundle.Chains.IssueComments
				.Select(chain => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, chain.Head.Id))
				.Distinct(StringComparer.Ordinal)
				.ToArray();
			var planEntryRecordKeys = bundle.Chains.PlanEntries
				.Select(chain => RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, chain.Head.Id))
				.Distinct(StringComparer.Ordinal)
				.ToArray();

			var owner = bundle.Instructions.Count > 0 && await SelectInstructionOwnerAsync() ? instructionOwnerId! : "";
			var overrideKeys = bundle.Instructions.Overrides.Select(row => row.ItemKey).Distinct(StringComparer.Ordinal).ToArray();
			var fragmentKeys = bundle.Instructions.PersonalFragments.Select(row => row.ItemKey).Distinct(StringComparer.Ordinal).ToArray();
			var historyKeys = bundle.Instructions.History.Select(row => row.ItemKey).Distinct(StringComparer.Ordinal).ToArray();

			var row = (await Query<CountRow>(
				"""
				SELECT
					(SELECT count(*) FROM entities WHERE tenant_id = @tenantId AND id = ANY(@entityIds)) AS Entities,
					(SELECT count(*) FROM relations WHERE tenant_id = @tenantId AND (from_id = ANY(@entityIds) OR to_id = ANY(@entityIds))) AS Relations,
					(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId AND key = ANY(@contextKeys)) AS Contexts,
					(SELECT count(*) FROM context_terms WHERE tenant_id = @tenantId AND context_key = ANY(@contextKeys)) AS ContextTerms,
					(SELECT count(*) FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds)) AS IssueComments,
					(SELECT count(*) FROM plan_entries WHERE tenant_id = @tenantId AND plan_id = ANY(@entityIds)) AS PlanEntries,
					(SELECT count(*) FROM completion_observations WHERE tenant_id = @tenantId AND issue_id = ANY(@entityIds)) AS CompletionObservations,
					(SELECT count(*) FROM revision_entries WHERE tenant_id = @tenantId AND (
						(record_kind = 'entity' AND record_key = ANY(@entityRecordKeys))
						OR (record_kind = 'context' AND record_key = ANY(@contextRecordKeys))
						OR (record_kind = 'context-term' AND record_key = ANY(@termRecordKeys))
						OR (record_kind = 'issue-comment' AND record_key = ANY(@commentRecordKeys))
						OR (record_kind = 'plan-entry' AND record_key = ANY(@planEntryRecordKeys))
					)) AS RevisionEntries,
					(SELECT count(*) FROM issue_breakdown_drafts WHERE tenant_id = @tenantId AND target_id = ANY(@entityIds)) AS IssueBreakdownDrafts,
					(SELECT count(*) FROM project_settings WHERE tenant_id = @tenantId AND project_id = ANY(@projectIds)) AS ProjectSettings,
					(SELECT count(*) FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@overrideKeys)) AS InstructionOverrides,
					(SELECT count(*) FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@fragmentKeys)) AS InstructionPersonalFragments,
					(SELECT count(*) FROM instruction_history WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@historyKeys)) AS InstructionHistory
				""",
				new
				{
					tenantId, projectIds, entityIds, contextKeys, entityRecordKeys, contextRecordKeys, termRecordKeys, commentRecordKeys, planEntryRecordKeys,
					owner, overrideKeys, fragmentKeys, historyKeys,
				})).Single();
			return new MigrationRecordCounts(
				(int)row.Entities, (int)row.Relations, (int)row.Contexts, (int)row.ContextTerms, (int)row.IssueComments, (int)row.PlanEntries, (int)row.CompletionObservations,
				(int)row.RevisionEntries, (int)row.IssueBreakdownDrafts, (int)row.ProjectSettings, (int)row.InstructionOverrides, (int)row.InstructionPersonalFragments,
				(int)row.InstructionHistory);
		}

		private async Task<MigrationInstructions> ExportInstructionsAsync()
		{
			if (!await SelectInstructionOwnerAsync())
			{
				return MigrationInstructions.Empty;
			}

			var owner = instructionOwnerId!;
			var overrides = await Query<MigrationInstructionOverride>(
				"SELECT item_key AS ItemKey, kind AS Kind, body AS Body, revision AS Revision, content_hash AS ContentHash, default_version AS DefaultVersion FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner ORDER BY item_key",
				new { tenantId, owner });
			var fragments = await Query<MigrationInstructionFragment>(
				"SELECT item_key AS ItemKey, revision AS Revision, body AS Body, content_hash AS ContentHash, removed AS Removed FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner ORDER BY item_key, revision",
				new { tenantId, owner });
			var history = await Query<MigrationInstructionHistoryEntry>(
				"SELECT item_key AS ItemKey, revision AS Revision, kind AS Kind, body AS Body, content_hash AS ContentHash, default_version AS DefaultVersion, is_default AS IsDefault FROM instruction_history WHERE tenant_id = @tenantId AND user_id = @owner ORDER BY item_key, revision",
				new { tenantId, owner });
			return new MigrationInstructions(overrides, fragments, history);
		}

		private async Task ImportInstructionsAsync(MigrationInstructions instructions, bool upsert)
		{
			if (instructions.Count == 0)
			{
				return;
			}

			if (!await SelectInstructionOwnerAsync())
			{
				throw new SynchronizeException("Importing personal instructions requires an authenticated owner.");
			}

			var owner = instructionOwnerId!;
			if (upsert)
			{
				var itemKeys = instructions.Overrides.Select(row => row.ItemKey)
					.Concat(instructions.PersonalFragments.Select(row => row.ItemKey))
					.Concat(instructions.History.Select(row => row.ItemKey))
					.Distinct(StringComparer.Ordinal)
					.ToArray();
				if (itemKeys.Length > 0)
				{
					await Execute("DELETE FROM instruction_history WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@itemKeys)", new { tenantId, owner, itemKeys });
					await Execute("DELETE FROM instruction_personal_fragments WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@itemKeys)", new { tenantId, owner, itemKeys });
					await Execute("DELETE FROM instruction_overrides WHERE tenant_id = @tenantId AND user_id = @owner AND item_key = ANY(@itemKeys)", new { tenantId, owner, itemKeys });
				}
			}

			var overrideConflict = upsert
				? " ON CONFLICT (tenant_id, user_id, item_key) DO UPDATE SET kind = excluded.kind, body = excluded.body, revision = excluded.revision, content_hash = excluded.content_hash, default_version = excluded.default_version"
				: "";
			var fragmentConflict = upsert
				? " ON CONFLICT (tenant_id, user_id, item_key, revision) DO UPDATE SET body = excluded.body, content_hash = excluded.content_hash, removed = excluded.removed"
				: "";
			var historyConflict = upsert
				? " ON CONFLICT (tenant_id, user_id, item_key, revision) DO UPDATE SET kind = excluded.kind, body = excluded.body, content_hash = excluded.content_hash, default_version = excluded.default_version, is_default = excluded.is_default"
				: "";

			foreach (var row in instructions.Overrides)
			{
				await Execute(
					$"INSERT INTO instruction_overrides (tenant_id, user_id, item_key, kind, body, revision, content_hash, default_version) VALUES (@tenantId, @owner, @itemKey, @kind, @body, @revision, @contentHash, @defaultVersion){overrideConflict}",
					new { tenantId, owner, row.ItemKey, row.Kind, row.Body, row.Revision, row.ContentHash, row.DefaultVersion });
			}

			foreach (var row in instructions.PersonalFragments)
			{
				await Execute(
					$"INSERT INTO instruction_personal_fragments (tenant_id, user_id, item_key, revision, body, content_hash, removed) VALUES (@tenantId, @owner, @itemKey, @revision, @body, @contentHash, @removed){fragmentConflict}",
					new { tenantId, owner, row.ItemKey, row.Revision, row.Body, row.ContentHash, row.Removed });
			}

			foreach (var row in instructions.History)
			{
				await Execute(
					$"INSERT INTO instruction_history (tenant_id, user_id, item_key, revision, kind, body, content_hash, default_version, is_default) VALUES (@tenantId, @owner, @itemKey, @revision, @kind, @body, @contentHash, @defaultVersion, @isDefault){historyConflict}",
					new { tenantId, owner, row.ItemKey, row.Revision, row.Kind, row.Body, row.ContentHash, row.DefaultVersion, row.IsDefault });
			}
		}

		// Row-level security shows instruction rows only for the owner that app.instruction_user_id names.
		private async Task<bool> SelectInstructionOwnerAsync()
		{
			if (string.IsNullOrEmpty(instructionOwnerId))
			{
				return false;
			}

			await Execute("SELECT set_config('app.instruction_user_id', @owner, true)", new { owner = instructionOwnerId });
			return true;
		}

		private static bool IsUuid(string value) => Guid.TryParseExact(value, "D", out _);

		private Task<int> Execute(string sql, object parameters) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private async Task<List<T>> Query<T>(string sql, object parameters) =>
			(await connection.QueryAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken))).AsList();
	}
}
