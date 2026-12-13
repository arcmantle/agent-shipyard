using System.Text.Json;
using System.Text.RegularExpressions;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Synchronize;
using Dapper;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Synchronize;

/// <summary>
/// Exports every canonical chain of a tenant and imports a bundle of chains in one transaction. The import compares the bundle with the
/// stored chains first: it rejects a divergent or stale record and then changes nothing.
/// The calls work on the whole tenant, not on one project.
/// </summary>
public static partial class CanonicalChainStore
{
	private static readonly string[] StructuralTypes = [.. EntityRules.StructuralRelationTypes];

	/// <summary>The heads and the reverse deltas of every entity, glossary, term, comment and Plan entry of the tenant, with its completion observations and users.</summary>
	public static Task<CanonicalChainBundle> ExportAsync(NpgsqlDataSource dataSource, string tenantId, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, cancellationToken).ExportAsync(), cancellationToken);

	internal static Task<CanonicalChainBundle> ExportAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken) =>
		new Session(connection, transaction, tenantId, cancellationToken).ExportAsync();

	/// <summary>Imports inside a transaction of the caller. A restore names the project that every entity belongs to.</summary>
	internal static Task<CanonicalChainImportResult> ImportAsync(
		NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CanonicalChainBundle bundle, string? restoreProjectId, CancellationToken cancellationToken) =>
		new Session(connection, transaction, tenantId, cancellationToken).ImportAsync(bundle, restoreProjectId);

	/// <summary>Writes the records that the tenant does not have, and advances the records that a bundle extends.</summary>
	/// <exception cref="SynchronizeConflictError">A record is divergent from, or older than, the stored one.</exception>
	/// <exception cref="SynchronizeException">The bundle breaks a rule of the canonical format.</exception>
	public static Task<CanonicalChainImportResult> ImportAsync(
		NpgsqlDataSource dataSource, string tenantId, CanonicalChainBundle bundle, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(bundle);
		return TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => new Session(connection, transaction, tenantId, cancellationToken).ImportAsync(bundle), cancellationToken);
	}

	/// <summary>The size and length of the histories, and the deepest reconstruction that the process has done.</summary>
	public static async Task<HistoryDiagnostics> GetHistoryDiagnosticsAsync(NpgsqlDataSource dataSource, string tenantId, CancellationToken cancellationToken = default)
	{
		var bundle = await ExportAsync(dataSource, tenantId, cancellationToken);
		// A tenant without any stored history has no reconstruction to report. The depths of earlier data (a deleted or emptied tenant) are dropped.
		if (bundle.Entities.All(chain => chain.Deltas.Count == 0) && bundle.Contexts.All(chain => chain.Deltas.Count == 0) && bundle.ContextTerms.All(chain => chain.Deltas.Count == 0))
		{
			HistoryMaterializationDepths.Reset(dataSource, tenantId);
		}

		var depths = HistoryMaterializationDepths.Get(dataSource, tenantId);
		return CanonicalChainMerge.MeasureHistory(bundle, depths.Entity, depths.Context, depths.ContextTerm);
	}

	[GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
	private static partial Regex HashPattern();

	[GeneratedRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
	private static partial Regex UuidPattern();

	private sealed class EntityHeadRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string? ShortReference { get; init; }
		public string? CreatedBy { get; init; }
		public string? UpdatedBy { get; init; }
		public string Kind { get; init; } = "";
		public string Title { get; init; } = "";
		public string Body { get; init; } = "";
		public string BodySource { get; init; } = "";
		public string? Category { get; init; }
		public string? Priority { get; init; }
		public string? Type { get; init; }
		public string Status { get; init; } = "";
		public int Revision { get; init; }
		public string ContentHash { get; init; } = "";
		public bool Tombstone { get; init; }
		public string? ProjectId { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
		public string? ParentId { get; init; }
	}

	private sealed class ContextHeadRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string? ShortReference { get; init; }
		public string? CreatedBy { get; init; }
		public string? UpdatedBy { get; init; }
		public string Key { get; init; } = "";
		public string? ScopeEntityId { get; init; }
		public string Title { get; init; } = "";
		public string Summary { get; init; } = "";
		public int Revision { get; init; }
		public string ContentHash { get; init; } = "";
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed class TermHeadRow
	{
		public string Id { get; init; } = "";
		public string? ShortReference { get; init; }
		public string? CreatedBy { get; init; }
		public string? UpdatedBy { get; init; }
		public string ContextKey { get; init; } = "";
		public string Term { get; init; } = "";
		public string Definition { get; init; } = "";
		public string AvoidTerms { get; init; } = "[]";
		public int Revision { get; init; }
		public string ContentHash { get; init; } = "";
		public bool Tombstone { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed class CommentHeadRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string? ShortReference { get; init; }
		public string IssueId { get; init; } = "";
		public string CreatedBy { get; init; } = "";
		public string UpdatedBy { get; init; } = "";
		public string Body { get; init; } = "";
		public int Revision { get; init; }
		public string ContentHash { get; init; } = "";
		public bool Tombstone { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed class PlanEntryHeadRow
	{
		public string Id { get; init; } = "";
		public string Reference { get; init; } = "";
		public string? ShortReference { get; init; }
		public string PlanId { get; init; } = "";
		public string CreatedBy { get; init; } = "";
		public string UpdatedBy { get; init; } = "";
		public string Role { get; init; } = "";
		public string Body { get; init; } = "";
		public string? ScopeDirection { get; init; }
		public int Revision { get; init; }
		public string ContentHash { get; init; } = "";
		public bool Tombstone { get; init; }
		public string CreatedAt { get; init; } = "";
		public string UpdatedAt { get; init; } = "";
	}

	private sealed record LinkRow(string OwnerId, string TargetId);

	private sealed class LedgerRow
	{
		public string Id { get; init; } = "";
		public string RecordKind { get; init; } = "";
		public string RecordKey { get; init; } = "";
		public int Revision { get; init; }
		public string Author { get; init; } = "";
		public int PatchFormat { get; init; }
		public byte[] ReversePatch { get; init; } = [];
		public byte[] SourceHash { get; init; } = [];
		public byte[] TargetHash { get; init; } = [];
		public int? RestoredFromRevision { get; init; }
		public string CreatedAt { get; init; } = "";
	}

	private sealed class ObservationRow
	{
		public string Id { get; init; } = "";
		public string IssueId { get; init; } = "";
		public int CompletionOrdinal { get; init; }
		public string? RepositoryIdentity { get; init; }
		public string? CommitSha { get; init; }
		public string? Branch { get; init; }
		public bool? Dirty { get; init; }
		public string CapturedAt { get; init; } = "";
		public string CalculatedVersionState { get; init; } = "";
		public string? CalculatedVersion { get; init; }
		public string Diagnostics { get; init; } = "[]";
	}

	private sealed class Session(NpgsqlConnection connection, NpgsqlTransaction transaction, string tenantId, CancellationToken cancellationToken)
	{
		private static readonly JsonSerializerOptions DiagnosticOptions = new(JsonSerializerDefaults.Web);

		// ---- export ----

		public async Task<CanonicalChainBundle> ExportAsync()
		{
			var entities = await Query<EntityHeadRow>(
				$"""
				SELECT entities.id::text AS Id, entities.reference AS Reference, entities.short_reference AS ShortReference, entities.created_by::text AS CreatedBy,
					entities.updated_by::text AS UpdatedBy, entities.kind AS Kind, entities.title AS Title, entities.body AS Body, entities.body_source AS BodySource,
					entities.category AS Category, entities.priority AS Priority, entities.type AS Type, entities.status AS Status, entities.revision AS Revision,
					entities.content_hash AS ContentHash, entities.tombstone AS Tombstone, entities.project_id::text AS ProjectId, entities.created_at AS CreatedAt,
					entities.updated_at AS UpdatedAt,
					(SELECT relations.from_id::text FROM relations WHERE relations.tenant_id = entities.tenant_id AND relations.to_id = entities.id
						AND relations.type = ANY(@structural) ORDER BY relations.created_at, relations.from_id LIMIT 1) AS ParentId
				FROM entities WHERE entities.tenant_id = @tenantId ORDER BY entities.created_at, entities.id
				""",
				new { tenantId, structural = StructuralTypes });
			var contexts = await Query<ContextHeadRow>(
				"""
				SELECT id::text AS Id, reference AS Reference, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy, key AS Key,
					scope_entity_id::text AS ScopeEntityId, title AS Title, summary AS Summary, revision AS Revision, content_hash AS ContentHash, created_at AS CreatedAt,
					updated_at AS UpdatedAt
				FROM contexts WHERE tenant_id = @tenantId ORDER BY created_at, id
				""",
				new { tenantId });
			var terms = await Query<TermHeadRow>(
				"""
				SELECT id::text AS Id, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy, context_key AS ContextKey, term AS Term,
					definition AS Definition, avoid_terms AS AvoidTerms, revision AS Revision, content_hash AS ContentHash, tombstone AS Tombstone, created_at AS CreatedAt,
					updated_at AS UpdatedAt
				FROM context_terms WHERE tenant_id = @tenantId ORDER BY created_at, id
				""",
				new { tenantId });
			var comments = await Query<CommentHeadRow>(
				"""
				SELECT id::text AS Id, reference AS Reference, short_reference AS ShortReference, issue_id::text AS IssueId, created_by::text AS CreatedBy,
					updated_by::text AS UpdatedBy, body AS Body, revision AS Revision, content_hash AS ContentHash, tombstone AS Tombstone, created_at AS CreatedAt,
					updated_at AS UpdatedAt
				FROM issue_comments WHERE tenant_id = @tenantId ORDER BY created_at, id
				""",
				new { tenantId });
			var commentReferences = await Query<LinkRow>(
				"SELECT comment_id::text AS OwnerId, issue_id::text AS TargetId FROM issue_comment_references WHERE tenant_id = @tenantId ORDER BY comment_id, position",
				new { tenantId });
			var planEntries = await Query<PlanEntryHeadRow>(
				"""
				SELECT id::text AS Id, reference AS Reference, short_reference AS ShortReference, plan_id::text AS PlanId, created_by::text AS CreatedBy,
					updated_by::text AS UpdatedBy, role AS Role, body AS Body, scope_direction AS ScopeDirection, revision AS Revision, content_hash AS ContentHash,
					tombstone AS Tombstone, created_at AS CreatedAt, updated_at AS UpdatedAt
				FROM plan_entries WHERE tenant_id = @tenantId ORDER BY created_at, id
				""",
				new { tenantId });
			var planEntryReferences = await Query<LinkRow>(
				"SELECT plan_entry_id::text AS OwnerId, entity_id::text AS TargetId FROM plan_entry_references WHERE tenant_id = @tenantId ORDER BY plan_entry_id, position",
				new { tenantId });
			var planEntrySupersessions = await Query<LinkRow>(
				"SELECT plan_entry_id::text AS OwnerId, superseded_entry_id::text AS TargetId FROM plan_entry_supersessions WHERE tenant_id = @tenantId ORDER BY plan_entry_id, position",
				new { tenantId });
			var users = await Query<UserDirectoryRecord>(
				"SELECT id::text AS Id, authentication_subject AS AuthenticationSubject, display_name AS DisplayName, updated_at AS UpdatedAt FROM users WHERE tenant_id = @tenantId ORDER BY id",
				new { tenantId });
			var ledger = (await Query<LedgerRow>(
				"""
				SELECT id AS Id, record_kind AS RecordKind, record_key AS RecordKey, revision AS Revision, author AS Author, patch_format AS PatchFormat,
					reverse_patch AS ReversePatch, source_hash AS SourceHash, target_hash AS TargetHash, restored_from_revision AS RestoredFromRevision, created_at AS CreatedAt
				FROM revision_entries WHERE tenant_id = @tenantId ORDER BY project_id, record_kind, record_key, revision
				""",
				new { tenantId })).ToLookup(row => (row.RecordKind, row.RecordKey));
			var observations = await Query<ObservationRow>(
				"""
				SELECT id::text AS Id, issue_id::text AS IssueId, completion_ordinal AS CompletionOrdinal, repository_identity AS RepositoryIdentity, commit_sha AS CommitSha,
					branch AS Branch, dirty AS Dirty, captured_at AS CapturedAt, calculated_version_state AS CalculatedVersionState, calculated_version AS CalculatedVersion,
					diagnostics AS Diagnostics
				FROM completion_observations WHERE tenant_id = @tenantId ORDER BY issue_id, completion_ordinal
				""",
				new { tenantId });

			IReadOnlyList<CanonicalDelta> DeltasOf(string kind, RevisionPatchRecordKind recordKind, string id) =>
				[.. ledger[(kind, RevisionPatchRecordKey.Encode(recordKind, id))].OrderBy(row => row.Revision).Select(ToDelta)];
			var commentLinks = commentReferences.ToLookup(link => link.OwnerId, link => link.TargetId);
			var referenceLinks = planEntryReferences.ToLookup(link => link.OwnerId, link => link.TargetId);
			var supersessionLinks = planEntrySupersessions.ToLookup(link => link.OwnerId, link => link.TargetId);

			return new CanonicalChainBundle(
				[.. entities.Select(row =>
				{
					if (!EntityRules.IsKind(row.Kind) || (row.BodySource is not ("authored" or "generated")))
					{
						throw new SynchronizeException($"Cannot export invalid entity {row.Id}.");
					}

					return new CanonicalEntityChain(
						new CanonicalEntityHead(
							row.Id, row.Reference, row.ShortReference, row.CreatedBy, row.UpdatedBy, row.Kind, row.Title, row.Body, row.BodySource,
							row.Category is { } category && EntityRules.IsCategory(category) ? category : null,
							row.Priority is { } priority && EntityRules.IsPriority(priority) ? priority : null,
							row.Type is { } type && EntityRules.IsType(row.Kind, type) ? type : null,
							row.Status, row.ParentId, row.ProjectId, row.Tombstone, row.Revision, row.ContentHash, row.CreatedAt, row.UpdatedAt),
						DeltasOf("entity", RevisionPatchRecordKind.Entity, row.Id));
				})],
				[.. contexts.Select(row => new CanonicalContextChain(
					new CanonicalContextHead(
						row.Id, row.Reference, row.ShortReference, row.CreatedBy, row.UpdatedBy, row.Key, row.ScopeEntityId, row.Title, row.Summary, row.Revision,
						row.ContentHash, row.CreatedAt, row.UpdatedAt),
					DeltasOf("context", RevisionPatchRecordKind.Context, row.Id)))],
				[.. terms.Select(row => new CanonicalContextTermChain(
					new CanonicalContextTermHead(
						row.Id, CanonicalReference.Encode(ReferenceKind.ContextTerm, row.Id), row.ShortReference, row.CreatedBy, row.UpdatedBy, row.ContextKey, row.Term,
						row.Definition, ParseStrings(row.AvoidTerms), row.Tombstone, row.Revision, row.ContentHash, row.CreatedAt, row.UpdatedAt),
					DeltasOf("context-term", RevisionPatchRecordKind.ContextTerm, row.Id)))],
				[.. comments.Select(row => new CanonicalIssueCommentChain(
					new CanonicalIssueCommentHead(
						row.Id, row.Reference, row.ShortReference, row.IssueId, row.CreatedBy, row.UpdatedBy, row.Body, [.. commentLinks[row.Id]], row.Tombstone, row.Revision,
						row.ContentHash, row.CreatedAt, row.UpdatedAt),
					DeltasOf("issue-comment", RevisionPatchRecordKind.IssueComment, row.Id)))],
				[.. planEntries.Select(row =>
				{
					if (!PlanEntryRules.IsRole(row.Role) || (row.ScopeDirection is not null && !PlanEntryRules.IsScopeDirection(row.ScopeDirection)))
					{
						throw new SynchronizeException($"Cannot export invalid Plan entry {row.Id}.");
					}

					return new CanonicalPlanEntryChain(
						new CanonicalPlanEntryHead(
							row.Id, row.Reference, row.ShortReference, row.PlanId, row.CreatedBy, row.UpdatedBy, row.Role, row.Body, row.ScopeDirection,
							[.. referenceLinks[row.Id]], [.. supersessionLinks[row.Id]], row.Tombstone, row.Revision, row.ContentHash, row.CreatedAt, row.UpdatedAt),
						DeltasOf("plan-entry", RevisionPatchRecordKind.PlanEntry, row.Id));
				})],
				[.. observations.Select(ToObservation)],
				users);
		}

		private static CanonicalDelta ToDelta(LedgerRow row) => new(
			row.Id, row.Revision, row.Author, row.CreatedAt, row.PatchFormat, row.ReversePatch, Convert.ToHexStringLower(row.SourceHash), Convert.ToHexStringLower(row.TargetHash))
		{
			RestoredFromRevision = row.RestoredFromRevision,
		};

		private static CompletionObservation ToObservation(ObservationRow row) => new(
			row.Id, row.IssueId, row.CompletionOrdinal, row.RepositoryIdentity, row.CommitSha, row.Branch, row.Dirty, row.CapturedAt, row.CalculatedVersionState,
			row.CalculatedVersion, JsonSerializer.Deserialize<List<CompletionDiagnostic>>(row.Diagnostics, DiagnosticOptions) ?? []);

		private static IReadOnlyList<string> ParseStrings(string json)
		{
			try
			{
				return JsonSerializer.Deserialize<JsonElement>(json) is { ValueKind: JsonValueKind.Array } array
					? [.. array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
					: [];
			}
			catch (JsonException)
			{
				return [];
			}
		}

		// ---- import ----

		public async Task<CanonicalChainImportResult> ImportAsync(CanonicalChainBundle incoming, string? restoreProjectId = null)
		{
			var current = await ExportAsync();
			var merged = CanonicalChainMerge.Merge(current, incoming);
			List<string> entitiesCreated = [], entitiesAdvanced = [], contextsCreated = [], contextsAdvanced = [], termsCreated = [], termsAdvanced = [];
			List<string> commentsCreated = [], commentsAdvanced = [], planEntriesCreated = [], planEntriesAdvanced = [], observationsCreated = [], usersCreated = [], usersUpdated = [];

			var currentEntities = current.Entities.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			var mergedEntities = merged.Entities.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			foreach (var chain in merged.Entities)
			{
				currentEntities.TryGetValue(chain.Head.Id, out var existing);
				if (existing?.Head.Revision == chain.Head.Revision)
				{
					continue;
				}

				await WriteEntityAsync(chain, existing is null, restoreProjectId ?? ResolveProjectId(chain, mergedEntities));
				(existing is null ? entitiesCreated : entitiesAdvanced).Add(chain.Head.Id);
			}

			await RebuildStructuralParentsAsync(merged.Entities);

			var currentContexts = current.Contexts.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			foreach (var chain in merged.Contexts)
			{
				currentContexts.TryGetValue(chain.Head.Id, out var existing);
				if (existing?.Head.Revision == chain.Head.Revision)
				{
					continue;
				}

				await WriteContextAsync(chain, existing is null);
				(existing is null ? contextsCreated : contextsAdvanced).Add(chain.Head.Key);
			}

			var currentTerms = current.ContextTerms.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			foreach (var chain in merged.ContextTerms)
			{
				currentTerms.TryGetValue(chain.Head.Id, out var existing);
				if (existing?.Head.Revision == chain.Head.Revision)
				{
					continue;
				}

				await WriteTermAsync(chain, existing is null);
				(existing is null ? termsCreated : termsAdvanced).Add($"{chain.Head.ContextKey}:{chain.Head.Term}");
			}

			var currentComments = current.IssueComments.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			foreach (var chain in merged.IssueComments)
			{
				currentComments.TryGetValue(chain.Head.Id, out var existing);
				if (existing?.Head.Revision == chain.Head.Revision)
				{
					continue;
				}

				await WriteCommentAsync(chain, existing is null);
				(existing is null ? commentsCreated : commentsAdvanced).Add(chain.Head.Id);
			}

			var currentPlanEntries = current.PlanEntries.ToDictionary(chain => chain.Head.Id, StringComparer.Ordinal);
			foreach (var chain in merged.PlanEntries)
			{
				currentPlanEntries.TryGetValue(chain.Head.Id, out var existing);
				if (existing?.Head.Revision == chain.Head.Revision)
				{
					continue;
				}

				await WritePlanEntryAsync(chain, existing is null);
				(existing is null ? planEntriesCreated : planEntriesAdvanced).Add(chain.Head.Id);
			}

			await RebuildPlanEntryLinksAsync(merged.PlanEntries);

			var knownObservations = (current.CompletionObservations ?? []).Select(observation => observation.Id).ToHashSet(StringComparer.Ordinal);
			foreach (var observation in merged.CompletionObservations ?? [])
			{
				if (!knownObservations.Contains(observation.Id) && await WriteObservationAsync(observation))
				{
					observationsCreated.Add(observation.Id);
				}
			}

			var currentUsers = current.Users.ToDictionary(user => user.Id, StringComparer.Ordinal);
			foreach (var user in merged.Users)
			{
				currentUsers.TryGetValue(user.Id, out var existing);
				if (existing is not null && existing.DisplayName == user.DisplayName && existing.UpdatedAt == user.UpdatedAt)
				{
					continue;
				}

				await WriteUserAsync(user, existing is null);
				(existing is null ? usersCreated : usersUpdated).Add(user.Id);
			}

			return new CanonicalChainImportResult(
				entitiesCreated, entitiesAdvanced, contextsCreated, contextsAdvanced, termsCreated, termsAdvanced, commentsCreated, commentsAdvanced, planEntriesCreated,
				planEntriesAdvanced, observationsCreated, usersCreated, usersUpdated);
		}

		private async Task WriteEntityAsync(CanonicalEntityChain chain, bool created, string projectId)
		{
			var head = chain.Head;
			var shortReference = CanonicalReference.ShortReference(head.Id, head.Kind, head.ShortReference);
			if (created)
			{
				await Execute(
					"""
					INSERT INTO entities (tenant_id, id, reference, short_reference, created_by, updated_by, kind, title, status, body, body_source, category, priority, type,
						revision, content_hash, tombstone, project_id, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @reference, @shortReference, @createdBy::uuid, @updatedBy::uuid, @kind, @title, @status, @body, @bodySource, @category, @priority, @type,
						@revision, @contentHash, @tombstone, @projectId::uuid, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = head.Id, reference = head.Reference, shortReference, createdBy = head.CreatedBy, updatedBy = head.UpdatedBy, kind = head.Kind, title = head.Title,
						status = head.Status, body = head.Body, bodySource = head.BodySource, category = head.Category, priority = head.Priority, type = head.Type,
						revision = head.Revision, contentHash = head.ContentHash, tombstone = head.Tombstone, projectId, createdAt = head.CreatedAt, updatedAt = head.UpdatedAt,
					});
			}
			else
			{
				await Execute(
					"""
					UPDATE entities SET updated_by = @updatedBy::uuid, title = @title, status = @status, body = @body, body_source = @bodySource, category = @category,
						priority = @priority, type = @type, revision = @revision, content_hash = @contentHash, tombstone = @tombstone, project_id = @projectId::uuid,
						updated_at = @updatedAt
					WHERE tenant_id = @tenantId AND id = @id::uuid
					""",
					new
					{
						tenantId, id = head.Id, updatedBy = head.UpdatedBy, title = head.Title, status = head.Status, body = head.Body, bodySource = head.BodySource,
						category = head.Category, priority = head.Priority, type = head.Type, revision = head.Revision, contentHash = head.ContentHash,
						tombstone = head.Tombstone, projectId, updatedAt = head.UpdatedAt,
					});
			}

			await WriteDeltasAsync(chain.Deltas, projectId, "entity", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Entity, head.Id));
		}

		/// <summary>
		/// The project of an entity: the nearest project above it. An entity without a parent (a handoff, or an entity that lost its parent)
		/// keeps the project that its head names. Without a project in the bundle, it gets the migrated default project.
		/// </summary>
		private static string ResolveProjectId(CanonicalEntityChain chain, Dictionary<string, CanonicalEntityChain> byId)
		{
			var current = chain;
			var visited = new HashSet<string>(StringComparer.Ordinal);
			while (current.Head.Kind != "project")
			{
				if (current.Head.ParentId is null)
				{
					if (current.Head.ProjectId is { } namedProjectId && byId.TryGetValue(namedProjectId, out var named) && named.Head.Kind == "project")
					{
						return namedProjectId;
					}

					var defaultProjectId = StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId;
					return byId.ContainsKey(defaultProjectId) ? defaultProjectId : throw new SynchronizeException("Missing canonical default project PROJ0.");
				}

				if (!visited.Add(current.Head.Id))
				{
					throw new SynchronizeException($"Cannot resolve canonical project for entity {chain.Head.Id}.");
				}

				current = byId.TryGetValue(current.Head.ParentId, out var parent)
					? parent
					: throw new SynchronizeException($"Missing canonical parent {current.Head.ParentId} for {current.Head.Id}.");
			}

			return current.Head.Id;
		}

		private async Task RebuildStructuralParentsAsync(IReadOnlyList<CanonicalEntityChain> chains)
		{
			var byId = chains.ToDictionary(candidate => candidate.Head.Id, StringComparer.Ordinal);
			foreach (var chain in chains)
			{
				await Execute(
					"DELETE FROM relations WHERE tenant_id = @tenantId AND to_id = @id::uuid AND type = ANY(@structural)",
					new { tenantId, id = chain.Head.Id, structural = StructuralTypes });
				if (chain.Head.ParentId is null || chain.Head.Tombstone)
				{
					continue;
				}

				var parent = byId.TryGetValue(chain.Head.ParentId, out var parentChain)
					? parentChain.Head
					: throw new SynchronizeException($"Missing canonical parent {chain.Head.ParentId} for {chain.Head.Id}.");
				var relationType = EntityRules.AllowedRelationType(parent.Kind, chain.Head.Kind);
				if (relationType is null || !EntityRules.IsStructuralRelationType(relationType))
				{
					throw new SynchronizeException($"Invalid canonical parent {parent.Id} for {chain.Head.Id}.");
				}

				await Execute(
					"INSERT INTO relations (tenant_id, from_id, to_id, type, created_at) VALUES (@tenantId, @parentId::uuid, @id::uuid, @relationType, @updatedAt) ON CONFLICT DO NOTHING",
					new { tenantId, parentId = parent.Id, id = chain.Head.Id, relationType, updatedAt = chain.Head.UpdatedAt });
				await Execute(
					"""
					UPDATE entities SET project_id = CASE WHEN @parentKind = 'project' THEN @parentId::uuid ELSE (SELECT project_id FROM entities WHERE tenant_id = @tenantId AND id = @parentId::uuid) END
					WHERE tenant_id = @tenantId AND id = @id::uuid
					""",
					new { tenantId, parentKind = parent.Kind, parentId = parent.Id, id = chain.Head.Id });
			}
		}

		private async Task WriteContextAsync(CanonicalContextChain chain, bool created)
		{
			var head = chain.Head;
			if (created)
			{
				await Execute(
					"""
					INSERT INTO contexts (tenant_id, id, reference, short_reference, key, created_by, updated_by, scope_entity_id, title, summary, revision, content_hash, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @reference, @shortReference, @key, @createdBy::uuid, @updatedBy::uuid, @scopeEntityId::uuid, @title, @summary, @revision, @contentHash, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = head.Id, reference = head.Reference, shortReference = CanonicalReference.ShortReference(head.Id, "context", head.ShortReference), key = head.Key,
						createdBy = head.CreatedBy, updatedBy = head.UpdatedBy, scopeEntityId = head.ScopeEntityId, title = head.Title, summary = head.Summary, revision = head.Revision,
						contentHash = head.ContentHash, createdAt = head.CreatedAt, updatedAt = head.UpdatedAt,
					});
			}
			else
			{
				await Execute(
					"""
					UPDATE contexts SET updated_by = @updatedBy::uuid, scope_entity_id = @scopeEntityId::uuid, title = @title, summary = @summary, revision = @revision,
						content_hash = @contentHash, updated_at = @updatedAt
					WHERE tenant_id = @tenantId AND key = @key
					""",
					new
					{
						tenantId, key = head.Key, updatedBy = head.UpdatedBy, scopeEntityId = head.ScopeEntityId, title = head.Title, summary = head.Summary, revision = head.Revision,
						contentHash = head.ContentHash, updatedAt = head.UpdatedAt,
					});
			}

			var projectId = await ResolveContextProjectIdAsync(head.Key, head.ScopeEntityId);
			await WriteDeltasAsync(chain.Deltas, projectId, "context", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Context, head.Id));
		}

		private async Task WriteTermAsync(CanonicalContextTermChain chain, bool created)
		{
			var head = chain.Head;
			var avoid = JsonSerializer.Serialize(head.Avoid);
			if (created)
			{
				await Execute(
					"""
					INSERT INTO context_terms (tenant_id, id, short_reference, context_key, created_by, updated_by, term, definition, avoid_terms, revision, content_hash, tombstone, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @shortReference, @contextKey, @createdBy::uuid, @updatedBy::uuid, @term, @definition, @avoid, @revision, @contentHash, @tombstone, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = head.Id, shortReference = CanonicalReference.ShortReference(head.Id, "contextTerm", head.ShortReference), contextKey = head.ContextKey,
						createdBy = head.CreatedBy, updatedBy = head.UpdatedBy, term = head.Term, definition = head.Definition, avoid, revision = head.Revision,
						contentHash = head.ContentHash, tombstone = head.Tombstone, createdAt = head.CreatedAt, updatedAt = head.UpdatedAt,
					});
			}
			else
			{
				await Execute(
					"""
					UPDATE context_terms SET updated_by = @updatedBy::uuid, context_key = @contextKey, term = @term, definition = @definition, avoid_terms = @avoid, revision = @revision,
						content_hash = @contentHash, tombstone = @tombstone, updated_at = @updatedAt
					WHERE tenant_id = @tenantId AND id = @id::uuid
					""",
					new
					{
						tenantId, id = head.Id, updatedBy = head.UpdatedBy, contextKey = head.ContextKey, term = head.Term, definition = head.Definition, avoid, revision = head.Revision,
						contentHash = head.ContentHash, tombstone = head.Tombstone, updatedAt = head.UpdatedAt,
					});
			}

			var projectId = await ResolveContextProjectIdAsync(head.ContextKey, null);
			await WriteDeltasAsync(chain.Deltas, projectId, "context-term", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.ContextTerm, head.Id));
		}

		private async Task WriteCommentAsync(CanonicalIssueCommentChain chain, bool created)
		{
			var head = chain.Head;
			if (created)
			{
				await Execute(
					"""
					INSERT INTO issue_comments (tenant_id, id, reference, short_reference, issue_id, created_by, updated_by, body, revision, content_hash, tombstone, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @reference, @shortReference, @issueId::uuid, @createdBy::uuid, @updatedBy::uuid, @body, @revision, @contentHash, @tombstone, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = head.Id, reference = head.Reference, shortReference = CanonicalReference.ShortReference(head.Id, "issueComment", head.ShortReference),
						issueId = head.IssueId, createdBy = head.CreatedBy, updatedBy = head.UpdatedBy, body = head.Body, revision = head.Revision, contentHash = head.ContentHash,
						tombstone = head.Tombstone, createdAt = head.CreatedAt, updatedAt = head.UpdatedAt,
					});
			}
			else
			{
				await Execute(
					"""
					UPDATE issue_comments SET updated_by = @updatedBy::uuid, body = @body, revision = @revision, content_hash = @contentHash, tombstone = @tombstone, updated_at = @updatedAt
					WHERE tenant_id = @tenantId AND id = @id::uuid
					""",
					new
					{
						tenantId, id = head.Id, updatedBy = head.UpdatedBy, body = head.Body, revision = head.Revision, contentHash = head.ContentHash, tombstone = head.Tombstone,
						updatedAt = head.UpdatedAt,
					});
			}

			var projectId = await ResolveEntityProjectIdAsync(head.IssueId);
			await WriteDeltasAsync(chain.Deltas, projectId, "issue-comment", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, head.Id));
			await Execute("DELETE FROM issue_comment_references WHERE tenant_id = @tenantId AND comment_id = @id::uuid", new { tenantId, id = head.Id });
			for (var position = 0; position < head.ReferencedIssueIds.Count; position++)
			{
				await Execute(
					"INSERT INTO issue_comment_references (tenant_id, comment_id, issue_id, position) VALUES (@tenantId, @id::uuid, @issueId::uuid, @position)",
					new { tenantId, id = head.Id, issueId = head.ReferencedIssueIds[position], position });
			}
		}

		private async Task WritePlanEntryAsync(CanonicalPlanEntryChain chain, bool created)
		{
			var head = chain.Head;
			if (created)
			{
				await Execute(
					"""
					INSERT INTO plan_entries (tenant_id, id, reference, short_reference, plan_id, created_by, updated_by, role, body, scope_direction, revision, content_hash, tombstone, created_at, updated_at)
					VALUES (@tenantId, @id::uuid, @reference, @shortReference, @planId::uuid, @createdBy::uuid, @updatedBy::uuid, @role, @body, @scopeDirection, @revision, @contentHash, @tombstone, @createdAt, @updatedAt)
					""",
					new
					{
						tenantId, id = head.Id, reference = head.Reference, shortReference = CanonicalReference.ShortReference(head.Id, "planEntry", head.ShortReference),
						planId = head.PlanId, createdBy = head.CreatedBy, updatedBy = head.UpdatedBy, role = head.Role, body = head.Body, scopeDirection = head.ScopeDirection,
						revision = head.Revision, contentHash = head.ContentHash, tombstone = head.Tombstone, createdAt = head.CreatedAt, updatedAt = head.UpdatedAt,
					});
			}
			else
			{
				await Execute(
					"""
					UPDATE plan_entries SET updated_by = @updatedBy::uuid, role = @role, body = @body, scope_direction = @scopeDirection, revision = @revision,
						content_hash = @contentHash, tombstone = @tombstone, updated_at = @updatedAt
					WHERE tenant_id = @tenantId AND id = @id::uuid
					""",
					new
					{
						tenantId, id = head.Id, updatedBy = head.UpdatedBy, role = head.Role, body = head.Body, scopeDirection = head.ScopeDirection, revision = head.Revision,
						contentHash = head.ContentHash, tombstone = head.Tombstone, updatedAt = head.UpdatedAt,
					});
			}

			var projectId = await ResolveEntityProjectIdAsync(head.PlanId);
			await WriteDeltasAsync(chain.Deltas, projectId, "plan-entry", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.PlanEntry, head.Id));
		}

		private async Task RebuildPlanEntryLinksAsync(IReadOnlyList<CanonicalPlanEntryChain> chains)
		{
			foreach (var chain in chains)
			{
				var head = chain.Head;
				await Execute("DELETE FROM plan_entry_references WHERE tenant_id = @tenantId AND plan_entry_id = @id::uuid", new { tenantId, id = head.Id });
				for (var position = 0; position < head.ReferencedEntityIds.Count; position++)
				{
					await Execute(
						"INSERT INTO plan_entry_references (tenant_id, plan_entry_id, entity_id, position) VALUES (@tenantId, @id::uuid, @entityId::uuid, @position)",
						new { tenantId, id = head.Id, entityId = head.ReferencedEntityIds[position], position });
				}

				await Execute("DELETE FROM plan_entry_supersessions WHERE tenant_id = @tenantId AND plan_entry_id = @id::uuid", new { tenantId, id = head.Id });
				for (var position = 0; position < head.SupersededEntryIds.Count; position++)
				{
					await Execute(
						"INSERT INTO plan_entry_supersessions (tenant_id, plan_entry_id, superseded_entry_id, position) VALUES (@tenantId, @id::uuid, @entryId::uuid, @position)",
						new { tenantId, id = head.Id, entryId = head.SupersededEntryIds[position], position });
				}
			}
		}

		/// <summary>Writes the observation, or checks that the stored one holds the same facts. The result tells whether it is new.</summary>
		private async Task<bool> WriteObservationAsync(CompletionObservation observation)
		{
			var inserted = await Query<string>(
				"""
				INSERT INTO completion_observations (tenant_id, id, issue_id, completion_ordinal, repository_identity, commit_sha, branch, dirty, captured_at,
					calculated_version_state, calculated_version, diagnostics)
				VALUES (@tenantId, @id::uuid, @issueId::uuid, @completionOrdinal, @repositoryIdentity, @commitSha, @branch, @dirty, @capturedAt, @calculatedVersionState,
					@calculatedVersion, @diagnostics)
				ON CONFLICT (tenant_id, id) DO NOTHING RETURNING id::text
				""",
				new
				{
					tenantId, id = observation.Id, issueId = observation.IssueId, completionOrdinal = observation.CompletionOrdinal, repositoryIdentity = observation.RepositoryIdentity,
					commitSha = observation.CommitSha, branch = observation.Branch, dirty = observation.Dirty, capturedAt = observation.CapturedAt,
					calculatedVersionState = observation.CalculatedVersionState, calculatedVersion = observation.CalculatedVersion,
					diagnostics = JsonSerializer.Serialize(observation.Diagnostics, DiagnosticOptions),
				});
			if (inserted.Count > 0)
			{
				return true;
			}

			var existing = (await Query<ObservationRow>(
				"""
				SELECT id::text AS Id, issue_id::text AS IssueId, completion_ordinal AS CompletionOrdinal, repository_identity AS RepositoryIdentity, commit_sha AS CommitSha,
					branch AS Branch, dirty AS Dirty, captured_at AS CapturedAt, calculated_version_state AS CalculatedVersionState, calculated_version AS CalculatedVersion,
					diagnostics AS Diagnostics
				FROM completion_observations WHERE tenant_id = @tenantId AND id = @id::uuid
				""",
				new { tenantId, id = observation.Id })).SingleOrDefault();
			if (existing is null || !CanonicalChainMerge.ObservationsMatch(ToObservation(existing), observation))
			{
				throw new CompletionObservationConflictError(observation.Id);
			}

			return false;
		}

		private Task<int> WriteUserAsync(UserDirectoryRecord user, bool created) => created
			? Execute(
				"INSERT INTO users (tenant_id, id, authentication_subject, display_name, created_at, updated_at) VALUES (@tenantId, @id::uuid, @subject, @displayName, @updatedAt, @updatedAt)",
				new { tenantId, id = user.Id, subject = user.AuthenticationSubject, displayName = user.DisplayName, updatedAt = user.UpdatedAt })
			: Execute(
				"UPDATE users SET display_name = @displayName, updated_at = @updatedAt WHERE tenant_id = @tenantId AND id = @id::uuid",
				new { tenantId, id = user.Id, displayName = user.DisplayName, updatedAt = user.UpdatedAt });

		private async Task WriteDeltasAsync(IReadOnlyList<CanonicalDelta> deltas, string projectId, string recordKind, string recordKey)
		{
			foreach (var delta in deltas)
			{
				if (!HashPattern().IsMatch(delta.SourceHash) || !HashPattern().IsMatch(delta.TargetHash))
				{
					throw new SynchronizeException("Revision patch hash must be a lowercase 64-character hexadecimal string.");
				}

				await Execute(
					"""
					INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash,
						restored_from_revision, created_at)
					VALUES (@id, @tenantId, @projectId::uuid, @recordKind, @recordKey, @revision, @author, @patchFormat, @reversePatch, @sourceHash, @targetHash, @restoredFromRevision, @createdAt)
					ON CONFLICT (tenant_id, project_id, record_kind, record_key, revision) DO NOTHING
					""",
					new
					{
						id = delta.Id, tenantId, projectId, recordKind, recordKey, revision = delta.Revision, author = delta.Author, patchFormat = delta.PatchFormat,
						reversePatch = delta.ReversePatch, sourceHash = Convert.FromHexString(delta.SourceHash), targetHash = Convert.FromHexString(delta.TargetHash),
						restoredFromRevision = delta.RestoredFromRevision, createdAt = delta.CreatedAt,
					});
			}
		}

		private async Task<string> ResolveEntityProjectIdAsync(string entityId) =>
			(await Query<string?>("SELECT project_id::text FROM entities WHERE tenant_id = @tenantId AND id = @entityId::uuid", new { tenantId, entityId })).FirstOrDefault()
			?? throw new SynchronizeException($"Cannot resolve project for entity {entityId}.");

		/// <summary>The project of a glossary: the project of its scope entity, the migrated project of the shared glossary, or the project that a key names.</summary>
		private async Task<string> ResolveContextProjectIdAsync(string contextKey, string? scopeEntityId)
		{
			if (scopeEntityId is not null)
			{
				return await ResolveEntityProjectIdAsync(scopeEntityId);
			}

			if (contextKey == "default")
			{
				return StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId;
			}

			if (contextKey.StartsWith("default:", StringComparison.Ordinal))
			{
				var named = contextKey["default:".Length..];
				// Legacy keys name the project by its reference before UUIDs, such as PROJ2.
				return UuidPattern().IsMatch(named) ? named : StableIdentity.DeriveEntity(ReferenceKind.Project, named).StableId;
			}

			var stored = (await Query<string?>("SELECT scope_entity_id::text FROM contexts WHERE tenant_id = @tenantId AND key = @contextKey", new { tenantId, contextKey })).FirstOrDefault();
			return stored is not null ? await ResolveEntityProjectIdAsync(stored) : throw new SynchronizeException($"Cannot resolve project for context {contextKey}.");
		}

		private Task<int> Execute(string sql, object parameters) =>
			connection.ExecuteAsync(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken));

		private async Task<List<T>> Query<T>(string sql, object parameters) =>
			(await connection.QueryAsync<T>(new CommandDefinition(sql, parameters, transaction, cancellationToken: cancellationToken))).AsList();
	}
}
