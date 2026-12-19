import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "./popover.js";
import type { LogbookPopover, PopoverPlacement, PopoverSelectOption, PopoverToggleDetail } from "./popover.js";

export interface PopoverSearchSelectOption extends PopoverSelectOption {
	description?: string;
	keywords?: string;
}

export class LogbookSearchSelect extends LitElement {
	static formAssociated = true;

	static override shadowRootOptions: ShadowRootInit = {
		...LitElement.shadowRootOptions,
		delegatesFocus: true
	};

	static properties = {
		options: { attribute: false },
		value: { type: String },
		placeholder: { type: String },
		searchPlaceholder: { type: String, attribute: "search-placeholder" },
		emptyText: { type: String, attribute: "empty-text" },
		disabled: { type: Boolean, reflect: true },
		label: { type: String },
		placement: { type: String },
		open: { state: true },
		query: { state: true }
	};

	constructor() {
		super();
		this.options = [];
		this.value = "";
		this.placeholder = "";
		this.searchPlaceholder = "Search...";
		this.emptyText = "No matching options.";
		this.disabled = false;
		this.label = "";
		this.placement = "bottom-start";
		this.open = false;
		this.query = "";
	}

	public options: readonly PopoverSearchSelectOption[];
	public value: string;
	public placeholder: string;
	public searchPlaceholder: string;
	public emptyText: string;
	public disabled: boolean;
	public label: string;
	public placement: PopoverPlacement;
	protected open: boolean;
	protected query: string;

	public show(): void {
		this.getPopover()?.show();
	}

	public hide(): void {
		this.getPopover()?.hide();
	}

	protected getPopover(): LogbookPopover | null {
		return this.renderRoot.querySelector<LogbookPopover>("logbook-popover");
	}

	protected getTriggerButton(): HTMLButtonElement | null {
		return this.renderRoot.querySelector<HTMLButtonElement>(".trigger");
	}

	protected getSearchInput(): HTMLInputElement | null {
		return this.renderRoot.querySelector<HTMLInputElement>(".search-input");
	}

	protected getEnabledOptionButtons(): HTMLButtonElement[] {
		return [...this.renderRoot.querySelectorAll<HTMLButtonElement>(".option:not(:disabled)")];
	}

	protected focusSearchInput(): void {
		const input = this.getSearchInput();
		if (input) {
			input.focus();
		}
	}

	protected getFilteredOptions(): readonly PopoverSearchSelectOption[] {
		const needle = this.query.trim().toLowerCase();
		if (needle.length === 0) {
			return this.options;
		}
		return this.options.filter((option) => {
			const haystack = [option.label, option.description ?? "", option.keywords ?? "", option.value]
				.join(" ")
				.toLowerCase();
			return haystack.includes(needle);
		});
	}

	protected getDisplayLabel(): string {
		const match = this.options.find((opt) => opt.value === this.value);
		if (match) {
			return match.label;
		}
		if (this.placeholder) {
			return this.placeholder;
		}
		return this.options[0]?.label ?? this.value;
	}

	protected selectValue(nextValue: string): void {
		const changed = this.value !== nextValue;
		this.value = nextValue;
		this.hide();
		this.getTriggerButton()?.focus();
		if (changed) {
			this.dispatchEvent(new Event("change", { bubbles: true, composed: true }));
		}
	}

	protected handlePopoverToggle = (event: Event): void => {
		const detail = (event as CustomEvent<PopoverToggleDetail>).detail;
		this.open = Boolean(detail?.open);
		if (this.open) {
			this.query = "";
			void this.updateComplete.then(() => this.focusSearchInput());
		} else {
			this.query = "";
		}
	};

	protected handleSearchInput = (event: Event): void => {
		const input = event.target as HTMLInputElement;
		this.query = input.value;
	};

	protected handleClearSearchClick = (): void => {
		this.query = "";
		this.focusSearchInput();
	};

