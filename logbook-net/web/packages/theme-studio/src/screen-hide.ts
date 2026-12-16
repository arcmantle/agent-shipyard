import { LitElement, css, html, type ReactiveController, type ReactiveControllerHost, type TemplateResult } from "lit";
import { themeStudioBaseStyles } from "./styles/studio-styles.js";

export const IDLE_HIDE_TIMEOUT_MS = 5 * 60 * 1000;

const IDLE_ACTIVITY_EVENTS = [
	"pointerdown",
	"pointermove",
	"keydown",
	"wheel",
	"touchstart"
] as const;

export interface ScreenHideControllerOptions {
	host?: ReactiveControllerHost;
	idleTimeoutMs?: number;
	canAutoHide?: () => boolean;
	onBeforeHide?: () => void;
	onChange?: (hidden: boolean) => void;
	onFocusRestoreButton?: () => void;
}

function isKeyboardActivation(event?: Event): boolean {
	return Boolean(event && "detail" in event && (event as MouseEvent).detail === 0);
}

export class ScreenHideController implements ReactiveController {
	protected readonly host?: ReactiveControllerHost;
	protected readonly idleTimeoutMs: number;
	protected readonly canAutoHideCallback: () => boolean;
	protected readonly onBeforeHide?: () => void;
	protected readonly onChange?: (hidden: boolean) => void;
	protected readonly onFocusRestoreButton?: () => void;

	protected _hidden = false;
	protected connected = false;
	protected lastHideTrigger: HTMLElement | null = null;
	protected lastActivityAt = Date.now();
	protected idleTimer: ReturnType<typeof setTimeout> | null = null;

	constructor(options: ScreenHideControllerOptions = {}) {
		this.host = options.host;
		this.idleTimeoutMs = options.idleTimeoutMs ?? IDLE_HIDE_TIMEOUT_MS;
		this.canAutoHideCallback = options.canAutoHide ?? (() => true);
		this.onBeforeHide = options.onBeforeHide;
		this.onChange = options.onChange;
		this.onFocusRestoreButton = options.onFocusRestoreButton;
		this.host?.addController(this);
	}

	get hidden(): boolean {
		return this._hidden;
	}

	hostConnected(): void {
		this.connect();
	}

	hostDisconnected(): void {
		this.disconnect();
	}

	hostUpdated(): void {
		this.syncIdleTimer();
		this.syncBodyScrollLock();
	}

	connect(): void {
		if (this.connected || typeof document === "undefined") {
			return;
		}
		this.connected = true;
		this.lastActivityAt = Date.now();
		document.addEventListener("keydown", this.handleKeyDown);
		document.addEventListener("visibilitychange", this.handleVisibilityChange);
		for (const eventName of IDLE_ACTIVITY_EVENTS) {
			document.addEventListener(eventName, this.handleUserActivity, { passive: true });
		}
		document.addEventListener("scroll", this.handleUserActivity, { capture: true, passive: true });
		this.syncIdleTimer();
		this.syncBodyScrollLock();
	}

	disconnect(): void {
		if (!this.connected) {
			return;
		}
		this.connected = false;
		this.clearIdleTimer();
		if (typeof document !== "undefined") {
			document.body?.classList.remove("screen-hidden");
			document.removeEventListener("keydown", this.handleKeyDown);
			document.removeEventListener("visibilitychange", this.handleVisibilityChange);
			for (const eventName of IDLE_ACTIVITY_EVENTS) {
				document.removeEventListener(eventName, this.handleUserActivity);
			}
			document.removeEventListener("scroll", this.handleUserActivity, { capture: true });
		}
	}

	hide(event?: Event, trigger?: HTMLElement | null): void {
		if (this._hidden) {
			return;
		}
		const isKeyboard = isKeyboardActivation(event);
		const resolvedTrigger =
			trigger ??
			(isKeyboard && event?.currentTarget instanceof HTMLElement ? event.currentTarget : null);

		this.lastHideTrigger = isKeyboard ? resolvedTrigger : null;
		this.clearIdleTimer();
		this.onBeforeHide?.();

		if (typeof document !== "undefined" && document.activeElement instanceof HTMLElement) {
			document.activeElement.blur();
		}

		this._hidden = true;
		this.syncBodyScrollLock();
		this.host?.requestUpdate();
		this.onChange?.(true);

		if (isKeyboard && this.onFocusRestoreButton) {
			const focusRestore = this.onFocusRestoreButton;
			const wait = this.host?.updateComplete ?? Promise.resolve();
			void wait.then(() => focusRestore());
		}
	}

	show(restoreFocus = false): void {
		if (!this._hidden) {
			return;
		}
		this._hidden = false;
		this.lastActivityAt = Date.now();
		const trigger = this.lastHideTrigger;
		this.lastHideTrigger = null;
		this.syncBodyScrollLock();
		this.syncIdleTimer();
		this.host?.requestUpdate();
		this.onChange?.(false);

		if (restoreFocus && trigger?.isConnected) {
			const wait = this.host?.updateComplete ?? Promise.resolve();
			void wait.then(() => {
				if (trigger.isConnected) {
					trigger.focus();
				}
			});
		}
	}

