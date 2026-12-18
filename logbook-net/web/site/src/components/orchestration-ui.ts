import { css } from "lit";
import type { OrchestrationRunRecord, OrchestrationSubRunRecord } from "../models.js";

export const TRACKER_ONLY_STOP_NOTICE = "Tracker-only stop: updates tracker state only and does not kill a running agent process.";

export type OrchestrationSubRunWaveGroup = {
	key: string;
	wave: number | null;
	label: string;
	subRuns: OrchestrationSubRunRecord[];
	runningCount: number;
};

export function groupSubRunsByWave(subRuns: readonly OrchestrationSubRunRecord[]): OrchestrationSubRunWaveGroup[] {
	const groupsByWave = new Map<number | null, OrchestrationSubRunRecord[]>();
	for (const subRun of subRuns) {
		const wave = subRun.wave ?? null;
		const existing = groupsByWave.get(wave);
		if (existing) {
			existing.push(subRun);
		} else {
			groupsByWave.set(wave, [subRun]);
		}
	}

	const orderedWaves = [...groupsByWave.keys()].sort((left, right) => {
		if (left === null && right === null) {
			return 0;
		}
		if (left === null) {
			return 1;
		}
		if (right === null) {
			return -1;
		}
		return left - right;
	});

	return orderedWaves.map((wave) => {
		const waveSubRuns = groupsByWave.get(wave) ?? [];
		return {
			key: wave === null ? "unassigned" : `wave-${wave}`,
			label: wave === null ? "Unassigned wave" : `Wave ${wave}`,
			runningCount: waveSubRuns.filter((subRun) => subRun.status === "running").length,
			subRuns: waveSubRuns,
			wave
		};
	});
}

export function formatWaveGroupCount(group: OrchestrationSubRunWaveGroup): string {
	const totalLabel = group.subRuns.length === 1 ? "1 sub-run" : `${group.subRuns.length} sub-runs`;
	if (group.runningCount > 0) {
		return `${group.runningCount} running · ${totalLabel}`;
	}
	return totalLabel;
}

export function runStatusTone(run: OrchestrationRunRecord): string {
	if (run.status === "running") {
		return run.stale ? "stale" : "running";
	}
	if (run.status === "blocked") {
		return "blocked";
	}
	if (run.status === "completed") {
		return "completed";
	}
	return "ended";
}

export function subRunStatusTone(status: string): string {
	if (status === "running") {
		return "running";
	}
	if (status === "completed") {
		return "completed";
	}
	if (status === "blocked" || status === "failed") {
		return "blocked";
	}
	return "ended";
}

export const orchestrationSharedStyles = css`
.orch-pill {
	display: inline-flex;
	align-items: center;
	padding: 2px 8px;
	border-radius: 999px;
	font-size: 11px;
	font-weight: 600;
	text-transform: uppercase;
	letter-spacing: 0.02em;
}
.orch-pill.tone-running {
	background: var(--accent-soft);
	color: var(--accent-text);
}
.orch-pill.tone-stale {
	background: var(--warn-bg);
	color: var(--warning);
}
.orch-pill.tone-blocked {
	background: var(--danger-bg);
	color: var(--danger);
}
.orch-pill.tone-completed {
	background: var(--success-bg);
	color: var(--success);
}
.orch-pill.tone-ended {
	background: var(--surface);
	color: var(--muted);
}
.orch-stop-bar {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 10px 12px;
	margin-top: 12px;
	padding: 10px 12px;
	border: 1px solid var(--border-muted);
	border-radius: 8px;
	background: var(--surface);
}
.orch-stop-button {
	padding: 5px 12px;
	border: 1px solid var(--danger);
	border-radius: 6px;
	background: var(--danger-bg);
	color: var(--danger);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 600;
}
.orch-stop-button:hover:not(:disabled) {
	border-color: var(--danger);
	background: var(--surface);
}
.orch-stop-button:disabled {
	opacity: 0.6;
	cursor: wait;
}
.orch-stop-notice {
	color: var(--muted);
	font-size: 12px;
	line-height: 1.4;
}
.orch-wave-groups {
	display: flex;
	flex-direction: column;
	gap: 10px;
}
.orch-wave-group {
	padding: 10px 12px;
	border: 1px solid var(--border-muted);
	border-radius: 8px;
	background: var(--surface);
}
.orch-wave-group.is-current {
	border-color: var(--accent);
}
.orch-wave-head {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
	margin-bottom: 8px;
}
.orch-wave-title-group {
	display: inline-flex;
	align-items: center;
	gap: 8px;
}
.orch-wave-title {
	color: var(--text);
	font-size: 12px;
	font-weight: 700;
}
.orch-wave-counts {
	color: var(--muted);
	font-size: 11px;
}
`;
