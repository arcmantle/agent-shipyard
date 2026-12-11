using AgentLogbook.Core.Entities;
using AgentLogbook.Core.Identity;
using AgentLogbook.Core.Rpc;
using AgentLogbook.Storage.Postgres.Synchronize;
using AgentLogbook.Storage.Postgres.Workspaces;
using Npgsql;

namespace AgentLogbook.Storage.Postgres.Entities;

/// <summary>
/// The entity records of one tenant: create, read with relations, list and query. It is the port of the TypeScript
/// <c>PgEntityStore</c> and <c>PgStore</c> methods of the same names, with the SQL of the TypeScript Postgres storage. Every call is one
/// transaction that is scoped to the tenant for row-level security, and acts in the project that the project identity names.
/// </summary>
public static class EntityStore
{
	/// <summary>Creates an entity under an optional structural parent and writes its first revision. The author is the user of the login.</summary>
	/// <exception cref="EntityException">The request breaks a workflow rule or names a record that does not exist.</exception>
	public static Task<EntitySummary> CreateAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string actorSubject,
		CreateEntityRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.CreateAsync(actorSubject, request), cancellationToken);
	}

	/// <summary>An entity with the relations around it, its derived status, and for an issue its completion observations and comments.</summary>
	/// <exception cref="EntityException">No entity has the ID, reference or short reference, or the workspace has no such entity.</exception>
	public static Task<EntityDetails> GetDetailsAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string entityId,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(entityId);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.GetDetailsAsync(entityId), cancellationToken);
	}

	/// <summary>The entities of one kind in the current project, by ID, with derived statuses.</summary>
	public static Task<IReadOnlyList<EntitySummary>> ListAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string? kind,
		CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListAsync(kind), cancellationToken);

	/// <summary>The entities of one kind that match the filters, with the total before the limit.</summary>
	public static Task<QueryEntitiesResult> QueryAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		QueryEntitiesRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.QueryAsync(request), cancellationToken);
	}

	/// <summary>An initiative with everything it reaches through relations, and the links between those records.</summary>
	/// <exception cref="EntityException">The selector names no entity, or an entity that is not an initiative.</exception>
	public static Task<InitiativeBundle> GetInitiativeBundleAsync(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		string initiativeId,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(initiativeId);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.GetInitiativeBundleAsync(initiativeId), cancellationToken);
	}

	/// <summary>Sets the status of an entity. A status that the graph derives, or that an open blocker or sub-issue forbids, is refused.</summary>
	public static Task<StatusUpdateResult> UpdateStatusAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, string entityId, string? status,
		System.Text.Json.JsonElement? workspaceObservation = null, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.UpdateStatusAsync(actorSubject, entityId, status, workspaceObservation), cancellationToken);

	/// <summary>Sets the status that ends the life of the entity kind: done, approved, archived or superseded.</summary>
	public static Task<StatusUpdateResult> ArchiveAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, string entityId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ArchiveAsync(actorSubject, entityId), cancellationToken);

	/// <summary>Replaces the body of an entity when the expected revision and content hash are the current ones.</summary>
	/// <exception cref="EntityConflictError">The revision or the content hash is stale.</exception>
	public static Task<EntityRecord> SetBodyAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, SetEntityBodyRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.SetBodyAsync(actorSubject, request), cancellationToken);
	}

	/// <summary>Edits the title, body, category, priority or type of an entity when the expected revision and content hash are the current ones.</summary>
	/// <exception cref="EntityConflictError">The revision or the content hash is stale.</exception>
	public static Task<EntityRecord> UpdateAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, UpdateEntityRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.UpdateAsync(actorSubject, request), cancellationToken);
	}

	/// <summary>Moves an entity under another structural parent.</summary>
	public static Task<MoveResult> MoveAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, MoveEntityRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.MoveAsync(actorSubject, request), cancellationToken);
	}

	/// <summary>Removes an entity. Its row stays as a tombstone so that its history can still be read and restored.</summary>
	public static Task<DeleteResult> DeleteAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, string entityId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.DeleteAsync(actorSubject, entityId), cancellationToken);

	/// <summary>Every revision of an entity, oldest first. An entity that does not exist has no history.</summary>
	public static Task<IReadOnlyList<HistoryEntryRecord>> ListHistoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string entityId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListHistoryAsync(entityId), cancellationToken);

	/// <summary>An entity as it was at one revision.</summary>
	/// <exception cref="EntityRevisionError">The entity does not exist, the revision is out of range, or the chain is broken.</exception>
	public static async Task<MaterializedEntityRevision> MaterializeAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, MaterializeEntityRevisionRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.MaterializeAsync(request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.Entity, result.HeadRevision, result.TargetRevision);
		return result;
	}

	/// <summary>Writes an earlier revision as a new head revision.</summary>
	/// <exception cref="EntityConflictError">The revision or the content hash is stale.</exception>
	public static async Task<MaterializedEntityRevision> RestoreAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, RestoreEntityRevisionRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.RestoreAsync(actorSubject, request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.Entity, request.ExpectedRevision, request.Revision);
		return result;
	}

	/// <summary>Creates a relation between two entities. A relation that exists already is reported as not created.</summary>
	/// <exception cref="EntityException">The pair is not allowed, the relation would form a cycle, or an entity does not exist.</exception>
	public static Task<LinkResult> LinkAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, RelationRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.LinkAsync(actorSubject, request), cancellationToken);
	}

	/// <summary>Removes a relation. A structural relation that would leave a subtree without an initiative, or an entity without its last parent, is refused.</summary>
	/// <exception cref="EntityException">The relation does not exist, or removing it breaks a structure rule.</exception>
	public static Task<UnlinkResult> UnlinkAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, RelationRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.UnlinkAsync(request), cancellationToken);
	}

	/// <summary>The relations around an entity, by direction and type, with derived statuses.</summary>
	public static Task<EntityRelations> QueryRelationsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, QueryEntityRelationsRequest request, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(request);
		return RunAsync(dataSource, tenantId, projectIdentity, session => session.QueryRelationsAsync(request), cancellationToken);
	}

	/// <summary>The entities that no initiative reaches. Initiatives, ADRs, projects and epics are never listed.</summary>
	public static Task<IReadOnlyList<EntityRecord>> ListOrphansAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? kind, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListOrphansAsync(kind), cancellationToken);

	/// <summary>The relations of the current project.</summary>
	public static Task<IReadOnlyList<RelationRecord>> ListAllRelationsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListAllRelationsAsync(), cancellationToken);

	/// <summary>Adds the relations that are not there yet.</summary>
	public static Task<ApplyRelationsResult> ApplyRelationsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, IReadOnlyList<RelationRecord> relations, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ApplyRelationsAsync(relations), cancellationToken);

	/// <summary>The ADRs of the current project that no initiative records.</summary>
	public static Task<IReadOnlyList<EntityRecord>> ListProjectAdrsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListProjectAdrsAsync(), cancellationToken);

	/// <summary>The projects of the tenant with their epic and initiative counts.</summary>
	public static Task<ProjectDiscovery> GetProjectDiscoveryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? projectId, CancellationToken cancellationToken = default) =>
		RunTenantWideAsync(dataSource, tenantId, projectIdentity, session => session.GetProjectDiscoveryAsync(projectId), cancellationToken);

	/// <summary>The epics of a project with the counts of their initiatives.</summary>
	public static Task<ProjectSummary> GetProjectSummaryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? projectId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetProjectSummaryAsync(projectId), cancellationToken);

	/// <summary>One initiative.</summary>
	public static Task<InitiativeDetail> GetInitiativeDetailAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? initiativeId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetInitiativeDetailAsync(initiativeId), cancellationToken);

	/// <summary>The records of one tab of an initiative page.</summary>
	public static Task<InitiativeTabData> GetInitiativeTabAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? initiativeId, string? tab, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetInitiativeTabAsync(initiativeId, tab), cancellationToken);

	/// <summary>The users of the tenant.</summary>
	public static Task<IReadOnlyList<UserDirectoryRecord>> ListUsersAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunTenantWideAsync(dataSource, tenantId, projectIdentity, session => session.ListUsersAsync(), cancellationToken);

	/// <summary>Registers a user or changes the display name of a known user.</summary>
	public static Task<UserDirectoryRecord> UpsertUserAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string authenticationSubject, string? displayName, CancellationToken cancellationToken = default) =>
		RunTenantWideAsync(dataSource, tenantId, projectIdentity, session => session.UpsertUserDirectoryAsync(authenticationSubject, displayName), cancellationToken);

	/// <summary>A text that changes when the data of the tenant changes.</summary>
	public static Task<string> GetSnapshotSignatureAsync(
		NpgsqlDataSource dataSource, string tenantId, CancellationToken cancellationToken = default) =>
		TenantTransaction.RunAsync(dataSource, tenantId, (connection, transaction) => SnapshotSignature.ReadAsync(connection, transaction, tenantId, cancellationToken), cancellationToken);

	/// <summary>The data of the current project, or of the selected project, for the website and for export.</summary>
	public static Task<DatabaseSnapshot> GetDatabaseSnapshotAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetDatabaseSnapshotAsync(), cancellationToken);

	/// <summary>The data that one project reaches along structural relations. A project that does not exist is <c>unavailable</c>.</summary>
	public static Task<ProjectSnapshot> GetProjectSnapshotAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string projectId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetProjectSnapshotAsync(projectId), cancellationToken);

	/// <summary>Adds an entry to a Plan. A draft Plan with its first entry becomes in-progress, and a ready Plan is reopened.</summary>
	public static Task<PlanEntrySummary> CreatePlanEntryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, CreatePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.CreatePlanEntryAsync(actorSubject, request), cancellationToken);

	/// <summary>A Plan entry with its body.</summary>
	public static Task<PlanEntryRecord> GetPlanEntryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string entryId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetPlanEntryAsync(entryId), cancellationToken);

	/// <summary>Replaces the body of a Plan entry.</summary>
	/// <exception cref="PlanEntryConflictError">The revision or the content hash is stale.</exception>
	public static Task<PlanEntryRecord> UpdatePlanEntryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, UpdatePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.UpdatePlanEntryAsync(actorSubject, request), cancellationToken);

	/// <summary>Deletes a Plan entry. The entry stays as a tombstone without a body.</summary>
	/// <exception cref="PlanEntryConflictError">The revision or the content hash is stale.</exception>
	public static Task<PlanEntryRecord> DeletePlanEntryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, DeletePlanEntryRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.DeletePlanEntryAsync(actorSubject, request), cancellationToken);

	/// <summary>Makes a Plan entry reference an entity. The relation type is <c>informs</c>.</summary>
	public static Task<LinkResult> LinkPlanEntryEntityAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, PlanEntryLinkRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.LinkPlanEntryEntityAsync(actorSubject, request), cancellationToken);

	/// <summary>Removes the reference of a Plan entry to an entity.</summary>
	public static Task<UnlinkResult> UnlinkPlanEntryEntityAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, PlanEntryLinkRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.UnlinkPlanEntryEntityAsync(actorSubject, request), cancellationToken);

	/// <summary>Every entry of a Plan, oldest first.</summary>
	public static Task<IReadOnlyList<PlanEntryRecord>> ListPlanEntriesAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? planId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListPlanEntriesAsync(planId), cancellationToken);

	/// <summary>One page of the entries of a Plan, newest page first, or all of them.</summary>
	public static Task<PlanEntryPage> ListPlanEntryPageAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, ListPlanEntryPageRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListPlanEntryPageAsync(request), cancellationToken);

	/// <summary>Every revision of a Plan entry, oldest first. An entry that does not exist has no history.</summary>
	public static Task<IReadOnlyList<PlanEntryHistoryEntry>> ListPlanEntryHistoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? entryId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListPlanEntryHistoryAsync(entryId), cancellationToken);

	/// <summary>Adds a comment to an issue of the selected project. The result has no body.</summary>
	public static Task<IssueCommentSummary> CreateIssueCommentAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, CreateIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.CreateIssueCommentAsync(actorSubject, request), cancellationToken);

	/// <summary>Replaces the body of a comment, and optionally its referenced issues, from the head that the request names.</summary>
	/// <exception cref="IssueCommentConflictError">The revision or the content hash is stale.</exception>
	public static Task<IssueCommentRecord> UpdateIssueCommentAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, UpdateIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.UpdateIssueCommentAsync(actorSubject, request), cancellationToken);

	/// <summary>Deletes a comment from the head that the request names. The comment stays as a placeholder.</summary>
	/// <exception cref="IssueCommentConflictError">The revision or the content hash is stale.</exception>
	public static Task<IssueCommentRecord> DeleteIssueCommentAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, DeleteIssueCommentRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.DeleteIssueCommentAsync(actorSubject, request), cancellationToken);

	/// <summary>One page of the comments of an issue, oldest first, or all of them.</summary>
	public static Task<IssueCommentPage> ListIssueCommentsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, ListIssueCommentsRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListIssueCommentsAsync(request), cancellationToken);

	/// <summary>Every revision of a comment, oldest first. A comment that does not exist has no history.</summary>
	public static Task<IReadOnlyList<IssueCommentHistoryEntry>> ListIssueCommentHistoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? commentId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListIssueCommentHistoryAsync(commentId), cancellationToken);

	/// <summary>Stores a proposed issue graph for an initiative or user story. An earlier active draft of the target is superseded.</summary>
	public static Task<IssueBreakdownDraft> CreateIssueBreakdownDraftAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, CreateIssueBreakdownDraftRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.CreateIssueBreakdownDraftAsync(actorSubject, request), cancellationToken);

	/// <summary>A draft by its ID.</summary>
	public static Task<IssueBreakdownDraft> GetIssueBreakdownDraftAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? draftId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetIssueBreakdownDraftAsync(draftId), cancellationToken);

	/// <summary>The active draft of a target.</summary>
	public static Task<IssueBreakdownDraft> GetLatestIssueBreakdownDraftAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string? targetId, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetLatestIssueBreakdownDraftAsync(targetId), cancellationToken);

	/// <summary>Creates the whole issue graph of a draft in one transaction when the digest is the digest of the draft.</summary>
	public static Task<IssueBreakdownApprovalResult> ApproveIssueBreakdownDraftAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, ApproveIssueBreakdownDraftRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ApproveIssueBreakdownDraftAsync(actorSubject, request), cancellationToken);

	/// <summary>Searches the entities, contexts, glossary terms, issue comments and Plan entries of the tenant. A request that cannot be read, and a failed read, answer <c>operational-error</c>.</summary>
	public static Task<SearchResponse> SearchAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, SearchRequest? request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.SearchAsync(request), cancellationToken);

	/// <summary>Confirms a Plan when the digest is the digest of its current state and it has no active question.</summary>
	public static Task<PlanConfirmationResult> ConfirmPlanAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, ConfirmPlanRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ConfirmPlanAsync(actorSubject, request), cancellationToken);

	/// <summary>Every glossary of the project: the shared one and one for each initiative.</summary>
	public static Task<ContextListResult> ListContextsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ListContextsAsync(), cancellationToken);

	/// <summary>The glossary of a scope with its terms.</summary>
	public static Task<ContextDetails> GetContextDetailsAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, GetContextDetailsRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetContextDetailsAsync(request), cancellationToken);

	/// <summary>The shared glossary, the initiative glossaries and the merged terms.</summary>
	public static Task<ContextDirectory> GetContextDirectoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.GetContextDirectoryAsync(), cancellationToken);

	/// <summary>The directory filtered by a query, a view and the conflicts-only flag.</summary>
	public static Task<QueryContextDirectoryResult> QueryContextDirectoryAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, QueryContextDirectoryRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.QueryContextDirectoryAsync(request), cancellationToken);

	/// <summary>Saves the title and the summary of a glossary.</summary>
	public static Task<ContextWriteResult> UpsertContextAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, UpsertContextRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.UpsertContextAsync(actorSubject, request), cancellationToken);

	/// <summary>Defines or changes a term.</summary>
	public static Task<DefineContextTermAcknowledgement> DefineContextTermAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, DefineContextTermRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.DefineContextTermAsync(actorSubject, request), cancellationToken);

	/// <summary>Removes a term. The term stays as a tombstone.</summary>
	public static Task<ForgetContextTermResult> ForgetContextTermAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, ForgetContextTermRequest request, CancellationToken cancellationToken = default) =>
		RunAsync(dataSource, tenantId, projectIdentity, session => session.ForgetContextTermAsync(actorSubject, request), cancellationToken);

	/// <summary>A glossary at one revision.</summary>
	public static async Task<MaterializedContextRevision> MaterializeContextRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, MaterializeContextRevisionRequest request, CancellationToken cancellationToken = default)
	{
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.MaterializeContextRevisionAsync(request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.Context, result.HeadRevision, result.TargetRevision);
		return result;
	}

	/// <summary>A term at one revision.</summary>
	public static async Task<MaterializedContextTermRevision> MaterializeContextTermRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, MaterializeContextTermRevisionRequest request, CancellationToken cancellationToken = default)
	{
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.MaterializeContextTermRevisionAsync(request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.ContextTerm, result.HeadRevision, result.TargetRevision);
		return result;
	}

	/// <summary>Restores a revision of a glossary as a new head.</summary>
	public static async Task<MaterializedContextRevision> RestoreContextRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, RestoreContextRevisionRequest request, CancellationToken cancellationToken = default)
	{
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.RestoreContextRevisionAsync(actorSubject, request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.Context, request.ExpectedRevision, request.Revision);
		return result;
	}

	/// <summary>Restores a revision of a term as a new head.</summary>
	public static async Task<MaterializedContextTermRevision> RestoreContextTermRevisionAsync(
		NpgsqlDataSource dataSource, string tenantId, string? projectIdentity, string actorSubject, RestoreContextTermRevisionRequest request, CancellationToken cancellationToken = default)
	{
		var result = await RunAsync(dataSource, tenantId, projectIdentity, session => session.RestoreContextTermRevisionAsync(actorSubject, request), cancellationToken);
		HistoryMaterializationDepths.Record(dataSource, tenantId, HistoryRecordKind.ContextTerm, request.ExpectedRevision, request.Revision);
		return result;
	}

	/// <summary>
	/// Runs a read that spans every project of the tenant. It resolves no project, so it never registers the default project: discovery tells
	/// which projects exist and must not change the snapshot signature of an unused tenant. The session has no current project.
	/// </summary>
	private static Task<T> RunTenantWideAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		Func<EntitySession, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		return TenantTransaction.RunAsync(dataSource, tenantId, async (connection, transaction) =>
			await work(new EntitySession(connection, transaction, tenantId, string.Empty, projectIdentity, new TenantWorkspace(connection, transaction, tenantId, cancellationToken), cancellationToken)), cancellationToken);
	}

	private static Task<T> RunAsync<T>(
		NpgsqlDataSource dataSource,
		string tenantId,
		string? projectIdentity,
		Func<EntitySession, Task<T>> work,
		CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(dataSource);
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		return TenantTransaction.RunAsync(dataSource, tenantId, async (connection, transaction) =>
		{
			// The project resolves before anything else, in the same transaction: its registration is serialized by an advisory lock.
			var workspace = new TenantWorkspace(connection, transaction, tenantId, cancellationToken);
			var projectId = await workspace.ResolveCurrentProjectIdAsync(projectIdentity);
			return await work(new EntitySession(connection, transaction, tenantId, projectId, projectIdentity, workspace, cancellationToken));
		}, cancellationToken);
	}
}
