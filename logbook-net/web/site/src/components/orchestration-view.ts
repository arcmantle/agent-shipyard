import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import type { OrchestrationRunRecord, OrchestrationSubRunRecord } from "../models.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { renderIcon } from "./icons.js";
import {
	TRACKER_ONLY_STOP_NOTICE,
	formatWaveGroupCount,
	groupSubRunsByWave,
	orchestrationSharedStyles,
	runStatusTone,
	subRunStatusTone,
	type OrchestrationSubRunWaveGroup
} from "./orchestration-ui.js";

const RECENT_PROJECT_RUNS_LIMIT = 50;

export class OrchestrationView extends SignalWatcher(LitElement) {
	public static override properties = {
		store: { attribute: false }
	};

	public constructor() {
		super();
	}

	public declare store: AgentLogbookStore;
	protected stopError: string | null = null;
	protected stopNotice: string | null = null;

	protected onRetry = () => {
		void this.store.retryProjectOrchestrationRuns();
	};

	protected onStopRun = async (event: Event) => {
		const runRef = (event.currentTarget as HTMLElement).dataset.stopRun;
		if (!runRef) {
			return;
		}
		const run = this.store.activeOrchestrationRuns.get().find(
			(candidate) => candidate.reference === runRef || candidate.id === runRef
		);
		if (!run) {
			return;
		}
		this.stopError = null;
		this.stopNotice = null;
		this.requestUpdate();
		try {
			await this.store.stopOrchestrationRun(run);
			this.stopNotice = `Marked ${run.reference} stopped in the tracker. ${TRACKER_ONLY_STOP_NOTICE}`;
		} catch (error) {
			this.stopError = error instanceof Error ? error.message : String(error);
		}
		this.requestUpdate();
	};

	protected onOpenInitiative = (event: Event) => {
		const initiativeId = (event.currentTarget as HTMLElement).dataset.openInitiative;
		if (!initiativeId) {
			return;
		}
		void this.store.openInitiative(initiativeId);
	};

	protected onOpenIssue = (event: Event) => {
		const issueId = (event.currentTarget as HTMLElement).dataset.openIssue;
		if (!issueId) {
			return;
		}
		void this.store.openEntity(issueId);
	};

	protected initiativeTitle(run: OrchestrationRunRecord): string {
		const rollup = this.store.projectSummaryInitiatives.get().find(
			(item) => item.initiative.id === run.initiativeId || item.initiative.reference === run.initiativeReference
		);
		if (rollup) {
			return rollup.initiative.title;
		}
		const entity = this.store.entityForId(run.initiativeId);
		return entity?.title ?? run.initiativeReference;
	}

	protected renderSubRun(subRun: OrchestrationSubRunRecord) {
		const store = this.store;
		return html`
		<li
			class="subrun-item"
			data-subrun-ref=${subRun.reference}
			data-subrun-status=${subRun.status}
		>
			<div class="subrun-head">
				<span class="subrun-role">${subRun.role}</span>
				<span class=${`orch-pill tone-${subRunStatusTone(subRun.status)}`}>${subRun.status}</span>
				${when(
					subRun.issueReference,
					() => when(
						subRun.issueId,
						() => html`
						<button
							class="link-button subrun-issue"
							data-open-issue=${subRun.issueId ?? ""}
							type="button"
							@click=${this.onOpenIssue}
						>
							${subRun.issueReference}
						</button>
						`,
						() => html`<span class="subrun-issue-static">${subRun.issueReference}</span>`
					),
					() => nothing
				)}
				<span class="subrun-time">${store.formatElapsedDuration(subRun.startedAt, subRun.endedAt)} · ${store.formatTimestamp(subRun.startedAt)}</span>
			</div>
			${when(
				subRun.summary,
				() => html`<p class="subrun-summary">${subRun.summary}</p>`,
				() => nothing
			)}
		</li>
		`;
	}

