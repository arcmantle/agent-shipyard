using System.Text.Json.Nodes;

namespace AgentLogbook.Mcp.CodeMode;

/// <summary>Metadata for one domain namespace exposed under <c>logbook.*</c> in Code Mode.</summary>
public sealed record CodeModeNamespaceInfo(
	string Namespace,
	string Description);

/// <summary>Catalog definition for one <c>logbook.&lt;namespace&gt;.&lt;method&gt;</c> operation.</summary>
public sealed record CodeModeApiOperation(
	string Namespace,
	string Method,
	string Mode,
	string ClassicTool,
	string Summary,
	string Signature,
	string? InputType,
	string OutputType,
	IReadOnlyList<string> SharedTypeNames)
{
	public string Operation => $"{Namespace}.{Method}";
}

/// <summary>
/// Canonical catalog of domain-grouped <c>logbook.*</c> operations for Code Mode.
/// Provides structured discovery for <c>search_api</c> and operation metadata for <c>run_code_read</c> and <c>run_code_write</c>.
/// </summary>
public static class CodeModeApiCatalog
{
	public const string ModeRead = "read";
	public const string ModeWrite = "write";
	public const string ModeAll = "all";

	public static IReadOnlyList<CodeModeNamespaceInfo> Namespaces { get; } =
	[
		new("entities", "Entities, comments, breakdowns, next work, bundles, project groups, settings, tenants, Asana."),
		new("plans", "Plan previews, confirmation, entries, and entity links."),
		new("context", "Glossaries, context terms, search, and conflicts."),
		new("relations", "Relation queries, links, and unlinks."),
		new("instructions", "Instruction retrieval, inspection, updates, fragments, resets."),
		new("orchestration", "Orchestration runs and sub-runs."),
	];

	private static readonly Dictionary<string, (string Declaration, string[] Dependencies)> SharedTypeDefinitions = new(StringComparer.Ordinal)
	{
		["EntityKind"] = (
			"""type EntityKind = "project" | "epic" | "version" | "initiative" | "prd" | "userStory" | "issue" | "adr" | "debt" | "handoff" | "plan";""",
			[]),
		["EntityStatus"] = (
			"""type EntityStatus = "todo" | "in-progress" | "blocked" | "deferred" | "done" | "draft" | "active" | "paused" | "ready" | "approved" | "superseded" | "current" | "archived" | "open" | "resolved";""",
			[]),
		["EntitySummary"] = (
			"""interface EntitySummary { id: string; reference: string; shortReference: string; createdBy: string; updatedBy: string; kind: EntityKind; title: string; status: EntityStatus; category: string | null; priority: string | null; type: string | null; revision: number; contentHash: string; createdAt: string; updatedAt: string; }""",
			["EntityKind", "EntityStatus"]),
		["EntityRecord"] = (
			"""interface EntityRecord extends EntitySummary { body: string; parentId: string | null; }""",
			["EntitySummary"]),
		["EntityLinkInput"] = (
			"""interface EntityLinkInput { relationType: string; targetId: string; }""",
			[]),
		["NextWorkCandidate"] = (
			"""interface NextWorkCandidate { issue: EntitySummary; unfinishedUnblockCount: number; blockers: string[]; unblocks: string[]; }""",
			["EntitySummary"]),
		["IssueCommentSummary"] = (
			"""interface IssueCommentSummary { id: string; reference: string; issueId: string; author: string; revision: number; contentHash: string; referencedIssueIds: string[]; createdAt: string; updatedAt: string; tombstone: boolean; }""",
			[]),
		["IssueCommentRecord"] = (
			"""interface IssueCommentRecord extends IssueCommentSummary { body: string; }""",
			["IssueCommentSummary"]),
		["IssueBreakdownRelationInput"] = (
			"""interface IssueBreakdownRelationInput { relationType: string; targetId?: string; targetKey?: string; targetReference?: string; }""",
			[]),
		["IssueBreakdownItemInput"] = (
			"""interface IssueBreakdownItemInput { key: string; title: string; outcome: string; scope: string[]; workMode: string; acceptanceCriteria: string[]; parentKey?: string; planEntryIds?: string[]; relationReferences: IssueBreakdownRelationInput[]; }""",
			["IssueBreakdownRelationInput"]),
		["IssueBreakdownDraft"] = (
			"""interface IssueBreakdownDraft { id: string; targetId: string; targetReference: string; snapshotDigest: string; status: string; issues: IssueBreakdownItemInput[]; createdAt: string; updatedAt: string; }""",
			["IssueBreakdownItemInput"]),
		["PlanEntryRole"] = (
			"""type PlanEntryRole = "question" | "decision" | "scope" | "constraint" | "preference" | "consideration";""",
			[]),
		["PlanScopeDirection"] = (
			"""type PlanScopeDirection = "included" | "excluded";""",
			[]),
		["PlanEntrySummary"] = (
			"""interface PlanEntrySummary { id: string; reference: string; shortReference: string; planId: string; role: PlanEntryRole; scopeDirection: PlanScopeDirection | null; referencedEntityIds: string[]; supersededEntryIds: string[]; tombstone: boolean; revision: number; contentHash: string; createdAt: string; updatedAt: string; }""",
			["PlanEntryRole", "PlanScopeDirection"]),
		["PlanEntryRecord"] = (
			"""interface PlanEntryRecord extends PlanEntrySummary { body: string; }""",
			["PlanEntrySummary"]),
		["ContextSummary"] = (
			"""interface ContextSummary { id: string | null; reference: string | null; shortReference: string | null; key: string; scopeKind: "global" | "initiative"; scopeEntityId: string | null; scopeLabel: string; title: string; revision: number; contentHash: string | null; exists: boolean; createdAt: string | null; updatedAt: string | null; }""",
			[]),
		["ContextTermSummary"] = (
			"""interface ContextTermSummary { id: string; reference: string; shortReference: string; term: string; avoid: string[]; revision: number; contentHash: string; createdAt: string; updatedAt: string; }""",
			[]),
		["ContextDirectoryTerm"] = (
			"""interface ContextDirectoryTerm { term: string; hasSharedSource: boolean; hasDuplicates: boolean; hasConflictingDefinitions: boolean; sources: Array<{ contextKey: string; contextTitle: string; scopeKind: "global" | "initiative"; scopeEntityId: string | null; scopeLabel: string; avoid: string[]; updatedAt: string }>; }""",
			[]),
		["RelationEdge"] = (
			"""interface RelationEdge { relationType: string; entity: EntitySummary; }""",
			["EntitySummary"]),
		["InstructionSourceMeta"] = (
			"""interface InstructionSourceMeta { key: string; kind: string; sourceType: string; revision: number; contentHash: string; updatedAt: string; }""",
			[]),
		["InstructionPreviewChange"] = (
			"""interface InstructionPreviewChange { key: string; body: string; }""",
			[]),
		["InstructionCommitChange"] = (
			"""interface InstructionCommitChange { operation: "save" | "remove"; key: string; body?: string; expectedRevision: number; }""",
			[]),
		["InstructionResetExpectedRevision"] = (
			"""interface InstructionResetExpectedRevision { key: string; sourceType: "override" | "personal"; expectedRevision: number; }""",
			[]),
		["OrchestrationSubRun"] = (
			"""interface OrchestrationSubRun { id: string; reference: string; runId: string; role: "builder" | "gap-checker" | "completeness-checker"; issueId: string | null; issueReference: string | null; wave: number | null; status: string; summary: string; startedAt: string; endedAt: string | null; }""",
			[]),
		["OrchestrationRun"] = (
			"""interface OrchestrationRun { id: string; reference: string; initiativeId: string; initiativeReference: string; status: string; stale: boolean; phase: string; currentWave: number | null; summary: string; stopReason: string | null; hostLabel: string | null; workspaceLabel: string | null; startedBy: string; startedAt: string; lastActivityAt: string; endedAt: string | null; endedBy: string | null; stoppedBy: string | null; subRuns: OrchestrationSubRun[]; }""",
			["OrchestrationSubRun"]),
		["ExternalTrackerLink"] = (
			"""interface ExternalTrackerLink { id: string; initiativeId: string; initiativeReference: string; provider: string; parentExternalId: string; managedSubtaskId: string | null; lastPushAt: string | null; lastPushHash: string | null; createdAt: string; updatedAt: string; }""",
			[]),
		["ExternalTrackerVerifiedTask"] = (
			"""interface ExternalTrackerVerifiedTask { gid: string; name: string; completed: boolean; permalinkUrl: string | null; }""",
			[]),
		["ProgressSummaryIssue"] = (
			"""interface ProgressSummaryIssue { id: string; reference: string; shortReference: string; title: string; status: string; }""",
			[]),
		["ProgressSummaryCounts"] = (
			"""interface ProgressSummaryCounts { activeTotal: number; done: number; inProgress: number; blocked: number; remaining: number; deferred: number; inProgressAndBlocked: number; }""",
			[]),
		["InitiativeProgressSummary"] = (
			"""interface InitiativeProgressSummary { initiativeId: string; initiativeReference: string; initiativeShortReference: string; initiativeTitle: string; initiativeStatus: string; counts: ProgressSummaryCounts; done: ProgressSummaryIssue[]; inProgressAndBlocked: ProgressSummaryIssue[]; remaining: ProgressSummaryIssue[]; shouldCompleteSubtask: boolean; }""",
			["ProgressSummaryCounts", "ProgressSummaryIssue"]),
		["AsanaProjectSettings"] = (
			"""interface AsanaProjectSettings { workspaceGid?: string | null; workspaceName?: string | null; boardGid: string; boardName?: string | null; defaultColumnGid?: string | null; defaultColumnName?: string | null; autoPush?: boolean; }""",
			[]),
		["ProjectExternalTrackersSettings"] = (
			"""interface ProjectExternalTrackersSettings { asana?: AsanaProjectSettings | null; }""",
			["AsanaProjectSettings"]),
		["ProjectSettingsDocument"] = (
			"""interface ProjectSettingsDocument { externalTrackers: ProjectExternalTrackersSettings; }""",
			["ProjectExternalTrackersSettings"]),
		["ProjectSettingsRecord"] = (
			"""interface ProjectSettingsRecord { projectId: string; settings: ProjectSettingsDocument; revision: number; updatedAt: string | null; }""",
			["ProjectSettingsDocument"]),
		["AsanaBoardInfo"] = (
			"""interface AsanaBoardInfo { gid: string; name: string; workspaceGid: string | null; workspaceName: string | null; permalinkUrl: string | null; archived: boolean; }""",
			[]),
		["AsanaSectionInfo"] = (
			"""interface AsanaSectionInfo { gid: string; name: string; }""",
			[]),
		["ProjectGroupRecord"] = (
			"""interface ProjectGroupRecord { id: string; name: string; description: string | null; color: string; icon: string; sortOrder: number; projectIds: string[]; createdAt: string; updatedAt: string; customIconHash?: string | null; parentGroupId?: string | null; }""",
			[]),
	};

