import { LitElement, css, html, nothing, type PropertyValues } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";

export type PopoverPlacement = "bottom-start" | "bottom-end" | "top-start" | "top-end";

export interface PopoverToggleDetail {
	open: boolean;
}

export interface PopoverSelectOption {
	value: string;
	label: string;
	disabled?: boolean;
}

export class LogbookPopover extends LitElement {
	static properties = {
		open: { type: Boolean, reflect: true },
		placement: { type: String, reflect: true },
		matchWidth: { type: Boolean, attribute: "match-width", reflect: true },
		disabled: { type: Boolean, reflect: true }
	};

	constructor() {
		super();
		this.open = false;
		this.placement = "bottom-start";
		this.matchWidth = false;
		this.disabled = false;
		this.suppressNextTriggerOpen = false;
	}

	public open: boolean;
	public placement: PopoverPlacement;
	public matchWidth: boolean;
	public disabled: boolean;
	protected suppressNextTriggerOpen: boolean;

	public show(): void {
		if (this.disabled) {
			return;
		}
		this.syncNativePopover(true);
		this.setOpenState(true, true);
	}

	public hide(): void {
		this.syncNativePopover(false);
		this.setOpenState(false, true);
	}

	public toggle(): void {
		if (this.open) {
			this.hide();
		} else {
			this.show();
		}
	}

	public focusTrigger(): void {
		const slot = this.renderRoot.querySelector<HTMLSlotElement>('slot[name="trigger"]');
		const assigned = slot?.assignedElements({ flatten: true }) ?? [];
		for (const el of assigned) {
			if (el instanceof HTMLElement) {
				const focusable = el.matches("button, [tabindex], input, a[href]")
					? el
					: el.querySelector<HTMLElement>("button, [tabindex], input, a[href]");
				if (focusable) {
					focusable.focus();
					return;
				}
				el.focus();
				return;
			}
		}
	}

	public override connectedCallback(): void {
		super.connectedCallback();
		this.addEventListener("pointerdown", this.handleHostPointerDown);
		this.addEventListener("click", this.handleHostClick);
	}

	public override disconnectedCallback(): void {
		this.removeEventListener("pointerdown", this.handleHostPointerDown);
		this.removeEventListener("click", this.handleHostClick);
		super.disconnectedCallback();
	}

	protected override updated(changed: PropertyValues): void {
		if (changed.has("open")) {
			this.syncNativePopover(this.open);
			this.syncTriggerExpanded();
		}
	}

	protected getTriggerElement(): HTMLElement | null {
		const slot = this.renderRoot.querySelector<HTMLSlotElement>('slot[name="trigger"]');
		const assigned = slot?.assignedElements({ flatten: true }) ?? [];
		for (const el of assigned) {
			if (el instanceof HTMLElement) {
				return el.matches("button, [tabindex], input, a[href]")
					? el
					: (el.querySelector<HTMLElement>("button, [tabindex], input, a[href]") ?? el);
			}
		}
		return null;
	}

	protected syncTriggerExpanded(): void {
		const trigger = this.getTriggerElement();
		if (trigger) {
			trigger.setAttribute("aria-expanded", String(this.open));
		}
	}

	protected handleTriggerSlotChange = (): void => {
		this.syncTriggerExpanded();
	};

	protected getPanel(): HTMLElement | null {
		return this.renderRoot.querySelector<HTMLElement>(".panel");
	}

	protected syncNativePopover(shouldOpen: boolean): void {
		const panel = this.getPanel();
		if (!panel) {
			return;
		}
		if (shouldOpen) {
			if (typeof panel.showPopover === "function") {
				try {
					panel.showPopover();
				} catch {
					// Already open or unsupported in test DOM.
				}
			}
		} else if (typeof panel.hidePopover === "function") {
			try {
				panel.hidePopover();
			} catch {
				// Already closed or unsupported in test DOM.
			}
		}
	}

	protected setOpenState(nextOpen: boolean, emitEvent: boolean): void {
		if (this.open === nextOpen) {
			return;
		}
		this.open = nextOpen;
		if (emitEvent) {
			this.dispatchEvent(
				new CustomEvent<PopoverToggleDetail>("popover-toggle", {
					detail: { open: nextOpen },
					bubbles: true,
					composed: true
				})
			);
		}
	}

	protected handleHostPointerDown = (event: Event): void => {
		const target = event.target as HTMLElement | null;
		const triggerRoot = target?.closest('[slot="trigger"]');
		this.suppressNextTriggerOpen = Boolean(triggerRoot && this.contains(triggerRoot) && this.open);
	};

	protected handleHostClick = (event: Event): void => {
		if (event.defaultPrevented) {
			this.suppressNextTriggerOpen = false;
			return;
		}
		const target = event.target as HTMLElement | null;
		if (!target) {
			this.suppressNextTriggerOpen = false;
			return;
		}
		const triggerRoot = target.closest('[slot="trigger"]');
		if (triggerRoot && this.contains(triggerRoot)) {
			const shouldSuppress = this.suppressNextTriggerOpen;
			this.suppressNextTriggerOpen = false;
			if (this.disabled) {
				return;
			}
			const button = target.closest("button");
			if (button?.disabled || target.closest('[aria-disabled="true"]')) {
				return;
			}
			if (shouldSuppress) {
				this.hide();
				return;
			}
			this.toggle();
			return;
		}
		this.suppressNextTriggerOpen = false;
		const closeTarget = target.closest("[data-popover-close]");
		if (closeTarget && this.contains(closeTarget)) {
			this.hide();
		}
	};

