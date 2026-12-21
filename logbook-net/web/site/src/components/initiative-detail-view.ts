import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import type { TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "./theme-studio/popover.js";
import type { LogbookSelect, PopoverSelectOption } from "./theme-studio/popover.js";
import "./context-view.js";
import "./markdown-view.js";
import { onTablistKeyDown } from "./tablist-keyboard.js";
import "./reference-copy-button.js";
import "./record-browser-elements.js";
import "./relationship-graph.js";
import "./relationship-graph-filters.js";
import type { AsanaSectionInfo, Entity, ExternalTrackerProgressPreviewResult, InitiativeBundle, InitiativeTab, OrchestrationRunRecord, OrchestrationSubRunRecord, ProgressSummaryIssue, ProjectGraphKind } from "../models.js";
import { ExternalTrackerPushToBoardError, type AgentLogbookStore } from "../services/agent-logbook-store.js";
import { issueBrowserControlStyles, issueBrowserTypographyStyles } from "../styles/issue-browser-shared-styles.js";
import { ASANA_APP_URL, asanaBoardUrl, asanaSyncStyles, asanaTaskUrl, formatPushFeedback, formatPushToBoardFeedback, type AsanaFeedbackState } from "./initiative-asana-sync.js";
import {
	TRACKER_ONLY_STOP_NOTICE,
	formatWaveGroupCount,
	groupSubRunsByWave,
	orchestrationSharedStyles,
	runStatusTone,
	subRunStatusTone,
	type OrchestrationSubRunWaveGroup
} from "./orchestration-ui.js";

type IssueTreeNode = {
	issue: Entity;
	children: IssueTreeNode[];
};

type RecordTreeTab = "issues" | "userStories";
type RecordView = "list" | "tree";
type RankedRecord = { index: number; rank: number; record: Entity };
type InitiativeTabDefinition = {
	label: string;
	recordCount?: number;
	tab: InitiativeTab;
};

const RECENT_INITIATIVE_RUNS_LIMIT = 20;
const INITIATIVE_GRAPH_KINDS: ProjectGraphKind[] = ["initiative", "plan", "prd", "adr", "story", "issue", "debt"];
const INITIATIVE_TAB_DETAILS: Array<[Exclude<InitiativeTab, "overview">, string]> = [
	["runs", "Runs"],
	["issues", "Issues"],
	["plans", "Plans"],
	["prds", "PRDs"],
	["adrs", "ADRs"],
	["graph", "Graph"],
	["context", "Context"],
	["userStories", "User stories"],
	["debt", "Debt"],
	["integrations", "Integrations"]
];

class InitiativeDetailView extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		initiativeId: { attribute: false },
		cascade: { attribute: false },
		activeChildId: { attribute: false }
	};

	public store: AgentLogbookStore | null = null;
	public initiativeId: string | null = null;
	public cascade = false;
	public activeChildId: string | null = null;
	protected collapsedIssueIds = new Set<string>();
	protected collapsedOverviewSectionIds = new Set<string>();
	protected recordQuery = "";
	protected recordStatus = "current-work";
	protected issueRecordView: RecordView = "tree";
	protected userStoryRecordView: RecordView = "tree";
	protected visibleGraphKinds = new Set<ProjectGraphKind>(INITIATIVE_GRAPH_KINDS);
	protected stopError: string | null = null;
	protected stopNotice: string | null = null;
	protected stopFeedbackInitiativeId: string | null = null;
	protected asanaStateInitiativeId: string | null = null;
	protected asanaTargetInput = "";
	protected asanaRelinkOpen = false;
	protected asanaBusyAction: "link" | "relink" | "unlink" | "preview" | "push" | "push-to-board" | null = null;
	protected asanaFeedback: AsanaFeedbackState | null = null;
	protected asanaPreview: ExternalTrackerProgressPreviewResult | null = null;
	protected asanaPushColumnInput = "";
	protected asanaBoardSections: AsanaSectionInfo[] = [];
	protected asanaBoardSectionsBoardGid: string | null = null;
	protected asanaBoardSectionsLoading = false;
	protected asanaBoardSectionsError: string | null = null;
	protected asanaAutoLoadedSectionsKey: string | null = null;

	protected override updated() {
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle || store.initTab.get() !== "integrations") {
			return;
		}

		const initiativeId = bundle.initiative.id;
		const linkState = store.externalTrackerLinkForInitiative(initiativeId);
		const isUnlinked = linkState?.loading !== true && linkState?.data?.linked !== true;
		const configuredBoardGid = store.projectAsanaSettings.get()?.boardGid?.trim() ?? "";
		if (!isUnlinked || configuredBoardGid.length === 0 || this.asanaBoardSectionsLoading) {
			return;
		}

		const autoLoadKey = `${initiativeId}:${configuredBoardGid}`;
		if (this.asanaAutoLoadedSectionsKey === autoLoadKey) {
			return;
		}

		this.asanaAutoLoadedSectionsKey = autoLoadKey;
		void this.onAsanaLoadBoardColumns();
	}

	protected activeBundle() {
		const store = this.store;
		if (!store) {
			return null;
		}

		return store.bundleForInitiativeId(this.initiativeId ?? store.selectedInitiativeId.get());
	}

	protected getTabButtonId(tab: InitiativeTab): string {
		return `initiative-tab-${tab}`;
	}

	protected getTabPanelId(tab: InitiativeTab): string {
		return `initiative-panel-${tab}`;
	}

	protected onSelectEntityClick = (event: Event) => {
		if (this.cascade) {
			const childId = (event.currentTarget as HTMLElement).dataset.id;
			if (childId && this.initiativeId) {
				this.store?.drillCascade(this.initiativeId, childId);
			}

			return;
		}

		this.store?.selectEntityFromEvent(event);
	};

	protected onSetTab = (event: Event) => {
		const tab = (event.currentTarget as HTMLElement).dataset.tab as InitiativeTab | undefined;
		if (!tab) {
			return;
		}

		this.recordQuery = "";
		this.recordStatus = tab === "issues" || tab === "userStories" ? "current-work" : "all";
		this.store?.setInitTab(tab);
	};

	protected onRetryLoad = (event: Event) => {
		const target = event.currentTarget as HTMLElement;
		const initiativeId = target.dataset.initiativeId;
		const tab = target.dataset.tab as Exclude<InitiativeTab, "overview"> | undefined;
		if (!initiativeId) {
			return;
		}

		if (tab) {
			void this.store?.retryInitiativeTab(initiativeId, tab);
			return;
		}

		void this.store?.retryInitiativeDetail(initiativeId);
	};

	protected onContextQueryInput = (event: Event) => {
		this.recordQuery = (event.target as HTMLInputElement).value;
		this.requestUpdate();
	};

	protected onRecordQueryChange = (event: Event) => {
		this.recordQuery = (event as CustomEvent<{ query: string }>).detail.query;
		this.requestUpdate();
	};

	protected onRecordStatusChange = (event: Event) => {
		this.recordStatus = (event as CustomEvent<{ status: string }>).detail.status;
		this.requestUpdate();
	};

	protected onRecordViewChange = (event: Event) => {
		const { tab, view } = (event as CustomEvent<{ tab: RecordTreeTab; view: RecordView }>).detail;
		if (tab === "issues") {
			this.issueRecordView = view;
		} else {
			this.userStoryRecordView = view;
		}
		this.requestUpdate();
	};

	protected onRecordOpen = (event: Event) => {
		const record = (event as CustomEvent<{ record: Entity }>).detail.record;
		if (this.cascade && this.initiativeId) {
			this.store?.drillCascade(this.initiativeId, record.id);
			return;
		}

		void this.store?.openEntity(record.id);
	};

	protected onNodeOpen = (event: Event) => {
		const id = (event as CustomEvent<{ id: string }>).detail.id;
		if (!id) {
			return;
		}

		void this.store?.openEntity(id);
	};

	protected onToggleGraphKind = (event: Event) => {
		const kind = (event as CustomEvent<{ kind: ProjectGraphKind }>).detail.kind;
		if (!kind) {
			return;
		}

		const visibleKinds = new Set(this.visibleGraphKinds);
		if (visibleKinds.has(kind)) {
			visibleKinds.delete(kind);
		} else {
			visibleKinds.add(kind);
		}
		this.visibleGraphKinds = visibleKinds;
		this.requestUpdate();
	};

	protected onToggleIssueBranch = (event: Event) => {
		event.stopPropagation();
		const issueId = (event.currentTarget as HTMLElement).dataset.id;
		if (!issueId) {
			return;
		}

		if (this.collapsedIssueIds.has(issueId)) {
			this.collapsedIssueIds.delete(issueId);
		} else {
			this.collapsedIssueIds.add(issueId);
		}

		this.requestUpdate();
	};

	protected onToggleOverviewSection = (event: Event) => {
		const sectionId = (event.currentTarget as HTMLElement).dataset.sectionId;
		if (!sectionId) {
			return;
		}

		if (this.collapsedOverviewSectionIds.has(sectionId)) {
			this.collapsedOverviewSectionIds.delete(sectionId);
		} else {
			this.collapsedOverviewSectionIds.add(sectionId);
		}

		this.requestUpdate();
	};

	protected onOpenIssue = (event: Event) => {
		const issueId = (event.currentTarget as HTMLElement).dataset.openIssue;
		if (!issueId) {
			return;
		}

		if (this.cascade && this.initiativeId) {
			this.store?.drillCascade(this.initiativeId, issueId);
			return;
		}

		void this.store?.openEntity(issueId);
	};

	protected onStopRun = async (event: Event) => {
		const runRef = (event.currentTarget as HTMLElement).dataset.stopRun;
		const store = this.store;
		const bundle = this.activeBundle();
		if (!runRef || !store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		const run = store.orchestrationRunsForInitiative(initiativeId).find(
			(candidate) => candidate.reference === runRef || candidate.id === runRef
		);
		if (!run) {
			return;
		}

		this.stopError = null;
		this.stopNotice = null;
		this.stopFeedbackInitiativeId = initiativeId;
		this.requestUpdate();
		try {
			await store.stopOrchestrationRun(run);
			this.stopFeedbackInitiativeId = initiativeId;
			this.stopNotice = `Marked ${run.reference} stopped in the tracker. ${TRACKER_ONLY_STOP_NOTICE}`;
		} catch (error) {
			this.stopFeedbackInitiativeId = initiativeId;
			this.stopError = error instanceof Error ? error.message : String(error);
		}
		this.requestUpdate();
	};

	protected syncAsanaScope(initiativeId: string) {
		if (this.asanaStateInitiativeId === initiativeId) {
			return;
		}

		this.asanaStateInitiativeId = initiativeId;
		this.asanaTargetInput = "";
		this.asanaRelinkOpen = false;
		this.asanaBusyAction = null;
		this.asanaFeedback = null;
		this.asanaPreview = null;
		this.asanaPushColumnInput = "";
	}

	protected onAsanaOpenProjectSettings = () => {
		this.store?.selectSection("settings");
	};

	protected onAsanaPushColumnChange = (event: Event) => {
		const bundle = this.activeBundle();
		if (bundle) {
			this.syncAsanaScope(bundle.initiative.id);
		}
		const select = event.currentTarget as LogbookSelect;
		this.asanaPushColumnInput = select.value;
		this.requestUpdate();
	};

	protected onAsanaLoadBoardColumns = async () => {
		const store = this.store;
		const boardGid = store?.projectAsanaSettings.get()?.boardGid?.trim() ?? "";
		if (!store || boardGid.length === 0 || this.asanaBoardSectionsLoading) {
			return;
		}

		this.asanaBoardSectionsLoading = true;
		this.asanaBoardSectionsError = null;
		this.requestUpdate();
		try {
			const result = await store.listExternalTrackerSections(boardGid, "asana");
			this.asanaBoardSections = result.sections;
			this.asanaBoardSectionsBoardGid = boardGid;
			if (
				this.asanaPushColumnInput.length > 0 &&
				!result.sections.some((section) => section.gid === this.asanaPushColumnInput)
			) {
				this.asanaPushColumnInput = "";
			}
		} catch (error) {
			this.asanaBoardSections = [];
			this.asanaBoardSectionsError = error instanceof Error ? error.message : String(error);
		} finally {
			this.asanaBoardSectionsLoading = false;
			this.requestUpdate();
		}
	};

	protected onAsanaPushToBoard = async () => {
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		this.syncAsanaScope(initiativeId);
		if (this.asanaBusyAction !== null) {
			return;
		}

		this.asanaBusyAction = "push-to-board";
		this.asanaFeedback = null;
		this.requestUpdate();
		try {
			const selectedColumn = this.asanaPushColumnInput.trim();
			const result = await store.pushExternalTrackerToBoard(
				initiativeId,
				selectedColumn.length > 0 ? selectedColumn : null
			);
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaPushColumnInput = "";
			this.asanaFeedback = formatPushToBoardFeedback(result);
		} catch (error) {
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			if (error instanceof ExternalTrackerPushToBoardError && error.partialFailure && error.parentTaskGid) {
				this.asanaFeedback = {
					kind: "error",
					message: error.message,
					partialFailure: {
						parentTaskGid: error.parentTaskGid,
						parentTaskName: error.parentTaskName,
						parentTaskUrl: error.parentTaskUrl ?? asanaTaskUrl(error.parentTaskGid)
					}
				};
			} else {
				this.asanaFeedback = {
					kind: "error",
					message: error instanceof Error ? error.message : String(error)
				};
			}
		} finally {
			if (this.asanaStateInitiativeId === initiativeId) {
				this.asanaBusyAction = null;
				this.requestUpdate();
			}
		}
	};

	protected onAsanaTargetInput = (event: Event) => {
		const bundle = this.activeBundle();
		if (bundle) {
			this.syncAsanaScope(bundle.initiative.id);
		}
		const input = event.target as HTMLInputElement;
		this.asanaTargetInput = input.value;
		this.requestUpdate();
	};

	protected onAsanaOpenRelink = () => {
		const bundle = this.activeBundle();
		if (!bundle) {
			return;
		}

		this.syncAsanaScope(bundle.initiative.id);
		const currentLink = this.store?.externalTrackerLinkForInitiative(bundle.initiative.id)?.data?.link ?? null;
		this.asanaTargetInput = currentLink?.parentExternalId ?? "";
		this.asanaRelinkOpen = true;
		this.asanaFeedback = null;
		this.requestUpdate();
	};

	protected onAsanaCancelRelink = () => {
		this.asanaRelinkOpen = false;
		this.asanaTargetInput = "";
		this.requestUpdate();
	};

	protected onAsanaRetryLoad = () => {
		const bundle = this.activeBundle();
		if (!bundle || !this.store) {
			return;
		}

		void this.store.loadExternalTrackerLink(bundle.initiative.id, true);
	};

	protected onAsanaLinkSubmit = async (event: Event) => {
		event.preventDefault();
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		this.syncAsanaScope(initiativeId);
		if (this.asanaBusyAction !== null) {
			return;
		}
		const target = this.asanaTargetInput.trim();
		if (!target) {
			this.asanaFeedback = { kind: "error", message: "Enter an Asana task URL or numeric GID." };
			this.requestUpdate();
			return;
		}

		const isLinked = store.externalTrackerLinkForInitiative(initiativeId)?.data?.linked === true;
		const action = isLinked ? "relink" : "link";
		this.asanaBusyAction = action;
		this.asanaFeedback = null;
		this.requestUpdate();
		try {
			const result = isLinked
				? await store.relinkExternalTracker(initiativeId, target)
				: await store.linkExternalTracker(initiativeId, target);
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaTargetInput = "";
			this.asanaRelinkOpen = false;
			this.asanaFeedback = {
				kind: "success",
				message: isLinked
					? `Relinked initiative to Asana task ${result.verifiedTask.gid} (${result.verifiedTask.name}).`
					: `Linked initiative to Asana task ${result.verifiedTask.gid} (${result.verifiedTask.name}).`
			};
		} catch (error) {
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaFeedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.asanaStateInitiativeId === initiativeId) {
				this.asanaBusyAction = null;
				this.requestUpdate();
			}
		}
	};

	protected onAsanaUnlink = async () => {
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		this.syncAsanaScope(initiativeId);
		if (this.asanaBusyAction !== null) {
			return;
		}
		this.asanaBusyAction = "unlink";
		this.asanaFeedback = null;
		this.requestUpdate();
		try {
			await store.unlinkExternalTracker(initiativeId);
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaRelinkOpen = false;
			this.asanaTargetInput = "";
			this.asanaFeedback = {
				kind: "success",
				message: "Unlinked Asana task from this initiative. No Asana tasks were modified."
			};
		} catch (error) {
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaFeedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.asanaStateInitiativeId === initiativeId) {
				this.asanaBusyAction = null;
				this.requestUpdate();
			}
		}
	};

	protected onAsanaPreview = async () => {
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		this.syncAsanaScope(initiativeId);
		if (this.asanaBusyAction !== null) {
			return;
		}
		this.asanaBusyAction = "preview";
		this.asanaFeedback = null;
		this.requestUpdate();
		try {
			const preview = await store.previewExternalTrackerProgress(initiativeId);
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaPreview = preview;
		} catch (error) {
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaFeedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.asanaStateInitiativeId === initiativeId) {
				this.asanaBusyAction = null;
				this.requestUpdate();
			}
		}
	};

	protected onAsanaClosePreview = () => {
		this.asanaPreview = null;
		this.requestUpdate();
	};

	protected onAsanaPush = async () => {
		const store = this.store;
		const bundle = this.activeBundle();
		if (!store || !bundle) {
			return;
		}

		const initiativeId = bundle.initiative.id;
		this.syncAsanaScope(initiativeId);
		if (this.asanaBusyAction !== null) {
			return;
		}
		this.asanaBusyAction = "push";
		this.asanaFeedback = null;
		this.requestUpdate();
		try {
			const result = await store.pushExternalTrackerProgress(initiativeId);
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaFeedback = formatPushFeedback(result);
		} catch (error) {
			if (this.asanaStateInitiativeId !== initiativeId) {
				return;
			}
			this.asanaFeedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.asanaStateInitiativeId === initiativeId) {
				this.asanaBusyAction = null;
				this.requestUpdate();
			}
		}
	};

	protected renderAsanaPreviewList(title: string, issues: ProgressSummaryIssue[]) {
		return html`
		<div class="asana-preview-group">
			<h4>${title} (${issues.length})</h4>
			${when(
				issues.length > 0,
				() => html`
				<ul class="asana-preview-list">
					${repeat(issues, (issue) => issue.id, (issue) => html`
					<li>${issue.shortReference || issue.reference}: ${issue.title} (${issue.status})</li>
					`)}
				</ul>
				`,
				() => html`<div class="empty-children">None</div>`
			)}
		</div>
		`;
	}

	protected renderAsanaPreviewPanel(preview: ExternalTrackerProgressPreviewResult) {
		const counts = preview.summary.counts;
		return html`
		<div
			class="asana-preview"
			data-asana-preview-panel="true"
		>
			<div class="asana-preview-head">
				<div class="asana-panel-title-group">
					<h3>Progress summary preview</h3>
					<span class="asana-status-pill">Dry run — no Asana write</span>
				</div>
				<button
					class="asana-button"
					data-asana-action="close-preview"
					type="button"
					@click=${this.onAsanaClosePreview}
				>
					Close preview
				</button>
			</div>
			<div class="asana-preview-counts">
				<span><b>${counts.done}/${counts.activeTotal}</b> active issues done</span>
				<span><b>${counts.inProgressAndBlocked}</b> in progress/blocked</span>
				<span><b>${counts.remaining}</b> remaining</span>
				${when(
					counts.deferred > 0,
					() => html`<span><b>${counts.deferred}</b> deferred</span>`,
					() => nothing
				)}
				${when(
					preview.summary.shouldCompleteSubtask,
					() => html`<span>Subtask will be marked <b>complete</b></span>`,
					() => nothing
				)}
			</div>
			${this.renderAsanaPreviewList("Done", preview.summary.done)}
			${this.renderAsanaPreviewList("In progress / blocked", preview.summary.inProgressAndBlocked)}
			${this.renderAsanaPreviewList("Remaining", preview.summary.remaining)}
			<details class="asana-preview-raw">
				<summary>Asana html_notes payload</summary>
				<pre>${preview.htmlNotes}</pre>
			</details>
		</div>
		`;
	}

	protected renderAsanaSyncPanel(bundle: InitiativeBundle) {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		const initiativeId = bundle.initiative.id;
		const isCurrentScope = this.asanaStateInitiativeId === initiativeId;
		const targetInput = isCurrentScope ? this.asanaTargetInput : "";
		const relinkOpen = isCurrentScope && this.asanaRelinkOpen;
		const busyAction = isCurrentScope ? this.asanaBusyAction : null;
		const feedback = isCurrentScope ? this.asanaFeedback : null;
		const preview = isCurrentScope ? this.asanaPreview : null;

		const linkState = store.externalTrackerLinkForInitiative(initiativeId);
		const loading = linkState?.loading === true;
		const link = linkState?.data?.linked ? linkState.data.link : null;
		const isLinked = link !== null;
		const isBusy = busyAction !== null;
		const asanaSettings = store.projectAsanaSettings.get();
		const configuredBoardGid = asanaSettings?.boardGid?.trim() ?? "";
		const isBoardConfigured = configuredBoardGid.length > 0;
		const pushColumnInput = isCurrentScope ? this.asanaPushColumnInput : "";
		const boardSections = this.asanaBoardSectionsBoardGid === configuredBoardGid ? this.asanaBoardSections : [];
		const defaultColumnLabel = asanaSettings?.defaultColumnName ?? asanaSettings?.defaultColumnGid ?? "board default";
		const openAsanaHref = link
			? asanaTaskUrl(link.parentExternalId)
			: isBoardConfigured
				? asanaBoardUrl(configuredBoardGid)
				: ASANA_APP_URL;
		const pushColumnOptions: PopoverSelectOption[] = [
			{ value: "", label: `Use project default (${defaultColumnLabel})` },
			...boardSections.map((section) => ({ value: section.gid, label: section.name }))
		];

		return html`
		<section
			class="asana-panel"
			data-asana-sync-panel="true"
		>
			<div class="asana-panel-head">
				<div class="asana-panel-title-group">
					<h2>Asana sync</h2>
					<span
						class=${classMap({ "asana-status-pill": true, linked: isLinked })}
						data-asana-link-status=${loading ? "loading" : isLinked ? "linked" : "unlinked"}
					>
						${when(
							loading,
							() => html`Loading`,
							() => when(isLinked, () => html`Linked`, () => html`Not linked`)
						)}
					</span>
				</div>
				<div class="asana-actions">
					<a
						class="asana-button asana-link-button"
						data-asana-action="open-asana"
						href=${openAsanaHref}
						rel="noopener noreferrer"
						target="_blank"
					>
						Open in Asana
					</a>
					<button
						class="asana-button"
						data-asana-action="preview"
						?disabled=${isBusy}
						type="button"
						@click=${this.onAsanaPreview}
					>
						${when(busyAction === "preview", () => html`Loading preview...`, () => html`Preview summary`)}
					</button>
					${when(
						isLinked,
						() => html`
						<button
							class="asana-button asana-button-primary"
							data-asana-action="push"
							?disabled=${isBusy}
							type="button"
							@click=${this.onAsanaPush}
						>
							${when(busyAction === "push", () => html`Pushing...`, () => html`Push to Asana`)}
						</button>
						<button
							class="asana-button"
							data-asana-action="open-relink"
							?disabled=${isBusy}
							type="button"
							@click=${this.onAsanaOpenRelink}
						>
							Relink
						</button>
						<button
							class="asana-button"
							data-asana-action="unlink"
							?disabled=${isBusy}
							type="button"
							@click=${this.onAsanaUnlink}
						>
							${when(busyAction === "unlink", () => html`Unlinking...`, () => html`Unlink`)}
						</button>
						`,
						() => nothing
					)}
				</div>
			</div>
			${when(
				Boolean(linkState?.error),
				() => html`
				<div
					class="asana-feedback error"
					data-asana-feedback-kind="error"
					role="alert"
				>
					<span>${linkState?.error}</span>
					<button
						class="asana-button"
						data-asana-action="retry-load"
						type="button"
						@click=${this.onAsanaRetryLoad}
					>
						Retry
					</button>
				</div>
				`,
				() => nothing
			)}
			${when(
				link,
				(currentLink) => html`
				<div
					class="asana-meta-grid"
					data-asana-link-meta="true"
				>
					<span class="asana-meta-item">
						<span>Asana task:</span>
						<a
							class="asana-link-anchor"
							data-asana-parent-id=${currentLink.parentExternalId}
							href=${asanaTaskUrl(currentLink.parentExternalId)}
							rel="noopener noreferrer"
							target="_blank"
						>
							${currentLink.parentExternalId}
						</a>
					</span>
					<span class="asana-meta-item">
						<span>Managed tracker subtask:</span>
						${when(
							currentLink.managedSubtaskId,
							(subtaskId) => html`
							<a
								class="asana-link-anchor"
								data-asana-subtask-id=${subtaskId}
								href=${asanaTaskUrl(subtaskId)}
								rel="noopener noreferrer"
								target="_blank"
							>
								${subtaskId}
							</a>
							`,
							() => html`<span class="asana-meta-value" data-asana-subtask-id="">Not created yet</span>`
						)}
					</span>
					<span class="asana-meta-item">
						<span>Last push:</span>
						<span
							class="asana-meta-value"
							data-asana-last-push=${currentLink.lastPushAt ?? ""}
						>
							${when(
								currentLink.lastPushAt,
								(lastPushAt) => html`${store.formatTimestamp(lastPushAt)}`,
								() => html`Never pushed`
							)}
						</span>
					</span>
				</div>
				`,
				() => nothing
			)}
			${when(
				!isLinked,
				() => html`
				<div class="asana-unlinked-grid">
					<div
						class="asana-unlinked-card"
						data-asana-push-to-board-panel="true"
					>
						<h3>Push to board</h3>
						${when(
							isBoardConfigured,
							() => html`
							<p class="asana-card-copy">
								Create a new parent Asana task in board ${asanaSettings?.boardName ?? configuredBoardGid}, save the External-tracker link, and push the Managed tracker subtask in one action.
							</p>
							<div class="asana-form">
								<logbook-select
									class="asana-select"
									data-asana-push-column-select="true"
									?disabled=${isBusy || this.asanaBoardSectionsLoading}
									label="Asana column override (optional)"
									.options=${pushColumnOptions}
									.value=${pushColumnInput}
									@change=${this.onAsanaPushColumnChange}
								></logbook-select>
								<button
									class="asana-button"
									data-asana-action="load-board-columns"
									?disabled=${isBusy || this.asanaBoardSectionsLoading}
									type="button"
									@click=${this.onAsanaLoadBoardColumns}
								>
									${when(this.asanaBoardSectionsLoading, () => html`Loading...`, () => html`Load columns`)}
								</button>
							</div>
							${when(
								Boolean(this.asanaBoardSectionsError),
								() => html`<p class="asana-card-copy" data-asana-board-columns-error="true">${this.asanaBoardSectionsError}</p>`,
								() => nothing
							)}
							<div class="asana-actions">
								<button
									class="asana-button asana-button-primary"
									data-asana-action="push-to-board"
									?disabled=${isBusy}
									type="button"
									@click=${this.onAsanaPushToBoard}
								>
									${when(busyAction === "push-to-board", () => html`Pushing to board...`, () => html`Push to board`)}
								</button>
							</div>
							`,
							() => html`
							<p class="asana-card-copy">
								No Asana board is configured in Project settings yet. Configure a board first to push unlinked initiatives directly to Asana.
							</p>
							<div class="asana-actions">
								<button
									class="asana-button asana-button-primary"
									data-asana-action="open-project-settings"
									type="button"
									@click=${this.onAsanaOpenProjectSettings}
								>
									Open Project settings
								</button>
							</div>
							`
						)}
					</div>
					<div
						class="asana-unlinked-card"
						data-asana-link-existing-panel="true"
					>
						<h3>Link existing Asana task</h3>
						<p class="asana-card-copy">
							Link this initiative to an existing parent Asana task by URL or numeric GID.
						</p>
						<form
							class="asana-form"
							data-asana-link-form="link"
							@submit=${this.onAsanaLinkSubmit}
						>
							<input
								aria-label="Asana task URL or GID"
								class="asana-input"
								data-asana-target-input="true"
								?disabled=${isBusy}
								placeholder="Asana task URL or GID"
								type="text"
								.value=${targetInput}
								@input=${this.onAsanaTargetInput}
							>
							<button
								class="asana-button asana-button-primary"
								data-asana-action="link"
								?disabled=${isBusy || targetInput.trim().length === 0}
								type="submit"
							>
								${when(busyAction === "link", () => html`Linking...`, () => html`Link Asana task`)}
							</button>
						</form>
					</div>
				</div>
				`,
				() => when(
					relinkOpen,
					() => html`
					<form
						class="asana-form"
						data-asana-link-form="relink"
						@submit=${this.onAsanaLinkSubmit}
					>
						<input
							aria-label="Asana task URL or GID"
							class="asana-input"
							data-asana-target-input="true"
							?disabled=${isBusy}
							placeholder="Asana task URL or GID"
							type="text"
							.value=${targetInput}
							@input=${this.onAsanaTargetInput}
						>
						<button
							class="asana-button asana-button-primary"
							data-asana-action="relink"
							?disabled=${isBusy || targetInput.trim().length === 0}
							type="submit"
						>
							${when(busyAction === "relink", () => html`Relinking...`, () => html`Confirm relink`)}
						</button>
						<button
							class="asana-button"
							data-asana-action="cancel-relink"
							?disabled=${isBusy}
							type="button"
							@click=${this.onAsanaCancelRelink}
						>
							Cancel
						</button>
					</form>
					`,
					() => nothing
				)
			)}
			${when(
				feedback,
				(currentFeedback) => html`
				<div
					class=${classMap({
						"asana-feedback": true,
						error: currentFeedback.kind === "error",
						recreated: currentFeedback.kind === "recreated"
					})}
					data-asana-feedback-kind=${currentFeedback.kind}
					data-asana-partial-failure=${currentFeedback.partialFailure ? "true" : nothing}
					role=${currentFeedback.kind === "error" ? "alert" : "status"}
				>
					<div>${currentFeedback.message}</div>
					${when(
						currentFeedback.partialFailure,
						(partial) => html`
						<div class="asana-partial-guidance">
							<span>
								Parent task GID:
								<a
									class="asana-link-anchor"
									data-asana-partial-parent-gid=${partial.parentTaskGid}
									data-asana-partial-parent-url=${partial.parentTaskUrl}
									href=${partial.parentTaskUrl}
									rel="noopener noreferrer"
									target="_blank"
								>
									${partial.parentTaskGid}
								</a>
							</span>
							<span>The External-tracker link was kept. Use Push to Asana above to retry creating the Managed tracker subtask.</span>
						</div>
						`,
						() => nothing
					)}
				</div>
				`,
				() => nothing
			)}
			${when(
				preview,
				(currentPreview) => this.renderAsanaPreviewPanel(currentPreview),
				() => nothing
			)}
		</section>
		`;
	}

	protected renderBodySourceNotice() {
		return html`
		<div class="ai-body-source ai-body-source-generated">
			<span class="ai-body-source-badge">Generated fallback</span>
			<span class="ai-body-source-copy">Generated from tracker metadata because no authored body was present.</span>
		</div>
		`;
	}

	protected renderIssueBranch(node: IssueTreeNode, reserveBranchGutter = true): TemplateResult {
		const store = this.store;
		if (!store) {
			return html``;
		}

		const isCollapsed = this.collapsedIssueIds.has(node.issue.id);
		const childListId = `issue-children-${node.issue.id}`;

		return html`
		<div class="issue-branch">
			<div class="issue-branch-row">
				${when(
					node.children.length > 0,
					() => html`
					<button
						aria-controls=${childListId}
						class="branch-toggle"
						data-id=${node.issue.id}
						aria-expanded=${String(!isCollapsed)}
						aria-label=${`${isCollapsed ? "Expand" : "Collapse"} sub-issues for ${node.issue.title}`}
						@click=${this.onToggleIssueBranch}
					>
						${isCollapsed ? "+" : "-"}
					</button>
					`,
					() => when(reserveBranchGutter, () => html`<span class="branch-spacer"></span>`, () => nothing)
				)}
				<button
					class=${`child issue-branch-head ${node.issue.id === this.activeChildId ? "is-active-ref" : ""}`}
					data-id=${node.issue.id}
					@click=${this.onSelectEntityClick}
				>
				<span class="idtag">${store.shortRef(node.issue)}</span>
				<span class="child-title">${node.issue.title}</span>
				<span class=${`badge ${store.badgeTone(node.issue.status)}`}>${node.issue.status}</span>
				</button>
			</div>
			${when(
				node.children.length > 0 && !isCollapsed,
				() => html`
				<div
					class="issue-branch-children"
					id=${childListId}
				>
					${repeat(node.children, (child) => child.issue.id, (child) => this.renderIssueBranch(child))}
				</div>
				`,
				() => nothing
			)}
		</div>
		`;
	}

	protected renderOverviewSection(
		sectionId: string,
		title: string,
		body: TemplateResult,
		options: { count?: string; sectionClassName?: string } = {}
	): TemplateResult {
		const isCollapsed = this.collapsedOverviewSectionIds.has(sectionId);
		const sectionClassName = options.sectionClassName ? `sec ${options.sectionClassName}` : "sec";

		return html`
		<section class=${sectionClassName}>
			<button
				class="sec-toggle"
				data-section-id=${sectionId}
				aria-expanded=${String(!isCollapsed)}
				@click=${this.onToggleOverviewSection}
			>
				<span class="sec-head">
					<span class="sec-title">${title}</span>
					${when(
						Boolean(options.count),
						() => html`<span class="sec-count">${options.count}</span>`,
						() => nothing
					)}
				</span>
				<span
					class=${classMap({ collapsed: isCollapsed, "sec-chevron": true })}
					aria-hidden="true"
				>
					>
				</span>
			</button>
			${when(!isCollapsed, () => body, () => nothing)}
		</section>
		`;
	}

	protected renderLine(entity: Entity) {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		return html`
		<agent-logbook-record-list-item
			.active=${entity.id === this.activeChildId}
			.record=${entity}
			.reference=${store.shortRef(entity)}
			.statusTone=${store.badgeTone(entity.status)}
			class=${classMap({ "is-active-ref": entity.id === this.activeChildId, line: true, "record-row": true })}
			data-id=${entity.id}
			@record-open=${this.onRecordOpen}
		></agent-logbook-record-list-item>
		`;
	}

	protected getRecordView(tab: RecordTreeTab): RecordView {
		return tab === "issues" ? this.issueRecordView : this.userStoryRecordView;
	}

	protected relatedRecordsFor(record: Entity, bundle: InitiativeBundle): Entity[] {
		const store = this.store;
		const relatedRecords = new Map<string, Entity>();
		const add = (relatedRecord: Entity) => {
			if (relatedRecord.id !== record.id) {
				relatedRecords.set(relatedRecord.id, relatedRecord);
			}
		};

		for (const link of bundle.fixLinks) {
			if (link.issue.id === record.id) add(link.userStory);
			if (link.userStory.id === record.id) add(link.issue);
		}
		for (const link of bundle.subIssueLinks) {
			if (link.issue.id === record.id) add(link.parent);
			if (link.parent.id === record.id) add(link.issue);
		}
		for (const link of bundle.blockerLinks) {
			if (link.source.id === record.id) add(link.target);
			if (link.target.id === record.id) add(link.source);
		}
		for (const link of bundle.constrainsLinks) {
			if (link.adr.id === record.id) add(link.issue);
			if (link.issue.id === record.id) add(link.adr);
		}
		for (const relation of [...(store?.incomingRelationsFor(record.id) ?? []), ...(store?.outgoingRelationsFor(record.id) ?? [])]) {
			const relatedId = relation.fromId === record.id ? relation.toId : relation.fromId;
			const relatedRecord = store?.entityById.get().get(relatedId);
			if (relatedRecord) add(relatedRecord);
		}

		return [...relatedRecords.values()];
	}

	protected recordSearchRank(record: Entity, bundle: InitiativeBundle): number | null {
		const query = this.recordQuery.trim().toLowerCase();
		if (!query) {
			return 0;
		}

		const store = this.store;
		const relations = [...(store?.incomingRelationsFor(record.id) ?? []), ...(store?.outgoingRelationsFor(record.id) ?? [])];
		const { body, ...recordFields } = record;
		if (JSON.stringify(recordFields).toLowerCase().includes(query)) {
			return 0;
		}

		if (relations.some((relation) => JSON.stringify(relation).toLowerCase().includes(query))) {
			return 1;
		}

		const relatedRecords = this.relatedRecordsFor(record, bundle);
		if (relatedRecords.some((relatedRecord) => {
			const { body: relatedBody, ...relatedRecordFields } = relatedRecord;
			return JSON.stringify(relatedRecordFields).toLowerCase().includes(query);
		})) {
			return 1;
		}

		if ((body ?? "").toLowerCase().includes(query)) {
			return 2;
		}

		if (relatedRecords.some((relatedRecord) => (relatedRecord.body ?? "").toLowerCase().includes(query))) {
			return 3;
		}

		return null;
	}

	protected filterRecords(records: Entity[], bundle: InitiativeBundle): Entity[] {
		const rankedRecords: RankedRecord[] = [];

		for (const [index, record] of records.entries()) {
			if (this.recordStatus === "current-work" && record.kind === "issue" && record.status === "deferred") continue;
			if (this.recordStatus !== "all" && this.recordStatus !== "current-work" && record.status !== this.recordStatus) {
				continue;
			}

			const rank = this.recordSearchRank(record, bundle);
			if (rank !== null) {
				rankedRecords.push({ index, rank, record });
			}
		}

		return rankedRecords
			.sort((left, right) => left.rank - right.rank || left.index - right.index)
			.map(({ record }) => record);
	}

	protected filterIssueTree(nodes: IssueTreeNode[], matchingIssueIds: ReadonlySet<string>): IssueTreeNode[] {
		return nodes.flatMap((node) => {
			const children = this.filterIssueTree(node.children, matchingIssueIds);
			if (this.recordStatus === "current-work" && node.issue.status === "deferred") return children;
			if (!matchingIssueIds.has(node.issue.id) && children.length === 0) return [];

			return [{ ...node, children }];
		});
	}

	protected issueTreeForRecords(bundle: InitiativeBundle, records: Entity[]): IssueTreeNode[] {
		const orderedRecords = this.store?.sortIssuesByExpectedCompletion(records, bundle) ?? records;
		const recordsById = new Map(orderedRecords.map((record) => [record.id, record]));
		const positionById = new Map(orderedRecords.map((record, index) => [record.id, index]));
		const childrenByParentId = new Map<string, Entity[]>();
		const childIds = new Set<string>();

		for (const link of bundle.subIssueLinks) {
			const parent = recordsById.get(link.parent.id);
			const child = recordsById.get(link.issue.id);
			if (!parent || !child) continue;

			const children = childrenByParentId.get(parent.id) ?? [];
			children.push(child);
			childrenByParentId.set(parent.id, children);
			childIds.add(child.id);
		}

		const buildNode = (record: Entity, visitedIds: ReadonlySet<string>): IssueTreeNode => ({
			children: (childrenByParentId.get(record.id) ?? [])
				.filter((child) => !visitedIds.has(child.id))
				.sort((left, right) => positionById.get(left.id)! - positionById.get(right.id)!)
				.map((child) => buildNode(child, new Set([...visitedIds, child.id]))),
			issue: record
		});

		return orderedRecords.filter((record) => !childIds.has(record.id)).map((record) => buildNode(record, new Set([record.id])));
	}

	protected renderIssueTreeTab(bundle: InitiativeBundle, matchingRecords: Entity[]) {
		const matchingIssueIds = new Set(matchingRecords.map((record) => record.id));
		const nodes = this.filterIssueTree(this.issueTreeForRecords(bundle, bundle.issues), matchingIssueIds);

		return html`
		<div class="record-tree issue-tree">
			${repeat(nodes, (node) => node.issue.id, (node) => this.renderIssueBranch(node, false))}
		</div>
		`;
	}

	protected renderUserStoryTreeTab(bundle: InitiativeBundle, matchingStories: Entity[]) {
		const matchingStoryIds = new Set(matchingStories.map((story) => story.id));
		const matchingIssueIds = new Set(this.filterRecords(bundle.issues, bundle).map((issue) => issue.id));

		return html`
		<div class="record-tree">
			${bundle.userStories.flatMap((story) => {
				const issueTree = this.filterIssueTree(this.store?.issueTreeForStory(bundle, story.id) ?? [], matchingIssueIds);
				if (!matchingStoryIds.has(story.id) && issueTree.length === 0) return [];

				return html`
				<div class="story-tree-block">
					${this.renderLine(story)}
					${when(
						issueTree.length > 0,
						() => html`<div class="children issue-tree">${repeat(issueTree, (node) => node.issue.id, (node) => this.renderIssueBranch(node))}</div>`,
						() => nothing
					)}
				</div>
				`;
			})}
		</div>
		`;
	}

	protected renderRecordTab(
		title: string,
		records: Entity[],
		emptyMessage: string,
		bundle: InitiativeBundle,
		options: { treeTab?: RecordTreeTab; treeContent?: (matchingRecords: Entity[]) => TemplateResult } = {}
	) {
		const orderedRecords = title === "Issues" ? this.store?.sortIssuesByExpectedCompletion(records, bundle) ?? records : records;
		const filteredRecords = this.filterRecords(orderedRecords, bundle);
		const statuses = [...new Set(records.map((record) => record.status))].sort((left, right) => left.localeCompare(right));
		const treeView = options.treeTab ? this.getRecordView(options.treeTab) === "tree" : false;

		return html`
		<section class="record-browser record-tab">
			<agent-logbook-record-filter-toolbar
				.countText=${`${filteredRecords.length} of ${records.length}`}
				.currentWorkFilter=${options.treeTab !== undefined || records.some((record) => record.kind === "issue")}
				.query=${this.recordQuery}
				.status=${this.recordStatus === "current-work" && !options.treeTab && !records.some((record) => record.kind === "issue") ? "all" : this.recordStatus}
				.statuses=${statuses}
				.title=${title}
				.treeTab=${options.treeTab ?? null}
				.treeView=${options.treeTab ? this.getRecordView(options.treeTab) : "list"}
				@record-query-change=${this.onRecordQueryChange}
				@record-status-change=${this.onRecordStatusChange}
				@record-view-change=${this.onRecordViewChange}
			></agent-logbook-record-filter-toolbar>
			<div class="record-browser-list record-tab-list">
				${when(
					records.length === 0,
					() => html`<div class="empty-children">${emptyMessage}</div>`,
					() => when(
						filteredRecords.length > 0,
						() => when(
							treeView && options.treeContent,
							() => options.treeContent?.(filteredRecords) ?? nothing,
							() => repeat(filteredRecords, (record) => record.id, (record) => this.renderLine(record))
						),
						() => html`<div class="empty-children">No ${title.toLowerCase()} match this filter.</div>`
					)
				)}
			</div>
		</section>
		`;
	}

	protected renderContextTab(bundle: InitiativeBundle) {
		const context = this.store?.getContextForInitiative(bundle.initiative.id) ?? null;
		if (!context) {
			return html`
			<section class="record-tab">
				<div class="empty-children">No initiative context has been defined yet.</div>
			</section>
			`;
		}

		const query = this.recordQuery.trim().toLowerCase();
		const contextText = JSON.stringify(context.context).toLowerCase();
		const terms = context.terms.filter((term) => JSON.stringify(term).toLowerCase().includes(query));
		const showsContext = !query || contextText.includes(query);

		return html`
		<section class="record-tab">
			<div class="context-tab-toolbar">
				<label class="record-filter">
					<span class="record-filter-label">Filter context</span>
					<input
						placeholder="Filter context"
						type="search"
						.value=${this.recordQuery}
						@input=${this.onContextQueryInput}
					>
				</label>
				<span class="context-count">${terms.length} terms</span>
			</div>
			${when(
				showsContext || terms.length > 0,
				() => html`
				<div class="context-tab-summary">
					<h2>${context.context.title}</h2>
					<agent-logbook-markdown .markdown=${context.context.summary ?? ""}></agent-logbook-markdown>
				</div>
				<div class="record-tab-list">
					${when(
						terms.length > 0,
						() => repeat(terms, (term) => term.term, (term) => html`
						<article class="context-term">
							<h3>${term.term}</h3>
							<p>${term.definition}</p>
							${when(
								term.avoid.length > 0,
								() => html`<p class="context-term-avoid">Avoid: ${term.avoid.join(", ")}</p>`,
								() => nothing
							)}
						</article>
						`),
						() => html`<div class="empty-children">No glossary terms match this filter.</div>`
					)}
				</div>
				`,
				() => html`<div class="empty-children">No initiative context matches this filter.</div>`
			)}
		</section>
		`;
	}

	protected renderActiveRunBanner(run: OrchestrationRunRecord) {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		const activeSubRunCount = run.subRuns.filter((subRun) => subRun.status === "running").length;
		const subRunLabel = activeSubRunCount === 1 ? "active sub-run" : "active sub-runs";

		return html`
		<div
			class=${classMap({ "orch-banner": true, stale: run.stale })}
			data-orchestration-banner="true"
			data-run-ref=${run.reference}
			data-stale=${String(run.stale)}
		>
			<div class="orch-banner-main">
				<div class="orch-banner-head">
					<span class=${`orch-pill tone-${runStatusTone(run)}`}>
						${when(run.stale, () => html`Stale`, () => html`Orchestrating`)}
					</span>
					<span class="orch-run-ref">${run.reference}</span>
					${when(
						run.stale,
						() => html`<span class="orch-stale-note" data-stale-indicator="true">No recent activity</span>`,
						() => nothing
					)}
				</div>
				<div class="orch-run-meta">
					<span class="orch-meta-chip">Phase: <b>${run.phase}</b></span>
					${when(
						run.currentWave !== null,
						() => html`<span class="orch-meta-chip">Wave <b>${run.currentWave}</b></span>`,
						() => nothing
					)}
					<span class="orch-meta-chip"><b>${activeSubRunCount}</b> ${subRunLabel}</span>
					<span class="orch-meta-chip">Last activity <b>${store.formatTimestamp(run.lastActivityAt)}</b></span>
				</div>
				${when(
					run.summary,
					() => html`<p class="orch-run-summary">${run.summary}</p>`,
					() => nothing
				)}
			</div>
			<button
				class="orch-banner-action"
				data-tab="runs"
				type="button"
				@click=${this.onSetTab}
			>
				View Runs
			</button>
		</div>
		`;
	}

	protected renderRunSubRun(subRun: OrchestrationSubRunRecord) {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		return html`
		<li
			class="orch-subrun-item"
			data-subrun-ref=${subRun.reference}
			data-subrun-status=${subRun.status}
		>
			<div class="orch-subrun-head">
				<span class="orch-subrun-role">${subRun.role}</span>
				<span class=${`orch-pill tone-${subRunStatusTone(subRun.status)}`}>${subRun.status}</span>
				${when(
					subRun.issueReference,
					() => when(
						subRun.issueId,
						() => html`
						<button
							class="orch-link-button orch-subrun-issue"
							data-open-issue=${subRun.issueId ?? ""}
							type="button"
							@click=${this.onOpenIssue}
						>
							${subRun.issueReference}
						</button>
						`,
						() => html`<span class="orch-subrun-issue-static">${subRun.issueReference}</span>`
					),
					() => nothing
				)}
				<span
					class="orch-subrun-elapsed"
					data-subrun-elapsed="true"
				>
					${store.formatElapsedDuration(subRun.startedAt, subRun.endedAt)}
				</span>
			</div>
			${when(
				subRun.summary,
				() => html`<p class="orch-subrun-note">${subRun.summary}</p>`,
				() => nothing
			)}
		</li>
		`;
	}

	protected renderRunSubRunWaveGroup(group: OrchestrationSubRunWaveGroup, currentWave: number | null) {
		const isCurrent = group.wave !== null && group.wave === currentWave;
		const waveAttr = group.wave === null ? "unassigned" : String(group.wave);
		const countText = formatWaveGroupCount(group);

		return html`
		<div
			class=${classMap({ "is-current": isCurrent, "orch-wave-group": true })}
			data-wave-group=${waveAttr}
		>
			<div class="orch-wave-head">
				<div class="orch-wave-title-group">
					<span class="orch-wave-title">${group.label}</span>
					${when(
						isCurrent,
						() => html`<span class="orch-pill tone-running">Current</span>`,
						() => nothing
					)}
				</div>
				<span class="orch-wave-counts">${countText}</span>
			</div>
			<ul class="orch-subruns-list">
				${repeat(group.subRuns, (subRun) => subRun.id, (subRun) => this.renderRunSubRun(subRun))}
			</ul>
		</div>
		`;
	}

	protected renderRunsTab(bundle: InitiativeBundle) {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		const runs = store.orchestrationRunsForInitiative(bundle.initiative.id).slice(0, RECENT_INITIATIVE_RUNS_LIMIT);
		const activeRun = store.activeOrchestrationRunForInitiative(bundle.initiative.id);
		const showStopFeedback = this.stopFeedbackInitiativeId === bundle.initiative.id;
		const stopError = showStopFeedback ? this.stopError : null;
		const stopNotice = showStopFeedback ? this.stopNotice : null;

		return html`
		<div
			class="runs-tab"
			data-initiative-runs-tab="true"
		>
			${when(
				stopError,
				() => html`
				<div
					class="local-state local-state-error"
					role="alert"
				>
					<span>${stopError}</span>
				</div>
				`,
				() => when(
					stopNotice,
					() => html`
					<div
						class="local-state"
						data-stop-feedback="true"
						role="status"
					>
						<span>${stopNotice}</span>
					</div>
					`,
					() => nothing
				)
			)}
			${when(
				activeRun,
				(run) => {
					const stopping = store.isStoppingOrchestrationRun(run.id) || store.isStoppingOrchestrationRun(run.reference);
					const activeSubRunCount = run.subRuns.filter((subRun) => subRun.status === "running").length;
					return html`
					<section
						class=${classMap({ "orch-panel": true, stale: run.stale })}
						data-initiative-active-run=${run.reference}
						data-stale=${String(run.stale)}
					>
						<div class="orch-panel-head">
							<div class="orch-banner-head">
								<h2>Active run</h2>
								<span class="orch-run-ref">${run.reference}</span>
							</div>
							<div class="orch-run-badges">
								<span class=${`orch-pill tone-${runStatusTone(run)}`}>
									${when(run.stale, () => html`Stale`, () => html`Orchestrating`)}
								</span>
								${when(
									run.stale,
									() => html`<span class="orch-stale-note" data-stale-indicator="true">No recent activity</span>`,
									() => nothing
								)}
							</div>
						</div>
						<div class="orch-run-meta">
							<span class="orch-meta-chip">Phase: <b>${run.phase}</b></span>
							${when(
								run.currentWave !== null,
								() => html`<span class="orch-meta-chip">Wave <b>${run.currentWave}</b></span>`,
								() => nothing
							)}
							<span class="orch-meta-chip"><b>${activeSubRunCount}</b> active sub-runs</span>
							<span class="orch-meta-chip">Started by <b>${run.startedBy}</b></span>
							<span class="orch-meta-chip">Last activity <b>${store.formatTimestamp(run.lastActivityAt)}</b></span>
							${when(
								run.hostLabel,
								() => html`<span class="orch-meta-chip">${run.hostLabel}</span>`,
								() => nothing
							)}
							${when(
								run.workspaceLabel,
								() => html`<span class="orch-meta-chip">${run.workspaceLabel}</span>`,
								() => nothing
							)}
						</div>
						${when(
							run.summary,
							() => html`<p class="orch-run-summary">${run.summary}</p>`,
							() => nothing
						)}
						<div class="orch-stop-bar">
							<button
								class="orch-stop-button"
								data-stop-run=${run.reference}
								?disabled=${stopping}
								type="button"
								@click=${this.onStopRun}
							>
								${when(stopping, () => html`Stopping...`, () => html`Stop run`)}
							</button>
							<span
								class="orch-stop-notice"
								data-tracker-only-stop-notice="true"
							>
								${TRACKER_ONLY_STOP_NOTICE}
							</span>
						</div>
						<div class="orch-subruns-block">
							<div class="orch-subruns-label">Sub-runs (${run.subRuns.length})</div>
							${when(
								run.subRuns.length > 0,
								() => {
									const waveGroups = groupSubRunsByWave(run.subRuns);
									return html`
									<div
										class="orch-wave-groups"
										data-initiative-subruns="true"
									>
										${repeat(waveGroups, (group) => group.key, (group) => this.renderRunSubRunWaveGroup(group, run.currentWave))}
									</div>
									`;
								},
								() => html`<div class="empty-children">No sub-runs recorded for this run yet.</div>`
							)}
						</div>
					</section>
					`;
				},
				() => nothing
			)}
			<section
				class="orch-panel"
				data-initiative-recent-runs="true"
			>
				<div class="orch-panel-head">
					<h2>Recent run history (latest ${RECENT_INITIATIVE_RUNS_LIMIT})</h2>
					<span class="sec-count">${runs.length}</span>
				</div>
				${when(
					runs.length > 0,
					() => html`
					<div class="orch-recent-list">
						${repeat(runs, (run) => run.id, (run) => {
							const note = run.stopReason || run.summary;
							return html`
							<article
								class="orch-recent-row"
								data-initiative-recent-run=${run.reference}
								data-run-status=${run.status}
							>
								<div class="orch-recent-head">
									<span class="orch-run-ref">${run.reference}</span>
									<div class="orch-run-badges">
										<span class=${`orch-pill tone-${runStatusTone(run)}`}>${run.status}</span>
										${when(
											run.stale,
											() => html`<span class="orch-pill tone-stale" data-stale-indicator="true">Stale</span>`,
											() => nothing
										)}
									</div>
								</div>
								<div class="orch-run-meta">
									<span class="orch-meta-chip">Phase: <b>${run.phase}</b></span>
									${when(
										run.currentWave !== null,
										() => html`<span class="orch-meta-chip">Wave <b>${run.currentWave}</b></span>`,
										() => nothing
									)}
									<span class="orch-meta-chip"><b>${run.subRuns.length}</b> sub-runs</span>
									<span class="orch-meta-chip">Started <b>${store.formatTimestamp(run.startedAt)}</b></span>
									${when(
										run.endedAt,
										() => html`<span class="orch-meta-chip">Ended <b>${store.formatTimestamp(run.endedAt!)}</b></span>`,
										() => nothing
									)}
									${when(
										run.endedBy,
										() => html`<span class="orch-meta-chip">Ended by <b>${run.endedBy}</b></span>`,
										() => nothing
									)}
								</div>
								${when(
									note,
									() => html`<p class="orch-run-summary">${note}</p>`,
									() => nothing
								)}
							</article>
							`;
						})}
					</div>
					`,
					() => html`<div class="empty-children">No orchestration runs recorded for this initiative yet.</div>`
				)}
			</section>
		</div>
		`;
	}

	render() {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		const bundle = this.activeBundle();
		if (!bundle) {
			return nothing;
		}

		const context = store.getContextForInitiative(bundle.initiative.id);
		const stats = store.initiativeStats(bundle);
		const requestedTab = store.initTab.get();
		const detailState = store.initiativeDetails.get().get(bundle.initiative.id);
		const tabState = store.initiativeTabs.get().get(`${bundle.initiative.id}:${requestedTab}`);
		const runsCache = store.initiativeOrchestrationRunsCache.get().get(bundle.initiative.id);
		const asanaLinkState = store.externalTrackerLinkForInitiative(bundle.initiative.id);
		const isAsanaLinked = asanaLinkState?.data?.linked === true;
		const initiativeRuns = store.orchestrationRunsForInitiative(bundle.initiative.id);
		const activeRun = store.activeOrchestrationRunForInitiative(bundle.initiative.id);
		const body = (bundle.initiative.body ?? "").trim();
		const bodySource = bundle.initiative.bodySource ?? "authored";
		const visibleGraphKinds = this.visibleGraphKinds;
		const graphFilterActive = visibleGraphKinds.size !== INITIATIVE_GRAPH_KINDS.length;
		const baseGraph = store.buildInitiativeGraph(bundle);
		const graph = graphFilterActive ? store.buildInitiativeGraph(bundle, visibleGraphKinds) : baseGraph;
		const hasProjectSummaryRollup = store.isSummaryInitiative(bundle.initiative.id);
		const rollup = store.projectSummaryInitiatives.get().find((candidate) => candidate.initiative.id === bundle.initiative.id);
		const debtSections = store.debtRecordSectionsFor(bundle.initiative.id);
		const debtRecords = hasProjectSummaryRollup && requestedTab === "debt"
			? bundle.entities.filter((entity) => entity.kind === "debt")
			: [...new Map(debtSections.flatMap((section) => section.records).map((record) => [record.id, record])).values()];
		const plans = bundle.entities
			.filter((entity) => entity.kind === "plan")
			.sort((left, right) => new Date(right.updatedAt).getTime() - new Date(left.updatedAt).getTime() || left.id.localeCompare(right.id));
		const tabCounts: Partial<Record<InitiativeTab, number>> = hasProjectSummaryRollup && rollup ? {
			adrs: rollup.adrCount ?? bundle.adrs.length,
			context: rollup.contextTermCount ?? context?.terms.length ?? 0,
			debt: rollup.debtCount ?? debtRecords.length,
			...(isAsanaLinked ? { integrations: 1 } : {}),
			issues: rollup.totalIssueCount ?? rollup.issueCount,
			plans: rollup.planCount ?? plans.length,
			prds: rollup.prdCount ?? bundle.prds.length,
			...(initiativeRuns.length > 0 ? { runs: initiativeRuns.length } : {}),
			userStories: rollup.userStoryCount
		} : {
			adrs: bundle.adrs.length,
			context: context?.terms.length ?? 0,
			debt: debtRecords.length,
			graph: baseGraph.nodes.length,
			...(isAsanaLinked ? { integrations: 1 } : {}),
			issues: bundle.issues.length,
			plans: plans.length,
			prds: bundle.prds.length,
			runs: initiativeRuns.length,
			userStories: bundle.userStories.length
		};
		const populatedInitiativeTabs: InitiativeTabDefinition[] = [
			{ label: "Overview", tab: "overview" },
			...INITIATIVE_TAB_DETAILS
				.filter(([candidate]) => {
					if (candidate === "integrations") return isAsanaLinked || requestedTab === "integrations";
					if (candidate === "runs") return initiativeRuns.length > 0 || requestedTab === "runs";
					if (candidate === "graph") return baseGraph.edges.length > 0;
					if (candidate === "context") return context?.context.exists === true;
					return (tabCounts[candidate] ?? 0) > 0;
				})
				.map(([candidate, label]) => ({ label, recordCount: tabCounts[candidate], tab: candidate }))
		];
		const initiativeTabs: InitiativeTabDefinition[] = hasProjectSummaryRollup
			? [{ label: "Overview", tab: "overview" }, ...INITIATIVE_TAB_DETAILS.map(([tab, label]) => ({ label, recordCount: tabCounts[tab], tab }))]
			: populatedInitiativeTabs;
		const tab = initiativeTabs.some(({ tab: candidate }) => candidate === requestedTab) ? requestedTab : "overview";
		const tabLoading = tab === "overview"
			? detailState?.loading === true
			: tab === "runs"
				? runsCache?.loading === true
				: tab === "integrations"
					? asanaLinkState?.loading === true
					: tabState?.loading === true;
		const tabError = tab === "runs"
			? runsCache?.error ?? null
			: tab === "integrations"
				? null
				: requestedTab !== "overview"
					? tabState?.error ?? null
					: null;

		return html`
		<div class="detail-inner">
			<div class="ai-crumbs">${store.selectedTenantDisplayName.get()} · Initiatives</div>
			<h1 class="d-title">
				${bundle.initiative.title}
				<span class=${`badge ${store.badgeTone(bundle.initiative.status)}`}>${bundle.initiative.status}</span>
				<agent-logbook-reference-copy .reference=${bundle.initiative.reference} .displayReference=${store.shortRef(bundle.initiative)}></agent-logbook-reference-copy>
				<button
					class=${classMap({
						"asana-header-chip": true,
						badge: true,
						info: isAsanaLinked,
						neutral: !isAsanaLinked
					})}
					data-asana-status-chip=${isAsanaLinked ? "linked" : "unlinked"}
					data-tab="integrations"
					title=${isAsanaLinked ? "Manage Asana sync in Integrations" : "Link Asana task in Integrations"}
					type="button"
					@click=${this.onSetTab}
				>
					${when(isAsanaLinked, () => html`Asana · Linked`, () => html`Asana`)}
				</button>
			</h1>

			<div class="kpis">
				<div class="kpi">
					<div class="k-num">${stats.stories}</div>
					<div class="k-label">User stories</div>
				</div>
				<div class="kpi">
					<div class="k-num">${stats.issues}</div>
					<div class="k-label">Issues</div>
				</div>
				<div class="kpi">
					<div class="k-num">${stats.pct}%</div>
					<div class="k-label">Complete</div>
				</div>
				<div class="kpi">
					<div class="k-num">${stats.adrs}</div>
					<div class="k-label">ADRs</div>
				</div>
			</div>

			<div class="bar">
				<span class="b-done" style=${`width:${stats.pct}%`}></span>
				<span class="b-open" style=${`width:${100 - stats.pct}%`}></span>
			</div>

			<div
				aria-label="Initiative details"
				class="subtabs"
				role="tablist"
				@keydown=${onTablistKeyDown}
			>
				${repeat(initiativeTabs, ({ tab: candidate }) => candidate, ({ label, recordCount, tab: candidate }) => html`
				<button
					aria-label=${candidate === tab && tabLoading
						? `${label}, loading`
						: recordCount === undefined ? label : `${label}: ${recordCount} records`}
					aria-controls=${this.getTabPanelId(candidate)}
					aria-selected=${String(tab === candidate)}
					class=${classMap({ active: tab === candidate, subtab: true })}
					data-tab=${candidate}
					id=${this.getTabButtonId(candidate)}
					@click=${this.onSetTab}
					role="tab"
					tabindex=${tab === candidate ? "0" : "-1"}
				>
					<span class="subtab-label">
						<span class="subtab-label-text">${label}</span>
					</span>
					${when(
						candidate === tab && tabLoading,
						() => html`<span aria-hidden="true" class="subtab-spinner"></span>`,
						() => when(recordCount !== undefined, () => html`<span aria-hidden="true" class="subtab-count">${recordCount}</span>`, () => nothing)
					)}
				</button>
				`)}
			</div>

			<section
				aria-busy=${String(tabLoading)}
				aria-labelledby=${this.getTabButtonId(tab)}
				id=${this.getTabPanelId(tab)}
				role="tabpanel"
			>
			${when(
				Boolean(tabError),
				() => html`
				<div class="local-state local-state-error" role="alert">
					<span>Could not load ${requestedTab}.</span>
					<button
						data-initiative-id=${bundle.initiative.id}
						data-tab=${requestedTab}
						@click=${this.onRetryLoad}
					>
						Retry
					</button>
				</div>
				`,
				() => nothing
			)}
			${choose(
				tab,
				[
					["overview", () => html`
					${when(
						activeRun,
						(run) => this.renderActiveRunBanner(run),
						() => nothing
					)}
					${when(
						Boolean(detailState?.error),
						() => html`
						<div class="local-state local-state-error" role="alert">
							<span>Could not load initiative details.</span>
							<button
								data-initiative-id=${bundle.initiative.id}
								@click=${this.onRetryLoad}
							>
								Retry
							</button>
						</div>
						`,
						() => nothing
					)}
					${when(
						body.length > 0,
						() => html`
						<div class="initiative-body overview-body">
							${when(bodySource === "generated", () => this.renderBodySourceNotice(), () => nothing)}
							<agent-logbook-markdown class="ai-body" .markdown=${body}></agent-logbook-markdown>
						</div>
						`,
						() => nothing
					)}
					${repeat(
						debtSections,
						(section) => section.key,
						(section) => this.renderOverviewSection(
							section.key,
							section.title,
							html`
							<div class="sec-body">
								${repeat(section.records, (record) => record.id, (record) => this.renderLine(record))}
							</div>
							`,
							{ count: String(section.records.length) }
						)
					)}
					`],
					["runs", () => this.renderRunsTab(bundle)],
					["issues", () => this.renderRecordTab("Issues", bundle.issues, "No issues attached.", bundle, {
						treeContent: (matchingRecords) => this.renderIssueTreeTab(bundle, matchingRecords),
						treeTab: "issues"
					})],
					["plans", () => this.renderRecordTab("Plans", plans, "No Plans attached.", bundle)],
					["prds", () => this.renderRecordTab("PRDs", bundle.prds, "No PRDs attached.", bundle)],
					["adrs", () => this.renderRecordTab("ADRs", bundle.adrs, "No ADRs recorded.", bundle)],
					["context", () => html`
					${this.renderContextTab(bundle)}
					`],
					["userStories", () => this.renderRecordTab("User stories", bundle.userStories, "No user stories attached.", bundle, {
						treeContent: (matchingRecords) => this.renderUserStoryTreeTab(bundle, matchingRecords),
						treeTab: "userStories"
					})],
					["debt", () => this.renderRecordTab("Debt", debtRecords, "No debt recorded.", bundle)],
					["integrations", () => this.renderAsanaSyncPanel(bundle)],
					["graph", () => html`
					<div class="ai-graph-wrap">
						<div class="graph-scroll-content">
							<div class="ai-graph-legend">
								<agent-logbook-relationship-graph-filters
									.kinds=${INITIATIVE_GRAPH_KINDS}
									.visibleKinds=${visibleGraphKinds}
									@graph-kind-toggle=${this.onToggleGraphKind}
								></agent-logbook-relationship-graph-filters>
								<span class="ai-graph-hint">Click any node to open it</span>
							</div>
							${when(
								graph.nodes.length > 0,
								() => html`
								<div class="graph-host">
									<agent-logbook-relationship-graph
										.graph=${graph}
										@node-open=${this.onNodeOpen}
									></agent-logbook-relationship-graph>
								</div>
								`,
								() => html`<div class="empty-children">No graph records match the selected filters.</div>`
							)}
						</div>
					</div>
					`]
				]
			)}
			</section>
		</div>
		`;
	}

	static styles = [
		issueBrowserTypographyStyles,
		issueBrowserControlStyles,
		orchestrationSharedStyles,
		asanaSyncStyles,
		css`
		:host {
			display: block;
		}
		.orch-banner {
			display: flex;
			flex-wrap: wrap;
			align-items: center;
			justify-content: space-between;
			gap: 12px 16px;
			margin-top: 18px;
			padding: 14px 16px;
			border: 1px solid var(--accent);
			border-radius: 10px;
			background: var(--surface);
		}
		.orch-banner.stale {
			border-color: var(--warning);
		}
		.orch-banner-main {
			display: flex;
			flex-direction: column;
			gap: 6px;
			min-width: 0;
			flex: 1 1 320px;
		}
		.orch-banner-head {
			display: flex;
			flex-wrap: wrap;
			align-items: center;
			gap: 8px;
		}
		.orch-banner-action {
			padding: 6px 12px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface-muted);
			color: var(--text);
			cursor: pointer;
			font: inherit;
			font-size: 12px;
			font-weight: 600;
		}
		.orch-banner-action:hover {
			border-color: var(--accent);
		}
		.runs-tab {
			display: flex;
			flex-direction: column;
			gap: 16px;
			margin-top: 18px;
		}
		.orch-panel {
			padding: 16px 18px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background: var(--surface);
		}
		.orch-panel.stale {
			border-color: var(--warning);
		}
		.orch-panel-head {
			display: flex;
			flex-wrap: wrap;
			align-items: center;
			justify-content: space-between;
			gap: 10px;
			margin-bottom: 10px;
		}
		.orch-panel-head h2 {
			margin: 0;
			font-size: 15px;
			color: var(--text);
		}
		.orch-run-ref {
			color: var(--muted);
			font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
			font-size: 12px;
		}
		.orch-run-badges {
			display: inline-flex;
			flex-wrap: wrap;
			align-items: center;
			gap: 6px;
		}
		.orch-stale-note {
			color: var(--warning);
			font-size: 12px;
			font-weight: 500;
		}
		.orch-run-meta {
			display: flex;
			flex-wrap: wrap;
			gap: 6px 14px;
			color: var(--muted);
			font-size: 12px;
		}
		.orch-meta-chip b {
			color: var(--text);
			font-weight: 600;
		}
		.orch-run-summary {
			margin: 8px 0 0;
			color: var(--text-secondary);
			font-size: 13px;
			line-height: 1.45;
		}
		.orch-subruns-block {
			margin-top: 14px;
			padding-top: 12px;
			border-top: 1px solid var(--border-muted);
		}
		.orch-subruns-label {
			margin-bottom: 8px;
			color: var(--muted);
			font-size: 12px;
			font-weight: 600;
		}
		.orch-subruns-list,
		.orch-recent-list {
			display: flex;
			flex-direction: column;
			gap: 8px;
			margin: 0;
			padding: 0;
			list-style: none;
		}
		.orch-subrun-item,
		.orch-recent-row {
			padding: 10px 12px;
			border: 1px solid var(--border-muted);
			border-radius: 8px;
			background: var(--surface-muted);
		}
		.orch-subrun-head,
		.orch-recent-head {
			display: flex;
			flex-wrap: wrap;
			align-items: center;
			gap: 8px;
			font-size: 12px;
		}
		.orch-recent-head {
			justify-content: space-between;
			margin-bottom: 6px;
		}
		.orch-subrun-role {
			color: var(--text);
			font-weight: 600;
		}
		.orch-link-button {
			padding: 0;
			border: 0;
			background: transparent;
			color: var(--accent-text);
			cursor: pointer;
			font: inherit;
			font-weight: 600;
		}
		.orch-link-button:hover {
			text-decoration: underline;
		}
		.orch-subrun-issue,
		.orch-subrun-issue-static {
			font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
			font-size: 12px;
		}
		.orch-subrun-issue-static {
			color: var(--muted);
		}
		.orch-subrun-elapsed {
			margin-left: auto;
			color: var(--muted);
			font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
			font-size: 12px;
		}
		.orch-subrun-note {
			margin: 6px 0 0;
			color: var(--text-secondary);
			font-size: 12px;
			line-height: 1.4;
		}
		.detail-inner {
			max-width: 920px;
			margin: 0 auto;
			padding: 28px 32px 64px;
		}
		.ai-crumbs {
			color: var(--muted);
			font-size: 12px;
		}
		.d-title {
			display: flex;
			gap: 12px;
			align-items: center;
			margin: 6px 0 0;
			font-size: 24px;
		}
		.kpis {
			display: grid;
			grid-template-columns: repeat(4, 1fr);
			gap: 12px;
			margin-top: 20px;
		}
		.kpi {
			padding: 14px 16px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background: var(--surface);
		}
		.k-num {
			font-size: 22px;
			font-weight: 700;
		}
		.k-label {
			margin-top: 2px;
			color: var(--muted);
			font-size: 12px;
		}
		.bar {
			display: flex;
			overflow: hidden;
			height: 8px;
			margin-top: 16px;
			border-radius: 999px;
			background: var(--surface-strong);
		}
		.b-done {
			background: var(--done);
		}
		.b-open {
			background: var(--success);
		}
		.subtabs {
			display: flex;
			flex-wrap: wrap;
			column-gap: 18px;
			row-gap: 4px;
			margin-top: 22px;
			border-bottom: 1px solid var(--border-muted);
		}
		.subtab {
			position: relative;
			flex: 0 0 auto;
			padding: 8px 24px;
			border: 0;
			border-bottom: 2px solid transparent;
			background: transparent;
			color: var(--muted);
			cursor: pointer;
			font: inherit;
				text-align: center;
		}
		.subtab-label {
			display: inline-block;
		}
		.subtab-spinner {
			box-sizing: border-box;
			position: absolute;
			top: 2px;
			right: 4px;
			width: 14px;
			height: 14px;
			border: 2px solid var(--border);
			border-top-color: var(--accent);
			border-radius: 50%;
			animation: tab-loading-spin 700ms linear infinite;
		}
		@keyframes tab-loading-spin {
			to {
				transform: rotate(360deg);
			}
		}
		@media (prefers-reduced-motion: reduce) {
			.subtab-spinner {
				animation: none;
			}
		}
		.subtab.active {
			border-bottom-color: var(--accent);
			color: var(--text);
		}
		.subtab.active .subtab-label-text {
			text-shadow: -0.25px 0 currentColor, 0.25px 0 currentColor;
		}
		.record-tab {
			margin-top: 18px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background: var(--surface);
		}
		.local-state {
			margin-top: 18px;
			padding: 12px 16px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--muted);
		}
		.local-state-error {
			display: flex;
			gap: 12px;
			align-items: center;
			justify-content: space-between;
			color: var(--danger);
		}
		.local-state-error button {
			padding: 6px 10px;
			border: 1px solid currentColor;
			border-radius: 6px;
			background: transparent;
			color: inherit;
			cursor: pointer;
			font: inherit;
		}
		.context-tab-toolbar {
			display: flex;
			gap: 12px;
			align-items: end;
			padding: 12px 16px;
			border-bottom: 1px solid var(--border-muted);
		}
		.record-filter {
			display: grid;
			gap: 4px;
		}
		.record-filter:first-child {
			flex: 1;
		}
		.record-filter-label {
			color: var(--muted);
			font-size: 12px;
			font-weight: 600;
		}
		.record-filter input,
		.record-filter select {
			box-sizing: border-box;
			min-height: 32px;
			padding: 6px 8px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			font: inherit;
		}
		.context-count {
			padding-bottom: 7px;
			color: var(--muted);
			font-size: 12px;
			white-space: nowrap;
		}
		.record-tab-list {
			display: grid;
			gap: 8px;
			padding: 8px;
		}
		.record-tree {
			display: grid;
			gap: 8px;
		}
		.context-tab-summary {
			padding: 14px 16px 0;
		}
		.context-tab-summary h2,
		.context-term h3 {
			margin: 0;
			font-size: 14px;
		}
		.context-tab-summary p,
		.context-term p {
			margin: 6px 0 0;
			color: var(--muted);
			font-size: 13px;
		}
		.context-term .context-term-avoid {
			color: var(--danger);
		}
		.context-term {
			padding: 10px 8px;
			border-bottom: 1px solid var(--border-muted);
		}
		.context-term:last-child {
			border-bottom: 0;
		}
		.sec {
			margin-top: 18px;
			border: 1px solid var(--border);
			border-radius: 12px;
			background: var(--surface);
		}
		.sec-toggle {
			display: flex;
			gap: 12px;
			align-items: center;
			justify-content: space-between;
			box-sizing: border-box;
			width: 100%;
			padding: 12px 16px;
			border: 0;
			border-bottom: 1px solid var(--border-muted);
			background: transparent;
			color: var(--text);
			cursor: pointer;
			font: inherit;
			text-align: left;
		}
		.sec-toggle:hover {
			background: var(--surface-muted);
		}
		.sec-head {
			display: flex;
			gap: 10px;
			align-items: baseline;
			flex-wrap: wrap;
		}
		.sec-title {
			font-weight: 600;
		}
		.sec-count {
			color: var(--muted);
			font-size: 12px;
			font-weight: 400;
		}
		.sec-chevron {
			color: var(--muted);
			font-size: 14px;
			line-height: 1;
			transform: rotate(90deg);
			transition: transform 120ms ease;
		}
		.sec-chevron.collapsed {
			transform: rotate(0deg);
		}
		.sec-body {
			padding: 8px;
		}
		.overview-body {
			margin-top: 18px;
		}
		.context-sec {
			padding: 16px;
		}
		.story-head:hover,
		.child:hover {
			border-color: var(--accent);
			background: var(--surface-muted);
		}
		.story-head.is-active-ref,
		.child.is-active-ref,
		.handoff-focus.is-active-ref {
			border-color: var(--accent);
			background: var(--surface-muted);
		}
		.issue-branch {
			display: grid;
			gap: 8px;
		}
		.issue-branch-row {
			display: flex;
			gap: 8px;
			align-items: stretch;
		}
		.branch-toggle,
		.branch-spacer {
			flex-shrink: 0;
			width: 24px;
			height: 24px;
			margin-top: 8px;
		}
		.branch-toggle {
			border: 1px solid var(--border-muted);
			border-radius: 6px;
			background: var(--surface);
			color: var(--muted);
			cursor: pointer;
			font: inherit;
			line-height: 1;
		}
		.branch-toggle:hover {
			border-color: var(--accent);
			color: var(--accent);
		}
		.issue-branch-children {
			display: grid;
			gap: 8px;
			margin-left: 22px;
			padding-left: 12px;
			border-left: 1px solid var(--border-muted);
		}
		.children {
			padding: 0 8px 8px 28px;
		}
		.issue-tree {
			display: grid;
			gap: 8px;
		}
		.empty-children {
			padding: 12px 8px;
			color: var(--muted);
			font-size: 13px;
		}
		@media (max-width: 640px) {
			.detail-inner {
				padding: 20px 16px 40px;
			}
			.kpis {
				grid-template-columns: repeat(2, 1fr);
			}
			.context-tab-toolbar {
				align-items: stretch;
				flex-direction: column;
			}
			.context-count {
				padding-bottom: 0;
			}
		}
		.child {
			display: flex;
			gap: 12px;
			align-items: center;
			box-sizing: border-box;
			width: 100%;
			padding: 10px 12px;
			border: 1px solid var(--border);
			border-radius: 8px;
			background: var(--surface);
			color: inherit;
			cursor: pointer;
			font: inherit;
			text-align: left;
		}
		.child-title {
			flex: 1;
			font-weight: 600;
		}
		.idtag {
			min-width: 56px;
			color: var(--muted);
			font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
			font-size: 12px;
		}
		.subtab-count {
			box-sizing: border-box;
			display: inline-grid;
			min-width: 16px;
			height: 16px;
			padding: 0 3px;
			place-items: center;
			position: absolute;
			top: 1px;
			right: 3px;
			border-radius: 50%;
			background: var(--accent);
			color: var(--on-accent);
			font-size: 10px;
			font-weight: 700;
			line-height: 1;
		}
		.handoff {
			padding: 14px 16px;
			border: 1px solid var(--border-muted);
			border-radius: 10px;
			background: var(--surface);
		}
		.handoff + .handoff {
			margin-top: 10px;
		}
		.handoff-head {
			display: flex;
			gap: 10px;
			align-items: baseline;
			flex-wrap: wrap;
		}
		.handoff-summary {
			flex: 1;
			font-weight: 600;
		}
		.handoff-time {
			color: var(--muted);
			font-size: 12px;
		}
		.handoff-focus {
			display: inline-flex;
			gap: 8px;
			align-items: center;
			margin-top: 8px;
			padding: 4px 8px;
			border: 1px solid var(--border-muted);
			border-radius: 6px;
			background: transparent;
			cursor: pointer;
			font: inherit;
			color: var(--text);
		}
		.handoff-focus-title {
			color: var(--muted);
			font-size: 13px;
		}
		.handoff-body {
			margin-top: 10px;
		}
		.ai-body-source {
			display: flex;
			gap: 10px;
			align-items: center;
			margin-bottom: 14px;
			padding: 10px 12px;
			border: 1px solid color-mix(in srgb, var(--accent) 28%, var(--border));
			border-radius: 10px;
			background: color-mix(in srgb, var(--surface-muted) 76%, var(--surface) 24%);
		}
		.ai-body-source-badge {
			padding: 4px 8px;
			border-radius: 999px;
			background: color-mix(in srgb, var(--accent) 16%, var(--surface) 84%);
			color: var(--accent-strong, var(--accent));
			font-size: 11px;
			font-weight: 700;
			letter-spacing: 0.04em;
			text-transform: uppercase;
		}
		.ai-body-source-copy {
			color: var(--muted);
			font-size: 12px;
			font-weight: 600;
		}
		.ai-body {
			max-width: 75ch;
			color: var(--text);
			font-size: 14px;
			line-height: 1.6;
		}
		.ai-graph-wrap {
			margin-top: 18px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background:
				radial-gradient(circle, var(--graph-canvas-grid) 1px, transparent 1px) 0 0 / 22px 22px,
				var(--surface);
			overflow-x: auto;
			overflow-y: hidden;
		}
			.graph-scroll-content,
			.graph-host {
				width: max-content;
				min-width: 100%;
			}
		.ai-graph-legend {
			display: flex;
			gap: 16px;
			flex-wrap: wrap;
			padding: 10px 14px;
			border-bottom: 1px solid var(--border-muted);
			font-size: 12px;
			color: var(--muted);
			background: var(--surface);
			position: sticky;
			top: 0;
			z-index: 1;
		}
		.ai-graph-legend .lg {
			display: inline-flex;
			gap: 6px;
			align-items: center;
		}
		.ai-graph-legend .sw {
			width: 10px;
			height: 10px;
			border-radius: 50%;
		}
		.ai-graph-hint {
			margin-left: auto;
		}
		.graph-host {
			padding: 0;
		}
		@media (max-width: 700px) {
			.kpis {
				grid-template-columns: repeat(2, 1fr);
			}
			.detail-inner {
				padding: 20px 16px 48px;
			}
		}
		`
	];
}

customElements.define("agent-logbook-initiative-detail-view", InitiativeDetailView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-initiative-detail-view": InitiativeDetailView;
	}
}