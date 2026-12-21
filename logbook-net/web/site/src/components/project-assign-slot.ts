import { LitElement, css, html } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "./theme-studio/popover.js";
import type { LogbookPopover, PopoverToggleDetail } from "./theme-studio/popover.js";
import { renderIcon } from "./icons.js";

export interface ProjectAssignOption {
	id: string;
	title: string;
	currentGroupName?: string | null;
}

export interface ProjectAssignDetail {
	projectId: string;
}

export class ProjectAssignSlot extends LitElement {
	public static override properties = {
		groupName: { type: String, attribute: "group-name" },
		options: { attribute: false },
		disabled: { type: Boolean },
		open: { state: true },
		search: { state: true },
		highlightedIndex: { state: true }
	};

	constructor() {
		super();
		this.groupName = "";
		this.options = [];
		this.disabled = false;
		this.open = false;
		this.search = "";
		this.highlightedIndex = 0;
	}

	declare public groupName: string;
	declare public options: ProjectAssignOption[];
	declare public disabled: boolean;
	declare protected open: boolean;
	declare protected search: string;
	declare protected highlightedIndex: number;

	protected filteredOptions(): ProjectAssignOption[] {
		const query = this.search.trim().toLowerCase();
		if (!query) {
			return this.options;
		}
		return this.options.filter((option) =>
			`${option.title} ${option.currentGroupName ?? ""}`.toLowerCase().includes(query)
		);
	}

	protected closePopover() {
		this.renderRoot.querySelector<LogbookPopover>("logbook-popover")?.hide();
		this.open = false;
		this.search = "";
		this.highlightedIndex = 0;
	}

	protected onPopoverToggle = (event: Event) => {
		const isOpen = (event as CustomEvent<PopoverToggleDetail>).detail?.open ?? false;
		this.open = isOpen;
		if (!isOpen) {
			this.search = "";
			this.highlightedIndex = 0;
			return;
		}
		this.highlightedIndex = 0;
		void this.updateComplete.then(() => {
			this.renderRoot.querySelector<HTMLInputElement>(".assign-search-input")?.focus();
		});
	};

	protected onSearchInput = (event: Event) => {
		this.search = (event.target as HTMLInputElement).value;
		this.highlightedIndex = 0;
	};

	protected onSearchKeydown = (event: KeyboardEvent) => {
		const matches = this.filteredOptions();
		if (event.key === "ArrowDown") {
			event.preventDefault();
			if (matches.length > 0) {
				this.highlightedIndex = (this.highlightedIndex + 1) % matches.length;
			}
			return;
		}
		if (event.key === "ArrowUp") {
			event.preventDefault();
			if (matches.length > 0) {
				this.highlightedIndex = (this.highlightedIndex - 1 + matches.length) % matches.length;
			}
			return;
		}
		if (event.key === "Enter") {
			const selected = matches[this.highlightedIndex];
			if (selected) {
				event.preventDefault();
				this.selectProject(selected.id);
			}
			return;
		}
		if (event.key === "Escape") {
			event.preventDefault();
			this.closePopover();
		}
	};

	protected onOptionClick = (event: Event) => {
		const projectId = (event.currentTarget as HTMLElement).dataset.value;
		if (!projectId || this.disabled) {
			return;
		}
		this.selectProject(projectId);
	};

	protected onOptionHover = (event: Event) => {
		const index = Number((event.currentTarget as HTMLElement).dataset.index);
		if (!Number.isNaN(index)) {
			this.highlightedIndex = index;
		}
	};

	protected selectProject(projectId: string) {
		this.closePopover();
		this.dispatchEvent(new CustomEvent<ProjectAssignDetail>("assign-project", {
			detail: { projectId },
			bubbles: true,
			composed: true
		}));
	}

	public override render() {
		const matches = this.filteredOptions();
		const count = this.options.length;
		const subtitle = count === 1 ? "1 available" : `${count} available`;
		const ariaLabel = this.groupName ? `Add project to ${this.groupName}` : "Add project";

		return html`
		<logbook-popover
			class="assign-popover"
			placement="bottom-start"
			?disabled=${this.disabled}
			@popover-toggle=${this.onPopoverToggle}
		>
			<button
				aria-expanded=${String(this.open)}
				aria-haspopup="listbox"
				aria-label=${ariaLabel}
				class=${classMap({ "assign-slot-trigger": true, open: this.open })}
				slot="trigger"
				type="button"
				?disabled=${this.disabled}
			>
				<span aria-hidden="true" class="assign-slot-plus">
					${renderIcon("plus", { size: 16 })}
				</span>
				<span class="assign-slot-label">Add project</span>
				<span class="assign-slot-sub">${subtitle}</span>
			</button>
			<div
				aria-label=${ariaLabel}
				class="assign-panel"
				role="dialog"
			>
				<div class="assign-search-wrap">
					<span aria-hidden="true" class="assign-search-icon">
						${renderIcon("search", { size: 14 })}
					</span>
					<input
						aria-label="Search projects to assign"
						autocomplete="off"
						class="assign-search-input"
						placeholder="Search projects…"
						type="search"
						.value=${this.search}
						@input=${this.onSearchInput}
						@keydown=${this.onSearchKeydown}
					/>
				</div>
				<div class="assign-list" role="listbox">
					${when(
						matches.length > 0,
						() => repeat(
							matches,
							(option) => option.id,
							(option, index) => html`
							<button
								aria-selected=${String(index === this.highlightedIndex)}
								class=${classMap({
									"assign-option": true,
									highlighted: index === this.highlightedIndex
								})}
								data-index=${String(index)}
								data-value=${option.id}
								role="option"
								type="button"
								@click=${this.onOptionClick}
								@mouseenter=${this.onOptionHover}
							>
								<span class="assign-option-title">${option.title}</span>
								${when(
									Boolean(option.currentGroupName),
									() => html`<span class="assign-option-badge">In ${option.currentGroupName}</span>`,
									() => html`<span class="assign-option-muted">Ungrouped</span>`
								)}
							</button>
							`
						),
						() => html`<div class="assign-empty">No matching projects.</div>`
					)}
				</div>
			</div>
		</logbook-popover>
		`;
	}