	public static IReadOnlyList<CodeModeApiOperation> Operations { get; } =
	[
		// ---- entities (read) ----
		Op("entities", "show", ModeRead, "resource_show",
			"Read entity metadata by ID, reference, or short reference without its body.",
			"logbook.entities.show(input: EntityShowInput): Promise<EntityShowResult>",
			"interface EntityShowInput { reference: string; }",
			"interface EntityShowResult { entity: EntitySummary; }",
			["EntitySummary"]),
		Op("entities", "body", ModeRead, "resource_body",
			"Read the complete current or historical Markdown body of an entity.",
			"logbook.entities.body(input: EntityBodyInput): Promise<EntityBodyResult>",
			"interface EntityBodyInput { entityId: string; revision?: number; }",
			"interface EntityBodyResult { resource: \"entity\"; reference: string; revision: number; body: string; }",
			[]),
		Op("entities", "list", ModeRead, "resource_list",
			"List entities of one kind with optional status, parent, and limit filters.",
			"logbook.entities.list(input: EntityListInput): Promise<EntityListResult>",
			"interface EntityListInput { kind: EntityKind; statuses?: EntityStatus[]; parentId?: string; limit?: number; }",
			"interface EntityListResult { entities: EntitySummary[]; total: number; }",
			["EntityKind", "EntityStatus", "EntitySummary"]),
		Op("entities", "listOrphans", ModeRead, "resource_list",
			"List entities that have no structural parent, optionally filtered by kind.",
			"logbook.entities.listOrphans(input?: OrphanEntityListInput): Promise<OrphanEntityListResult>",
			"interface OrphanEntityListInput { kind?: EntityKind; }",
			"interface OrphanEntityListResult { entities: EntitySummary[]; }",
			["EntityKind", "EntitySummary"]),
		Op("entities", "history", ModeRead, "resource_history",
			"Read metadata for one historical revision of an entity without its body.",
			"logbook.entities.history(input: EntityHistoryInput): Promise<EntityHistoryResult>",
			"interface EntityHistoryInput { entityId: string; revision: number; }",
			"interface EntityHistoryResult { entityId: string; reference: string; targetRevision: number; headRevision: number; title: string; status: EntityStatus; parentId: string | null; tombstone: boolean; author: string; createdAt: string; restoredFromRevision: number | null; }",
			["EntityStatus"]),
		Op("entities", "nextWork", ModeRead, "entity_next_work",
			"Read available next-in-line issues, blocked issues, counts, and optional execution waves for an initiative or descendant scope.",
			"logbook.entities.nextWork(input: EntityNextWorkInput): Promise<EntityNextWorkResult>",
			"interface EntityNextWorkInput { scopeId: string; limit?: number; waves?: boolean; }",
			"interface EntityNextWorkResult { initiative: EntitySummary; available: NextWorkCandidate[]; blocked: NextWorkCandidate[]; counts: { available: number; blocked: number }; hasMore: boolean; waves?: string[][]; unplaced?: string[]; }",
			["EntitySummary", "NextWorkCandidate"]),
		Op("entities", "initiativeBundle", ModeRead, "initiative_bundle",
			"Read all summary sections of an initiative: entities, PRDs, user stories, ADRs, issues, links, and version coverage.",
			"logbook.entities.initiativeBundle(input: InitiativeBundleInput): Promise<InitiativeBundleResult>",
			"interface InitiativeBundleInput { initiativeId: string; }",
			"interface InitiativeBundleResult { initiative: EntitySummary; entities: EntitySummary[]; prds: EntitySummary[]; userStories: EntitySummary[]; adrs: EntitySummary[]; issues: EntitySummary[]; fixLinks: Array<{ issue: EntitySummary; userStory: EntitySummary }>; subIssueLinks: Array<{ parent: EntitySummary; issue: EntitySummary }>; blockerLinks: Array<{ source: EntitySummary; target: EntitySummary }>; constrainsLinks: Array<{ adr: EntitySummary; issue: EntitySummary }>; versionCoverage: Array<Record<string, unknown>>; }",
			["EntitySummary"]),
		Op("entities", "listComments", ModeRead, "resource_list",
			"List all comments on an issue without bodies, oldest first.",
			"logbook.entities.listComments(input: CommentListInput): Promise<CommentListResult>",
			"interface CommentListInput { issueId: string; }",
			"interface CommentListResult { comments: IssueCommentSummary[]; users: Array<Record<string, unknown>>; total: number; }",
			["IssueCommentSummary"]),
		Op("entities", "commentBody", ModeRead, "resource_body",
			"Read the complete current or historical text of an issue comment.",
			"logbook.entities.commentBody(input: CommentBodyInput): Promise<CommentBodyResult>",
			"interface CommentBodyInput { commentId: string; revision?: number; }",
			"interface CommentBodyResult { resource: \"comment\"; reference: string; revision: number; body: string; }",
			[]),
		Op("entities", "commentHistory", ModeRead, "resource_history",
			"List revision metadata for an issue comment without bodies.",
			"logbook.entities.commentHistory(input: CommentHistoryInput): Promise<CommentHistoryResult>",
			"interface CommentHistoryInput { commentId: string; }",
			"interface CommentHistoryResult { history: Array<{ commentId: string; targetRevision: number; headRevision: number; author: string; createdAt: string; tombstone: boolean }>; }",
			[]),
		Op("entities", "projectIdentity", ModeRead, "project_identity",
			"Get the resolved project identity and workspace root for this MCP server.",
			"logbook.entities.projectIdentity(): Promise<ProjectIdentityResult>",
			null,
			"interface ProjectIdentityResult { projectIdentity: string; workspaceRoot: string; }",
			[]),
		Op("entities", "listTenants", ModeRead, "resource_list",
			"List all tenants and return the current tenant ID.",
			"logbook.entities.listTenants(): Promise<TenantListResult>",
			null,
			"interface TenantListResult { currentTenantId: string; tenants: Array<Record<string, unknown>>; }",
			[]),
		Op("entities", "deleteInspect", ModeRead, "resource_delete",
			"Inspect entity delete impact without deleting and issue a confirmation token for a later run.",
			"logbook.entities.deleteInspect(input: EntityDeleteInspectInput): Promise<EntityDeleteInspectResult>",
			"interface EntityDeleteInspectInput { entityId: string; }",
			"interface EntityDeleteInspectResult { impact: Record<string, unknown>; confirmationToken: string; expiresAt: string; }",
			[]),
		Op("entities", "restoreInspect", ModeRead, "entity_restore_inspect",
			"Inspect an entity revision restore without writing and issue a confirmation token for a later run.",
			"logbook.entities.restoreInspect(input: EntityRestoreInspectInput): Promise<EntityRestoreInspectResult>",
			"interface EntityRestoreInspectInput { entityId: string; revision: number; }",
			"interface EntityRestoreInspectResult { impact: Record<string, unknown>; confirmationToken: string; expiresAt: string; }",
			[]),
		Op("entities", "bodyBackfillInspect", ModeRead, "body_backfill_inspect",
			"Inspect body backfill impact without writing and issue a confirmation token for a later run.",
			"logbook.entities.bodyBackfillInspect(input?: BodyBackfillInspectInput): Promise<BodyBackfillInspectResult>",
			"interface BodyBackfillInspectInput { kinds?: EntityKind[]; force?: boolean; }",
			"interface BodyBackfillInspectResult { impact: Record<string, unknown>; confirmationToken: string; expiresAt: string; }",
			["EntityKind"]),
		Op("entities", "showIssueBreakdown", ModeRead, "resource_show",
			"Read issue-breakdown draft metadata by draftId (action show) or latest draft for targetId (action latest).",
			"logbook.entities.showIssueBreakdown(input: ShowIssueBreakdownInput): Promise<ShowIssueBreakdownResult>",
			"interface ShowIssueBreakdownInput { action: \"show\" | \"latest\"; draftId?: string; targetId?: string; }",
			"interface ShowIssueBreakdownResult { draft: Omit<IssueBreakdownDraft, \"issues\">; }",
			["IssueBreakdownDraft"]),
		Op("entities", "previewIssueBreakdown", ModeRead, "issue_breakdown_preview",
			"Preview a proposed issue breakdown draft with its full issue list and snapshotDigest.",
			"logbook.entities.previewIssueBreakdown(input: PreviewIssueBreakdownInput): Promise<PreviewIssueBreakdownResult>",
			"interface PreviewIssueBreakdownInput { draftId: string; }",
			"interface PreviewIssueBreakdownResult { draft: IssueBreakdownDraft; }",
			["IssueBreakdownDraft"]),
		Op("entities", "asanaShow", ModeRead, "asana_show",
			"Show the current Asana External-tracker link for an initiative without calling Asana.",
			"logbook.entities.asanaShow(input: AsanaShowInput): Promise<AsanaShowResult>",
			"interface AsanaShowInput { initiativeId: string; }",
			"interface AsanaShowResult { linked: boolean; link: ExternalTrackerLink | null; }",
			["ExternalTrackerLink"]),
		Op("entities", "asanaPreview", ModeRead, "asana_preview",
			"Preview the rendered Asana Progress summary and html_notes for an initiative in dry-run mode without sending any requests to Asana.",
			"logbook.entities.asanaPreview(input: AsanaPreviewInput): Promise<AsanaPreviewResult>",
			"interface AsanaPreviewInput { initiativeId: string; }",
			"interface AsanaPreviewResult { dryRun: boolean; provider: string; linked: boolean; link: ExternalTrackerLink | null; summary: InitiativeProgressSummary; htmlNotes: string; contentHash: string; lastUpdatedAt: string; }",
			["ExternalTrackerLink", "InitiativeProgressSummary"]),
		Op("entities", "projectSettingsShow", ModeRead, "project_settings_show",
			"Read non-secret Project settings for the current project.",
			"logbook.entities.projectSettingsShow(): Promise<ProjectSettingsShowResult>",
			null,
			"type ProjectSettingsShowResult = ProjectSettingsRecord;",
			["ProjectSettingsRecord"]),
		Op("entities", "asanaCredentialStatus", ModeRead, "asana_credential_status",
			"Read non-secret Asana credential configuration status without exposing any token value.",
			"logbook.entities.asanaCredentialStatus(): Promise<AsanaCredentialStatusResult>",
			null,
			"interface AsanaCredentialStatusResult { provider: string; configured: boolean; source: string; environmentConfigured: boolean; localFileConfigured: boolean; localFilePath?: string; }",
			[]),
		Op("entities", "asanaBoards", ModeRead, "asana_boards",
			"List live Asana boards accessible to the configured Asana credential.",
			"logbook.entities.asanaBoards(input?: AsanaBoardsInput): Promise<AsanaBoardsResult>",
			"interface AsanaBoardsInput { workspaceGid?: string; }",
			"interface AsanaBoardsResult { provider: string; boards: AsanaBoardInfo[]; }",
			["AsanaBoardInfo"]),
		Op("entities", "asanaColumns", ModeRead, "asana_columns",
			"Resolve an Asana board URL or GID and list its live columns (sections).",
			"logbook.entities.asanaColumns(input: AsanaColumnsInput): Promise<AsanaColumnsResult>",
			"interface AsanaColumnsInput { board: string; }",
			"interface AsanaColumnsResult { provider: string; board: AsanaBoardInfo; sections: AsanaSectionInfo[]; }",
			["AsanaBoardInfo", "AsanaSectionInfo"]),
		Op("entities", "listProjectGroups", ModeRead, "project_group_list",
			"List all tenant-scoped project groups with their ordered member project IDs.",
			"logbook.entities.listProjectGroups(): Promise<ProjectGroupListResult>",
			null,
			"interface ProjectGroupListResult { groups: ProjectGroupRecord[]; }",
			["ProjectGroupRecord"]),

		// ---- entities (write) ----
		Op("entities", "create", ModeWrite, "resource_create",
			"Create a new tracker entity with optional parent, status, metadata, and initial relation links.",
			"logbook.entities.create(input: EntityCreateInput): Promise<EntityCreateResult>",
			"interface EntityCreateInput { kind: EntityKind; title: string; body?: string; parentId?: string; status?: EntityStatus; category?: string; priority?: string; type?: string; links?: EntityLinkInput[]; }",
			"interface EntityCreateResult { entity: EntitySummary; }",
			["EntityKind", "EntityStatus", "EntityLinkInput", "EntitySummary"]),
		Op("entities", "edit", ModeWrite, "resource_edit",
			"Edit an entity using expectedRevision and expectedContentHash for optimistic concurrency.",
			"logbook.entities.edit(input: EntityEditInput): Promise<EntityEditResult>",
			"interface EntityEditInput { entityId: string; expectedRevision: number; expectedContentHash: string; title?: string; body?: string; category?: string; priority?: string; type?: string; }",
			"interface EntityEditResult { entity: EntityRecord; }",
			["EntityRecord"]),
		Op("entities", "status", ModeWrite, "entity_status",
			"Update the status of a tracker entity.",
			"logbook.entities.status(input: EntityStatusUpdateInput): Promise<EntityStatusUpdateResult>",
			"interface EntityStatusUpdateInput { entityId: string; status: EntityStatus; }",
			"interface EntityStatusUpdateResult { entity: EntitySummary; previousStatus: EntityStatus; }",
			["EntityStatus", "EntitySummary"]),
		Op("entities", "move", ModeWrite, "entity_move",
			"Move a tracker entity to a new structural parent.",
			"logbook.entities.move(input: EntityMoveInput): Promise<EntityMoveResult>",
			"interface EntityMoveInput { entityId: string; newParentId: string; }",
			"interface EntityMoveResult { entity: EntitySummary; previousParentId: string | null; newParentId: string; relationType: string; }",
			["EntitySummary"]),
		Op("entities", "archive", ModeWrite, "entity_archive",
			"Archive a tracker entity.",
			"logbook.entities.archive(input: EntityArchiveInput): Promise<EntityArchiveResult>",
			"interface EntityArchiveInput { entityId: string; }",
			"interface EntityArchiveResult { entity: EntitySummary; previousStatus: EntityStatus; }",
			["EntityStatus", "EntitySummary"]),
		Op("entities", "delete", ModeWrite, "resource_delete",
			"Delete a tracker entity using a confirmationToken issued by entities.deleteInspect in an earlier call.",
			"logbook.entities.delete(input: EntityDeleteInput): Promise<EntityDeleteResult>",
			"interface EntityDeleteInput { entityId: string; confirmationToken: string; }",
			"interface EntityDeleteResult { entity: EntitySummary; removed: boolean; }",
			["EntitySummary"]),
		Op("entities", "restore", ModeWrite, "entity_restore",
			"Restore an entity revision using a confirmationToken issued by entities.restoreInspect in an earlier call.",
			"logbook.entities.restore(input: EntityRestoreInput): Promise<EntityRestoreResult>",
			"interface EntityRestoreInput { entityId: string; revision: number; confirmationToken: string; }",
			"interface EntityRestoreResult { entityId: string; targetRevision: number; headRevision: number; title: string; body: string; bodySource: string; category: string | null; priority: string | null; type: string | null; status: EntityStatus; parentId: string | null; tombstone: boolean | null; author: string; createdAt: string; restoredFromRevision: number | null; }",
			["EntityStatus"]),
		Op("entities", "createComment", ModeWrite, "resource_create",
			"Create a comment on an issue.",
			"logbook.entities.createComment(input: CommentCreateInput): Promise<CommentCreateResult>",
			"interface CommentCreateInput { issueId: string; body: string; referencedIssueIds?: string[]; }",
			"interface CommentCreateResult { comment: IssueCommentSummary; }",
			["IssueCommentSummary"]),
		Op("entities", "editComment", ModeWrite, "resource_edit",
			"Edit an issue comment using expectedRevision and expectedContentHash.",
			"logbook.entities.editComment(input: CommentEditInput): Promise<CommentEditResult>",
			"interface CommentEditInput { commentId: string; body: string; expectedRevision: number; expectedContentHash: string; referencedIssueIds?: string[]; }",
			"interface CommentEditResult { comment: IssueCommentRecord; }",
			["IssueCommentRecord"]),
		Op("entities", "deleteComment", ModeWrite, "resource_delete",
			"Delete an issue comment using expectedRevision and expectedContentHash.",
			"logbook.entities.deleteComment(input: CommentDeleteInput): Promise<CommentDeleteResult>",
			"interface CommentDeleteInput { commentId: string; expectedRevision: number; expectedContentHash: string; }",
			"interface CommentDeleteResult { comment: IssueCommentRecord; }",
			["IssueCommentRecord"]),
		Op("entities", "createIssueBreakdown", ModeWrite, "issue_breakdown_create",
			"Create an issue-breakdown draft for an initiative or user story without creating issue records.",
			"logbook.entities.createIssueBreakdown(input: IssueBreakdownCreateInput): Promise<IssueBreakdownCreateResult>",
			"interface IssueBreakdownCreateInput { targetId: string; issues: IssueBreakdownItemInput[]; }",
			"interface IssueBreakdownCreateResult { draft: IssueBreakdownDraft; }",
			["IssueBreakdownItemInput", "IssueBreakdownDraft"]),
		Op("entities", "approveIssueBreakdown", ModeWrite, "issue_breakdown_approve",
			"Approve a proposed issue-breakdown draft by snapshotDigest and create its issue graph.",
			"logbook.entities.approveIssueBreakdown(input: IssueBreakdownApproveInput): Promise<IssueBreakdownApproveResult>",
			"interface IssueBreakdownApproveInput { draftId: string; snapshotDigest: string; }",
			"type IssueBreakdownApproveResult = Record<string, unknown>;",
			[]),
		Op("entities", "renameTenant", ModeWrite, "tenant_rename",
			"Rename the current tracker tenant.",
			"logbook.entities.renameTenant(input: TenantRenameInput): Promise<TenantRenameResult>",
			"interface TenantRenameInput { previousTenantId: string; newTenantId: string; }",
			"type TenantRenameResult = Record<string, unknown>;",
			[]),
		Op("entities", "bodyBackfill", ModeWrite, "body_backfill",
			"Backfill tracker bodies using a confirmationToken issued by entities.bodyBackfillInspect in an earlier call.",
			"logbook.entities.bodyBackfill(input: BodyBackfillInput): Promise<BodyBackfillResult>",
			"interface BodyBackfillInput { confirmationToken: string; kinds?: EntityKind[]; force?: boolean; }",
			"type BodyBackfillResult = Record<string, unknown>;",
			["EntityKind"]),
		Op("entities", "asanaLink", ModeWrite, "asana_link",
			"Link an initiative to a verified parent Asana task by URL or raw GID without modifying the parent task.",
			"logbook.entities.asanaLink(input: AsanaLinkInput): Promise<AsanaLinkResult>",
			"interface AsanaLinkInput { initiativeId: string; target: string; }",
			"interface AsanaLinkResult { link: ExternalTrackerLink; verifiedTask: ExternalTrackerVerifiedTask; }",
			["ExternalTrackerLink", "ExternalTrackerVerifiedTask"]),
		Op("entities", "asanaRelink", ModeWrite, "asana_relink",
			"Explicitly relink an already linked initiative to a new verified parent Asana task by URL or raw GID.",
			"logbook.entities.asanaRelink(input: AsanaRelinkInput): Promise<AsanaLinkResult>",
			"interface AsanaRelinkInput { initiativeId: string; target: string; }",
			"interface AsanaLinkResult { link: ExternalTrackerLink; verifiedTask: ExternalTrackerVerifiedTask; }",
			["ExternalTrackerLink", "ExternalTrackerVerifiedTask"]),
		Op("entities", "asanaUnlink", ModeWrite, "asana_unlink",
			"Remove only the Asana External-tracker link record in Logbook without modifying Asana.",
			"logbook.entities.asanaUnlink(input: AsanaUnlinkInput): Promise<AsanaUnlinkResult>",
			"interface AsanaUnlinkInput { initiativeId: string; }",
			"interface AsanaUnlinkResult { unlinked: boolean; initiativeId: string; provider: string; }",
			[]),
		Op("entities", "asanaPush", ModeWrite, "asana_push",
			"Push an initiative's Progress summary on demand to its Managed tracker subtask in Asana with 404 recreation and completion-state sync.",
			"logbook.entities.asanaPush(input: AsanaPushInput): Promise<AsanaPushResult>",
			"interface AsanaPushInput { initiativeId: string; }",
			"interface AsanaPushResult { provider: string; link: ExternalTrackerLink; subtask: ExternalTrackerVerifiedTask; created: boolean; recreated: boolean; completed: boolean; summary: InitiativeProgressSummary; htmlNotes: string; contentHash: string; lastUpdatedAt: string; }",
			["ExternalTrackerLink", "ExternalTrackerVerifiedTask", "InitiativeProgressSummary"]),
		Op("entities", "projectSettingsUpsert", ModeWrite, "project_settings_upsert",
			"Replace the non-secret Project settings document for the current project.",
			"logbook.entities.projectSettingsUpsert(input: ProjectSettingsUpsertInput): Promise<ProjectSettingsUpsertResult>",
			"interface ProjectSettingsUpsertInput { settings: ProjectSettingsDocument; }",
			"type ProjectSettingsUpsertResult = ProjectSettingsRecord;",
			["ProjectSettingsDocument", "ProjectSettingsRecord"]),
		Op("entities", "projectSettingsSetAsana", ModeWrite, "project_settings_set_asana",
			"Resolve and save the Asana board, optional default column, and optional autoPush setting in Project settings.",
			"logbook.entities.projectSettingsSetAsana(input: ProjectSettingsSetAsanaInput): Promise<ProjectSettingsSetAsanaResult>",
			"interface ProjectSettingsSetAsanaInput { board: string; defaultColumn?: string; autoPush?: boolean; }",
			"type ProjectSettingsSetAsanaResult = ProjectSettingsRecord;",
			["ProjectSettingsRecord"]),
		Op("entities", "projectSettingsClear", ModeWrite, "project_settings_clear",
			"Remove one external-tracker provider section (such as asana) from Project settings.",
			"logbook.entities.projectSettingsClear(input: ProjectSettingsClearInput): Promise<ProjectSettingsClearResult>",
			"interface ProjectSettingsClearInput { provider: string; }",
			"type ProjectSettingsClearResult = ProjectSettingsRecord;",
			["ProjectSettingsRecord"]),
		Op("entities", "asanaPushToBoard", ModeWrite, "asana_push_to_board",
			"Create a parent Asana task in the configured board, save the External-tracker link, and push the Managed tracker subtask in one action.",
			"logbook.entities.asanaPushToBoard(input: AsanaPushToBoardInput): Promise<AsanaPushToBoardResult>",
			"interface AsanaPushToBoardInput { initiativeId: string; column?: string; }",
			"interface AsanaPushToBoardResult { provider: string; boardGid: string; boardName: string | null; columnGid: string | null; columnName: string | null; parentTask: ExternalTrackerVerifiedTask; link: ExternalTrackerLink; subtask: ExternalTrackerVerifiedTask; completed: boolean; summary: InitiativeProgressSummary; htmlNotes: string; contentHash: string; lastUpdatedAt: string; }",
			["ExternalTrackerVerifiedTask", "ExternalTrackerLink", "InitiativeProgressSummary"]),
		Op("entities", "createProjectGroup", ModeWrite, "project_group_create",
			"Create a tenant-scoped project group with a unique name, optional description, curated color, curated icon, sort order, and optional parent group.",
			"logbook.entities.createProjectGroup(input: ProjectGroupCreateInput): Promise<ProjectGroupCreateResult>",
			"interface ProjectGroupCreateInput { name: string; description?: string; color?: string; icon?: string; sortOrder?: number; parentGroupId?: string; }",
			"interface ProjectGroupCreateResult { group: ProjectGroupRecord; }",
			["ProjectGroupRecord"]),
		Op("entities", "editProjectGroup", ModeWrite, "project_group_edit",
			"Edit an existing tenant-scoped project group's name, description, curated color, curated icon, sort order, or parent group.",
			"logbook.entities.editProjectGroup(input: ProjectGroupEditInput): Promise<ProjectGroupEditResult>",
			"interface ProjectGroupEditInput { groupId: string; name?: string; description?: string; clearDescription?: boolean; color?: string; icon?: string; sortOrder?: number; parentGroupId?: string; clearParentGroup?: boolean; }",
			"interface ProjectGroupEditResult { group: ProjectGroupRecord; }",
			["ProjectGroupRecord"]),
		Op("entities", "deleteProjectGroup", ModeWrite, "project_group_delete",
			"Delete a tenant-scoped project group and unassign its member projects without modifying any project.",
			"logbook.entities.deleteProjectGroup(input: ProjectGroupDeleteInput): Promise<ProjectGroupDeleteResult>",
			"interface ProjectGroupDeleteInput { groupId: string; }",
			"interface ProjectGroupDeleteResult { groupId: string; removed: boolean; }",
			[]),
		Op("entities", "assignProjectGroup", ModeWrite, "project_group_assign",
			"Assign a project to a tenant-scoped project group (defaults to the current project when projectId is omitted).",
			"logbook.entities.assignProjectGroup(input: ProjectGroupAssignInput): Promise<ProjectGroupAssignResult>",
			"interface ProjectGroupAssignInput { groupId: string; projectId?: string; }",
			"interface ProjectGroupAssignResult { group: ProjectGroupRecord; }",
			["ProjectGroupRecord"]),
		Op("entities", "unassignProjectGroup", ModeWrite, "project_group_unassign",
			"Unassign a project from its project group (defaults to the current project when projectId is omitted).",
			"logbook.entities.unassignProjectGroup(input?: ProjectGroupUnassignInput): Promise<ProjectGroupUnassignResult>",
			"interface ProjectGroupUnassignInput { projectId?: string; }",
			"interface ProjectGroupUnassignResult { projectId: string; removed: boolean; }",
			[]),

		// ---- plans (read) ----
		Op("plans", "preview", ModeRead, "plan_preview",
			"Get a Proposed Plan projection with active grouped entries and its snapshotDigest.",
			"logbook.plans.preview(input: PlanPreviewInput): Promise<PlanPreviewResult>",
			"interface PlanPreviewInput { planId: string; }",
			"interface PlanPreviewResult { plan: { reference: string; title: string; goal: string; context: string; current: Array<{ title: string; entries: PlanEntryRecord[] }>; hasActiveQuestions: boolean; snapshotDigest: string; status: EntityStatus; revision: number }; }",
			["PlanEntryRecord", "EntityStatus"]),
		Op("plans", "listEntries", ModeRead, "resource_list",
			"List all entries of a Plan without bodies in entry ID order.",
			"logbook.plans.listEntries(input: PlanEntryListInput): Promise<PlanEntryListResult>",
			"interface PlanEntryListInput { planId: string; }",
			"interface PlanEntryListResult { entries: PlanEntrySummary[]; }",
			["PlanEntrySummary"]),
		Op("plans", "showEntry", ModeRead, "resource_show",
			"Read summary or detailed metadata for one Plan entry without its body.",
			"logbook.plans.showEntry(input: PlanEntryShowInput): Promise<PlanEntryShowResult>",
			"interface PlanEntryShowInput { entryId: string; view?: \"summary\" | \"details\"; revision?: number; }",
			"interface PlanEntryShowResult { entry: PlanEntrySummary; }",
			["PlanEntrySummary"]),
		Op("plans", "entryBody", ModeRead, "resource_body",
			"Read the complete current or historical text of a Plan entry.",
			"logbook.plans.entryBody(input: PlanEntryBodyInput): Promise<PlanEntryBodyResult>",
			"interface PlanEntryBodyInput { entryId: string; revision?: number; }",
			"interface PlanEntryBodyResult { resource: \"planEntry\"; reference: string; revision: number; body: string; }",
			[]),
		Op("plans", "entryHistory", ModeRead, "resource_history",
			"List revision metadata for one Plan entry without bodies.",
			"logbook.plans.entryHistory(input: PlanEntryHistoryInput): Promise<PlanEntryHistoryResult>",
			"interface PlanEntryHistoryInput { entryId: string; }",
			"interface PlanEntryHistoryResult { history: Array<{ entryId: string; targetRevision: number; headRevision: number; author: string; createdAt: string; tombstone: boolean }>; }",
			[]),

		// ---- plans (write) ----
		Op("plans", "confirm", ModeWrite, "plan_confirm",
			"Confirm the exact Proposed Plan snapshot as ready using its 64-char hex snapshotDigest.",
			"logbook.plans.confirm(input: PlanConfirmInput): Promise<PlanConfirmResult>",
			"interface PlanConfirmInput { planId: string; snapshotDigest: string; }",
			"type PlanConfirmResult = Record<string, unknown>;",
			[]),
		Op("plans", "createEntry", ModeWrite, "resource_create",
			"Create a Plan entry with role, body, optional scopeDirection, referenced entities, and superseded entries.",
			"logbook.plans.createEntry(input: PlanEntryCreateInput): Promise<PlanEntryCreateResult>",
			"interface PlanEntryCreateInput { planId: string; role: PlanEntryRole; body: string; scopeDirection?: PlanScopeDirection; referencedEntityIds?: string[]; supersededEntryIds?: string[]; }",
			"interface PlanEntryCreateResult { entry: PlanEntrySummary; }",
			["PlanEntryRole", "PlanScopeDirection", "PlanEntrySummary"]),
		Op("plans", "editEntry", ModeWrite, "resource_edit",
			"Edit the body of a Plan entry using expectedRevision and expectedContentHash.",
			"logbook.plans.editEntry(input: PlanEntryEditInput): Promise<PlanEntryEditResult>",
			"interface PlanEntryEditInput { entryId: string; body: string; expectedRevision: number; expectedContentHash: string; }",
			"interface PlanEntryEditResult { entry: PlanEntryRecord; }",
			["PlanEntryRecord"]),
		Op("plans", "deleteEntry", ModeWrite, "resource_delete",
			"Delete a Plan entry using expectedRevision and expectedContentHash.",
			"logbook.plans.deleteEntry(input: PlanEntryDeleteInput): Promise<PlanEntryDeleteResult>",
			"interface PlanEntryDeleteInput { entryId: string; expectedRevision: number; expectedContentHash: string; }",
			"interface PlanEntryDeleteResult { entry: PlanEntryRecord; }",
			["PlanEntryRecord"]),
		Op("plans", "linkEntryEntity", ModeWrite, "plan_entry_entity_link",
			"Link a Plan entry to a tracker entity.",
			"logbook.plans.linkEntryEntity(input: PlanEntryEntityLinkInput): Promise<PlanEntryEntityLinkResult>",
			"interface PlanEntryEntityLinkInput { entryId: string; targetId: string; }",
			"type PlanEntryEntityLinkResult = Record<string, unknown>;",
			[]),
		Op("plans", "unlinkEntryEntity", ModeWrite, "plan_entry_entity_unlink",
			"Remove a link between a Plan entry and a tracker entity.",
			"logbook.plans.unlinkEntryEntity(input: PlanEntryEntityUnlinkInput): Promise<PlanEntryEntityUnlinkResult>",
			"interface PlanEntryEntityUnlinkInput { entryId: string; targetId: string; }",
			"type PlanEntryEntityUnlinkResult = Record<string, unknown>;",
			[]),

		// ---- context (read) ----
		Op("context", "show", ModeRead, "resource_show",
			"Read glossary metadata and term summaries for the shared glossary or an initiative scope.",
			"logbook.context.show(input?: ContextShowInput): Promise<ContextShowResult>",
			"interface ContextShowInput { scopeRef?: string; }",
			"interface ContextShowResult { context: ContextSummary; terms: ContextTermSummary[]; }",
			["ContextSummary", "ContextTermSummary"]),
		Op("context", "body", ModeRead, "resource_body",
			"Read the complete current or historical summary text of a glossary.",
			"logbook.context.body(input?: ContextBodyInput): Promise<ContextBodyResult>",
			"interface ContextBodyInput { scopeRef?: string; revision?: number; }",
			"interface ContextBodyResult { resource: \"context\"; reference: string; revision: number; contextKey: string; body: string; }",
			[]),
		Op("context", "list", ModeRead, "resource_list",
			"List all glossaries (view list) or read the merged context directory (view directory).",
			"logbook.context.list(input?: ContextListInput): Promise<ContextListResult>",
			"interface ContextListInput { view?: \"list\" | \"directory\"; }",
			"interface ContextListResult { contexts?: Array<{ context: ContextSummary; termCount: number }>; shared?: { context: ContextSummary; termCount: number } | null; initiatives?: Array<{ context: ContextSummary; termCount: number }>; terms?: ContextDirectoryTerm[]; duplicateTerms?: string[]; }",
			["ContextSummary", "ContextDirectoryTerm"]),
		Op("context", "search", ModeRead, "context_search",
			"Search context glossaries and terms with optional view and termsOnly filters.",
			"logbook.context.search(input?: ContextSearchInput): Promise<ContextSearchResult>",
			"interface ContextSearchInput { query?: string; view?: \"all\" | \"global\" | \"initiatives\"; termsOnly?: boolean; }",
			"interface ContextSearchResult { query: string; view: string; conflictsOnly: boolean; shared?: { context: ContextSummary; termCount: number } | null; initiatives?: Array<{ context: ContextSummary; termCount: number }>; terms: ContextDirectoryTerm[]; duplicateTerms: string[]; }",
			["ContextSummary", "ContextDirectoryTerm"]),
		Op("context", "conflicts", ModeRead, "context_conflicts",
			"Find conflicting tracker context terms across glossaries.",
			"logbook.context.conflicts(input?: ContextConflictsInput): Promise<ContextConflictsResult>",
			"interface ContextConflictsInput { query?: string; view?: \"all\" | \"initiatives\"; }",
			"interface ContextConflictsResult { query: string; view: string; conflictsOnly: boolean; terms: ContextDirectoryTerm[]; }",
			["ContextDirectoryTerm"]),
		Op("context", "history", ModeRead, "resource_history",
			"Read metadata for one historical revision of a glossary without its summary text.",
			"logbook.context.history(input: ContextHistoryInput): Promise<ContextHistoryResult>",
			"interface ContextHistoryInput { revision: number; scopeRef?: string; }",
			"type ContextHistoryResult = Record<string, unknown>;",
			[]),
		Op("context", "showTerm", ModeRead, "resource_show",
			"Read metadata for one context term without its definition text.",
			"logbook.context.showTerm(input: ContextTermShowInput): Promise<ContextTermShowResult>",
			"interface ContextTermShowInput { term: string; scopeRef?: string; }",
			"interface ContextTermShowResult { term: ContextTermSummary; }",
			["ContextTermSummary"]),
		Op("context", "termBody", ModeRead, "resource_body",
			"Read the complete current or historical definition text of a context term.",
			"logbook.context.termBody(input: ContextTermBodyInput): Promise<ContextTermBodyResult>",
			"interface ContextTermBodyInput { term: string; scopeRef?: string; revision?: number; }",
			"interface ContextTermBodyResult { resource: \"contextTerm\"; reference: string; revision: number; contextKey: string; term: string; body: string; }",
			[]),
		Op("context", "termHistory", ModeRead, "resource_history",
			"Read metadata for one historical revision of a context term without its definition.",
			"logbook.context.termHistory(input: ContextTermHistoryInput): Promise<ContextTermHistoryResult>",
			"interface ContextTermHistoryInput { term: string; revision: number; scopeRef?: string; }",
			"type ContextTermHistoryResult = Record<string, unknown>;",
			[]),

		// ---- context (write) ----
		Op("context", "upsert", ModeWrite, "resource_create",
			"Create or update the title and summary text of the shared or initiative glossary.",
			"logbook.context.upsert(input: ContextUpsertInput): Promise<ContextUpsertResult>",
			"interface ContextUpsertInput { title: string; summary: string; scopeRef?: string; expectedRevision?: number; expectedContentHash?: string; }",
			"interface ContextUpsertResult { context: ContextSummary; }",
			["ContextSummary"]),
		Op("context", "defineTerm", ModeWrite, "context_term_define",
			"Create or edit a context term definition and optional avoid list.",
			"logbook.context.defineTerm(input: ContextTermDefineInput): Promise<ContextTermDefineResult>",
			"interface ContextTermDefineInput { term: string; definition: string; scopeRef?: string; avoid?: string[]; expectedRevision?: number; expectedContentHash?: string; }",
			"interface ContextTermDefineResult { context: ContextSummary; term: ContextTermSummary; created: boolean; }",
			["ContextSummary", "ContextTermSummary"]),
		Op("context", "deleteTerm", ModeWrite, "resource_delete",
			"Delete a context term as a tombstone.",
			"logbook.context.deleteTerm(input: ContextTermDeleteInput): Promise<ContextTermDeleteResult>",
			"interface ContextTermDeleteInput { term: string; scopeRef?: string; expectedRevision?: number; expectedContentHash?: string; }",
			"type ContextTermDeleteResult = Record<string, unknown>;",
			[]),

		// ---- relations (read) ----
		Op("relations", "query", ModeRead, "relation_query",
			"Query incoming and outgoing entity relations and linked Plan entry provenance.",
			"logbook.relations.query(input: RelationQueryInput): Promise<RelationQueryResult>",
			"interface RelationQueryInput { entityId: string; direction?: \"incoming\" | \"outgoing\" | \"both\"; types?: string[]; }",
			"interface RelationQueryResult { entity: { id: string; reference: string; kind: EntityKind; revision: number }; incoming: RelationEdge[]; outgoing: RelationEdge[]; planEntries: PlanEntrySummary[]; }",
			["EntityKind", "RelationEdge", "PlanEntrySummary"]),

		// ---- relations (write) ----
		Op("relations", "link", ModeWrite, "relation_link",
			"Create a relation link between two tracker entities.",
			"logbook.relations.link(input: RelationLinkInput): Promise<RelationLinkResult>",
			"interface RelationLinkInput { fromId: string; relationType: string; toId: string; }",
			"type RelationLinkResult = Record<string, unknown>;",
			[]),
		Op("relations", "unlink", ModeWrite, "relation_unlink",
			"Remove a relation link between two tracker entities.",
			"logbook.relations.unlink(input: RelationUnlinkInput): Promise<RelationUnlinkResult>",
			"interface RelationUnlinkInput { fromId: string; relationType: string; toId: string; }",
			"type RelationUnlinkResult = Record<string, unknown>;",
			[]),

		// ---- instructions (read) ----
		Op("instructions", "retrieve", ModeRead, "instruction_retrieve",
			"Retrieve expanded Markdown instructions for a skill or agent key. Deduplicates shared fragments across calls in one script; set includeSharedContract: false to omit the shared operating contract.",
			"logbook.instructions.retrieve(input: InstructionRetrieveInput): Promise<InstructionRetrieveResult>",
			"interface InstructionRetrieveInput { key: string; includeSharedContract?: boolean; omitFragments?: string[]; }",
			"interface InstructionRetrieveResult { version: string; body: string; }",
			[]),
		Op("instructions", "list", ModeRead, "resource_list",
			"List all instruction sources in ascending key order without source bodies.",
			"logbook.instructions.list(): Promise<InstructionListResult>",
			null,
			"interface InstructionListResult { version: string; items: InstructionSourceMeta[]; }",
			["InstructionSourceMeta"]),
		Op("instructions", "body", ModeRead, "resource_body",
			"Read unexpanded current or historical Markdown source for an instruction key.",
			"logbook.instructions.body(input: InstructionBodyInput): Promise<InstructionBodyResult>",
			"interface InstructionBodyInput { key: string; revision?: number; }",
			"interface InstructionBodyResult { resource: \"instructionSource\"; reference: string; revision: number; version: string; source: InstructionSourceMeta; body: string; }",
			["InstructionSourceMeta"]),
		Op("instructions", "history", ModeRead, "resource_history",
			"List revisions or read metadata for one revision of an instruction source.",
			"logbook.instructions.history(input: InstructionHistoryInput): Promise<InstructionHistoryResult>",
			"interface InstructionHistoryInput { key: string; action: \"list\" | \"revision\"; revision?: number; }",
			"type InstructionHistoryResult = Record<string, unknown>;",
			[]),
		Op("instructions", "inspect", ModeRead, "instruction_inspect",
			"Inspect instruction comparison with defaults, fragment dependencies, or preview pending changes without saving.",
			"logbook.instructions.inspect(input: InstructionInspectInput): Promise<InstructionInspectResult>",
			"interface InstructionInspectInput { action: \"compare\" | \"dependencies\" | \"preview\"; key: string; changes?: InstructionPreviewChange[]; }",
			"type InstructionInspectResult = Record<string, unknown>;",
			["InstructionPreviewChange"]),
		Op("instructions", "resetInspect", ModeRead, "instruction_reset",
			"Inspect impact of resetting one or all personal instruction sources and issue a confirmation token for a later run.",
			"logbook.instructions.resetInspect(input: InstructionResetInspectInput): Promise<InstructionResetInspectResult>",
			"interface InstructionResetInspectInput { scope: \"one\" | \"all\"; key?: string; }",
			"interface InstructionResetInspectResult { impact: Record<string, unknown>; confirmationToken: string; expiresAt: string; }",
			[]),

		// ---- instructions (write) ----
		Op("instructions", "update", ModeWrite, "instruction_update",
			"Save, commit, restore, create_fragment, or remove_fragment on personal instruction sources.",
			"logbook.instructions.update(input: InstructionUpdateInput): Promise<InstructionUpdateResult>",
			"interface InstructionUpdateInput { action: \"save\" | \"commit\" | \"restore\" | \"create_fragment\" | \"remove_fragment\"; key?: string; body?: string; revision?: number; expectedRevision?: number; changes?: InstructionCommitChange[]; }",
			"type InstructionUpdateResult = Record<string, unknown>;",
			["InstructionCommitChange"]),
		Op("instructions", "reset", ModeWrite, "instruction_reset",
			"Reset one or all personal instruction sources to release defaults using a confirmationToken from instructions.resetInspect.",
			"logbook.instructions.reset(input: InstructionResetInput): Promise<InstructionResetResult>",
			"interface InstructionResetInput { scope: \"one\" | \"all\"; confirmationToken: string; key?: string; expectedRevision?: number; expectedRevisions?: InstructionResetExpectedRevision[]; }",
			"type InstructionResetResult = Record<string, unknown>;",
			["InstructionResetExpectedRevision"]),

		// ---- orchestration (read) ----
		Op("orchestration", "read", ModeRead, "orchestration_read",
			"List orchestration runs or show one orchestration run with its sub-runs.",
			"logbook.orchestration.read(input: OrchestrationReadInput): Promise<OrchestrationReadResult>",
			"interface OrchestrationReadInput { action: \"list\" | \"show\"; runId?: string; initiativeId?: string; statuses?: string[]; limit?: number; }",
			"interface OrchestrationReadResult { run?: OrchestrationRun; runs?: OrchestrationRun[]; }",
			["OrchestrationRun"]),

		// ---- orchestration (write) ----
		Op("orchestration", "run", ModeWrite, "orchestration_run",
			"Start, update, or finish an orchestration run or sub-run.",
			"logbook.orchestration.run(input: OrchestrationRunInput): Promise<OrchestrationRunResult>",
			"interface OrchestrationRunInput { action: \"start\" | \"update\" | \"finish\" | \"subrun_start\" | \"subrun_finish\"; initiativeId?: string; runId?: string; subRunId?: string; phase?: string; currentWave?: number; summary?: string; status?: string; stopReason?: string; endedBy?: \"orchestrator\" | \"stop-hook\" | \"user\" | \"superseded\"; hostLabel?: string; workspaceLabel?: string; force?: boolean; role?: \"builder\" | \"gap-checker\" | \"completeness-checker\"; issueId?: string; wave?: number; }",
			"interface OrchestrationRunResult { run?: OrchestrationRun; subRun?: OrchestrationSubRun; }",
			["OrchestrationRun", "OrchestrationSubRun"]),
	];