	protected handleSearchKeyDown = (event: KeyboardEvent): void => {
		if (event.key === "ArrowDown") {
			event.preventDefault();
			this.getEnabledOptionButtons()[0]?.focus();
		} else if (event.key === "ArrowUp") {
			event.preventDefault();
			const buttons = this.getEnabledOptionButtons();
			buttons[buttons.length - 1]?.focus();
		} else if (event.key === "Enter") {
			const first = this.getEnabledOptionButtons()[0];
			const nextValue = first?.dataset.value;
			if (nextValue !== undefined) {
				event.preventDefault();
				this.selectValue(nextValue);
			}
		} else if (event.key === "Escape") {
			event.preventDefault();
			event.stopPropagation();
			this.hide();
			this.getTriggerButton()?.focus();
		} else if (event.key === "Tab") {
			this.hide();
			this.getTriggerButton()?.focus();
		}
	};

	protected handleOptionClick = (event: Event): void => {
		const button = event.currentTarget as HTMLButtonElement;
		const nextValue = button.dataset.value;
		if (nextValue === undefined || button.disabled) {
			return;
		}
		this.selectValue(nextValue);
	};

	protected handleTriggerKeyDown = (event: KeyboardEvent): void => {
		if (this.disabled) {
			return;
		}
		if (event.key === "ArrowDown" || event.key === "ArrowUp") {
			event.preventDefault();
			if (!this.open) {
				this.show();
			} else {
				this.focusSearchInput();
			}
		} else if (event.key === "Escape" && this.open) {
			event.preventDefault();
			this.hide();
		}
	};

	protected handleListboxKeyDown = (event: KeyboardEvent): void => {
		const buttons = this.getEnabledOptionButtons();
		if (buttons.length === 0) {
			return;
		}
		const active = this.shadowRoot?.activeElement as HTMLButtonElement | null;
		const currentIndex = active ? buttons.indexOf(active) : -1;

		if (event.key === "ArrowDown") {
			event.preventDefault();
			const next = buttons[(currentIndex + 1) % buttons.length];
			next?.focus();
		} else if (event.key === "ArrowUp") {
			event.preventDefault();
			if (currentIndex <= 0) {
				this.focusSearchInput();
				return;
			}
			buttons[currentIndex - 1]?.focus();
		} else if (event.key === "Home") {
			event.preventDefault();
			buttons[0]?.focus();
		} else if (event.key === "End") {
			event.preventDefault();
			buttons[buttons.length - 1]?.focus();
		} else if (event.key === "Escape") {
			event.preventDefault();
			event.stopPropagation();
			this.hide();
			this.getTriggerButton()?.focus();
		} else if (event.key === "Tab") {
			this.hide();
			this.getTriggerButton()?.focus();
		}
	};

