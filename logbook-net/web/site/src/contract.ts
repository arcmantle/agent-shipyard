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
export type ProjectChangeEvent = Schemas["ProjectChangeEvent"];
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