	protected renderSubRunWaveGroup(group: OrchestrationSubRunWaveGroup, currentWave: number | null) {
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
			<ul class="subruns-list">
				${repeat(group.subRuns, (subRun) => subRun.id, (subRun) => this.renderSubRun(subRun))}
			</ul>
		</div>
		`;
	}

	protected renderActiveRunCard(run: OrchestrationRunRecord) {
		const store = this.store;
		const activeSubRunCount = run.subRuns.filter((subRun) => subRun.status === "running").length;
		const title = this.initiativeTitle(run);
		const stopping = store.isStoppingOrchestrationRun(run.id) || store.isStoppingOrchestrationRun(run.reference);

		return html`
		<article
			class=${classMap({ "run-card": true, stale: run.stale })}
			data-active-run=${run.reference}
			data-stale=${String(run.stale)}
		>
			<div class="run-card-head">
				<div class="run-title-group">
					<button
						class="link-button run-initiative-title"
						data-open-initiative=${run.initiativeId}
						type="button"
						@click=${this.onOpenInitiative}
					>
						${title}
					</button>
					<span class="run-ref">${run.reference}</span>
				</div>
				<div class="run-badges">
					<span class=${`orch-pill tone-${runStatusTone(run)}`}>
						${when(run.stale, () => html`Stale`, () => html`Orchestrating`)}
					</span>
					${when(
						run.stale,
						() => html`<span class="stale-note" data-stale-indicator="true">No recent activity</span>`,
						() => nothing
					)}
				</div>
			</div>
			<div class="run-meta">
				<span class="meta-chip">Phase: <b>${run.phase}</b></span>
				${when(
					run.currentWave !== null,
					() => html`<span class="meta-chip">Wave <b>${run.currentWave}</b></span>`,
					() => nothing
				)}
				<span class="meta-chip"><b>${activeSubRunCount}</b> active sub-runs</span>
				<span class="meta-chip">Started by <b>${run.startedBy}</b></span>
				<span class="meta-chip">Last activity <b>${store.formatTimestamp(run.lastActivityAt)}</b></span>
				${when(
					run.hostLabel,
					() => html`<span class="meta-chip">${run.hostLabel}</span>`,
					() => nothing
				)}
				${when(
					run.workspaceLabel,
					() => html`<span class="meta-chip">${run.workspaceLabel}</span>`,
					() => nothing
				)}
			</div>
			${when(
				run.summary,
				() => html`<p class="run-summary">${run.summary}</p>`,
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
			<div class="subruns-block">
				<div class="subruns-label">Live sub-runs (${run.subRuns.length})</div>
				${when(
					run.subRuns.length > 0,
					() => {
						const waveGroups = groupSubRunsByWave(run.subRuns);
						return html`
						<div
							class="orch-wave-groups"
							data-orchestration-subruns
						>
							${repeat(waveGroups, (group) => group.key, (group) => this.renderSubRunWaveGroup(group, run.currentWave))}
						</div>
						`;
					},
					() => html`<p class="empty-inline">No sub-runs recorded for this run yet.</p>`
				)}
			</div>
		</article>
		`;
	}

	protected renderRecentRunRow(run: OrchestrationRunRecord) {
		const store = this.store;
		const title = this.initiativeTitle(run);
		const note = run.stopReason || run.summary;

		return html`
		<article
			class="recent-row"
			data-recent-run=${run.reference}
			data-run-status=${run.status}
		>
			<div class="recent-main">
				<div class="run-title-group">
					<button
						class="link-button recent-title"
						data-open-initiative=${run.initiativeId}
						type="button"
						@click=${this.onOpenInitiative}
					>
						${title}
					</button>
					<span class="run-ref">${run.reference}</span>
				</div>
				<div class="run-badges">
					<span class=${`orch-pill tone-${runStatusTone(run)}`}>${run.status}</span>
					${when(
						run.stale,
						() => html`<span class="orch-pill tone-stale" data-stale-indicator="true">Stale</span>`,
						() => nothing
					)}
				</div>
			</div>
			<div class="run-meta">
				<span class="meta-chip">Phase: <b>${run.phase}</b></span>
				${when(
					run.currentWave !== null,
					() => html`<span class="meta-chip">Wave <b>${run.currentWave}</b></span>`,
					() => nothing
				)}
				<span class="meta-chip"><b>${run.subRuns.length}</b> sub-runs</span>
				<span class="meta-chip">Started <b>${store.formatTimestamp(run.startedAt)}</b></span>
				${when(
					run.endedAt,
					() => html`<span class="meta-chip">Ended <b>${store.formatTimestamp(run.endedAt!)}</b></span>`,
					() => nothing
				)}
				${when(
					run.endedBy,
					() => html`<span class="meta-chip">Ended by <b>${run.endedBy}</b></span>`,
					() => nothing
				)}
			</div>
			${when(
				note,
				() => html`<p class="run-summary">${note}</p>`,
				() => nothing
			)}
		</article>
		`;
	}

	public override render() {
		const store = this.store;
		const cache = store.projectOrchestrationRunsCache.get();
		const activeRuns = store.activeOrchestrationRuns.get();
		const recentRuns = store.projectOrchestrationRuns.get().slice(0, RECENT_PROJECT_RUNS_LIMIT);
		const activeSubRunCount = store.activeOrchestrationSubRunCount.get();
		const staleCount = activeRuns.filter((run) => run.stale).length;

		return html`
		<div class="orchestration-shell" data-orchestration-view>
			<div class="crumbs">${store.selectedTenantDisplayName.get()} · Orchestration</div>
			<h1 class="title">Orchestration</h1>
			<p class="subtitle">Live orchestration runs, active sub-runs, stale indicators, and recent project history (latest ${RECENT_PROJECT_RUNS_LIMIT}).</p>
			${when(
				cache.error,
				() => html`
				<div class="feedback error">
					<span>Could not refresh orchestration runs.</span>
					<button
						class="retry-button"
						type="button"
						@click=${this.onRetry}
					>
						Retry
					</button>
				</div>
				`,
				() => when(
					cache.loading && cache.data === null,
					() => html`<div class="feedback">Loading orchestration runs...</div>`,
					() => nothing
				)
			)}
			${when(
				this.stopError,
				() => html`
				<div
					class="feedback error"
					role="alert"
				>
					<span>${this.stopError}</span>
				</div>
				`,
				() => when(
					this.stopNotice,
					() => html`
					<div
						class="feedback"
						data-stop-feedback="true"
						role="status"
					>
						<span>${this.stopNotice}</span>
					</div>
					`,
					() => nothing
				)
			)}
			<div class="summary-strip">
				<div class="summary-card">
					<span class="summary-label">Active runs</span>
					<strong class="summary-value">${activeRuns.length}</strong>
				</div>
				<div class="summary-card">
					<span class="summary-label">Live sub-runs</span>
					<strong class="summary-value">${activeSubRunCount}</strong>
				</div>
				<div class="summary-card">
					<span class="summary-label">Stale runs</span>
					<strong class="summary-value">${staleCount}</strong>
				</div>
				<div class="summary-card">
					<span class="summary-label">Recent history</span>
					<strong class="summary-value">${recentRuns.length}</strong>
				</div>
			</div>
			<section class="panel" data-orchestration-active>
				<div class="panel-head">
					<h2>${renderIcon("orchestration", { size: 16 })} Active runs</h2>
					<span class="panel-count">${activeRuns.length}</span>
				</div>
				${when(
					activeRuns.length > 0,
					() => html`
					<div class="run-cards">
						${repeat(activeRuns, (run) => run.id, (run) => this.renderActiveRunCard(run))}
					</div>
					`,
					() => html`<p class="empty-state">No active orchestration runs.</p>`
				)}
			</section>
			<section class="panel" data-orchestration-recent>
				<div class="panel-head">
					<h2>Recent project runs</h2>
					<span class="panel-count">${recentRuns.length}</span>
				</div>
				${when(
					recentRuns.length > 0,
					() => html`
					<div class="recent-list">
						${repeat(recentRuns, (run) => run.id, (run) => this.renderRecentRunRow(run))}
					</div>
					`,
					() => html`<p class="empty-state">No orchestration runs recorded for this project yet.</p>`
				)}
			</section>
		</div>
		`;
	}

	public static override styles = [
		orchestrationSharedStyles,
		css`
	:host {
		display: block;
		color: var(--text);
	}
	.orchestration-shell {
		max-width: 1120px;
		margin: 0 auto;
		padding: 28px 32px 48px;
	}
	.crumbs {
		color: var(--muted);
		font-size: 12px;
		margin-bottom: 6px;
	}
	.title {
		margin: 0;
		font-size: 26px;
		line-height: 1.2;
		color: var(--text);
	}
	.subtitle {
		margin: 8px 0 20px;
		color: var(--muted);
		font-size: 14px;
	}
	.feedback {
		display: flex;
		align-items: center;
		gap: 12px;
		margin-bottom: 16px;
		padding: 12px 14px;
		border: 1px solid var(--border);
		border-radius: 8px;
		background: var(--surface-muted);
		color: var(--text);
		font-size: 13px;
	}
	.feedback.error {
		border-color: var(--danger);
		background: var(--danger-bg);
		color: var(--danger);
	}
	.retry-button {
		padding: 4px 10px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
	}
	.retry-button:hover {
		border-color: var(--accent);
	}
	.summary-strip {
		display: grid;
		grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
		gap: 12px;
		margin-bottom: 24px;
	}
	.summary-card {
		display: flex;
		flex-direction: column;
		gap: 4px;
		padding: 12px 14px;
		border: 1px solid var(--border-muted);
		border-radius: 10px;
		background: var(--surface);
	}
	.summary-label {
		color: var(--muted);
		font-size: 12px;
	}
	.summary-value {
		font-size: 22px;
		color: var(--text);
	}
	.panel {
		margin-bottom: 24px;
		padding: 18px 20px;
		border: 1px solid var(--border-muted);
		border-radius: 12px;
		background: var(--surface);
	}
	.panel-head {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 12px;
		margin-bottom: 14px;
	}
	.panel-head h2 {
		display: inline-flex;
		align-items: center;
		gap: 8px;
		margin: 0;
		font-size: 16px;
		color: var(--text);
	}
	.panel-count {
		padding: 2px 8px;
		border-radius: 999px;
		background: var(--surface-muted);
		color: var(--muted);
		font-size: 12px;
		font-weight: 600;
	}
	.run-cards,
	.recent-list {
		display: flex;
		flex-direction: column;
		gap: 12px;
	}
	.run-card,
	.recent-row {
		padding: 14px 16px;
		border: 1px solid var(--border-muted);
		border-radius: 10px;
		background: var(--surface-muted);
	}
	.run-card.stale {
		border-color: var(--warning);
	}
	.run-card-head,
	.recent-main {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 10px;
		margin-bottom: 8px;
	}
	.run-title-group {
		display: flex;
		flex-wrap: wrap;
		align-items: baseline;
		gap: 8px;
		min-width: 0;
	}
	.link-button {
		padding: 0;
		border: 0;
		background: transparent;
		color: var(--accent-text);
		cursor: pointer;
		font: inherit;
		font-weight: 600;
		text-align: left;
	}
	.link-button:hover {
		text-decoration: underline;
	}
	.run-initiative-title {
		font-size: 15px;
	}
	.recent-title {
		font-size: 14px;
	}
	.run-ref {
		color: var(--muted);
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
		font-size: 12px;
	}
	.run-badges {
		display: inline-flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 6px;
	}
	.stale-note {
		color: var(--warning);
		font-size: 12px;
		font-weight: 500;
	}
	.run-meta {
		display: flex;
		flex-wrap: wrap;
		gap: 8px 14px;
		color: var(--muted);
		font-size: 12px;
	}
	.meta-chip b {
		color: var(--text);
		font-weight: 600;
	}
	.run-summary {
		margin: 10px 0 0;
		color: var(--text-secondary);
		font-size: 13px;
		line-height: 1.45;
	}
	.subruns-block {
		margin-top: 12px;
		padding-top: 12px;
		border-top: 1px solid var(--border-muted);
	}
	.subruns-label {
		margin-bottom: 8px;
		color: var(--muted);
		font-size: 12px;
		font-weight: 600;
	}
	.subruns-list {
		display: flex;
		flex-direction: column;
		gap: 8px;
		margin: 0;
		padding: 0;
		list-style: none;
	}
	.subrun-item {
		padding: 8px 10px;
		border: 1px solid var(--border-muted);
		border-radius: 8px;
		background: var(--surface-muted);
	}
	.subrun-head {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
		font-size: 12px;
	}
	.subrun-role {
		font-weight: 600;
		color: var(--text);
	}
	.subrun-issue,
	.subrun-issue-static {
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
		font-size: 12px;
	}
	.subrun-issue-static {
		color: var(--muted);
	}
	.subrun-time {
		margin-left: auto;
		color: var(--muted);
	}
	.subrun-summary {
		margin: 6px 0 0;
		color: var(--text-secondary);
		font-size: 12px;
	}
	.empty-state,
	.empty-inline {
		margin: 0;
		color: var(--muted);
		font-size: 13px;
	}
	`
	];
}

customElements.define("agent-logbook-orchestration-view", OrchestrationView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-orchestration-view": OrchestrationView;
	}
}
