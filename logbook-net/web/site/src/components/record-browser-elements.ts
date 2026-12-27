import { LitElement, css, html } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";
import "./theme-studio/popover.js";
import type { LogbookSelect, PopoverSelectOption } from "./theme-studio/popover.js";

import type { Entity } from "../models.js";
import { issueBrowserControlStyles } from "../styles/issue-browser-shared-styles.js";
import { recordRowStyles } from "../styles/record-list-styles.js";

export type RecordBrowserView = "list" | "tree";

class RecordListItem extends LitElement {
	static properties = {
		active: { type: Boolean },
		crossLink: { type: Boolean },
		record: { attribute: false },
		reference: { type: String },
		statusTone: { type: String }
	};

	public active = false;
	public crossLink = false;
	public record: Entity | null = null;
	public reference = "";
	public statusTone = "neutral";

	protected onOpen = () => {
		if (!this.record) return;

		this.dispatchEvent(
			new CustomEvent<{ crossLink: boolean; record: Entity }>("record-open", {
				bubbles: true,
				composed: true,
				detail: { crossLink: this.crossLink, record: this.record }
			})
		);
	};

	render() {
		const record = this.record;
		if (!record) return html``;

		return html`
		<button
			aria-label=${`Open ${this.reference} ${record.title}`}
			class=${classMap({ active: this.active, line: true })}
			@click=${this.onOpen}
		>
			<span class="idtag">${this.reference}</span>
			<span class="line-title">${record.title}</span>
			<span class=${`badge ${this.statusTone}`}>${record.status}</span>
		</button>
		`;
	}

	static styles = [issueBrowserControlStyles, css`
	:host {
		display: block;
	}
	`, recordRowStyles];
}

class RecordFilterToolbar extends LitElement {
	static properties = {
		countText: { type: String },
		currentWorkFilter: { type: Boolean },
		query: { type: String },
		status: { type: String },
		statuses: { attribute: false },
		title: { type: String },
		treeTab: { type: String },
		treeView: { type: String }
	};

	public countText = "";
	public currentWorkFilter = false;
	public query = "";
	public status = "all";
	public statuses: string[] = [];
	public title = "Records";
	public treeTab: string | null = null;
	public treeView: RecordBrowserView = "list";

	protected onQueryInput = (event: Event) => {
		this.dispatchEvent(
			new CustomEvent<{ query: string }>("record-query-change", {
				bubbles: true,
				composed: true,
				detail: { query: (event.target as HTMLInputElement).value }
			})
		);
	};

	protected onStatusChange = (event: Event) => {
		this.dispatchEvent(
			new CustomEvent<{ status: string }>("record-status-change", {
				bubbles: true,
				composed: true,
				detail: { status: (event.target as LogbookSelect).value }
			})
		);
	};

	protected onSetView = (event: Event) => {
		const view = (event.currentTarget as HTMLElement).dataset.view as RecordBrowserView | undefined;
		if (!view || !this.treeTab) return;

		this.dispatchEvent(
			new CustomEvent<{ tab: string; view: RecordBrowserView }>("record-view-change", {
				bubbles: true,
				composed: true,
				detail: { tab: this.treeTab, view }
			})
		);
	};

	render() {
		const title = this.title.toLowerCase();
		const statusOptions: PopoverSelectOption[] = [
			...(this.currentWorkFilter ? [{ value: "current-work", label: "Current work" }] : []),
			{ value: "all", label: "All statuses" },
			...this.statuses.map((status) => ({ value: status, label: status }))
		];
		return html`
		<div class="toolbar">
			<label class="filter">
				<span>Filter ${title}</span>
				<input
					placeholder=${`Filter ${title}`}
					type="search"
					.value=${this.query}
					@input=${this.onQueryInput}
				>
			</label>
			<label class="filter">
				<span>Status</span>
				<logbook-select
					aria-label="Status"
					.options=${statusOptions}
					.value=${this.status}
					@change=${this.onStatusChange}
				></logbook-select>
			</label>
			${when(
				this.treeTab !== null,
				() => html`
				<div
					aria-label="Record view"
					class="view-toggle"
					role="group"
				>
					<button
						aria-pressed=${String(this.treeView === "list")}
						class=${classMap({ active: this.treeView === "list", "view-button": true })}
						data-view="list"
						@click=${this.onSetView}
						type="button"
					>
						List
					</button>
					<button
						aria-pressed=${String(this.treeView === "tree")}
						class=${classMap({ active: this.treeView === "tree", "view-button": true })}
						data-view="tree"
						@click=${this.onSetView}
						type="button"
					>
						Tree
					</button>
				</div>
				`,
				() => html``
			)}
			<span class="count">${this.countText}</span>
		</div>
		`;
	}

	static styles = css`
	:host {
		display: block;
	}
	.toolbar {
		--border: var(--border-muted);
		display: flex;
		gap: 8px;
		align-items: center;
	}
	.filter {
		display: grid;
	}
	.filter:first-child {
		flex: 1;
	}
	.filter > span {
		position: absolute;
		overflow: hidden;
		width: 1px;
		height: 1px;
		clip-path: inset(50%);
		white-space: nowrap;
	}
	.filter input {
		box-sizing: border-box;
		min-height: 32px;
		padding: 6px 10px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: color-mix(in srgb, var(--text) 4%, transparent);
		color: var(--text);
		font: inherit;
	}
	.filter logbook-select {
		min-width: 140px;
		--select-min-height: 32px;
		--select-padding: 6px 10px;
		--select-bg: color-mix(in srgb, var(--text) 4%, transparent);
		--select-font-size: inherit;
	}
	.view-toggle {
		display: inline-flex;
		overflow: hidden;
		border: 1px solid var(--border);
		border-radius: 6px;
	}
	.view-button {
		min-height: 30px;
		padding: 5px 10px;
		border: 0;
		background: transparent;
		color: var(--muted);
		cursor: pointer;
		font: inherit;
	}
	.view-button.active {
		background: color-mix(in srgb, var(--text) 10%, transparent);
		color: var(--text);
		font-weight: 600;
	}
	.count {
		min-width: 6ch;
		color: var(--muted);
		font-size: 12px;
		text-align: right;
		white-space: nowrap;
	}
	@media (max-width: 640px) {
		.toolbar {
			align-items: stretch;
			flex-direction: column;
		}
		.count {
			text-align: left;
		}
	}
	`;
}

customElements.define("agent-logbook-record-list-item", RecordListItem);
customElements.define("agent-logbook-record-filter-toolbar", RecordFilterToolbar);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-record-filter-toolbar": RecordFilterToolbar;
		"agent-logbook-record-list-item": RecordListItem;
	}
	interface HTMLElementEventMap {
		"record-open": CustomEvent<{ crossLink: boolean; record: Entity }>;
		"record-query-change": CustomEvent<{ query: string }>;
		"record-status-change": CustomEvent<{ status: string }>;
		"record-view-change": CustomEvent<{ tab: string; view: RecordBrowserView }>;
	}
}