	private static readonly Dictionary<string, CodeModeApiOperation> OperationsByName = Operations.ToDictionary(op => op.Operation, StringComparer.Ordinal);
	private static readonly HashSet<string> ValidNamespaces = new(Namespaces.Select(ns => ns.Namespace), StringComparer.Ordinal);

	public static IReadOnlyList<string> AllOperationNames { get; } = [.. Operations.Select(op => op.Operation)];

	public static IReadOnlyList<string> ReadOperationNames { get; } = [.. Operations.Where(op => op.Mode == ModeRead).Select(op => op.Operation)];

	public static IReadOnlyList<string> WriteOperationNames { get; } = [.. Operations.Where(op => op.Mode == ModeWrite).Select(op => op.Operation)];

	public static bool TryGetOperation(string operation, out CodeModeApiOperation? entry) =>
		OperationsByName.TryGetValue(operation, out entry);

	public static bool IsValidNamespace(string value) => ValidNamespaces.Contains(value);

	public static bool IsValidMode(string value) => value is ModeRead or ModeWrite or ModeAll;

	/// <summary>
	/// Resolves all shared TypeScript type declarations referenced directly or transitively by <paramref name="operations"/>,
	/// ordered dependencies-first without duplicates.
	/// </summary>
	public static IReadOnlyList<string> ResolveSharedTypes(IEnumerable<CodeModeApiOperation> operations)
	{
		var resolved = new List<string>();
		var visited = new HashSet<string>(StringComparer.Ordinal);

		void Visit(string name)
		{
			if (!visited.Add(name))
			{
				return;
			}

			if (!SharedTypeDefinitions.TryGetValue(name, out var def))
			{
				throw new InvalidOperationException($"Unknown shared TypeScript type referenced by catalog: {name}");
			}

			foreach (var dep in def.Dependencies)
			{
				Visit(dep);
			}

			resolved.Add(def.Declaration);
		}

		foreach (var op in operations)
		{
			foreach (var typeName in op.SharedTypeNames)
			{
				Visit(typeName);
			}
		}

		return resolved;
	}