	override render() {
		const accessibleLabel = this.label || this.getAttribute("aria-label") || "";
		const displayLabel = this.getDisplayLabel();
		const filteredOptions = this.getFilteredOptions();

		return html`
		<logbook-popover
			?disabled=${this.disabled}
			match-width
			placement=${this.placement}
			@popover-toggle=${this.handlePopoverToggle}
		>
			<button
				aria-controls="listbox"
				aria-expanded=${String(this.open)}
				aria-haspopup="listbox"
				aria-label=${accessibleLabel || nothing}
				class="trigger"
				?disabled=${this.disabled}
				part="trigger"
				role="combobox"
				slot="trigger"
				title=${displayLabel}
				type="button"
				@keydown=${this.handleTriggerKeyDown}
			>
				<span class="trigger-label">${displayLabel}</span>
				<svg
					aria-hidden="true"
					class=${classMap({ chevron: true, open: this.open })}
					fill="none"
					height="14"
					stroke="currentColor"
					stroke-linecap="round"
					stroke-linejoin="round"
					stroke-width="2"
					viewBox="0 0 24 24"
					width="14"
				>
					<path d="m6 9 6 6 6-6"></path>
				</svg>
			</button>
			<div
				class="dropdown-body"
				part="dropdown-body"
			>
				<div
					class="search-bar"
					part="search-bar"
				>
					<svg
						aria-hidden="true"
						class="search-icon"
						fill="none"
						height="14"
						stroke="currentColor"
						stroke-linecap="round"
						stroke-linejoin="round"
						stroke-width="2"
						viewBox="0 0 24 24"
						width="14"
					>
						<circle cx="11" cy="11" r="8"></circle>
						<path d="m21 21-4.3-4.3"></path>
					</svg>
					<input
						aria-label=${this.searchPlaceholder || "Search options"}
						autocomplete="off"
						class="search-input"
						part="search-input"
						placeholder=${this.searchPlaceholder}
						spellcheck="false"
						type="search"
						.value=${this.query}
						@input=${this.handleSearchInput}
						@keydown=${this.handleSearchKeyDown}
					>
					${when(
						this.query.length > 0,
						() => html`
						<button
							aria-label="Clear search"
							class="search-clear"
							part="search-clear"
							type="button"
							@click=${this.handleClearSearchClick}
						>
							×
						</button>
						`,
						() => nothing
					)}
				</div>
				<div
					aria-label=${accessibleLabel || nothing}
					class="listbox"
					id="listbox"
					part="listbox"
					role="listbox"
					@keydown=${this.handleListboxKeyDown}
				>
					${when(
						filteredOptions.length > 0,
						() => repeat(
							filteredOptions,
							(option) => option.value,
							(option) => html`
							<button
								aria-selected=${String(option.value === this.value)}
								class=${classMap({ option: true, selected: option.value === this.value })}
								data-value=${option.value}
								?disabled=${Boolean(option.disabled)}
								part="option"
								role="option"
								title=${option.label}
								type="button"
								@click=${this.handleOptionClick}
							>
								<span class="option-check">
									${when(
										option.value === this.value,
										() => html`
										<svg
											aria-hidden="true"
											fill="none"
											height="14"
											stroke="currentColor"
											stroke-linecap="round"
											stroke-linejoin="round"
											stroke-width="2.2"
											viewBox="0 0 24 24"
											width="14"
										>
											<path d="M20 6 9 17l-5-5"></path>
										</svg>
										`,
										() => nothing
									)}
								</span>
								<span class="option-text">
									<span class="option-label">${option.label}</span>
									${when(
										Boolean(option.description),
										() => html`<span class="option-description">${option.description}</span>`,
										() => nothing
									)}
								</span>
							</button>
							`
						),
						() => html`
						<div
							class="empty"
							part="empty"
						>
							${this.emptyText}
						</div>
						`
					)}
				</div>
			</div>
		</logbook-popover>
		`;
	}

