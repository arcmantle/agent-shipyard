import { css } from "lit";
import type { OrchestrationRunRecord } from "../models.js";

export const TRACKER_ONLY_STOP_NOTICE = "Tracker-only stop: updates tracker state only and does not kill a running agent process.";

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
`;
