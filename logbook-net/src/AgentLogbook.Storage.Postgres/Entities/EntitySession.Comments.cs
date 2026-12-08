using System.Buffers.Text;
using System.Text;
using System.Text.Json;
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
	private const string IssueCommentColumns =
		"issue_comments.id::text AS Id, issue_comments.reference AS Reference, issue_comments.short_reference AS ShortReference, issue_comments.issue_id::text AS IssueId, " +
		"issue_comments.created_by::text AS CreatedBy, issue_comments.updated_by::text AS UpdatedBy, issue_comments.body AS Body, issue_comments.tombstone AS Tombstone, " +
		"issue_comments.revision AS Revision, issue_comments.content_hash AS ContentHash, issue_comments.created_at AS CreatedAt, issue_comments.updated_at AS UpdatedAt";

	private sealed class IssueCommentRow
	{
		public string Id { get; init; } = "";

		public string Reference { get; init; } = "";

		public string ShortReference { get; init; } = "";

		public string IssueId { get; init; } = "";

		public string CreatedBy { get; init; } = "";

		public string UpdatedBy { get; init; } = "";

		public string Body { get; init; } = "";

		public bool Tombstone { get; init; }

		public int Revision { get; init; }

		public string ContentHash { get; init; } = "";

		public string CreatedAt { get; init; } = "";

		public string UpdatedAt { get; init; } = "";

		public IssueCommentRecord ToRecord(IReadOnlyList<string> referencedIssueIds) => new(
			Id, Reference, ShortReference, IssueId, CreatedBy, UpdatedBy, Tombstone ? null : Body, referencedIssueIds, Tombstone, Revision, ContentHash, CreatedAt, UpdatedAt);
	}

	private sealed record IssueCommentState(string Body, IReadOnlyList<string> ReferencedIssueIds, bool Tombstone);

	public async Task<IssueCommentSummary> CreateIssueCommentAsync(string actorSubject, CreateIssueCommentRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var issueId = await GetProjectIssueIdOrThrowAsync(request.IssueId ?? "undefined");
		var body = request.Body ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')");
		if (JavaScriptWhiteSpace.Trim(body).Length == 0)
		{
			throw new EntityException("Issue comment body must not be empty.");
		}

		var referencedIssueIds = await ValidateReferencedIssueIdsOfCommentAsync(request.ReferencedIssueIds ?? []);
		var id = Guid.NewGuid().ToString("D");
		var reference = CanonicalReference.Encode(ReferenceKind.IssueComment, id);
		var shortReference = await AllocateIssueCommentShortReferenceAsync(id);
		var createdAt = TenantWorkspace.Now();
		var state = new IssueCommentState(body, referencedIssueIds, false);
		var contentHash = HashOf(state);
		await Execute(
			"""
			INSERT INTO issue_comments (tenant_id, id, reference, short_reference, issue_id, created_by, updated_by, body, revision, content_hash, tombstone, created_at, updated_at)
			VALUES (@tenantId, @id::uuid, @reference, @shortReference, @issueId::uuid, @actorId::uuid, @actorId::uuid, @body, 1, @contentHash, false, @createdAt, @createdAt)
			""",
			new { tenantId, id, reference, shortReference, issueId, actorId, body, contentHash, createdAt });
		await ReplaceIssueCommentReferencesAsync(id, referencedIssueIds);
		await AppendIssueCommentDeltaAsync(id, 1, state, state, actorId, createdAt);
		return new IssueCommentSummary(id, reference, shortReference, issueId, actorId, actorId, referencedIssueIds, false, 1, contentHash, createdAt, createdAt);
	}

	public async Task<IssueCommentRecord> UpdateIssueCommentAsync(string actorSubject, UpdateIssueCommentRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var commentId = request.CommentId ?? "undefined";
		var existing = await GetProjectIssueCommentOrThrowAsync(commentId);
		if (existing.Tombstone)
		{
			throw new EntityException($"Issue comment not found: {commentId}");
		}

		AssertIssueCommentHead(existing, request.ExpectedRevision, request.ExpectedContentHash);
		var body = request.Body ?? throw new EntityException("Cannot read properties of undefined (reading 'trim')");
		if (JavaScriptWhiteSpace.Trim(body).Length == 0)
		{
			throw new EntityException("Issue comment body must not be empty.");
		}

		var existingReferences = await ListIssueCommentReferencesAsync(existing.Id);
		var referencedIssueIds = request.ReferencedIssueIds is null ? existingReferences : await ValidateReferencedIssueIdsOfCommentAsync(request.ReferencedIssueIds);
		var updatedAt = TenantWorkspace.Now();
		var successor = new IssueCommentState(body, referencedIssueIds, false);
		var revision = existing.Revision + 1;
		var contentHash = HashOf(successor);
		var changed = await Execute(
			"""
			UPDATE issue_comments SET body = @body, updated_by = @actorId::uuid, revision = @revision, content_hash = @contentHash, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash AND tombstone = false
			""",
			new { tenantId, id = existing.Id, body, actorId, revision, contentHash, updatedAt, expectedRevision = request.ExpectedRevision, expectedContentHash = request.ExpectedContentHash });
		if (changed == 0)
		{
			throw await IssueCommentConflictAsync(commentId);
		}

		await ReplaceIssueCommentReferencesAsync(existing.Id, referencedIssueIds);
		await AppendIssueCommentDeltaAsync(existing.Id, revision, successor, new IssueCommentState(existing.Body, existingReferences, false), actorId, updatedAt);
		return new IssueCommentRecord(
			existing.Id, existing.Reference, existing.ShortReference, existing.IssueId, existing.CreatedBy, actorId, body, referencedIssueIds, false, revision, contentHash,
			existing.CreatedAt, updatedAt);
	}

	public async Task<IssueCommentRecord> DeleteIssueCommentAsync(string actorSubject, DeleteIssueCommentRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var commentId = request.CommentId ?? "undefined";
		var existing = await GetProjectIssueCommentOrThrowAsync(commentId);
		if (existing.Tombstone)
		{
			throw new EntityException($"Issue comment not found: {commentId}");
		}

		AssertIssueCommentHead(existing, request.ExpectedRevision, request.ExpectedContentHash);
		var referencedIssueIds = await ListIssueCommentReferencesAsync(existing.Id);
		var updatedAt = TenantWorkspace.Now();
		var successor = new IssueCommentState(existing.Body, referencedIssueIds, true);
		var revision = existing.Revision + 1;
		var contentHash = HashOf(successor);
		var changed = await Execute(
			"""
			UPDATE issue_comments SET updated_by = @actorId::uuid, revision = @revision, content_hash = @contentHash, tombstone = true, updated_at = @updatedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid AND revision = @expectedRevision AND content_hash = @expectedContentHash AND tombstone = false
			""",
			new { tenantId, id = existing.Id, actorId, revision, contentHash, updatedAt, expectedRevision = request.ExpectedRevision, expectedContentHash = request.ExpectedContentHash });
		if (changed == 0)
		{
			throw await IssueCommentConflictAsync(commentId);
		}

		await AppendIssueCommentDeltaAsync(existing.Id, revision, successor, successor with { Tombstone = false }, actorId, updatedAt);
		return new IssueCommentRecord(
			existing.Id, existing.Reference, existing.ShortReference, existing.IssueId, existing.CreatedBy, actorId, null, referencedIssueIds, true, revision, contentHash,
			existing.CreatedAt, updatedAt);
	}

	public async Task<IssueCommentPage> ListIssueCommentsAsync(ListIssueCommentsRequest request)
	{
		var requested = request.IssueId ?? "undefined";
		var issueId = await FindProjectIssueIdAsync(requested) ?? throw new EntityException($"Entity not found: {requested}");
		var cursor = string.IsNullOrEmpty(request.Before) ? ((string CreatedAt, string Reference)?)null : DecodeIssueCommentCursor(request.Before);
		var before = cursor is null ? "" : "AND (created_at < @cursorCreatedAt OR (created_at = @cursorCreatedAt AND reference < @cursorReference))";
		var parameters = new { tenantId, issueId, cursorCreatedAt = cursor?.CreatedAt, cursorReference = cursor?.Reference };
		var all = request.All == true;
		var total = (await Query<long>("SELECT count(*) FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = @issueId::uuid", parameters))[0];
		var available = (await Query<long>($"SELECT count(*) FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = @issueId::uuid {before}", parameters))[0];
		var rows = all
			? await Query<IssueCommentRow>(
				$"SELECT {IssueCommentColumns} FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = @issueId::uuid {before} ORDER BY created_at ASC, reference ASC", parameters)
			: await Query<IssueCommentRow>(
				$"""
				SELECT * FROM (
					SELECT {IssueCommentColumns} FROM issue_comments WHERE tenant_id = @tenantId AND issue_id = @issueId::uuid {before}
					ORDER BY created_at DESC, reference DESC LIMIT {IssueCommentRpc.PageSize}
				) AS page ORDER BY CreatedAt ASC, Reference ASC
				""", parameters);
		var references = new Dictionary<string, List<string>>();
		if (rows.Count > 0)
		{
			var found = await Query<(string CommentId, string IssueId)>(
				"""
				SELECT comment_id::text AS CommentId, issue_id::text AS IssueId FROM issue_comment_references
				WHERE tenant_id = @tenantId AND comment_id = ANY(@ids::uuid[]) ORDER BY comment_id, position
				""",
				new { tenantId, ids = rows.Select(row => row.Id).ToArray() });
			foreach (var (commentId, referenced) in found)
			{
				if (!references.TryGetValue(commentId, out var list))
				{
					references[commentId] = list = [];
				}

				list.Add(referenced);
			}
		}

		var comments = rows.Select(row => row.ToRecord(references.TryGetValue(row.Id, out var list) ? list : [])).ToList();
		var userIds = comments.SelectMany(comment => new[] { comment.CreatedBy, comment.UpdatedBy }).ToHashSet();
		var users = (await ListUsersAsync()).Where(user => userIds.Contains(user.Id)).ToList();
		var nextBefore = !all && comments.Count > 0 && available > comments.Count ? EncodeIssueCommentCursor(comments[0].CreatedAt, comments[0].Reference) : null;
		return new IssueCommentPage(comments, users, (int)total, nextBefore);
	}

	public async Task<IReadOnlyList<IssueCommentHistoryEntry>> ListIssueCommentHistoryAsync(string? requestedCommentId)
	{
		var comment = await FindProjectIssueCommentAsync(requestedCommentId ?? "undefined");
		if (comment is null)
		{
			return [];
		}

		var headState = new IssueCommentState(comment.Body, await ListIssueCommentReferencesAsync(comment.Id), comment.Tombstone);
		var patches = await Query<RevisionRow>(
			"""
			SELECT id::text AS Id, revision AS Revision, author AS Author, created_at AS CreatedAt, patch_format AS PatchFormat, reverse_patch AS ReversePatch,
				source_hash AS SourceHash, target_hash AS TargetHash, restored_from_revision AS RestoredFromRevision
			FROM revision_entries
			WHERE tenant_id = @tenantId AND project_id = @projectId::uuid AND record_kind = 'issue-comment' AND record_key = @recordKey
			ORDER BY revision
			""",
			new { tenantId, projectId, recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, comment.Id) });
		var patchByRevision = patches.ToDictionary(patch => patch.Revision);
		var registry = ReversePatchRegistry.For(RevisionPatchRecordKind.IssueComment);
		var history = new List<IssueCommentHistoryEntry>();
		foreach (var patch in patches)
		{
			var state = JsonOf(headState);
			for (var revision = comment.Revision; revision > patch.Revision; revision--)
			{
				if (!patchByRevision.TryGetValue(revision, out var step))
				{
					throw new EntityException($"Broken delta chain for issue comment: delta for revision {revision} is missing.");
				}

				state = ApplyPatch(state, step, registry);
			}

			history.Add(new IssueCommentHistoryEntry(
				comment.Id, patch.Revision, comment.Revision, state["body"]!.GetValue<string>(),
				[.. state["referencedIssueIds"]!.AsArray().Select(node => node!.GetValue<string>())], state["tombstone"]!.GetValue<bool>(),
				patch.Author, patch.CreatedAt, patch.RestoredFromRevision));
		}

		return history;
	}

	/// <summary>The newest page of the comments of an issue of the selected project, for an issue detail read.</summary>
	private async Task<IssueCommentPage> ReadIssueCommentPageAsync(string issueId) => await ListIssueCommentsAsync(new ListIssueCommentsRequest { IssueId = issueId });

	private async Task<string?> FindProjectIssueIdAsync(string issueId) =>
		(await Query<string>(
			"""
			SELECT entities.id::text FROM entities
			WHERE entities.tenant_id = @tenantId AND entities.project_id = @projectId::uuid AND entities.kind = 'issue' AND entities.tombstone = false
				AND (entities.id::text = @issueId OR entities.reference = @issueId)
			""",
			new { tenantId, projectId, issueId })).FirstOrDefault();

	private async Task<string> GetProjectIssueIdOrThrowAsync(string issueId) =>
		await FindProjectIssueIdAsync(issueId) ?? throw new EntityException($"Entity not found: {issueId}");

	private async Task<IssueCommentRow?> FindProjectIssueCommentAsync(string commentId) =>
		(await Query<IssueCommentRow>(
			$"""
			SELECT {IssueCommentColumns}
			FROM issue_comments
			JOIN entities AS issue ON issue.tenant_id = issue_comments.tenant_id AND issue.id = issue_comments.issue_id
			WHERE issue_comments.tenant_id = @tenantId AND issue.project_id = @projectId::uuid
				AND (issue_comments.id::text = @commentId OR issue_comments.reference = @commentId OR issue_comments.short_reference = @commentId)
			""",
			new { tenantId, projectId, commentId })).FirstOrDefault();

	private async Task<IssueCommentRow> GetProjectIssueCommentOrThrowAsync(string commentId) =>
		await FindProjectIssueCommentAsync(commentId) ?? throw new EntityException($"Issue comment not found: {commentId}");

	private async Task<IReadOnlyList<string>> ValidateReferencedIssueIdsOfCommentAsync(IReadOnlyList<string> referencedIssueIds)
	{
		var deduplicated = referencedIssueIds.Distinct(StringComparer.Ordinal).ToList();
		foreach (var issueId in deduplicated)
		{
			await GetProjectIssueIdOrThrowAsync(issueId);
		}

		return deduplicated;
	}

	private async Task<IReadOnlyList<string>> ListIssueCommentReferencesAsync(string commentId) =>
		await Query<string>(
			"SELECT issue_id::text FROM issue_comment_references WHERE tenant_id = @tenantId AND comment_id = @commentId::uuid ORDER BY position", new { tenantId, commentId });

	private async Task ReplaceIssueCommentReferencesAsync(string commentId, IReadOnlyList<string> issueIds)
	{
		await Execute("DELETE FROM issue_comment_references WHERE tenant_id = @tenantId AND comment_id = @commentId::uuid", new { tenantId, commentId });
		for (var position = 0; position < issueIds.Count; position++)
		{
			await Execute(
				"INSERT INTO issue_comment_references (tenant_id, comment_id, issue_id, position) VALUES (@tenantId, @commentId::uuid, @issueId::uuid, @position)",
				new { tenantId, commentId, issueId = issueIds[position], position });
		}
	}

	private async Task<IssueCommentConflictError> IssueCommentConflictAsync(string commentId)
	{
		var current = await GetProjectIssueCommentOrThrowAsync(commentId);
		return new IssueCommentConflictError(current.Id, current.Revision, current.ContentHash);
	}

	private static void AssertIssueCommentHead(IssueCommentRow existing, int? expectedRevision, string? expectedContentHash)
	{
		if (existing.Revision != expectedRevision || existing.ContentHash != expectedContentHash)
		{
			throw new IssueCommentConflictError(existing.Id, existing.Revision, existing.ContentHash);
		}
	}

	private static string HashOf(IssueCommentState state) => ContentHash.ForIssueComment(state.Body, state.ReferencedIssueIds, state.Tombstone);

	private static JsonObject JsonOf(IssueCommentState state) =>
		new()
		{
			["body"] = state.Body,
			["referencedIssueIds"] = new JsonArray([.. state.ReferencedIssueIds.Select(id => (JsonNode?)JsonValue.Create(id))]),
			["tombstone"] = state.Tombstone,
		};

	private async Task AppendIssueCommentDeltaAsync(string commentId, int revision, IssueCommentState successor, IssueCommentState predecessor, string author, string createdAt)
	{
		var transition = ReverseFieldPatch.Create(JsonOf(successor), JsonOf(predecessor), ReversePatchRegistry.For(RevisionPatchRecordKind.IssueComment));
		await Execute(
			"""
			INSERT INTO revision_entries (id, tenant_id, project_id, record_kind, record_key, revision, author, patch_format, reverse_patch, source_hash, target_hash, restored_from_revision, created_at)
			VALUES (@id, @tenantId, @projectId::uuid, 'issue-comment', @recordKey, @revision, @author, @patchFormat, @reversePatch, @sourceHash, @targetHash, NULL, @createdAt)
			""",
			new
			{
				id = Guid.NewGuid().ToString("D"),
				tenantId,
				projectId,
				recordKey = RevisionPatchRecordKey.Encode(RevisionPatchRecordKind.IssueComment, commentId),
				revision,
				author,
				patchFormat = transition.PatchFormat,
				reversePatch = transition.ReversePatch,
				sourceHash = Convert.FromHexString(transition.SourceHash),
				targetHash = Convert.FromHexString(transition.TargetHash),
				createdAt,
			});
	}

	private async Task<string> AllocateIssueCommentShortReferenceAsync(string id)
	{
		var baseReference = CanonicalReference.ShortReference(id, "issueComment");
		var reference = baseReference;
		for (var suffix = 2; (await Query<string>("SELECT id::text FROM issue_comments WHERE tenant_id = @tenantId AND short_reference = @reference", new { tenantId, reference })).Count > 0; suffix++)
		{
			reference = $"{baseReference}-{suffix}";
		}

		return reference;
	}

	private static string EncodeIssueCommentCursor(string createdAt, string reference) =>
		Base64Url.EncodeToString(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Dictionary<string, string> { ["createdAt"] = createdAt, ["reference"] = reference })));

	private static (string CreatedAt, string Reference) DecodeIssueCommentCursor(string value)
	{
		try
		{
			using var document = JsonDocument.Parse(Base64Url.DecodeFromChars(value));
			if (document.RootElement.ValueKind == JsonValueKind.Object
				&& document.RootElement.TryGetProperty("createdAt", out var createdAt) && createdAt.ValueKind == JsonValueKind.String
				&& document.RootElement.TryGetProperty("reference", out var reference) && reference.ValueKind == JsonValueKind.String)
			{
				return (createdAt.GetString()!, reference.GetString()!);
			}
		}
		catch (Exception exception) when (exception is JsonException or FormatException)
		{
		}

		throw new EntityException("Invalid issue comment cursor.");
	}
}
