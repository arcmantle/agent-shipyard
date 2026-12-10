using System.Text.Json;
using System.Text.Json.Nodes;
using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Workspaces;

namespace AgentLogbook.Storage.Postgres.Entities;

internal sealed partial class EntitySession
{
	private sealed class IssueBreakdownDraftRow
	{
		public string Id { get; init; } = "";

		public string TargetId { get; init; } = "";

		public string Status { get; init; } = "";

		public string SnapshotJson { get; init; } = "";

		public string? ApprovedAt { get; init; }

		public string CreatedIssueReferences { get; init; } = "[]";
	}

	public async Task<IssueBreakdownDraft> CreateIssueBreakdownDraftAsync(string actorSubject, CreateIssueBreakdownDraftRequest request)
	{
		await UpsertUserAsync(actorSubject);
		var targetSelector = request.TargetId ?? "undefined";
		await AssertSelectedProjectEntityAsync(targetSelector, includeTombstone: false);
		var target = await GetEntityOrThrowAsync(targetSelector);
		if (target.Kind is not ("initiative" or "userStory"))
		{
			throw new EntityException($"Issue-breakdown draft target must be an initiative or user story: {targetSelector}");
		}

		var issues = request.Issues ?? throw new EntityException("input.issues is not iterable");
		if (issues.Count == 0)
		{
			throw new EntityException("Issue-breakdown input must have a non-empty issues array.");
		}

		if (IssueBreakdownInput.FindInvalidIssue(issues) is { } invalid)
		{
			throw new EntityException($"Issue-breakdown input has an invalid issue at index {invalid}.");
		}

		var digest = IssueBreakdownDigest.Compute(target.Id, target.Reference, issues);
		var snapshot = new JsonObject { ["targetId"] = target.Id, ["targetReference"] = target.Reference, ["issues"] = issues.DeepClone(), ["snapshotDigest"] = digest };
		var id = Guid.NewGuid().ToString("D");
		var now = TenantWorkspace.Now();
		await Execute(
			"UPDATE issue_breakdown_drafts SET status = 'superseded', updated_at = @now WHERE tenant_id = @tenantId AND target_id = @targetId::uuid AND status = 'active'",
			new { tenantId, targetId = target.Id, now });
		await Execute(
			"""
			INSERT INTO issue_breakdown_drafts (tenant_id, id, target_id, status, snapshot_json, snapshot_digest, created_at, updated_at)
			VALUES (@tenantId, @id::uuid, @targetId::uuid, 'active', @snapshotJson, @digest, @now, @now)
			""",
			new { tenantId, id, targetId = target.Id, snapshotJson = snapshot.ToJsonString(), digest, now });
		return new IssueBreakdownDraft(id, "active", null, [], target.Id, target.Reference, (JsonArray)snapshot["issues"]!, digest);
	}

	public Task<IssueBreakdownDraft> GetIssueBreakdownDraftAsync(string? draftId) =>
		ReadIssueBreakdownDraftAsync("id = @key::uuid", draftId ?? "undefined");

	public Task<IssueBreakdownDraft> GetLatestIssueBreakdownDraftAsync(string? targetId) =>
		ReadIssueBreakdownDraftAsync("target_id = @key::uuid AND status = 'active'", targetId ?? "undefined");