	/// <summary>
	/// Searches the API catalog using optional structured filters.
	/// When all filters are omitted, returns a compact namespace and method overview.
	/// </summary>
	public static JsonObject Search(string? query = null, string? @namespace = null, string? mode = null)
	{
		var trimmedQuery = string.IsNullOrWhiteSpace(query) ? null : query.Trim();
		var trimmedNamespace = string.IsNullOrWhiteSpace(@namespace) ? null : @namespace.Trim();
		var trimmedMode = string.IsNullOrWhiteSpace(mode) ? null : mode.Trim();

		if (trimmedNamespace is not null && !IsValidNamespace(trimmedNamespace))
		{
			var allowed = string.Join(", ", Namespaces.Select(ns => ns.Namespace));
			throw new ArgumentException($"Invalid search_api input: namespace must be one of {allowed}, not {trimmedNamespace}.", nameof(@namespace));
		}

		if (trimmedMode is not null && !IsValidMode(trimmedMode))
		{
			throw new ArgumentException($"Invalid search_api input: mode must be read, write, or all, not {trimmedMode}.", nameof(mode));
		}

		if (trimmedQuery is null && trimmedNamespace is null && trimmedMode is null)
		{
			return BuildOverview();
		}

		var effectiveMode = trimmedMode ?? ModeAll;
		var tokens = trimmedQuery is null
			? []
			: trimmedQuery.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

		var matches = Operations
			.Where(op => trimmedNamespace is null || string.Equals(op.Namespace, trimmedNamespace, StringComparison.Ordinal))
			.Where(op => effectiveMode == ModeAll || string.Equals(op.Mode, effectiveMode, StringComparison.Ordinal))
			.Where(op => MatchesQuery(op, tokens))
			.ToList();

		var operationsArray = new JsonArray();
		foreach (var op in matches)
		{
			var item = new JsonObject
			{
				["operation"] = op.Operation,
				["namespace"] = op.Namespace,
				["method"] = op.Method,
				["mode"] = op.Mode,
				["summary"] = op.Summary,
				["signature"] = op.Signature,
				["inputType"] = op.InputType,
				["outputType"] = op.OutputType,
			};
			operationsArray.Add((JsonNode)item);
		}

		var sharedTypes = ResolveSharedTypes(matches);
		var sharedTypesArray = new JsonArray([.. sharedTypes.Select(t => (JsonNode)JsonValue.Create(t)!)]);

		return new JsonObject
		{
			["mode"] = "detail",
			["filters"] = new JsonObject
			{
				["query"] = trimmedQuery,
				["namespace"] = trimmedNamespace,
				["mode"] = effectiveMode,
			},
			["count"] = matches.Count,
			["operations"] = operationsArray,
			["sharedTypes"] = sharedTypesArray,
		};
	}