	toggle(event?: Event, trigger?: HTMLElement | null): void {
		if (this._hidden) {
			this.show(isKeyboardActivation(event));
		} else {
			this.hide(event, trigger);
		}
	}

	syncIdleTimer(): void {
		if (!this.canScheduleAutoHide()) {
			this.clearIdleTimer();
			return;
		}
		if (this.idleTimer === null) {
			this.lastActivityAt = Date.now();
			this.scheduleIdleTimer(this.idleTimeoutMs);
		}
	}

	protected canScheduleAutoHide(): boolean {
		return (
			this.connected &&
			!this._hidden &&
			(typeof document === "undefined" || !document.hidden) &&
			this.canAutoHideCallback()
		);
	}

	protected clearIdleTimer(): void {
		if (this.idleTimer !== null) {
			clearTimeout(this.idleTimer);
			this.idleTimer = null;
		}
	}

	protected scheduleIdleTimer(delayMs: number): void {
		this.clearIdleTimer();
		this.idleTimer = setTimeout(() => {
			this.idleTimer = null;
			if (!this.canScheduleAutoHide()) {
				return;
			}
			const remaining = this.idleTimeoutMs - (Date.now() - this.lastActivityAt);
			if (remaining > 0) {
				this.scheduleIdleTimer(remaining);
				return;
			}
			this.hide();
		}, delayMs);
	}

	protected syncBodyScrollLock(): void {
		if (typeof document === "undefined") {
			return;
		}
		document.body?.classList.toggle("screen-hidden", this.connected && this._hidden);
	}

	protected handleUserActivity = (): void => {
		this.lastActivityAt = Date.now();
	};

	protected handleVisibilityChange = (): void => {
		if (typeof document !== "undefined" && !document.hidden) {
			this.lastActivityAt = Date.now();
		}
		this.syncIdleTimer();
	};

	protected handleKeyDown = (event: KeyboardEvent): void => {
		if (event.key === "Escape" && this._hidden) {
			event.preventDefault();
			event.stopPropagation();
			this.show(true);
		}
	};
}

export const screenHideShellStyles = css`
	.screen-hide-shell {
		opacity: 1;
		visibility: visible;
		transition: opacity 180ms ease, background-color 180ms ease, visibility 0ms linear 0ms;
	}
	.screen-hide-shell.screen-hidden {
		background: transparent;
		opacity: 0;
		visibility: hidden;
		pointer-events: none;
		transition: opacity 180ms ease, background-color 180ms ease, visibility 0ms linear 180ms;
	}
	@media (prefers-reduced-motion: reduce) {
		.screen-hide-shell,
		.screen-hide-shell.screen-hidden {
			transition: none;
		}
	}
`;

export class ThemeScreenHideRestore extends LitElement {
	static properties = {
		label: { type: String },
		shortcut: { type: String }
	};

	public label = "Show UI";
	public shortcut = "Esc";

	public focusButton(): void {
		this.renderRoot.querySelector<HTMLButtonElement>('[data-action="show-screen"]')?.focus();
	}

	protected handleClick(event: MouseEvent): void {
		this.dispatchEvent(
			new CustomEvent<{ keyboard: boolean }>("restore-screen", {
				detail: { keyboard: event.detail === 0 },
				bubbles: true,
				composed: true
			})
		);
	}

	override render(): TemplateResult {
		return html`
			<button
				type="button"
				class="button restore-screen-btn"
				data-action="show-screen"
				aria-label=${this.label}
				@click=${this.handleClick}
			>
				<svg class="eye-icon" viewBox="0 0 24 24" aria-hidden="true">
					<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z"></path>
					<circle cx="12" cy="12" r="3"></circle>
				</svg>
				<span>${this.label}</span>
				<kbd class="shortcut-hint">${this.shortcut}</kbd>
			</button>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		css`
			:host {
				position: fixed;
				top: 10px;
				left: 16px;
				z-index: 1000;
			}
			.restore-screen-btn {
				background: var(--bg-surface);
				backdrop-filter: var(--surface-backdrop);
				border-color: var(--border-strong);
				opacity: 0.8;
				box-shadow: 0 8px 24px color-mix(in srgb, var(--text-primary) 18%, transparent);
				transition: opacity 150ms ease, background-color 120ms ease, border-color 120ms ease;
			}
			.restore-screen-btn:hover,
			.restore-screen-btn:focus-visible {
				opacity: 1;
				background: var(--bg-hover);
			}
			.eye-icon {
				width: 16px;
				height: 16px;
				fill: none;
				stroke: currentColor;
				stroke-width: 1.75;
				stroke-linecap: round;
				stroke-linejoin: round;
			}
			.shortcut-hint {
				padding: 1px 6px;
				border-radius: 4px;
				border: 1px solid var(--border-strong);
				background: var(--bg-elevated);
				color: var(--text-muted);
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, monospace);
				font-size: 11px;
				font-weight: 600;
				line-height: 1.4;
			}
			@media (prefers-reduced-motion: reduce) {
				.restore-screen-btn {
					transition: none;
				}
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-screen-hide-restore")) {
	customElements.define("theme-screen-hide-restore", ThemeScreenHideRestore);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-screen-hide-restore": ThemeScreenHideRestore;
	}
	interface HTMLElementEventMap {
		"restore-screen": CustomEvent<{ keyboard: boolean }>;
	}
}
