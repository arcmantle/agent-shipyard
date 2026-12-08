using System.Text.Json.Nodes;
using AgentLogbook.Core.ContentHashes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.RevisionLedger;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

internal sealed partial class EntitySession
{
	private const string ContextColumns =
		"id::text AS Id, reference AS Reference, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy, " +
		"key AS Key, title AS Title, summary AS Summary, revision AS Revision, content_hash AS ContentHash, created_at AS CreatedAt, updated_at AS UpdatedAt";

	private const string ContextTermColumns =
		"id::text AS Id, short_reference AS ShortReference, created_by::text AS CreatedBy, updated_by::text AS UpdatedBy, term AS Term, " +
		"definition AS Definition, avoid_terms AS AvoidTerms, revision AS Revision, content_hash AS ContentHash, tombstone AS Tombstone, " +
		"created_at AS CreatedAt, updated_at AS UpdatedAt";

	/// <summary>The glossary that a scope reference names, with the title and summary that an unsaved glossary has.</summary>
	private sealed record ContextScope(string Key, string Kind, string? EntityId, string Label, string DefaultTitle, string DefaultSummary);

	/// <summary>A stored term, tombstones included.</summary>
	private sealed record ContextTermHead(ContextTermRecord Record, bool Tombstone);

	// ---- reads ----

	public async Task<ContextListResult> ListContextsAsync()
	{
		var defaultScope = await ResolveDefaultContextScopeAsync();
		var items = new List<ContextListItem>
		{
			new(await ReadContextRecordAsync(defaultScope), await CountContextTermsAsync(defaultScope.Key)),
		};
		foreach (var initiative in await ListInitiativesAsync())
		{
			var scope = await CreateInitiativeScopeAsync(initiative);
			items.Add(new ContextListItem(await ReadContextRecordAsync(scope), await CountContextTermsAsync(scope.Key)));
		}

		return new ContextListResult(items);
	}

	public async Task<ContextDetails> GetContextDetailsAsync(GetContextDetailsRequest request) => await ReadContextDetailsAsync(await ResolveContextScopeAsync(request.ScopeRef));

	public async Task<ContextDirectory> GetContextDirectoryAsync()
	{
		var shared = await ReadContextDetailsAsync(await ResolveDefaultContextScopeAsync());
		var initiatives = new List<ContextDetails>();
		foreach (var initiative in await ListInitiativesAsync())
		{
			initiatives.Add(await ReadContextDetailsAsync(await ResolveContextScopeAsync(initiative.Id)));
		}

		return ContextDirectoryLogic.Merge(shared, initiatives);
	}

	public async Task<QueryContextDirectoryResult> QueryContextDirectoryAsync(QueryContextDirectoryRequest request) =>
		ContextDirectoryLogic.Filter(await GetContextDirectoryAsync(), request.ConflictsOnly, request.Query, request.View);

	// ---- writes ----

