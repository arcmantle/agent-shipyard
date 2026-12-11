using System.Text.Json;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage;
using AgentLogbook.Storage.Postgres.Entities;
using Npgsql;

namespace AgentLogbook.Storage.Postgres;

/// <summary>Runs the PostgreSQL implementation of <see cref="IEntityStore"/> on one data source.</summary>
public sealed class PostgresEntityStore(NpgsqlDataSource dataSource) : IEntityStore
{
	public Task<EntitySummary> CreateAsync(string tenantId, string? projectIdentity, string actorSubject, CreateEntityRequest request, CancellationToken cancellationToken) =>
		EntityStore.CreateAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<EntityDetails> GetDetailsAsync(string tenantId, string? projectIdentity, string entityId, CancellationToken cancellationToken) =>
		EntityStore.GetDetailsAsync(dataSource, tenantId, projectIdentity, entityId, cancellationToken);

	public Task<IReadOnlyList<EntitySummary>> ListAsync(string tenantId, string? projectIdentity, string? kind, CancellationToken cancellationToken) =>
		EntityStore.ListAsync(dataSource, tenantId, projectIdentity, kind, cancellationToken);

	public Task<QueryEntitiesResult> QueryAsync(string tenantId, string? projectIdentity, QueryEntitiesRequest request, CancellationToken cancellationToken) =>
		EntityStore.QueryAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<InitiativeBundle> GetInitiativeBundleAsync(string tenantId, string? projectIdentity, string initiativeId, CancellationToken cancellationToken) =>
		EntityStore.GetInitiativeBundleAsync(dataSource, tenantId, projectIdentity, initiativeId, cancellationToken);

	public Task<StatusUpdateResult> UpdateStatusAsync(string tenantId, string? projectIdentity, string actorSubject, string entityId, string? status, System.Text.Json.JsonElement? workspaceObservation, CancellationToken cancellationToken) =>
		EntityStore.UpdateStatusAsync(dataSource, tenantId, projectIdentity, actorSubject, entityId, status, workspaceObservation, cancellationToken);

	public Task<StatusUpdateResult> ArchiveAsync(string tenantId, string? projectIdentity, string actorSubject, string entityId, CancellationToken cancellationToken) =>
		EntityStore.ArchiveAsync(dataSource, tenantId, projectIdentity, actorSubject, entityId, cancellationToken);

	public Task<EntityRecord> SetBodyAsync(string tenantId, string? projectIdentity, string actorSubject, SetEntityBodyRequest request, CancellationToken cancellationToken) =>
		EntityStore.SetBodyAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<EntityRecord> UpdateAsync(string tenantId, string? projectIdentity, string actorSubject, UpdateEntityRequest request, CancellationToken cancellationToken) =>
		EntityStore.UpdateAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<MoveResult> MoveAsync(string tenantId, string? projectIdentity, string actorSubject, MoveEntityRequest request, CancellationToken cancellationToken) =>
		EntityStore.MoveAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<DeleteResult> DeleteAsync(string tenantId, string? projectIdentity, string actorSubject, string entityId, CancellationToken cancellationToken) =>
		EntityStore.DeleteAsync(dataSource, tenantId, projectIdentity, actorSubject, entityId, cancellationToken);

	public Task<IReadOnlyList<HistoryEntryRecord>> ListHistoryAsync(string tenantId, string? projectIdentity, string entityId, CancellationToken cancellationToken) =>
		EntityStore.ListHistoryAsync(dataSource, tenantId, projectIdentity, entityId, cancellationToken);