	public static override styles = css`
	:host {
		display: block;
		height: 100%;
		min-height: 116px;
	}
	.assign-popover {
		display: block;
		width: 100%;
		height: 100%;
	}
	.assign-slot-trigger {
		display: flex;
		flex-direction: column;
		align-items: center;
		justify-content: center;
		gap: 6px;
		width: 100%;
		height: 100%;
		min-height: 116px;
		padding: 14px;
		border: 1px dashed color-mix(in srgb, var(--group-accent, var(--accent)) 36%, var(--border));
		border-radius: 8px;
		background: color-mix(in srgb, var(--surface) 45%, transparent);
		color: var(--text);
		font: inherit;
		cursor: pointer;
		transition: border-color 140ms ease, background 140ms ease, transform 140ms ease;
	}
	.assign-slot-trigger:hover:not(:disabled),
	.assign-slot-trigger.open {
		border-color: color-mix(in srgb, var(--group-accent, var(--accent)) 78%, var(--border));
		background: color-mix(in srgb, var(--group-accent, var(--accent)) 10%, var(--surface));
	}
	.assign-slot-trigger:focus-visible {
		outline: 2px solid var(--focus-ring);
		outline-offset: 2px;
	}
	.assign-slot-trigger:disabled {
		opacity: 0.45;
		cursor: default;
	}
	.assign-slot-plus {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		width: 30px;
		height: 30px;
		border-radius: 999px;
		background: color-mix(in srgb, var(--group-accent, var(--accent)) 14%, var(--surface));
		color: var(--group-accent, var(--accent-text));
		transition: background 140ms ease, color 140ms ease, transform 140ms ease;
	}
	.assign-slot-trigger:hover:not(:disabled) .assign-slot-plus,
	.assign-slot-trigger.open .assign-slot-plus {
		background: color-mix(in srgb, var(--group-accent, var(--accent)) 24%, var(--surface));
		transform: scale(1.05);
	}
	.assign-slot-label {
		font-size: 13px;
		font-weight: 600;
		line-height: 1.2;
		color: var(--text);
	}
	.assign-slot-sub {
		font-size: 11px;
		line-height: 1.2;
		color: var(--muted);
	}
	.assign-panel {
		display: grid;
		gap: 8px;
		width: min(320px, calc(100vw - 32px));
		padding: 10px;
		border: 1px solid var(--border);
		border-radius: 10px;
		background: var(--surface);
		box-shadow: 0 12px 32px rgba(0, 0, 0, 0.28);
		color: var(--text);
	}
	.assign-search-wrap {
		display: flex;
		align-items: center;
		gap: 8px;
		padding: 0 10px;
		border: 1px solid var(--border);
		border-radius: 7px;
		background: var(--bg, var(--surface-muted));
	}
	.assign-search-wrap:focus-within {
		border-color: var(--accent);
	}
	.assign-search-icon {
		display: inline-flex;
		color: var(--muted);
		flex-shrink: 0;
	}
	.assign-search-input {
		width: 100%;
		height: 32px;
		padding: 0;
		border: 0;
		background: transparent;
		color: var(--text);
		font: 13px/1.2 var(--font-sans, system-ui, sans-serif);
		outline: none;
	}
	.assign-list {
		display: grid;
		gap: 2px;
		max-height: 240px;
		overflow-y: auto;
	}
	.assign-option {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 10px;
		width: 100%;
		padding: 8px 10px;
		border: 0;
		border-radius: 6px;
		background: transparent;
		color: var(--text);
		font: inherit;
		text-align: left;
		cursor: pointer;
	}
	.assign-option:hover,
	.assign-option.highlighted {
		background: color-mix(in srgb, var(--group-accent, var(--accent)) 14%, var(--surface));
	}
	.assign-option-title {
		font-size: 13px;
		font-weight: 600;
		min-width: 0;
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.assign-option-badge {
		padding: 2px 7px;
		border: 1px solid var(--border-muted);
		border-radius: 999px;
		background: var(--surface-muted, var(--bg));
		color: var(--muted);
		font-size: 11px;
		white-space: nowrap;
		flex-shrink: 0;
	}
	.assign-option-muted {
		color: var(--muted);
		font-size: 11px;
		white-space: nowrap;
		flex-shrink: 0;
	}
	.assign-empty {
		padding: 14px 10px;
		color: var(--muted);
		font-size: 12px;
		text-align: center;
	}
	`;
}

if (!customElements.get("agent-logbook-project-assign-slot")) {
	customElements.define("agent-logbook-project-assign-slot", ProjectAssignSlot);
}

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-project-assign-slot": ProjectAssignSlot;
	}
	interface HTMLElementEventMap {
		"assign-project": CustomEvent<ProjectAssignDetail>;
	}
}
