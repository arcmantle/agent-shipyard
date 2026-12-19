
import type { AsanaBoardInfo, AsanaProjectSettings, AsanaSectionInfo, ClearProjectSettingsProviderSiteRequest, ContextDetails, ContextRecord, ContextTermRecord, Entity, EntitySummary, ExternalTrackerBoardsResult, ExternalTrackerCredentialStatusResult, ExternalTrackerInitiativeSiteRequest, ExternalTrackerLinkRecord, ExternalTrackerLinkResult, ExternalTrackerLinkShowResult, ExternalTrackerLinkSiteRequest, ExternalTrackerProgressPreviewResult, ExternalTrackerProgressPushResult, ExternalTrackerPushToBoardResult, ExternalTrackerPushToBoardSiteRequest, ExternalTrackerSectionsResult, ExternalTrackerUnlinkResult, ExternalTrackerVerifiedTask, InitiativeProgressSummary, InitiativeRollup, IssueComment, IssueCommentPage, OrchestrationRunRecord, OrchestrationRunsResponse, OrchestrationStopResponse, OrchestrationSubRunRecord, PlanEntry, PlanEntryPage, ProgressSummaryCounts, ProgressSummaryIssue, ProjectExternalTrackersSettings, ProjectSettingsDocument, ProjectSettingsRecord, Relation, SetProjectSettingsAsanaSiteRequest, StopOrchestrationRunSiteRequest, UserDirectoryEntry } from "./contract.js";

export type { AsanaBoardInfo, AsanaProjectSettings, AsanaSectionInfo, ClearProjectSettingsProviderSiteRequest, ContextDetails, ContextRecord, ContextTermRecord, Entity, EntitySummary, ExternalTrackerBoardsResult, ExternalTrackerCredentialStatusResult, ExternalTrackerInitiativeSiteRequest, ExternalTrackerLinkRecord, ExternalTrackerLinkResult, ExternalTrackerLinkShowResult, ExternalTrackerLinkSiteRequest, ExternalTrackerProgressPreviewResult, ExternalTrackerProgressPushResult, ExternalTrackerPushToBoardResult, ExternalTrackerPushToBoardSiteRequest, ExternalTrackerSectionsResult, ExternalTrackerUnlinkResult, ExternalTrackerVerifiedTask, InitiativeProgressSummary, InitiativeRollup, IssueComment, IssueCommentPage, OrchestrationRunRecord, OrchestrationRunsResponse, OrchestrationStopResponse, OrchestrationSubRunRecord, PlanEntry, PlanEntryPage, ProgressSummaryCounts, ProgressSummaryIssue, ProjectExternalTrackersSettings, ProjectSettingsDocument, ProjectSettingsRecord, Relation, SetProjectSettingsAsanaSiteRequest, StopOrchestrationRunSiteRequest, UserDirectoryEntry };

export type InitiativeOrchestrationBadgeKind = "orchestrating" | "blocked" | "stale";

export type InitiativeOrchestrationBadge = {
	kind: InitiativeOrchestrationBadgeKind;
	label: "Orchestrating" | "Blocked" | "Stale";
	activeSubRunCount: number;
	run: OrchestrationRunRecord;
};

export type BodySource = "authored" | "generated";

export type FixLink = {
	issue: Entity;
	userStory: Entity;
};

export type SubIssueLink = {
	parent: Entity;
	issue: Entity;
};

export type BlockerLink = {
	source: Entity;
	target: Entity;
};

export type ConstrainsLink = {
	adr: Entity;
	issue: Entity;
};

export type AdrRailEntry = {
	adr: Entity;
	scope: "project" | "initiative";
	scopeLabel: string;
};

export type InitiativeBundle = {
	initiative: Entity;
	entities: Entity[];
	prds: Entity[];
	userStories: Entity[];
	adrs: Entity[];
	issues: Entity[];
	relations?: Relation[];
	fixLinks: FixLink[];
	subIssueLinks: SubIssueLink[];
	blockerLinks: BlockerLink[];
	constrainsLinks: ConstrainsLink[];
};

export type InitiativeDetail = {
	initiative: Entity;
};

export type InitiativeSortCriterion = "changed" | "created" | "title";

