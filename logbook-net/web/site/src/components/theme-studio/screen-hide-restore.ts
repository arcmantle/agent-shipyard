import { LitElement, css, html, type TemplateResult } from "lit";
import { themeStudioBaseStyles } from "./studio-styles.js";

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
			aria-label=${this.label}
			class="button restore-screen-btn"
			data-action="show-screen"
			type="button"
			@click=${this.handleClick}
		>
			<svg
				aria-hidden="true"
				class="eye-icon"
				viewBox="0 0 24 24"
			>
				<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7-10-7-10-7Z"></path>
				<circle
					cx="12"
					cy="12"
					r="3"
				></circle>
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