	public async Task<IssueBreakdownApprovalResult> ApproveIssueBreakdownDraftAsync(string actorSubject, ApproveIssueBreakdownDraftRequest request)
	{
		var actorId = await UpsertUserAsync(actorSubject);
		var draft = await ReadIssueBreakdownDraftAsync("id = @key::uuid", request.DraftId ?? "undefined");
		if (draft.Status == "approved" && draft.SnapshotDigest == request.SnapshotDigest)
		{
			return new IssueBreakdownApprovalResult("approved", draft.TargetReference, draft.CreatedIssueReferences, null);
		}

		if (draft.SnapshotDigest != request.SnapshotDigest || draft.Status == "superseded")
		{
			var current = draft.Status == "approved" ? draft : await ReadIssueBreakdownDraftAsync("target_id = @key::uuid AND status = 'active'", draft.TargetId);
			return new IssueBreakdownApprovalResult("stale", null, null, current);
		}

		var issueIds = new Dictionary<string, string>(StringComparer.Ordinal);
		var created = new List<string>();
		var issues = draft.Issues.Select(node => node as JsonObject ?? throw new EntityException("Issue-breakdown draft contains an invalid issue.")).ToList();
		foreach (var issue in issues)
		{
			var key = Text(issue, "key");
			if (issueIds.ContainsKey(key))
			{
				throw new EntityException($"Issue-breakdown draft contains duplicate issue key: {key}");
			}

			var parentKey = OptionalText(issue, "parentKey");
			var parentId = parentKey is null ? draft.TargetId : issueIds.GetValueOrDefault(parentKey);
			if (parentId is null)
			{
				throw new EntityException($"Issue-breakdown draft contains an unknown parent key: {parentKey}");
			}

			var entity = await CreateAsync(
				actorSubject, new CreateEntityRequest { Kind = "issue", Title = Text(issue, "title"), ParentId = parentId, Body = FormatIssueBody(issue) });
			issueIds[key] = entity.Id;
			created.Add(entity.Reference);
		}

		foreach (var issue in issues)
		{
			foreach (var entryId in TextList(issue, "planEntryIds"))
			{
				await LinkPlanEntryEntityAsync(actorSubject, new PlanEntryLinkRequest(entryId, issueIds[Text(issue, "key")]));
			}
		}

		foreach (var issue in issues)
		{
			var key = Text(issue, "key");
			foreach (var relation in (issue["relationReferences"] as JsonArray ?? []).OfType<JsonObject>())
			{
				var targetKey = OptionalText(relation, "targetKey");
				var targetId = targetKey is not null ? issueIds.GetValueOrDefault(targetKey) : OptionalText(relation, "targetId") ?? OptionalText(relation, "targetReference");
				if (string.IsNullOrEmpty(targetId))
				{
					throw new EntityException($"Issue-breakdown draft contains an unresolved relation target for {key}");
				}

				await LinkCoreAsync(actorId, new RelationRequest(issueIds[key], targetId, Text(relation, "relationType")));
			}
		}

		var approvedAt = TenantWorkspace.Now();
		await Execute(
			"""
			UPDATE issue_breakdown_drafts SET status = 'approved', approved_at = @approvedAt, created_issue_references = @references, updated_at = @approvedAt
			WHERE tenant_id = @tenantId AND id = @id::uuid
			""",
			new { tenantId, id = draft.Id, approvedAt, references = JsonSerializer.Serialize(created) });
		return new IssueBreakdownApprovalResult("approved", draft.TargetReference, created, null);
	}

	private async Task<IssueBreakdownDraft> ReadIssueBreakdownDraftAsync(string predicate, string key)
	{
		var row = Guid.TryParse(key, out _)
			? (await Query<IssueBreakdownDraftRow>(
				$"""
				SELECT id::text AS Id, target_id::text AS TargetId, status AS Status, snapshot_json AS SnapshotJson, approved_at AS ApprovedAt,
					created_issue_references AS CreatedIssueReferences
				FROM issue_breakdown_drafts WHERE tenant_id = @tenantId AND {predicate} ORDER BY created_at DESC LIMIT 1
				""",
				new { tenantId, key })).FirstOrDefault()
			: null;
		if (row is null)
		{
			throw new EntityException("Issue-breakdown draft not found.");
		}

		await AssertSelectedProjectEntityAsync(row.TargetId, includeTombstone: false);
		try
		{
			var snapshot = JsonNode.Parse(row.SnapshotJson)!.AsObject();
			return new IssueBreakdownDraft(
				row.Id, row.Status, row.ApprovedAt, JsonSerializer.Deserialize<List<string>>(row.CreatedIssueReferences)!,
				snapshot["targetId"]!.GetValue<string>(), snapshot["targetReference"]!.GetValue<string>(), snapshot["issues"]!.AsArray(), snapshot["snapshotDigest"]!.GetValue<string>());
		}
		catch (Exception exception) when (exception is JsonException or InvalidOperationException or NullReferenceException)
		{
			throw new EntityException($"Issue-breakdown draft contains malformed JSON: {row.Id}");
		}
	}

	private static string Text(JsonObject source, string name) =>
		OptionalText(source, name) ?? throw new EntityException($"Issue-breakdown draft contains an issue without {name}.");

	private static string? OptionalText(JsonObject source, string name) =>
		source[name] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

	private static IEnumerable<string> TextList(JsonObject source, string name) =>
		source[name] is JsonArray array ? array.Select(node => node?.GetValue<string>() ?? "") : [];

	private static string FormatIssueBody(JsonObject issue) =>
		string.Join(
			"\n",
			new[] { "## Work Mode", "", Text(issue, "workMode"), "", "## Outcome", "", Text(issue, "outcome"), "", "## Scope", "" }
				.Concat(TextList(issue, "scope").Select(item => $"- {item}"))
				.Concat(["", "## Acceptance Criteria", ""])
				.Concat(TextList(issue, "acceptanceCriteria").Select(item => $"- {item}")));
}