export type EntityDetails = {
	entity: Entity;
	incoming: Array<{ relationType: string; entity: EntitySummary }>;
	outgoing: Array<{ relationType: string; entity: EntitySummary }>;
	planEntries: PlanEntry[];
	comments?: IssueCommentPage;
};

export type EpicInitiativeGroup = {
	epic: Entity;
	initiatives: InitiativeBundle[];
	completedInitiativeCount: number;
};

export type ProjectContextTermSource = {
	contextKey: string;
	contextTitle: string;
	scopeKind: string;
	scopeEntityId: string | null;
	scopeLabel: string;
	definition: string;
	avoid: string[];
	updatedAt: string;
};

export type ProjectContextTermEntry = {
	term: string;
	sources: ProjectContextTermSource[];
	hasSharedSource: boolean;
	hasDuplicates: boolean;
	hasConflictingDefinitions: boolean;
};

export type SnapshotContexts = {
	shared: ContextDetails;
	initiatives: ContextDetails[];
};

export type ProjectAdrSectionData = {
	projectAdrs: Entity[];
	initiativeAdrs: Array<{
		initiative: EntitySummary;
		adrs: Entity[];
	}>;
};

export type ProjectContextSectionData = {
	shared: ContextDetails;
	initiatives: ContextDetails[];
	terms: ProjectContextTermEntry[];
	duplicateTerms: string[];
};

export type Snapshot = {
	generatedAt: string;
	users: UserDirectoryEntry[];
	issueComments: Record<string, IssueCommentPage>;
	planEntries?: PlanEntry[];
	entities: Entity[];
	relations: Relation[];
	initiatives: InitiativeBundle[];
	orphans: Entity[];
	projectAdrs: Entity[];
	contexts: SnapshotContexts;
};

export type SiteConfig = {
	availableTenants: Array<{
		displayName: string;
		id: string;
	}>;
	currentTenant: string;
	dbPath: string;
	localEditor?: boolean;
};

export type ProjectRollup = {
	project: Entity;
	epicCount: number;
	initiativeCount: number;
	completedInitiativeCount: number;
};

export type ProjectDiscovery =
	| {
			kind: "available";
			projects: ProjectRollup[];
	  }
	| {
			kind: "unavailable";
	  };

export type ProjectSummaryEpicGroup = {
	epic: EntitySummary;
	initiatives: InitiativeRollup[];
};

export type ProjectSummary =
	| {
			kind: "available";
			project: EntitySummary;
			epics: ProjectSummaryEpicGroup[];
			counts: {
				epics: number;
				initiatives: number;
				completedInitiatives: number;
			};
	  }
	| {
			kind: "unavailable";
	  };

export type ViewMode = "overview" | "graph" | "raw";

export type PageMode = "list" | "initiative" | "entity" | "instructions" | "themes";

export type RootTab = "initiatives" | "adrs";

export type ContextPageTab = "all" | "global" | "initiatives";

export const CONSOLE_SECTIONS = ["initiatives", "orchestration", "adrs", "debt", "graph", "context", "settings"] as const;

export type ConsoleSection = (typeof CONSOLE_SECTIONS)[number];

export function isConsoleSection(value: string | null): value is ConsoleSection {
	return typeof value === "string" && (CONSOLE_SECTIONS as readonly string[]).includes(value);
}

export type DebtFilter = "lifecycle" | "category" | "priority";

export type InitiativeTab = "overview" | "runs" | "issues" | "plans" | "prds" | "adrs" | "context" | "userStories" | "debt" | "graph" | "integrations";

export type InitiativeTabData = {
	tab: InitiativeTab;
	records: Entity[];
	relations: Relation[];
	rollup?: InitiativeRollup;
	context?: ContextDetails;
};

export const PROJECT_GRAPH_KINDS = ["project", "epic", "initiative", "plan", "prd", "adr", "story", "issue", "debt"] as const;

export type ProjectGraphKind = (typeof PROJECT_GRAPH_KINDS)[number];

export type GraphNode = {
	key: string;
	id: string;
	label: string;
	fullLabel: string;
	kind: string;
	col: number;
	status?: string;
};

export type GraphEdge = {
	from: string;
	to: string;
	label?: string;
};

export type RelationshipGraph = {
	columns: string[];
	nodes: GraphNode[];
	edges: GraphEdge[];
};