	public async Task<ContextWriteResult> UpsertContextAsync(string actorSubject, UpsertContextRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var title = JavaScriptWhiteSpace.Trim(request.Title ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		var summary = JavaScriptWhiteSpace.Trim(request.Summary ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		if (title.Length == 0)
		{
			throw new EntityException("Context title must not be empty.");
		}

		if (summary.Length == 0)
		{
			throw new EntityException("Context summary must not be empty.");
		}

		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var existing = (await ReadContextDetailsAsync(scope)).Context;
		var now = TenantWorkspace.Now();
		var hash = ContentHash.ForContext(title, summary);
		if (existing.Exists)
		{
			if (request.ExpectedRevision is null || request.ExpectedContentHash is null
				|| existing.Revision != request.ExpectedRevision || existing.ContentHash != request.ExpectedContentHash)
			{
				throw new ContextConflictError(scope.Key, existing.Revision, existing.ContentHash);
			}

			var revision = existing.Revision + 1;
			var updated = await Execute(
				"""
				UPDATE contexts SET title = @title, summary = @summary, revision = @revision, content_hash = @hash, updated_by = @actorId::uuid, updated_at = @now
				WHERE tenant_id = @tenantId AND key = @key AND revision = @expectedRevision AND content_hash = @expectedHash
				""",
				new { title, summary, revision, hash, actorId, now, tenantId, key = scope.Key, expectedRevision = request.ExpectedRevision, expectedHash = request.ExpectedContentHash });
			if (updated == 0)
			{
				var fresh = await FetchContextRowAsync(scope.Key)
					?? throw new EntityException($"Context {scope.Key} disappeared during CAS update.");
				throw new ContextConflictError(scope.Key, fresh.Revision ?? 1, fresh.ContentHash ?? "");
			}

			await AppendContextDeltaAsync(scope.Key, revision, existing.Title, existing.Summary, actorId, now, null);
		}
		else
		{
			await InsertContextAsync(scope, title, summary, actorId, now);
		}

		return new ContextWriteResult(ToContextSummary((await ReadContextDetailsAsync(scope)).Context));
	}

	public async Task<DefineContextTermAcknowledgement> DefineContextTermAsync(string actorSubject, DefineContextTermRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var term = JavaScriptWhiteSpace.Trim(request.Term ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		var definition = JavaScriptWhiteSpace.Trim(request.Definition ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		if (term.Length == 0)
		{
			throw new EntityException("Context term must not be empty.");
		}

		if (definition.Length == 0)
		{
			throw new EntityException("Context term definition must not be empty.");
		}

		var scope = await EnsureContextExistsAsync(request.ScopeRef, actorId);
		var avoid = ContextTermRules.NormalizeAvoid(request.Avoid, term);
		var existing = await GetContextTermHeadAsync(scope.Key, term);
		var now = TenantWorkspace.Now();
		var hash = ContentHash.ForContextTerm(term, definition, avoid, false);
		if (existing is not null)
		{
			AssertContextTermHead(scope.Key, term, existing.Record, request.ExpectedRevision, request.ExpectedContentHash);
			var revision = existing.Record.Revision + 1;
			var updated = await Execute(
				"""
				UPDATE context_terms SET definition = @definition, avoid_terms = @avoidTerms, revision = @revision, content_hash = @hash, tombstone = FALSE,
					updated_by = @actorId::uuid, updated_at = @now
				WHERE tenant_id = @tenantId AND context_key = @key AND term = @term AND revision = @expectedRevision AND content_hash = @expectedHash
				""",
				new
				{
					definition, avoidTerms = ContextTermRules.AvoidJson(avoid), revision, hash, actorId, now, tenantId, key = scope.Key, term,
					expectedRevision = request.ExpectedRevision, expectedHash = request.ExpectedContentHash,
				});
			if (updated == 0)
			{
				var fresh = (await GetContextTermHeadAsync(scope.Key, term))!.Record;
				throw new ContextTermConflictError(scope.Key, term, fresh.Revision, fresh.ContentHash);
			}

			await AppendContextTermDeltaAsync(scope.Key, term, revision, existing, actorId, now, null);
		}
		else
		{
			var id = Guid.NewGuid().ToString("D");
			var shortReference = await AllocateContextShortReferenceAsync("context_terms", "contextTerm", id);
			await Execute(
				"""
				INSERT INTO context_terms (tenant_id, id, short_reference, context_key, created_by, updated_by, term, definition, avoid_terms, revision, content_hash, tombstone, created_at, updated_at)
				VALUES (@tenantId, @id::uuid, @shortReference, @key, @actorId::uuid, @actorId::uuid, @term, @definition, @avoidTerms, 1, @hash, FALSE, @now, @now)
				""",
				new { tenantId, id, shortReference, key = scope.Key, actorId, term, definition, avoidTerms = ContextTermRules.AvoidJson(avoid), hash, now });
			var created = new ContextTermHead(
				new ContextTermRecord(id, CanonicalReference.Encode(ReferenceKind.ContextTerm, id), shortReference, actorId, actorId, term, definition, avoid, 1, hash, now, now), false);
			await AppendContextTermDeltaAsync(scope.Key, term, 1, created, actorId, now, null);
		}

		var stored = (await GetContextTermHeadAsync(scope.Key, term))
			?? throw new EntityException($"Failed to persist context term: {term}");
		return new DefineContextTermAcknowledgement(
			ToContextSummary((await ReadContextDetailsAsync(scope)).Context), ToContextTermSummary(stored.Record), existing is null);
	}

	public async Task<ForgetContextTermResult> ForgetContextTermAsync(string actorSubject, ForgetContextTermRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var term = JavaScriptWhiteSpace.Trim(request.Term ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		if (term.Length == 0)
		{
			throw new EntityException("Context term must not be empty.");
		}

		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var existing = await GetContextTermHeadAsync(scope.Key, term);
		if (existing is null)
		{
			return new ForgetContextTermResult((await ReadContextDetailsAsync(scope)).Context, term, false);
		}

		AssertContextTermHead(scope.Key, term, existing.Record, request.ExpectedRevision, request.ExpectedContentHash);
		if (existing.Tombstone)
		{
			return new ForgetContextTermResult((await ReadContextDetailsAsync(scope)).Context, term, false)
			{
				CurrentRevision = existing.Record.Revision,
				CurrentContentHash = existing.Record.ContentHash,
			};
		}

		var revision = existing.Record.Revision + 1;
		var hash = ContentHash.ForContextTerm(existing.Record.Term, existing.Record.Definition, existing.Record.Avoid, true);
		var now = TenantWorkspace.Now();
		var updated = await Execute(
			"""
			UPDATE context_terms SET revision = @revision, content_hash = @hash, tombstone = TRUE, updated_by = @actorId::uuid, updated_at = @now
			WHERE tenant_id = @tenantId AND context_key = @key AND term = @term AND revision = @expectedRevision AND content_hash = @expectedHash
			""",
			new { revision, hash, actorId, now, tenantId, key = scope.Key, term, expectedRevision = request.ExpectedRevision, expectedHash = request.ExpectedContentHash });
		if (updated == 0)
		{
			var fresh = (await GetContextTermHeadAsync(scope.Key, term))!.Record;
			throw new ContextTermConflictError(scope.Key, term, fresh.Revision, fresh.ContentHash);
		}

		await AppendContextTermDeltaAsync(scope.Key, term, revision, existing, actorId, now, null);
		return new ForgetContextTermResult((await ReadContextDetailsAsync(scope)).Context, term, true)
		{
			CurrentRevision = revision,
			CurrentContentHash = hash,
		};
	}

	// ---- revisions ----

	public async Task<MaterializedContextRevision> MaterializeContextRevisionAsync(MaterializeContextRevisionRequest request)
	{
		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var head = await FetchContextRowAsync(scope.Key)
			?? throw new ContextRevisionError(scope.Key, "context-not-found", $"Context not found: {scope.Key}");
		return await MaterializeContextRowAsync(scope, head, request.Revision);
	}

	public async Task<MaterializedContextRevision> RestoreContextRevisionAsync(string actorSubject, RestoreContextRevisionRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var current = (await ReadContextDetailsAsync(scope)).Context;
		if (!current.Exists)
		{
			throw new ContextRevisionError(scope.Key, "context-not-found", $"Context not found: {scope.Key}");
		}

		if (current.Revision != request.ExpectedRevision || current.ContentHash != request.ExpectedContentHash)
		{
			throw new ContextConflictError(scope.Key, current.Revision, current.ContentHash);
		}

		var head = (await FetchContextRowAsync(scope.Key))!;
		var source = await MaterializeContextRowAsync(scope, head, request.Revision);
		var revision = current.Revision + 1;
		var hash = ContentHash.ForContext(source.Title, source.Summary);
		var updatedAt = TenantWorkspace.Now();
		var updated = await Execute(
			"""
			UPDATE contexts SET title = @title, summary = @summary, revision = @revision, content_hash = @hash, updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND key = @key AND revision = @expectedRevision AND content_hash = @expectedHash
			""",
			new { title = source.Title, summary = source.Summary, revision, hash, actorId, updatedAt, tenantId, key = scope.Key, expectedRevision = request.ExpectedRevision, expectedHash = request.ExpectedContentHash });
		if (updated == 0)
		{
			var fresh = await FetchContextRowAsync(scope.Key)
				?? throw new ContextRevisionError(scope.Key, "context-not-found", $"Context not found: {scope.Key}");
			throw new ContextConflictError(scope.Key, fresh.Revision ?? 1, fresh.ContentHash ?? "");
		}

		await AppendContextDeltaAsync(scope.Key, revision, current.Title, current.Summary, actorId, updatedAt, request.Revision);
		return await MaterializeContextRowAsync(scope, (await FetchContextRowAsync(scope.Key))!, revision);
	}

	public async Task<MaterializedContextTermRevision> MaterializeContextTermRevisionAsync(MaterializeContextTermRevisionRequest request)
	{
		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var term = JavaScriptWhiteSpace.Trim(request.Term ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		var head = await GetContextTermHeadAsync(scope.Key, term)
			?? throw new ContextRevisionError(scope.Key, "term-not-found", $"Context term not found: {request.Term}", null, request.Term);
		return await MaterializeContextTermHeadAsync(scope, head, request.Revision);
	}

	public async Task<MaterializedContextTermRevision> RestoreContextTermRevisionAsync(string actorSubject, RestoreContextTermRevisionRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var scope = await ResolveContextScopeAsync(request.ScopeRef);
		var term = JavaScriptWhiteSpace.Trim(request.Term ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')"));
		var current = await GetContextTermHeadAsync(scope.Key, term)
			?? throw new ContextRevisionError(scope.Key, "term-not-found", $"Context term not found: {term}", null, term);
		AssertContextTermHead(scope.Key, term, current.Record, request.ExpectedRevision, request.ExpectedContentHash);
		var source = await MaterializeContextTermHeadAsync(scope, current, request.Revision);
		var revision = current.Record.Revision + 1;
		var hash = ContentHash.ForContextTerm(source.Term, source.Definition, source.Avoid, source.Tombstone);
		var updatedAt = TenantWorkspace.Now();
		var updated = await Execute(
			"""
			UPDATE context_terms SET definition = @definition, avoid_terms = @avoidTerms, revision = @revision, content_hash = @hash, tombstone = @tombstone,
				updated_by = @actorId::uuid, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND context_key = @key AND term = @term AND revision = @expectedRevision AND content_hash = @expectedHash
			""",
			new
			{
				definition = source.Definition, avoidTerms = ContextTermRules.AvoidJson(source.Avoid), revision, hash, tombstone = source.Tombstone, actorId, updatedAt,
				tenantId, key = scope.Key, term, expectedRevision = request.ExpectedRevision, expectedHash = request.ExpectedContentHash,
			});
		if (updated == 0)
		{
			var fresh = await GetContextTermHeadAsync(scope.Key, term)
				?? throw new ContextRevisionError(scope.Key, "term-not-found", $"Context term not found: {term}", null, term);
			throw new ContextTermConflictError(scope.Key, term, fresh.Record.Revision, fresh.Record.ContentHash);
		}

		await AppendContextTermDeltaAsync(scope.Key, term, revision, current, actorId, updatedAt, request.Revision);
		return await MaterializeContextTermHeadAsync(scope, (await GetContextTermHeadAsync(scope.Key, term))!, revision);
	}

	// ---- scopes ----

	private async Task<ContextScope> ResolveContextScopeAsync(string? scopeRef)
	{
		if (string.IsNullOrEmpty(scopeRef) || scopeRef == ContextRpc.DefaultKey)
		{
			return await ResolveDefaultContextScopeAsync();
		}

		var entity = await GetEntityOrThrowAsync(scopeRef);
		if (entity.Kind == "initiative")
		{
			return await CreateInitiativeScopeAsync(entity);
		}

		if (entity.Kind == "project")
		{
			return CreateProjectScope(entity);
		}

		return await CreateInitiativeScopeAsync(await GetOwningInitiativeAsync(entity.Id));
	}

	private async Task<ContextScope> ResolveDefaultContextScopeAsync() =>
		selector is null
			? new ContextScope(ContextRpc.DefaultKey, "default", null, "Shared", ContextRpc.DefaultTitle, ContextRpc.DefaultSummary)
			: CreateProjectScope(await GetEntityOrThrowAsync(projectId));

	private static ContextScope CreateProjectScope(EntityRow project) =>
		new(
			$"{ContextRpc.DefaultKey}:{project.Id}", "project", project.Id, project.Title, $"{project.Title} Context",
			$"Shared glossary of project-specific domain terms and preferred language for {project.Title}.");

	private async Task<ContextScope> CreateInitiativeScopeAsync(EntityRow initiative)
	{
		var key = (await Query<string>(
			"SELECT key FROM contexts WHERE tenant_id = @tenantId AND scope_entity_id = @id::uuid LIMIT 1", new { tenantId, id = initiative.Id })).FirstOrDefault();
		return new ContextScope(
			key ?? initiative.Id, "initiative", initiative.Id, initiative.Title, $"{initiative.Title} Context",
			$"Glossary of initiative-specific domain terms for {initiative.Title}.");
	}

	/// <summary>Walks the structural relations from an entity up to its initiative.</summary>
	private async Task<EntityRow> GetOwningInitiativeAsync(string entityId)
	{
		var currentId = entityId;
		var seen = new HashSet<string> { entityId };
		while (true)
		{
			var parents = await Query<EntityRow>(
				$"""
				SELECT {EntityColumns} FROM relations
				JOIN entities ON entities.tenant_id = relations.tenant_id AND entities.id = relations.from_id
				WHERE relations.tenant_id = @tenantId AND relations.to_id = @currentId::uuid
					AND relations.type IN ('owns', 'records', 'tracks', 'creates', 'decomposes')
				ORDER BY entities.id
				""",
				new { tenantId, currentId });
			if (parents.Count == 0)
			{
				throw new EntityException($"No owning initiative found for {entityId}.");
			}

			if (parents.Count > 1)
			{
				throw new EntityException($"Cannot resolve owning initiative for {entityId} because {currentId} has multiple structural parents.");
			}

			var parent = parents[0];
			if (seen.Contains(parent.Id))
			{
				throw new EntityException($"Cannot resolve owning initiative for {entityId} because the structural graph contains a cycle.");
			}

			if (parent.Kind == "initiative")
			{
				return parent;
			}

			seen.Add(parent.Id);
			currentId = parent.Id;
		}
	}

	private async Task<List<EntityRow>> ListInitiativesAsync() =>
		await Query<EntityRow>(
			$"SELECT {EntityColumns} FROM entities WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.kind = 'initiative' AND entities.tombstone = false ORDER BY entities.id",
			new { tenantId, projectId });

	// ---- context reads ----

	private async Task<ContextRow?> FetchContextRowAsync(string key) =>
		(await Query<ContextRow>($"SELECT {ContextColumns} FROM contexts WHERE tenant_id = @tenantId AND key = @key LIMIT 1", new { tenantId, key })).FirstOrDefault();

	private async Task<ContextRecord> ReadContextRecordAsync(ContextScope scope) =>
		ToContextRecord(await FetchContextRowAsync(scope.Key), scope);

	private async Task<ContextDetails> ReadContextDetailsAsync(ContextScope scope)
	{
		var row = await FetchContextRowAsync(scope.Key);
		var terms = row is null
			? []
			: await Query<ContextTermRow>(
				$"SELECT {ContextTermColumns} FROM context_terms WHERE tenant_id = @tenantId AND context_key = @key AND tombstone = false ORDER BY lower(term), term",
				new { tenantId, key = scope.Key });
		return new ContextDetails(ToContextRecord(row, scope), [.. terms.Select(ToContextTermRecord)]);
	}

	private async Task<int> CountContextTermsAsync(string key) =>
		(await Query<int>("SELECT count(*)::int FROM context_terms WHERE tenant_id = @tenantId AND context_key = @key AND tombstone = false", new { tenantId, key })).Single();

	private async Task<ContextTermHead?> GetContextTermHeadAsync(string key, string term)
	{
		var row = (await Query<ContextTermRow>(
			$"SELECT {ContextTermColumns} FROM context_terms WHERE tenant_id = @tenantId AND context_key = @key AND term = @term LIMIT 1", new { tenantId, key, term })).FirstOrDefault();
		return row is null ? null : new ContextTermHead(ToContextTermRecord(row), row.Tombstone);
	}

	private static ContextRecord ToContextRecord(ContextRow? row, ContextScope scope) =>
		row is null
			? new ContextRecord(null, null, null, null, null, scope.Key, scope.Kind, scope.EntityId, scope.Label, scope.DefaultTitle, scope.DefaultSummary, 0, "", null, null, false)
			: new ContextRecord(
				row.Id, row.Reference, row.ShortReference, row.CreatedBy, row.UpdatedBy, row.Key, scope.Kind, scope.EntityId, scope.Label, row.Title, row.Summary,
				row.Revision ?? 1, row.ContentHash ?? "", row.CreatedAt, row.UpdatedAt, true);

	private static ContextTermRecord ToContextTermRecord(ContextTermRow term) =>
		new(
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
			term.UpdatedAt);

	private static ContextSummary ToContextSummary(ContextRecord context) =>
		new(
			context.Id, context.Reference, context.ShortReference, context.CreatedBy, context.UpdatedBy, context.Key, context.ScopeKind, context.ScopeEntityId,
			context.ScopeLabel, context.Title, context.Revision, context.ContentHash, context.CreatedAt, context.UpdatedAt, context.Exists);

	private static ContextTermSummary ToContextTermSummary(ContextTermRecord term) =>
		new(term.Id, term.Reference, term.ShortReference, term.CreatedBy, term.UpdatedBy, term.Term, term.Avoid, term.Revision, term.ContentHash, term.CreatedAt, term.UpdatedAt);

	// ---- context writes ----

	private async Task<ContextScope> EnsureContextExistsAsync(string? scopeRef, string actorId)
	{
		var scope = await ResolveContextScopeAsync(scopeRef);
		if (await FetchContextRowAsync(scope.Key) is null)
		{
			await InsertContextAsync(scope, scope.DefaultTitle, scope.DefaultSummary, actorId, TenantWorkspace.Now());
		}

		return scope;
	}

	private async Task InsertContextAsync(ContextScope scope, string title, string summary, string actorId, string now)
	{
		var id = Guid.NewGuid().ToString("D");
		var shortReference = await AllocateContextShortReferenceAsync("contexts", "context", id);
		await Execute(
			"""
			INSERT INTO contexts (tenant_id, id, reference, short_reference, key, created_by, updated_by, scope_entity_id, title, summary, revision, content_hash, created_at, updated_at)
			VALUES (@tenantId, @id::uuid, @reference, @shortReference, @key, @actorId::uuid, @actorId::uuid, @scopeEntityId::uuid, @title, @summary, 1, @hash, @now, @now)
			""",
			new
			{
				tenantId, id, reference = CanonicalReference.Encode(ReferenceKind.Context, id), shortReference, key = scope.Key, actorId,
				scopeEntityId = scope.EntityId, title, summary, hash = ContentHash.ForContext(title, summary), now,
			});
		await AppendContextDeltaAsync(scope.Key, 1, title, summary, actorId, now, null);
	}

	private async Task<string> AllocateContextShortReferenceAsync(string table, string kind, string id)
	{
		var baseReference = CanonicalReference.ShortReference(id, kind);
		var reference = baseReference;
		for (var suffix = 2; (await Query<string>($"SELECT id::text FROM {table} WHERE tenant_id = @tenantId AND short_reference = @reference", new { tenantId, reference })).Count > 0; suffix++)
		{
			reference = $"{baseReference}-{suffix}";
		}

		return reference;
	}

	private static void AssertContextTermHead(string key, string term, ContextTermRecord existing, int? expectedRevision, string? expectedHash)
	{
		if (existing.Revision != expectedRevision || existing.ContentHash != expectedHash)
		{
			throw new ContextTermConflictError(key, term, existing.Revision, existing.ContentHash);
		}
	}

	private async Task AppendContextDeltaAsync(string key, int revision, string priorTitle, string priorSummary, string author, string createdAt, int? restoredFromRevision)
	{
		var head = await FetchContextRowAsync(key) ?? throw new EntityException($"Cannot append reverse patch for missing context {key}.");
		var transition = ReverseFieldPatch.Create(
			new JsonObject { ["title"] = head.Title, ["summary"] = head.Summary },
			new JsonObject { ["title"] = priorTitle, ["summary"] = priorSummary },
			ReversePatchRegistry.For(RevisionPatchRecordKind.Context));
		await InsertContextRevisionAsync(key, "context", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Context, head.Id), revision, author, transition, restoredFromRevision, createdAt);
	}

	private async Task AppendContextTermDeltaAsync(string key, string term, int revision, ContextTermHead prior, string author, string createdAt, int? restoredFromRevision)
	{
		var successor = await GetContextTermHeadAsync(key, term) ?? throw new EntityException($"Cannot append reverse patch for missing context term {term}.");
		var transition = ReverseFieldPatch.Create(TermStateOf(successor), TermStateOf(prior), ReversePatchRegistry.For(RevisionPatchRecordKind.ContextTerm));
		await InsertContextRevisionAsync(
			key, "context-term", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.ContextTerm, successor.Record.Id), revision, author, transition, restoredFromRevision, createdAt);
	}

	private async Task InsertContextRevisionAsync(
		string key, string recordKind, string recordKey, int revision, string author, ReverseFieldPatchTransition transition, int? restoredFromRevision, string createdAt) =>
		await Execute(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash, restored_from_revision, created_at)
			VALUES (@id, @tenantId, @revisionProjectId::uuid, @recordKind, @recordKey, @revision, @author, @patchFormat, @reversePatch, @sourceHash, @targetHash, @restoredFromRevision, @createdAt)
			""",
			new
			{
				id = Guid.NewGuid().ToString("D"),
				tenantId,
				revisionProjectId = await ResolveContextProjectIdAsync(key),
				recordKind,
				recordKey,
				revision,
				author,
				patchFormat = transition.PatchFormat,
				reversePatch = transition.ReversePatch,
				sourceHash = Convert.FromHexString(transition.SourceHash),
				targetHash = Convert.FromHexString(transition.TargetHash),
				restoredFromRevision,
				createdAt,
			});

	private static JsonObject TermStateOf(ContextTermHead head) =>
		new()
		{
			["term"] = head.Record.Term,
			["definition"] = head.Record.Definition,
			["avoid"] = new JsonArray([.. head.Record.Avoid.Select(item => (JsonNode?)JsonValue.Create(item))]),
			["tombstone"] = head.Tombstone,
		};

	/// <summary>The project of a glossary: the project of its scope entity, the project of the key for a project glossary, or the migrated project of the shared glossary.</summary>
	private async Task<string> ResolveContextProjectIdAsync(string key)
	{
		var scoped = (await Query<string?>(
			"""
			SELECT scope.project_id::text FROM contexts AS context
			LEFT JOIN entities AS scope ON scope.tenant_id = context.tenant_id AND scope.id = context.scope_entity_id
			WHERE context.tenant_id = @tenantId AND context.key = @key
			""",
			new { tenantId, key })).FirstOrDefault();
		if (scoped is not null)
		{
			return scoped;
		}

		if (key == ContextRpc.DefaultKey)
		{
			return StableIdentity.DeriveEntity(ReferenceKind.Project, "PROJ0").StableId;
		}

		if (key.StartsWith($"{ContextRpc.DefaultKey}:", StringComparison.Ordinal))
		{
			return (await GetEntityOrThrowAsync(key[(ContextRpc.DefaultKey.Length + 1)..])).Id;
		}

		throw new EntityException($"Cannot resolve project for context {key}.");
	}

	// ---- revision chains ----

	private async Task<List<RevisionRow>> ReadContextRevisionRowsAsync(string key, string recordKind, string recordKey) =>
		await Query<RevisionRow>(
			"""
			SELECT id::text AS Id, revision AS Revision, author AS Author, created_at AS CreatedAt, patch_format AS PatchFormat, reverse_patch AS ReversePatch,
				source_hash AS SourceHash, target_hash AS TargetHash, restored_from_revision AS RestoredFromRevision
			FROM revision_entries
			WHERE tenant_id = @tenantId AND project_id = @revisionProjectId::uuid AND record_kind = @recordKind AND record_key = @recordKey
			ORDER BY revision DESC
			""",
			new { tenantId, revisionProjectId = await ResolveContextProjectIdAsync(key), recordKind, recordKey });

	private async Task<MaterializedContextRevision> MaterializeContextRowAsync(ContextScope scope, ContextRow head, int targetRevision)
	{
		var patches = await ReadContextRevisionRowsAsync(scope.Key, "context", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.Context, head.Id));
		var (state, author, createdAt, target) = WalkContextChain(
			$"context {head.Key}", new JsonObject { ["title"] = head.Title, ["summary"] = head.Summary }, head.Revision ?? 1, head.CreatedAt, patches, targetRevision,
			ReversePatchRegistry.For(RevisionPatchRecordKind.Context), (message, headRevision) => new ContextRevisionError(head.Key, ChainReason(message), message, headRevision));
		return new MaterializedContextRevision(
			head.Key, targetRevision, head.Revision ?? 1, state["title"]!.GetValue<string>(), state["summary"]!.GetValue<string>(), author, createdAt, target?.RestoredFromRevision);
	}

	private async Task<MaterializedContextTermRevision> MaterializeContextTermHeadAsync(ContextScope scope, ContextTermHead head, int targetRevision)
	{
		var patches = await ReadContextRevisionRowsAsync(scope.Key, "context-term", RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.ContextTerm, head.Record.Id));
		var (state, author, createdAt, target) = WalkContextChain(
			$"context term {head.Record.Term} in {scope.Key}", TermStateOf(head), head.Record.Revision, head.Record.CreatedAt, patches, targetRevision,
			ReversePatchRegistry.For(RevisionPatchRecordKind.ContextTerm),
			(message, headRevision) => new ContextRevisionError(scope.Key, ChainReason(message), message, headRevision, head.Record.Term));
		return new MaterializedContextTermRevision(
			head.Record.Id, scope.Key, state["term"]!.GetValue<string>(), targetRevision, head.Record.Revision, state["definition"]!.GetValue<string>(),
			[.. state["avoid"]!.AsArray().Select(item => item!.GetValue<string>())], state["tombstone"]!.GetValue<bool>(), author, createdAt, target?.RestoredFromRevision);
	}

	private static string ChainReason(string message) => message.StartsWith("Broken", StringComparison.Ordinal) ? "broken-chain" : "revision-out-of-range";

	private static (JsonObject State, string Author, string CreatedAt, RevisionRow? Target) WalkContextChain(
		string label, JsonObject headState, int headRevision, string headCreatedAt, List<RevisionRow> patches, int targetRevision,
		IReadOnlyList<ReversePatchField> registry, Func<string, int, Exception> createError)
	{
		if (targetRevision < 1)
		{
			throw createError($"Revision {targetRevision} is out of range for {label}: revision must be >= 1.", headRevision);
		}

		if (targetRevision > headRevision)
		{
			throw createError($"Revision {targetRevision} is out of range for {label}: head is at revision {headRevision}.", headRevision);
		}

		var byRevision = patches.ToDictionary(patch => patch.Revision);
		var state = headState;
		for (var revision = headRevision; revision > targetRevision; revision--)
		{
			if (!byRevision.TryGetValue(revision, out var patch))
			{
				throw createError($"Broken delta chain for {label}: delta for revision {revision} is missing.", headRevision);
			}

			state = ApplyPatch(state, patch, registry);
		}

		byRevision.TryGetValue(targetRevision, out var target);
		if (targetRevision > 1 && target is null)
		{
			throw createError($"Broken delta chain for {label}: delta for revision {targetRevision} is missing.", headRevision);
		}

		return (state, target?.Author ?? "system", target?.CreatedAt ?? headCreatedAt, target);
	}
}
