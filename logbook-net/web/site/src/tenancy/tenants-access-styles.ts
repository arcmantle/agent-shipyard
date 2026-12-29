import { css } from "lit";

export const tenantsAccessStyles = css`
:host {
	display: block;
}
.access-page {
	box-sizing: border-box;
	display: flex;
	flex-direction: column;
	gap: 16px;
	width: 100%;
	max-width: 1120px;
	margin: 0 auto;
	padding: 24px 28px 48px;
	color: var(--text);
}
.access-page-header {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	justify-content: space-between;
	gap: 12px;
}
h1 {
	margin: 0;
	font-size: 24px;
	line-height: 1.2;
}
h2 {
	margin: 0;
	font-size: 16px;
	line-height: 1.3;
}
h3 {
	margin: 0;
	font-size: 13px;
	line-height: 1.3;
}
.access-layout {
	display: grid;
	grid-template-columns: minmax(280px, 340px) minmax(0, 1fr);
	gap: 18px;
	align-items: start;
}
.access-card {
	box-sizing: border-box;
	display: flex;
	flex-direction: column;
	gap: 14px;
	padding: 16px 18px;
	border: 1px solid var(--border);
	border-radius: 12px;
	background: var(--surface);
}
.access-master-header {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 10px;
}
.access-filter-bar {
	display: grid;
	grid-template-columns: 1fr 1fr;
	gap: 4px;
	padding: 3px;
	border: 1px solid var(--border);
	border-radius: 8px;
	background: var(--page-bg);
}
.access-filter-button {
	display: inline-flex;
	align-items: center;
	justify-content: center;
	gap: 6px;
	padding: 6px 10px;
	border: 1px solid transparent;
	border-radius: 6px;
	background: transparent;
	color: var(--muted);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 600;
}
.access-filter-button.active {
	border-color: var(--accent);
	background: var(--surface);
	color: var(--text);
}
.access-count {
	padding: 1px 6px;
	border-radius: 999px;
	background: var(--surface-muted);
	font-size: 11px;
	font-weight: 600;
	color: var(--muted);
}
.access-count.attention {
	background: var(--accent);
	color: var(--on-accent);
}
.access-search {
	box-sizing: border-box;
	width: 100%;
	padding: 7px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--page-bg);
	color: var(--text);
	font: inherit;
	font-size: 13px;
}
.access-master-list {
	display: flex;
	flex-direction: column;
	gap: 6px;
	max-height: 580px;
	margin: 0;
	padding: 0;
	overflow-y: auto;
	list-style: none;
}
.access-tenant-item {
	box-sizing: border-box;
	display: flex;
	flex-direction: column;
	gap: 6px;
	width: 100%;
	padding: 10px 12px;
	border: 1px solid var(--border-muted);
	border-radius: 8px;
	background: var(--page-bg);
	color: var(--text);
	text-align: left;
	cursor: pointer;
	font: inherit;
}
.access-tenant-item:hover {
	border-color: var(--accent);
}
.access-tenant-item.selected {
	border-color: var(--accent);
	background: var(--surface-muted);
}
.access-tenant-top {
	display: flex;
	align-items: baseline;
	justify-content: space-between;
	gap: 8px;
}
.access-tenant-slug {
	overflow-wrap: anywhere;
	font-size: 11px;
	color: var(--muted);
}
.access-badges {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 6px;
}
.access-detail-header {
	display: flex;
	flex-wrap: wrap;
	align-items: flex-start;
	justify-content: space-between;
	gap: 10px;
}
.access-detail-title {
	display: flex;
	flex-direction: column;
	gap: 3px;
	min-width: 0;
}
.access-tabs {
	display: flex;
	flex-wrap: wrap;
	gap: 6px;
	padding-bottom: 10px;
	border-bottom: 1px solid var(--border-muted);
}
.access-tab {
	display: inline-flex;
	align-items: center;
	gap: 6px;
	padding: 7px 12px;
	border: 1px solid transparent;
	border-radius: 7px;
	background: transparent;
	color: var(--muted);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 600;
}
.access-tab:hover {
	color: var(--text);
	background: var(--surface-muted);
}
.access-tab.active {
	border-color: var(--accent);
	background: var(--surface-muted);
	color: var(--text);
}
.access-tab-panel {
	display: flex;
	flex-direction: column;
	gap: 14px;
}
.access-subsection {
	display: flex;
	flex-direction: column;
	gap: 10px;
	padding: 14px 16px;
	border: 1px solid var(--border-muted);
	border-radius: 9px;
	background: var(--page-bg);
}
.access-subsection.danger-zone {
	border-color: color-mix(in srgb, var(--danger) 45%, var(--border-muted));
}
.access-subsection-header {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 10px;
}
.access-edit-form {
	display: flex;
	flex-direction: column;
	gap: 12px;
}
.access-edit-fields {
	display: grid;
	grid-template-columns: repeat(auto-fit, minmax(200px, 1fr));
	gap: 12px;
}
.access-field {
	display: flex;
	flex-direction: column;
	gap: 5px;
	min-width: 0;
}
.access-field-label {
	font-size: 11px;
	font-weight: 600;
	color: var(--muted);
}
.access-meta-grid {
	display: grid;
	grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
	gap: 12px;
	margin: 0;
}
.access-meta-item {
	display: flex;
	flex-direction: column;
	gap: 3px;
	min-width: 0;
}
.access-meta-term {
	font-size: 11px;
	font-weight: 600;
	color: var(--muted);
}
.access-meta-value {
	margin: 0;
	overflow-wrap: anywhere;
	font-size: 13px;
	font-weight: 500;
}
.access-actions {
	display: flex;
	flex-wrap: wrap;
	align-items: center;
	gap: 8px;
}
.access-note {
	margin: 0;
	font-size: 12px;
	line-height: 1.45;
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
	padding: 10px 0;
	border-bottom: 1px solid var(--border-muted);
}
.access-row:last-child {
	border-bottom: 0;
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
.access-pill.kind-personal {
	border-color: var(--border);
	color: var(--text);
}
.access-pill.kind-shared {
	border-color: color-mix(in srgb, var(--accent) 55%, var(--border));
	color: var(--text);
}
.access-pill.kind-dedicated {
	border-color: var(--accent);
	color: var(--accent);
}
.access-pill.owner {
	border-color: var(--accent);
	color: var(--text);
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
	width: 160px;
	--select-bg: var(--surface);
}
.access-select.grow {
	flex: 1 1 240px;
}
.access-input {
	flex: 1 1 200px;
	min-width: 160px;
	padding: 7px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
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
@media (max-width: 820px) {
	.access-page {
		padding: 18px 16px 36px;
	}
	.access-layout {
		grid-template-columns: 1fr;
	}
	.access-master-list {
		max-height: 280px;
	}
}
`;