	static override styles = css`
	:host {
		display: block;
		width: 100%;
		min-width: 0;
	}
	logbook-popover {
		display: block;
		width: 100%;
	}
	.trigger {
		display: inline-flex;
		align-items: center;
		justify-content: space-between;
		gap: 8px;
		box-sizing: border-box;
		width: 100%;
		min-width: 0;
		max-width: 100%;
		min-height: var(--select-min-height, 34px);
		padding: var(--select-padding, 6px 10px);
		border: 1px solid var(--border, var(--border-strong, #94a7c0));
		border-radius: var(--select-radius, var(--radius-sm, 6px));
		background: var(--select-bg, var(--surface, var(--bg-elevated, #f6f9fc)));
		color: var(--text, var(--text-primary, #0f1c2e));
		cursor: pointer;
		font: inherit;
		font-size: var(--select-font-size, 13px);
		text-align: left;
		transition: border-color 120ms ease, background-color 120ms ease;
	}
	.trigger:hover:not(:disabled) {
		border-color: var(--accent, #8a6410);
		background: var(--surface-muted, var(--bg-hover, #e8eff8));
	}
	.trigger:focus-visible {
		outline: 2px solid var(--accent, #8a6410);
		outline-offset: 2px;
	}
	.trigger:disabled {
		opacity: 0.5;
		cursor: default;
	}
	.trigger-label {
		flex: 1 1 auto;
		min-width: 0;
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.chevron {
		flex-shrink: 0;
		color: var(--muted, var(--text-muted, #556882));
		transition: transform 140ms ease;
	}
	.chevron.open {
		transform: rotate(180deg);
	}
	.dropdown-body {
		display: flex;
		flex-direction: column;
		min-width: 0;
	}
	.search-bar {
		position: sticky;
		top: 0;
		z-index: 1;
		display: flex;
		align-items: center;
		gap: 6px;
		padding: 6px 8px;
		border-bottom: 1px solid var(--border, var(--border-strong, #94a7c0));
		background: linear-gradient(var(--surface, var(--bg-surface, #ffffff)), var(--surface, var(--bg-surface, #ffffff))), var(--bg-base, #f0f4f9);
	}
	.search-icon {
		flex-shrink: 0;
		color: var(--muted, var(--text-muted, #556882));
	}
	.search-input {
		flex: 1 1 auto;
		min-width: 0;
		box-sizing: border-box;
		padding: 4px 2px;
		border: 0;
		background: transparent;
		color: var(--text, var(--text-primary, #0f1c2e));
		font: inherit;
		font-size: var(--select-font-size, 13px);
		outline: none;
	}
	.search-input::placeholder {
		color: var(--muted, var(--text-muted, #556882));
	}
	.search-clear {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		width: 20px;
		height: 20px;
		padding: 0;
		border: 0;
		border-radius: 4px;
		background: transparent;
		color: var(--muted, var(--text-muted, #556882));
		cursor: pointer;
		font: inherit;
		font-size: 14px;
		line-height: 1;
	}
	.search-clear:hover {
		background: var(--surface-muted, var(--bg-hover, #e8eff8));
		color: var(--text, var(--text-primary, #0f1c2e));
	}
	.listbox {
		display: flex;
		flex-direction: column;
		padding: 4px;
		gap: 2px;
	}
	.option {
		display: flex;
		align-items: center;
		gap: 8px;
		box-sizing: border-box;
		width: 100%;
		min-width: 0;
		padding: 7px 10px;
		border: 0;
		border-radius: 6px;
		background: transparent;
		color: var(--text, var(--text-primary, #0f1c2e));
		cursor: pointer;
		font: inherit;
		font-size: var(--select-font-size, 13px);
		text-align: left;
	}
	.option:hover:not(:disabled),
	.option:focus-visible {
		background: var(--surface-muted, var(--bg-hover, #e8eff8));
		outline: none;
	}
	.option.selected {
		background: var(--accent-soft, color-mix(in srgb, var(--accent, #8a6410) 14%, transparent));
		color: var(--accent-text, var(--text, var(--text-primary, #0f1c2e)));
		font-weight: 600;
	}
	.option:disabled {
		opacity: 0.45;
		cursor: default;
	}
	.option-check {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		width: 14px;
		height: 14px;
		flex-shrink: 0;
		color: var(--accent, #8a6410);
	}
	.option-text {
		flex: 1 1 auto;
		display: flex;
		flex-direction: column;
		min-width: 0;
	}
	.option-label {
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.option-description {
		font-size: 11px;
		font-weight: 400;
		color: var(--muted, var(--text-muted, #556882));
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.empty {
		padding: 10px 12px;
		font-size: 12px;
		color: var(--muted, var(--text-muted, #556882));
		text-align: center;
	}
	`;
}

if (typeof customElements !== "undefined" && !customElements.get("logbook-search-select")) {
	customElements.define("logbook-search-select", LogbookSearchSelect);
}

declare global {
	interface HTMLElementTagNameMap {
		"logbook-search-select": LogbookSearchSelect;
	}
}
