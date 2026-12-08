using System.Text.Json;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Core.Workspaces;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

/// <summary>The graph reads of an entity session: entities that no initiative reaches.</summary>
internal sealed partial class EntitySession
{
	/// <summary>
	/// The entities that no initiative reaches along relations. Initiatives, ADRs, projects and epics are never orphans.
	/// An unknown <paramref name="kind"/> is an error.
	/// </summary>
	public async Task<IReadOnlyList<EntityRecord>> ListOrphansAsync(string? kind)
	{
		if (kind is { Length: > 0 } && !EntityRules.IsKind(kind))
		{
			throw new EntityException($"Unknown entity kind: {kind}");
		}

		var rows = await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.tombstone = false ORDER BY entities.created_at, entities.id",
			new { tenantId, projectId });
		var relations = await GetProjectRelationsAsync();
		var reachable = new HashSet<string>();
		foreach (var initiative in rows.Where(row => row.Kind == "initiative"))
		{
			reachable.UnionWith(CollectReachable(relations, initiative.Id));
		}

		var statuses = await GetDerivedStatusesAsync();
		return
		[
			.. rows
				.Where(row => row.Kind is not ("initiative" or "adr" or "project" or "epic")
					&& (string.IsNullOrEmpty(kind) || row.Kind == kind)
					&& !reachable.Contains(row.Id))
				.Select(row => row.ToRecord(StatusOf(statuses, row.Id, row.Status))),
		];
	}

	/// <summary>Every relation of the current project whose two ends are live, in the order of the keys.</summary>
	public async Task<IReadOnlyList<RelationRecord>> ListAllRelationsAsync() =>
		await Query<RelationRecord>(
			"""
			SELECT relations.from_id::text AS FromId, relations.to_id::text AS ToId, relations.type AS Type,
				coalesce(relations.created_by::text, @system) AS CreatedBy, relations.created_at AS CreatedAt
			FROM relations
			JOIN entities AS source ON source.tenant_id = relations.tenant_id AND source.id = relations.from_id
			JOIN entities AS target ON target.tenant_id = relations.tenant_id AND target.id = relations.to_id
			WHERE relations.tenant_id = @tenantId
				AND source.project_id = @projectId::uuid AND target.project_id = @projectId::uuid
				AND source.tombstone = false AND target.tombstone = false
			ORDER BY relations.from_id, relations.to_id, relations.type
			""",
			new { tenantId, projectId, system = SystemUserId });

	/// <summary>Adds the relations that the tenant does not have yet. An entity that does not exist is an error.</summary>
	public async Task<ApplyRelationsResult> ApplyRelationsAsync(IReadOnlyList<RelationRecord> relations)
	{
		var inserted = 0;
		foreach (var relation in relations)
		{
			var from = await GetEntityOrThrowAsync(relation.FromId);
			var to = await GetEntityOrThrowAsync(relation.ToId);
			var createdBy = relation.CreatedBy is null or "system" ? SystemUserId : relation.CreatedBy;
			if (await InsertRelationAsync(from.Id, to.Id, relation.Type, createdBy, relation.CreatedAt) > 0)
			{
				inserted++;
			}
		}

		return new ApplyRelationsResult(inserted);
	}

	/// <summary>The ADRs of the current project that no initiative records.</summary>
	public async Task<IReadOnlyList<EntityRecord>> ListProjectAdrsAsync()
	{
		var rows = await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.tombstone = false ORDER BY entities.created_at, entities.id",
			new { tenantId, projectId });
		var kindById = rows.ToDictionary(row => row.Id, row => row.Kind, StringComparer.Ordinal);
		var initiativeAdrIds = (await GetProjectRelationsAsync())
			.Where(relation => relation.Type == "records" && kindById.GetValueOrDefault(relation.FromId) == "initiative")
			.Select(relation => relation.ToId)
			.ToHashSet(StringComparer.Ordinal);
		return [.. rows.Where(row => row.Kind == "adr" && !initiativeAdrIds.Contains(row.Id)).Select(row => row.ToRecord())];
	}

	/// <summary>
	/// The projects of the tenant, except the default project, with their epics and initiatives. It spans every project of the tenant.
	/// A <paramref name="requestedProjectId"/> that names no project reports <c>unavailable</c>.
	/// </summary>
	public async Task<ProjectDiscovery> GetProjectDiscoveryAsync(string? requestedProjectId)
	{
		var rows = await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.tombstone = false ORDER BY entities.created_at, entities.id",
			new { tenantId });
		var relations = await Query<RelationRow>(
			"""
			SELECT relations.from_id::text AS FromId, relations.to_id::text AS ToId, relations.type AS Type
			FROM relations
			JOIN entities AS source ON source.tenant_id = relations.tenant_id AND source.id = relations.from_id
			JOIN entities AS target ON target.tenant_id = relations.tenant_id AND target.id = relations.to_id
			WHERE relations.tenant_id = @tenantId AND source.tombstone = false AND target.tombstone = false
			ORDER BY relations.from_id, relations.to_id, relations.type
			""",
			new { tenantId });
		var statuses = await GetDerivedStatusesAsync(tenantWide: true);
		var projects = rows
			.Where(row => row.Kind == "project" && row.Id != DefaultWorkspace.Project.StableId)
			.Select(row => row.ToRecord(StatusOf(statuses, row.Id, row.Status)))
			.ToList();
		if (!string.IsNullOrEmpty(requestedProjectId) && !projects.Any(project => project.Id == requestedProjectId))
		{
			return new ProjectDiscovery("unavailable");
		}

		var initiatives = rows.Where(row => row.Kind == "initiative").ToList();
		return new ProjectDiscovery("available")
		{
			Projects =
			[
				.. projects.Select(project =>
				{
					var epicIds = relations.Where(relation => relation.Type == "contains" && relation.FromId == project.Id).Select(relation => relation.ToId).ToHashSet(StringComparer.Ordinal);
					var owned = initiatives
						.Where(initiative => relations.Any(relation => relation.Type == "contains" && epicIds.Contains(relation.FromId) && relation.ToId == initiative.Id))
						.ToList();
					return new ProjectRollup(
						project,
						epicIds.Count,
						owned.Count,
						owned.Count(initiative => StatusOf(statuses, initiative.Id, initiative.Status) == "done"));
				}),
			],
		};
	}

	/// <summary>The epics of a project, with the counts of each of their initiatives. A project that discovery does not list is <c>unavailable</c>.</summary>
	public async Task<ProjectSummary> GetProjectSummaryAsync(string? requestedProjectId)
	{
		var discovery = await GetProjectDiscoveryAsync(requestedProjectId ?? "undefined");
		if (discovery.Kind == "unavailable")
		{
			return new ProjectSummary("unavailable");
		}

		var project = discovery.Projects!.First(entry => entry.Project.Id == requestedProjectId).Project;
		var rows = await Query<SummaryRow>(
			$"SELECT {SummaryColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.tombstone = false ORDER BY entities.id",
			new { tenantId, projectId = project.Id });
		var relations = await GetProjectRelationsAsync(project.Id);
		var statuses = await GetDerivedStatusesAsync(project.Id);
		var entities = rows.Select(row => row.ToSummary(StatusOf(statuses, row.Id, row.Status))).ToList();
		var termCounts = (await Query<TermCountRow>(
			"""
			SELECT contexts.scope_entity_id::text AS InitiativeId, count(context_terms.id) AS TermCount
			FROM contexts
			LEFT JOIN context_terms ON context_terms.tenant_id = contexts.tenant_id AND context_terms.context_key = contexts.key AND context_terms.tombstone = false
			WHERE contexts.tenant_id = @tenantId AND contexts.scope_entity_id IS NOT NULL
			GROUP BY contexts.scope_entity_id
			""",
			new { tenantId })).ToDictionary(row => row.InitiativeId, row => (int)row.TermCount, StringComparer.Ordinal);
		var structural = relations.Where(relation => EntityRules.IsStructuralRelationType(relation.Type)).ToList();
		var epicIds = relations.Where(relation => relation.Type == "contains" && relation.FromId == project.Id).Select(relation => relation.ToId).ToHashSet(StringComparer.Ordinal);
		var epics = entities.Where(entity => entity.Kind == "epic" && epicIds.Contains(entity.Id)).ToList();
		var groups = epics.Select(epic => new EpicRollup(
			epic,
			[
				.. entities
					.Where(entity => entity.Kind == "initiative" && relations.Any(relation => relation.Type == "contains" && relation.FromId == epic.Id && relation.ToId == entity.Id))
					.Select(initiative =>
					{
						var reachable = CollectReachable(structural, initiative.Id);
						var inside = entities.Where(entity => reachable.Contains(entity.Id)).ToList();
						var issues = inside.Where(entity => entity.Kind == "issue").ToList();
						return new InitiativeRollup(
							initiative,
							inside.Count(entity => entity.Kind == "adr"),
							termCounts.GetValueOrDefault(initiative.Id),
							inside.Count(entity => entity.Kind == "debt"),
							issues.Count(issue => issue.Status != "deferred"),
							issues.Count,
							issues.Count(issue => issue.Status == "done"),
							inside.Count(entity => entity.Kind == "plan"),
							inside.Count(entity => entity.Kind == "prd"),
							inside.Count(entity => entity.Kind == "userStory"));
					}),
			])).ToList();
		var initiativeRollups = groups.SelectMany(group => group.Initiatives).ToList();
		return new ProjectSummary("available")
		{
			Project = project.ToSummary(),
			Epics = groups,
			Counts = new ProjectSummaryCounts(epics.Count, initiativeRollups.Count, initiativeRollups.Count(rollup => rollup.Initiative.Status == "done")),
		};
	}

	/// <summary>The initiative with its derived status. Anything else than an initiative is an error.</summary>
	public async Task<InitiativeDetail> GetInitiativeDetailAsync(string? initiativeId)
	{
		var id = initiativeId ?? "undefined";
		var initiative = await GetEntityOrThrowAsync(id);
		if (initiative.Kind != "initiative")
		{
			throw new EntityException($"{id} is not an initiative.");
		}

		var statuses = await GetDerivedStatusesAsync();
		return new InitiativeDetail(initiative.ToRecord(StatusOf(statuses, initiative.Id, initiative.Status)));
	}

	/// <summary>The records and relations of one tab of an initiative page.</summary>
	public async Task<InitiativeTabData> GetInitiativeTabAsync(string? initiativeId, string? tab)
	{
		var bundle = await GetInitiativeBundleAsync(initiativeId ?? "undefined");
		IReadOnlyList<EntityRecord> records;
		switch (tab)
		{
			case "overview":
				return new InitiativeTabData(tab, [], [])
				{
					Rollup = new InitiativeRollup(
						bundle.Initiative.ToSummary(),
						bundle.Adrs.Count,
						(await ReadInitiativeContextAsync(bundle.Initiative)).Terms.Count,
						bundle.Entities.Count(entity => entity.Kind == "debt"),
						bundle.Issues.Count(issue => issue.Status != "deferred"),
						bundle.Issues.Count,
						bundle.Issues.Count(issue => issue.Status == "done"),
						bundle.Entities.Count(entity => entity.Kind == "plan"),
						bundle.Prds.Count,
						bundle.UserStories.Count),
				};
			case "context":
				return new InitiativeTabData(tab, [], []) { Context = await ReadInitiativeContextAsync(bundle.Initiative) };
			case "issues":
				records = bundle.Issues;
				break;
			case "plans":
				records = [.. bundle.Entities.Where(entity => entity.Kind == "plan")];
				break;
			case "prds":
				records = bundle.Prds;
				break;
			case "adrs":
				records = bundle.Adrs;
				break;
			case "userStories":
				records = [.. bundle.UserStories, .. bundle.Issues];
				break;
			case "debt":
				records = [.. bundle.Entities.Where(entity => entity.Kind == "debt")];
				break;
			case "graph":
				records = bundle.Entities;
				break;
			default:
				throw new EntityException($"Initiative tab {tab ?? "undefined"} is not supported.");
		}

		var recordIds = records.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
		return new InitiativeTabData(
			tab,
			records,
			[.. (await ListAllRelationsAsync()).Where(relation => recordIds.Contains(relation.FromId) && recordIds.Contains(relation.ToId))]);
	}

	/// <summary>The glossary of an initiative, or the empty glossary that the initiative would get when none is stored.</summary>
	private async Task<ContextDetails> ReadInitiativeContextAsync(EntityRecord initiative)
	{
		var storedKey = (await Query<string>(
			"SELECT key FROM contexts WHERE tenant_id = @tenantId AND scope_entity_id = @id::uuid LIMIT 1",
			new { tenantId, id = initiative.Id })).FirstOrDefault();
		var key = storedKey ?? initiative.Id;
		var scopeLabel = initiative.Title;
		var row = (await Query<ContextRow>(
			"""
			SELECT id::text AS Id, reference AS Reference, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy,
				key AS Key, title AS Title, summary AS Summary, revision AS Revision, content_hash AS ContentHash, created_at AS CreatedAt, updated_at AS UpdatedAt
			FROM contexts WHERE tenant_id = @tenantId AND key = @key LIMIT 1
			""",
			new { tenantId, key })).FirstOrDefault();
		var context = row is null
			? new ContextRecord(
				null, null, null, null, null, key, "initiative", initiative.Id, scopeLabel,
				$"{scopeLabel} Context", $"Glossary of initiative-specific domain terms for {scopeLabel}.", 0, "", null, null, false)
			: new ContextRecord(
				row.Id, row.Reference, row.ShortReference, row.CreatedBy, row.UpdatedBy, row.Key, "initiative", initiative.Id, scopeLabel,
				row.Title, row.Summary, row.Revision ?? 1, row.ContentHash ?? "", row.CreatedAt, row.UpdatedAt, true);
		var terms = row is null
			? []
			: await Query<ContextTermRow>(
				"""
				SELECT id::text AS Id, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy, term AS Term,
					definition AS Definition, avoid_terms AS AvoidTerms, revision AS Revision, content_hash AS ContentHash, created_at AS CreatedAt, updated_at AS UpdatedAt
				FROM context_terms WHERE tenant_id = @tenantId AND context_key = @key AND tombstone = false
				ORDER BY lower(term), term
				""",
				new { tenantId, key });
		return new ContextDetails(
			context,
			[
				.. terms.Select(term => new ContextTermRecord(
					term.Id,
					CanonicalReference.Encode(ReferenceKind.ContextTerm, term.Id),
					term.ShortReference ?? CanonicalReference.ShortReference(term.Id, "contextTerm"),
					term.CreatedBy ?? SystemUserId,
					term.UpdatedBy ?? SystemUserId,
					term.Term,
					term.Definition,
					ParseAvoidTerms(term.AvoidTerms),
					term.Revision,
					term.ContentHash,
					term.CreatedAt,
					term.UpdatedAt)),
			]);
	}

	private static string[] ParseAvoidTerms(string value)
	{
		try
		{
			using var document = JsonDocument.Parse(value);
			return document.RootElement.ValueKind == JsonValueKind.Array
				? [.. document.RootElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)]
				: [];
		}
		catch (JsonException)
		{
			return [];
		}
	}

	private sealed class TermCountRow
	{
		public string InitiativeId { get; init; } = "";

		public long TermCount { get; init; }
	}

	/// <summary>A cheap aggregate of the data of the tenant: it changes when an entity, a relation, a context or a term changes.</summary>
	public async Task<string> GetSnapshotSignatureAsync()
	{
		var row = (await Query<SignatureRow>(
			"""
			SELECT
				(SELECT count(*) FROM entities WHERE tenant_id = @tenantId)::text AS EntityCount,
				(SELECT max(updated_at) FROM entities WHERE tenant_id = @tenantId) AS EntityMaxUpdated,
				(SELECT count(*) FROM relations WHERE tenant_id = @tenantId)::text AS RelationCount,
				(SELECT sum(hashtext(from_id::text || to_id::text || type)::bigint) FROM relations WHERE tenant_id = @tenantId)::text AS RelationDigest,
				(SELECT count(*) FROM contexts WHERE tenant_id = @tenantId)::text AS ContextCount,
				(SELECT max(updated_at) FROM contexts WHERE tenant_id = @tenantId) AS ContextMaxUpdated,
				(SELECT count(*) FROM context_terms WHERE tenant_id = @tenantId)::text AS TermCount,
				(SELECT max(updated_at) FROM context_terms WHERE tenant_id = @tenantId) AS TermMaxUpdated
			""",
			new { tenantId })).First();
		static string Part(string? value) => value ?? "null";
		return string.Join(
			"|",
			$"entities:{row.EntityCount}:{Part(row.EntityMaxUpdated)}",
			$"relations:{row.RelationCount}:{Part(row.RelationDigest)}",
			$"contexts:{row.ContextCount}:{Part(row.ContextMaxUpdated)}",
			$"terms:{row.TermCount}:{Part(row.TermMaxUpdated)}");
	}

	private sealed class SignatureRow
	{
		public string EntityCount { get; init; } = "";

		public string? EntityMaxUpdated { get; init; }

		public string RelationCount { get; init; } = "";

		public string? RelationDigest { get; init; }

		public string ContextCount { get; init; } = "";

		public string? ContextMaxUpdated { get; init; }

		public string TermCount { get; init; } = "";

		public string? TermMaxUpdated { get; init; }
	}

	// ---- user directory ----

	/// <summary>The users of the tenant, in the order of their IDs.</summary>
	public async Task<IReadOnlyList<UserDirectoryRecord>> ListUsersAsync() =>
		await Query<UserDirectoryRecord>(
			"SELECT id::text AS Id, authentication_subject AS AuthenticationSubject, display_name AS DisplayName, updated_at AS UpdatedAt FROM users WHERE tenant_id = @tenantId ORDER BY id",
			new { tenantId });

	/// <summary>
	/// Registers a user, or changes the display name of a known user. A blank display name never replaces a stored one, so the
	/// same call can run again without effect.
	/// </summary>
	public async Task<UserDirectoryRecord> UpsertUserDirectoryAsync(string authenticationSubject, string? displayName)
	{
		var identity = StableIdentity.DeriveUser(authenticationSubject);
		var trimmed = JavaScriptWhiteSpace.Trim(displayName ?? string.Empty);
		var name = trimmed.Length == 0 ? null : trimmed;
		var existing = (await Query<UserDirectoryRecord>(
			"SELECT id::text AS Id, authentication_subject AS AuthenticationSubject, display_name AS DisplayName, updated_at AS UpdatedAt FROM users WHERE tenant_id = @tenantId AND id = @id::uuid",
			new { tenantId, id = identity.Id })).FirstOrDefault();
		var now = TenantWorkspace.Now();
		if (existing is not null)
		{
			if (name is not null && name != existing.DisplayName)
			{
				await Execute(
					"UPDATE users SET display_name = @name, updated_at = @now WHERE tenant_id = @tenantId AND id = @id::uuid",
					new { name, now, tenantId, id = identity.Id });
				return new UserDirectoryRecord(identity.Id, identity.AuthenticationSubject, name, now);
			}

			return existing;
		}

		await Execute(
			"INSERT INTO users (tenant_id, id, authentication_subject, display_name, created_at, updated_at) VALUES (@tenantId, @id::uuid, @subject, @name, @now, @now)",
			new { tenantId, id = identity.Id, subject = identity.AuthenticationSubject, name, now });
		return new UserDirectoryRecord(identity.Id, identity.AuthenticationSubject, name, now);
	}
}
