import type { components } from "@agent-logbook/core/api";

// The wire records of the API. They come from the generated OpenAPI types (web/core/src/generated/api.ts); nothing is copied by hand.
type Schemas = components["schemas"];

export type Entity = Schemas["EntityRecord"];
export type EntitySummary = Schemas["EntitySummary"];
export type Relation = Schemas["RelationRecord"];
export type IssueComment = Schemas["IssueCommentRecord"];
export type IssueCommentPage = Schemas["IssueCommentPage"];
export type PlanEntry = Schemas["PlanEntryRecord"];
export type PlanEntryPage = Schemas["PlanEntryPage"];
export type UserDirectoryEntry = Schemas["UserDirectoryRecord"];
export type ContextRecord = Schemas["ContextRecord"];
export type ContextTermRecord = Schemas["ContextTermRecord"];
export type ContextDetails = Schemas["ContextDetails"];
export type InitiativeRollup = Schemas["InitiativeRollup"];
export type OrchestrationRunRecord = Schemas["OrchestrationRunRecord"];
export type OrchestrationSubRunRecord = Schemas["OrchestrationSubRunRecord"];
export type OrchestrationRunsResponse = Schemas["OrchestrationRunsResponse"];
export type OrchestrationStopResponse = Schemas["OrchestrationStopResponse"];
export type StopOrchestrationRunSiteRequest = Schemas["StopOrchestrationRunSiteRequest"];
export type ExternalTrackerLinkRecord = Schemas["ExternalTrackerLinkRecord"];
export type ExternalTrackerVerifiedTask = Schemas["ExternalTrackerVerifiedTask"];
export type ExternalTrackerLinkResult = Schemas["ExternalTrackerLinkResult"];
export type ExternalTrackerLinkShowResult = Schemas["ExternalTrackerLinkShowResult"];
export type ExternalTrackerUnlinkResult = Schemas["ExternalTrackerUnlinkResult"];
export type ExternalTrackerProgressPreviewResult = Schemas["ExternalTrackerProgressPreviewResult"];
export type ExternalTrackerProgressPushResult = Schemas["ExternalTrackerProgressPushResult"];
export type ExternalTrackerPushToBoardResult = Schemas["ExternalTrackerPushToBoardResult"];
export type ExternalTrackerPushToBoardSiteRequest = Schemas["ExternalTrackerPushToBoardSiteRequest"];
export type ExternalTrackerCredentialStatusResult = Schemas["ExternalTrackerCredentialStatusResult"];
export type ExternalTrackerBoardsResult = Schemas["ExternalTrackerBoardsResult"];
export type ExternalTrackerSectionsResult = Schemas["ExternalTrackerSectionsResult"];
export type AsanaBoardInfo = Schemas["AsanaBoardInfo"];
export type AsanaSectionInfo = Schemas["AsanaSectionInfo"];
export type AsanaProjectSettings = Schemas["AsanaProjectSettings"];
export type ProjectExternalTrackersSettings = Schemas["ProjectExternalTrackersSettings"];
export type ProjectSettingsDocument = Schemas["ProjectSettingsDocument"];
export type ProjectSettingsRecord = Schemas["ProjectSettingsRecord"];
export type SetProjectSettingsAsanaSiteRequest = Schemas["SetProjectSettingsAsanaSiteRequest"];
export type ClearProjectSettingsProviderSiteRequest = Schemas["ClearProjectSettingsProviderSiteRequest"];
export type ExternalTrackerLinkSiteRequest = Schemas["ExternalTrackerLinkSiteRequest"];
export type ExternalTrackerInitiativeSiteRequest = Schemas["ExternalTrackerInitiativeSiteRequest"];
export type InitiativeProgressSummary = Schemas["InitiativeProgressSummary"];
export type ProgressSummaryCounts = Schemas["ProgressSummaryCounts"];
export type ProgressSummaryIssue = Schemas["ProgressSummaryIssue"];
export type ProjectChangeEvent = Schemas["ProjectChangeEvent"];
export type ProjectGroupRecord = Schemas["ProjectGroupRecord"];
export type ProjectGroupsResponse = Schemas["ProjectGroupsResponse"];
export type CreateProjectGroupRpcRequest = Schemas["CreateProjectGroupRpcRequest"];
export type EditProjectGroupRpcRequest = Schemas["EditProjectGroupRpcRequest"];
export type DeleteProjectGroupRpcRequest = Schemas["DeleteProjectGroupRpcRequest"];
export type AssignProjectGroupRpcRequest = Schemas["AssignProjectGroupRpcRequest"];
export type UnassignProjectGroupRpcRequest = Schemas["UnassignProjectGroupRpcRequest"];
export type ProjectGroupMutationResponse = Schemas["ProjectGroupMutationResponse"];
export type DeleteProjectGroupMutationResponse = Schemas["DeleteProjectGroupMutationResponse"];
export type UnassignProjectGroupMutationResponse = Schemas["UnassignProjectGroupMutationResponse"];
export type SearchCapability = Schemas["SearchCapability"];
/** The source types the search overlay can ask for. The OpenAPI document types the field as a plain string. */
export type SearchSourceType = "entity" | "context" | "context-term" | "plan-entry" | "issue-comment";

// The OpenAPI document types the search records with plain strings and optional fields. The site reads them through these closed forms.
type GeneratedTarget = Schemas["SearchNavigationTarget"];
export type SearchNavigationTarget =
	| GeneratedTarget & { type: "entity"; entityId: string }
	| GeneratedTarget & { type: "context" }
	| GeneratedTarget & { type: "context-term"; term: string }
	| GeneratedTarget & { type: "issue-comment"; issueId: string; commentId: string }
	| GeneratedTarget & { type: "plan-entry"; planId: string; entryId: string };
export type SearchResult = Omit<Schemas["SearchResult"], "identity" | "navigationTarget"> & {
	identity: Schemas["SearchResultIdentity"] & { sourceType: SearchSourceType };
	navigationTarget: SearchNavigationTarget;
};
export type SearchResponse =
	| { state: "available"; results: SearchResult[]; retrievalDiagnostics?: Schemas["SearchResponse"]["retrievalDiagnostics"] }
	| { state: "rebuilding" | "unsupported" | "operational-error" }
	| { state: "parse-error"; error: Schemas["SearchQueryParseError"] };
