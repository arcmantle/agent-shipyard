import { css } from "lit";

export const tenantsAccessStyles = css`
:host {
	display: block;
}
.access-page {
	box-sizing: border-box;
	display: flex;
	flex-direction: column;
	gap: 18px;
	max-width: 860px;
	margin: 0 auto;
	padding: 28px 32px 48px;
	color: var(--text);
}
h1 {
	margin: 0;
	font-size: 24px;
	line-height: 1.2;
}
h2 {
	margin: 0;
	font-size: 16px;
}
h3 {
	margin: 8px 0 0;
	font-size: 14px;
}
.access-card {
	display: flex;
	flex-direction: column;
	gap: 12px;
	padding: 16px 18px;
	border: 1px solid var(--border);
	border-radius: 10px;
	background: var(--surface);
}
.access-note {
	margin: 0;
	font-size: 12px;
	color: var(--muted);
}
.access-error {
	margin: 0;
	font-size: 12px;
	color: var(--danger);
}
.access-feedback {
	margin: 0;
	padding: 10px 12px;
	border: 1px solid var(--accent);
	border-radius: 8px;
	background: var(--surface-muted);
	font-size: 12px;
}
.access-feedback.error {
	border-color: var(--danger);
	color: var(--danger);
}
.access-field {
	display: flex;
	flex-direction: column;
	gap: 6px;
}
.access-label {
	font-size: 12px;
	font-weight: 600;
}
.access-list {
	display: flex;
	flex-direction: column;
	margin: 0;
	padding: 0;
	list-style: none;
}
.access-row {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
	padding: 8px 0;
	border-bottom: 1px solid var(--border-muted);
}
.access-identity {
	display: grid;
	flex: 1 1 200px;
	min-width: 0;
}
.access-name {
	overflow-wrap: anywhere;
	font-size: 13px;
	font-weight: 600;
}
.access-detail {
	overflow-wrap: anywhere;
	font-size: 12px;
	color: var(--muted);
}
.access-pill {
	padding: 2px 8px;
	border: 1px solid var(--border);
	border-radius: 999px;
	background: var(--surface-muted);
	font-size: 11px;
	font-weight: 600;
	color: var(--muted);
}
.access-pill.archived {
	border-color: var(--danger);
	color: var(--danger);
}
.access-form,
agent-logbook-tenant-user-picker {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}
agent-logbook-tenant-user-picker {
	flex: 1 1 100%;
}
.access-select {
	flex: 0 0 auto;
	width: 170px;
	--select-bg: var(--page-bg);
}
.access-field .access-select {
	width: 100%;
}
.access-select.grow {
	flex: 1 1 260px;
}
.access-input {
	flex: 1 1 200px;
	min-width: 160px;
	padding: 7px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--page-bg);
	color: var(--text);
	font: inherit;
	font-size: 13px;
}
.access-button {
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
.access-button:hover:not(:disabled) {
	border-color: var(--accent);
}
.access-button:disabled {
	opacity: 0.6;
	cursor: default;
}
.access-button.primary {
	border-color: var(--accent);
	background: var(--accent);
	color: var(--on-accent);
}
.access-button.danger {
	border-color: var(--danger);
	color: var(--danger);
}
`;
