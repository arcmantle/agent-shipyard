import { css } from "lit";
import type { ExternalTrackerProgressPushResult, ExternalTrackerPushToBoardResult } from "../models.js";

export type AsanaPartialFailureInfo = {
	parentTaskGid: string;
	parentTaskUrl: string;
	parentTaskName?: string | null;
};

export type AsanaFeedbackState = {
	kind: "success" | "recreated" | "error";
	message: string;
	partialFailure?: AsanaPartialFailureInfo;
};

export const ASANA_APP_URL = "https://app.asana.com";

export function asanaTaskUrl(gid: string): string {
	return `https://app.asana.com/0/0/${encodeURIComponent(gid)}/f`;
}

export function asanaBoardUrl(boardGid: string): string {
	return `https://app.asana.com/0/${encodeURIComponent(boardGid)}/board`;
}

export function formatPushFeedback(result: ExternalTrackerProgressPushResult): AsanaFeedbackState {
	const completionNote = result.completed ? " Subtask marked complete." : "";
	if (result.recreated) {
		return {
			kind: "recreated",
			message: `Recreated Managed tracker subtask ${result.subtask.gid} because the previous subtask was deleted in Asana, and pushed Progress summary.${completionNote}`
		};
	}

	if (result.created) {
		return {
			kind: "success",
			message: `Created Managed tracker subtask ${result.subtask.gid} and pushed Progress summary.${completionNote}`
		};
	}

	return {
		kind: "success",
		message: `Pushed Progress summary to Managed tracker subtask ${result.subtask.gid}.${completionNote}`
	};
}

export function formatPushToBoardFeedback(result: ExternalTrackerPushToBoardResult): AsanaFeedbackState {
	const boardLabel = result.boardName ?? result.boardGid;
	const columnPart = result.columnName
		? ` (column ${result.columnName})`
		: result.columnGid
			? ` (column ${result.columnGid})`
			: "";
	const completionNote = result.completed ? " Subtask marked complete." : "";
	return {
		kind: "success",
		message: `Created parent Asana task ${result.parentTask.gid} in board ${boardLabel}${columnPart}, saved the External-tracker link, and pushed Managed tracker subtask ${result.subtask.gid}.${completionNote}`
	};
}

export const asanaSyncStyles = css`
.asana-header-chip {
	flex-shrink: 0;
	gap: 5px;
	font-family: inherit;
	white-space: nowrap;
	cursor: pointer;
}
.asana-header-chip:hover {
	border-color: var(--accent);
}
.asana-panel {
	margin-top: 18px;
	padding: 16px 18px;
	border: 1px solid var(--border);
	border-radius: 10px;
	background: var(--surface);
	display: flex;
	flex-direction: column;
	gap: 12px;
}
.asana-panel-head {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	justify-content: space-between;
	gap: 10px;
}
.asana-panel-title-group {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}
.asana-panel-head h2 {
	margin: 0;
	font-size: 15px;
	color: var(--text);
}
.asana-status-pill {
	display: inline-flex;
	align-items: center;
	padding: 2px 8px;
	border-radius: 999px;
	font-size: 11px;
	font-weight: 600;
	border: 1px solid var(--border);
	background: var(--surface-muted);
	color: var(--muted);
}
.asana-status-pill.linked {
	border-color: var(--accent);
	color: var(--accent);
}
.asana-meta-grid {
	display: flex;
	flex-wrap: wrap;
	gap: 8px 18px;
	font-size: 12px;
	color: var(--muted);
}
.asana-meta-item {
	display: inline-flex;
	align-items: center;
	gap: 6px;
}
.asana-meta-value {
	color: var(--text);
	font-weight: 600;
	font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
}
.asana-link-anchor {
	color: var(--accent);
	text-decoration: none;
	font-weight: 600;
	font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
}
.asana-link-anchor:hover {
	text-decoration: underline;
}
.asana-actions {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}
.asana-form {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}
.asana-input {
	flex: 1 1 260px;
	min-width: 200px;
	padding: 7px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--bg);
	color: var(--text);
	font: inherit;
	font-size: 13px;
}
.asana-button {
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
.asana-button:hover:not(:disabled) {
	border-color: var(--accent);
}
.asana-button:disabled {
	opacity: 0.6;
	cursor: default;
}
.asana-button-primary {
	border-color: var(--accent);
	background: var(--accent);
	color: var(--surface);
}
.asana-link-button {
	display: inline-flex;
	align-items: center;
	text-decoration: none;
}
.asana-feedback {
	padding: 10px 12px;
	border-radius: 8px;
	border: 1px solid var(--border);
	background: var(--surface-muted);
	color: var(--text);
	font-size: 12px;
	line-height: 1.45;
}
.asana-feedback.recreated {
	border-color: var(--warning);
}
.asana-feedback.error {
	border-color: var(--danger);
	color: var(--danger);
}
.asana-unlinked-grid {
	display: grid;
	grid-template-columns: repeat(auto-fit, minmax(280px, 1fr));
	gap: 12px;
}
.asana-unlinked-card {
	padding: 12px 14px;
	border: 1px solid var(--border-muted);
	border-radius: 8px;
	background: var(--bg);
	display: flex;
	flex-direction: column;
	gap: 10px;
}
.asana-unlinked-card h3 {
	margin: 0;
	font-size: 13px;
	color: var(--text);
}
.asana-card-copy {
	margin: 0;
	font-size: 12px;
	color: var(--muted);
	line-height: 1.45;
}
.asana-select {
	flex: 1 1 200px;
	min-width: 180px;
	--select-font-size: 12px;
	--select-bg: var(--surface);
}
.asana-partial-guidance {
	margin-top: 6px;
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 6px 12px;
	color: var(--text);
}
.asana-preview {
	padding: 12px 14px;
	border: 1px solid var(--border-muted);
	border-radius: 8px;
	background: var(--bg);
	display: flex;
	flex-direction: column;
	gap: 10px;
}
.asana-preview-head {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
}
.asana-preview-head h3 {
	margin: 0;
	font-size: 13px;
	color: var(--text);
}
.asana-preview-counts {
	display: flex;
	flex-wrap: wrap;
	gap: 6px 14px;
	font-size: 12px;
	color: var(--muted);
}
.asana-preview-group h4 {
	margin: 0 0 4px;
	font-size: 12px;
	color: var(--text);
}
.asana-preview-list {
	margin: 0;
	padding-left: 18px;
	font-size: 12px;
	color: var(--text-secondary);
}
.asana-preview-raw {
	font-size: 12px;
	color: var(--muted);
}
.asana-preview-raw pre {
	margin: 6px 0 0;
	padding: 8px;
	border: 1px solid var(--border-muted);
	border-radius: 6px;
	overflow-x: auto;
	font-size: 11px;
	color: var(--text);
}
`;