	private static JsonObject BuildOverview()
	{
		var namespacesArray = new JsonArray();
		foreach (var ns in Namespaces)
		{
			var readMethods = Operations
				.Where(op => op.Namespace == ns.Namespace && op.Mode == ModeRead)
				.Select(op => (JsonNode)JsonValue.Create(op.Method)!);
			var writeMethods = Operations
				.Where(op => op.Namespace == ns.Namespace && op.Mode == ModeWrite)
				.Select(op => (JsonNode)JsonValue.Create(op.Method)!);

			namespacesArray.Add((JsonNode)new JsonObject
			{
				["namespace"] = ns.Namespace,
				["description"] = ns.Description,
				["read"] = new JsonArray([.. readMethods]),
				["write"] = new JsonArray([.. writeMethods]),
			});
		}

		return new JsonObject
		{
			["mode"] = "overview",
			["totalOperations"] = Operations.Count,
			["namespaces"] = namespacesArray,
		};
	}

	private static bool MatchesQuery(CodeModeApiOperation op, string[] tokens)
	{
		if (tokens.Length == 0)
		{
			return true;
		}

		foreach (var token in tokens)
		{
			if (!ContainsToken(op, token))
			{
				return false;
			}
		}

		return true;
	}

	private static bool ContainsToken(CodeModeApiOperation op, string token) =>
		op.Operation.Contains(token, StringComparison.OrdinalIgnoreCase)
		|| op.ClassicTool.Contains(token, StringComparison.OrdinalIgnoreCase)
		|| op.Summary.Contains(token, StringComparison.OrdinalIgnoreCase)
		|| op.Signature.Contains(token, StringComparison.OrdinalIgnoreCase)
		|| (op.InputType is not null && op.InputType.Contains(token, StringComparison.OrdinalIgnoreCase))
		|| op.OutputType.Contains(token, StringComparison.OrdinalIgnoreCase);

	private static CodeModeApiOperation Op(
		string @namespace,
		string method,
		string mode,
		string classicTool,
		string summary,
		string signature,
		string? inputType,
		string outputType,
		string[] sharedTypeNames) =>
		new(@namespace, method, mode, classicTool, summary, signature, inputType, outputType, sharedTypeNames);
}