	protected handlePanelKeyDown = (event: KeyboardEvent): void => {
		if (event.key === "Escape" && this.open) {
			event.preventDefault();
			event.stopPropagation();
			this.hide();
			this.focusTrigger();
		}
	};

	protected handleNativeToggle = (event: Event): void => {
		const toggleEvent = event as Event & { newState?: string };
		if (toggleEvent.newState === "open") {
			this.setOpenState(true, true);
		} else if (toggleEvent.newState === "closed") {
			this.setOpenState(false, true);
		}
	};

	override render() {
		return html`
		<div
			class="anchor"
			part="anchor"
		>
			<slot
				name="trigger"
				@slotchange=${this.handleTriggerSlotChange}
			></slot>
		</div>
		<div
			class="panel"
			data-open=${String(this.open)}
			data-placement=${this.placement}
			?data-match-width=${this.matchWidth}
			part="panel"
			popover="auto"
			@keydown=${this.handlePanelKeyDown}
			@toggle=${this.handleNativeToggle}
		>
			<slot></slot>
		</div>
		`;
	}

	static override styles = css`
	:host {
		display: inline-block;
		position: relative;
		max-width: 100%;
	}
	.anchor {
		display: inline-flex;
		width: 100%;
		anchor-name: --popover-anchor;
	}
	.panel {
		box-sizing: border-box;
		position: fixed;
		position-anchor: --popover-anchor;
		position-try-fallbacks: flip-block, flip-inline, flip-block flip-inline;
		inset: auto;
		margin: 0;
		padding: 0;
		border: 1px solid var(--border, var(--border-strong, #94a7c0));
		border-radius: var(--popover-radius, 10px);
		background: linear-gradient(var(--surface, var(--bg-surface, #ffffff)), var(--surface, var(--bg-surface, #ffffff))), var(--bg-base, #f0f4f9);
		color: var(--text, var(--text-primary, #0f1c2e));
		box-shadow: 0 12px 28px var(--shadow, rgba(15, 28, 46, 0.2));
		overflow-x: hidden;
		overflow-y: auto;
		max-block-size: var(--popover-max-height, min(320px, 60dvh));
		max-inline-size: calc(100vw - 16px);
	}
	.panel:popover-open {
		display: block;
	}
	.panel[data-placement="bottom-start"] {
		top: calc(anchor(bottom) + var(--popover-offset, 4px));
		left: anchor(left);
	}
	.panel[data-placement="bottom-end"] {
		top: calc(anchor(bottom) + var(--popover-offset, 4px));
		right: anchor(right);
	}
	.panel[data-placement="top-start"] {
		bottom: calc(anchor(top) + var(--popover-offset, 4px));
		left: anchor(left);
	}
	.panel[data-placement="top-end"] {
		bottom: calc(anchor(top) + var(--popover-offset, 4px));
		right: anchor(right);
	}
	.panel[data-match-width] {
		width: var(--popover-width, anchor-size(width));
		min-width: anchor-size(width);
		max-inline-size: min(var(--popover-max-width, anchor-size(width)), calc(100vw - 16px));
	}
	`;
}

export class LogbookSelect extends LitElement {
	static formAssociated = true;

	static override shadowRootOptions: ShadowRootInit = {
		...LitElement.shadowRootOptions,
		delegatesFocus: true
	};

	static properties = {
		options: { attribute: false },
		value: { type: String },
		placeholder: { type: String },
		disabled: { type: Boolean, reflect: true },
		label: { type: String },
		placement: { type: String },
		open: { state: true }
	};

	constructor() {
		super();
		this.options = [];
		this.value = "";
		this.placeholder = "";
		this.disabled = false;
		this.label = "";
		this.placement = "bottom-start";
		this.open = false;
	}

	public options: readonly PopoverSelectOption[];
	public value: string;
	public placeholder: string;
	public disabled: boolean;
	public label: string;
	public placement: PopoverPlacement;
	protected open: boolean;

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

	protected getEnabledOptionButtons(): HTMLButtonElement[] {
		return [...this.renderRoot.querySelectorAll<HTMLButtonElement>('.option:not(:disabled)')];
	}

	protected focusActiveOption(): void {
		const buttons = this.getEnabledOptionButtons();
		if (buttons.length === 0) {
			return;
		}
		const selected = buttons.find((btn) => btn.dataset.value === this.value);
		(selected ?? buttons[0])?.focus();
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
			void this.updateComplete.then(() => this.focusActiveOption());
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
				this.focusActiveOption();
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
			const prev = buttons[(currentIndex - 1 + buttons.length) % buttons.length];
			prev?.focus();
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

	override render() {
		const accessibleLabel = this.label || this.getAttribute("aria-label") || "";
		const displayLabel = this.getDisplayLabel();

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
				aria-label=${accessibleLabel || nothing}
				class="listbox"
				id="listbox"
				part="listbox"
				role="listbox"
				@keydown=${this.handleListboxKeyDown}
			>
				${repeat(
					this.options,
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
						<span class="option-label">${option.label}</span>
					</button>
					`
				)}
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
	.option-label {
		flex: 1 1 auto;
		min-width: 0;
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	`;
}

if (typeof customElements !== "undefined" && !customElements.get("logbook-popover")) {
	customElements.define("logbook-popover", LogbookPopover);
}

if (typeof customElements !== "undefined" && !customElements.get("logbook-select")) {
	customElements.define("logbook-select", LogbookSelect);
}

declare global {
	interface HTMLElementTagNameMap {
		"logbook-popover": LogbookPopover;
		"logbook-select": LogbookSelect;
	}
	interface HTMLElementEventMap {
		"popover-toggle": CustomEvent<PopoverToggleDetail>;
	}
}