	public Task<MaterializedEntityRevision> MaterializeAsync(string tenantId, string? projectIdentity, MaterializeEntityRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.MaterializeAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<MaterializedEntityRevision> RestoreAsync(string tenantId, string? projectIdentity, string actorSubject, RestoreEntityRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.RestoreAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<LinkResult> LinkAsync(string tenantId, string? projectIdentity, string actorSubject, RelationRequest request, CancellationToken cancellationToken) =>
		EntityStore.LinkAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<UnlinkResult> UnlinkAsync(string tenantId, string? projectIdentity, RelationRequest request, CancellationToken cancellationToken) =>
		EntityStore.UnlinkAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<EntityRelations> QueryRelationsAsync(string tenantId, string? projectIdentity, QueryEntityRelationsRequest request, CancellationToken cancellationToken) =>
		EntityStore.QueryRelationsAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<IReadOnlyList<EntityRecord>> ListOrphansAsync(string tenantId, string? projectIdentity, string? kind, CancellationToken cancellationToken) =>
		EntityStore.ListOrphansAsync(dataSource, tenantId, projectIdentity, kind, cancellationToken);

	public Task<IReadOnlyList<RelationRecord>> ListAllRelationsAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.ListAllRelationsAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<ApplyRelationsResult> ApplyRelationsAsync(string tenantId, string? projectIdentity, IReadOnlyList<RelationRecord> relations, CancellationToken cancellationToken) =>
		EntityStore.ApplyRelationsAsync(dataSource, tenantId, projectIdentity, relations, cancellationToken);

	public Task<IReadOnlyList<EntityRecord>> ListProjectAdrsAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.ListProjectAdrsAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<ProjectDiscovery> GetProjectDiscoveryAsync(string tenantId, string? projectIdentity, string? projectId, CancellationToken cancellationToken) =>
		EntityStore.GetProjectDiscoveryAsync(dataSource, tenantId, projectIdentity, projectId, cancellationToken);

	public Task<ProjectSummary> GetProjectSummaryAsync(string tenantId, string? projectIdentity, string? projectId, CancellationToken cancellationToken) =>
		EntityStore.GetProjectSummaryAsync(dataSource, tenantId, projectIdentity, projectId, cancellationToken);

	public Task<InitiativeDetail> GetInitiativeDetailAsync(string tenantId, string? projectIdentity, string? initiativeId, CancellationToken cancellationToken) =>
		EntityStore.GetInitiativeDetailAsync(dataSource, tenantId, projectIdentity, initiativeId, cancellationToken);

	public Task<InitiativeTabData> GetInitiativeTabAsync(string tenantId, string? projectIdentity, string? initiativeId, string? tab, CancellationToken cancellationToken) =>
		EntityStore.GetInitiativeTabAsync(dataSource, tenantId, projectIdentity, initiativeId, tab, cancellationToken);

	public Task<IReadOnlyList<UserDirectoryRecord>> ListUsersAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.ListUsersAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<UserDirectoryRecord> UpsertUserAsync(string tenantId, string? projectIdentity, string authenticationSubject, string? displayName, CancellationToken cancellationToken) =>
		EntityStore.UpsertUserAsync(dataSource, tenantId, projectIdentity, authenticationSubject, displayName, cancellationToken);

	public Task<string> GetSnapshotSignatureAsync(string tenantId, CancellationToken cancellationToken) =>
		EntityStore.GetSnapshotSignatureAsync(dataSource, tenantId, cancellationToken);

	public Task<DatabaseSnapshot> GetDatabaseSnapshotAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.GetDatabaseSnapshotAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<ProjectSnapshot> GetProjectSnapshotAsync(string tenantId, string? projectIdentity, string projectId, CancellationToken cancellationToken) =>
		EntityStore.GetProjectSnapshotAsync(dataSource, tenantId, projectIdentity, projectId, cancellationToken);

	public Task<PlanEntrySummary> CreatePlanEntryAsync(string tenantId, string? projectIdentity, string actorSubject, CreatePlanEntryRequest request, CancellationToken cancellationToken) =>
		EntityStore.CreatePlanEntryAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<PlanEntryRecord> GetPlanEntryAsync(string tenantId, string? projectIdentity, string entryId, CancellationToken cancellationToken) =>
		EntityStore.GetPlanEntryAsync(dataSource, tenantId, projectIdentity, entryId, cancellationToken);

	public Task<PlanEntryRecord> UpdatePlanEntryAsync(string tenantId, string? projectIdentity, string actorSubject, UpdatePlanEntryRequest request, CancellationToken cancellationToken) =>
		EntityStore.UpdatePlanEntryAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<PlanEntryRecord> DeletePlanEntryAsync(string tenantId, string? projectIdentity, string actorSubject, DeletePlanEntryRequest request, CancellationToken cancellationToken) =>
		EntityStore.DeletePlanEntryAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<LinkResult> LinkPlanEntryEntityAsync(string tenantId, string? projectIdentity, string actorSubject, PlanEntryLinkRequest request, CancellationToken cancellationToken) =>
		EntityStore.LinkPlanEntryEntityAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<UnlinkResult> UnlinkPlanEntryEntityAsync(string tenantId, string? projectIdentity, string actorSubject, PlanEntryLinkRequest request, CancellationToken cancellationToken) =>
		EntityStore.UnlinkPlanEntryEntityAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<IReadOnlyList<PlanEntryRecord>> ListPlanEntriesAsync(string tenantId, string? projectIdentity, string? planId, CancellationToken cancellationToken) =>
		EntityStore.ListPlanEntriesAsync(dataSource, tenantId, projectIdentity, planId, cancellationToken);

	public Task<PlanEntryPage> ListPlanEntryPageAsync(string tenantId, string? projectIdentity, ListPlanEntryPageRequest request, CancellationToken cancellationToken) =>
		EntityStore.ListPlanEntryPageAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<IReadOnlyList<PlanEntryHistoryEntry>> ListPlanEntryHistoryAsync(string tenantId, string? projectIdentity, string? entryId, CancellationToken cancellationToken) =>
		EntityStore.ListPlanEntryHistoryAsync(dataSource, tenantId, projectIdentity, entryId, cancellationToken);

	public Task<IssueCommentSummary> CreateIssueCommentAsync(string tenantId, string? projectIdentity, string actorSubject, CreateIssueCommentRequest request, CancellationToken cancellationToken) =>
		EntityStore.CreateIssueCommentAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<IssueCommentRecord> UpdateIssueCommentAsync(string tenantId, string? projectIdentity, string actorSubject, UpdateIssueCommentRequest request, CancellationToken cancellationToken) =>
		EntityStore.UpdateIssueCommentAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<IssueCommentRecord> DeleteIssueCommentAsync(string tenantId, string? projectIdentity, string actorSubject, DeleteIssueCommentRequest request, CancellationToken cancellationToken) =>
		EntityStore.DeleteIssueCommentAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<IssueCommentPage> ListIssueCommentsAsync(string tenantId, string? projectIdentity, ListIssueCommentsRequest request, CancellationToken cancellationToken) =>
		EntityStore.ListIssueCommentsAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<IReadOnlyList<IssueCommentHistoryEntry>> ListIssueCommentHistoryAsync(string tenantId, string? projectIdentity, string? commentId, CancellationToken cancellationToken) =>
		EntityStore.ListIssueCommentHistoryAsync(dataSource, tenantId, projectIdentity, commentId, cancellationToken);

	public Task<IssueBreakdownDraft> CreateIssueBreakdownDraftAsync(string tenantId, string? projectIdentity, string actorSubject, CreateIssueBreakdownDraftRequest request, CancellationToken cancellationToken) =>
		EntityStore.CreateIssueBreakdownDraftAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<IssueBreakdownDraft> GetIssueBreakdownDraftAsync(string tenantId, string? projectIdentity, string? draftId, CancellationToken cancellationToken) =>
		EntityStore.GetIssueBreakdownDraftAsync(dataSource, tenantId, projectIdentity, draftId, cancellationToken);

	public Task<IssueBreakdownDraft> GetLatestIssueBreakdownDraftAsync(string tenantId, string? projectIdentity, string? targetId, CancellationToken cancellationToken) =>
		EntityStore.GetLatestIssueBreakdownDraftAsync(dataSource, tenantId, projectIdentity, targetId, cancellationToken);

	public Task<IssueBreakdownApprovalResult> ApproveIssueBreakdownDraftAsync(string tenantId, string? projectIdentity, string actorSubject, ApproveIssueBreakdownDraftRequest request, CancellationToken cancellationToken) =>
		EntityStore.ApproveIssueBreakdownDraftAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<SearchResponse> SearchAsync(string tenantId, string? projectIdentity, SearchRequest? request, CancellationToken cancellationToken) =>
		EntityStore.SearchAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<PlanConfirmationResult> ConfirmPlanAsync(string tenantId, string? projectIdentity, string actorSubject, ConfirmPlanRequest request, CancellationToken cancellationToken) =>
		EntityStore.ConfirmPlanAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<ContextListResult> ListContextsAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.ListContextsAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<ContextDetails> GetContextDetailsAsync(string tenantId, string? projectIdentity, GetContextDetailsRequest request, CancellationToken cancellationToken) =>
		EntityStore.GetContextDetailsAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<ContextDirectory> GetContextDirectoryAsync(string tenantId, string? projectIdentity, CancellationToken cancellationToken) =>
		EntityStore.GetContextDirectoryAsync(dataSource, tenantId, projectIdentity, cancellationToken);

	public Task<QueryContextDirectoryResult> QueryContextDirectoryAsync(string tenantId, string? projectIdentity, QueryContextDirectoryRequest request, CancellationToken cancellationToken) =>
		EntityStore.QueryContextDirectoryAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<ContextWriteResult> UpsertContextAsync(string tenantId, string? projectIdentity, string actorSubject, UpsertContextRequest request, CancellationToken cancellationToken) =>
		EntityStore.UpsertContextAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<DefineContextTermAcknowledgement> DefineContextTermAsync(string tenantId, string? projectIdentity, string actorSubject, DefineContextTermRequest request, CancellationToken cancellationToken) =>
		EntityStore.DefineContextTermAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<ForgetContextTermResult> ForgetContextTermAsync(string tenantId, string? projectIdentity, string actorSubject, ForgetContextTermRequest request, CancellationToken cancellationToken) =>
		EntityStore.ForgetContextTermAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<MaterializedContextRevision> MaterializeContextRevisionAsync(string tenantId, string? projectIdentity, MaterializeContextRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.MaterializeContextRevisionAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<MaterializedContextTermRevision> MaterializeContextTermRevisionAsync(string tenantId, string? projectIdentity, MaterializeContextTermRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.MaterializeContextTermRevisionAsync(dataSource, tenantId, projectIdentity, request, cancellationToken);

	public Task<MaterializedContextRevision> RestoreContextRevisionAsync(string tenantId, string? projectIdentity, string actorSubject, RestoreContextRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.RestoreContextRevisionAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);

	public Task<MaterializedContextTermRevision> RestoreContextTermRevisionAsync(string tenantId, string? projectIdentity, string actorSubject, RestoreContextTermRevisionRequest request, CancellationToken cancellationToken) =>
		EntityStore.RestoreContextTermRevisionAsync(dataSource, tenantId, projectIdentity, actorSubject, request, cancellationToken);
}
