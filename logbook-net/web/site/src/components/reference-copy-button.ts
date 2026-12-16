import { LitElement, css, html, nothing, type PropertyValues } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";

import { copyTextToClipboard, type ClipboardWriter } from "../services/clipboard.js";
import { renderIcon, type LogbookIconName } from "./icons.js";

export type CopyFeedbackState = "idle" | "copied" | "error";

export type ReferenceCopiedDetail = {
	reference: string;
};

const DEFAULT_FEEDBACK_DURATION_MS = 1800;

export class ReferenceCopyButton extends LitElement {
	static properties = {
		compact: { type: Boolean, reflect: true },
		copyText: { attribute: false },
		displayReference: { type: String, attribute: "display-reference" },
		feedbackDurationMs: { type: Number, attribute: "feedback-duration-ms" },
		reference: { type: String },
		copyState: { state: true }
	};

	public compact = false;
	public copyText: ClipboardWriter = copyTextToClipboard;
	public displayReference = "";
	public feedbackDurationMs = DEFAULT_FEEDBACK_DURATION_MS;
	public reference = "";
	protected copyState: CopyFeedbackState = "idle";
	protected resetTimer: ReturnType<typeof setTimeout> | null = null;

	protected override willUpdate(changedProperties: PropertyValues<this>) {
		if (changedProperties.has("reference")) {
			this.clearResetTimer();
			this.copyState = "idle";
		}
	}

	public override disconnectedCallback() {
		this.clearResetTimer();
		this.copyState = "idle";
		super.disconnectedCallback();
	}

	protected clearResetTimer() {
		if (this.resetTimer !== null) {
			clearTimeout(this.resetTimer);
			this.resetTimer = null;
		}
	}

	protected scheduleReset() {
		this.clearResetTimer();
		this.resetTimer = setTimeout(() => {
			this.copyState = "idle";
			this.resetTimer = null;
		}, this.feedbackDurationMs);
	}

	protected onCopy = async (event: Event) => {
		event.stopPropagation();
		const canonicalReference = (this.reference ?? "").trim();
		if (!canonicalReference) return;

		try {
			await this.copyText(canonicalReference);
			if (!this.isConnected || (this.reference ?? "").trim() !== canonicalReference) return;
			this.copyState = "copied";
			this.dispatchEvent(
				new CustomEvent<ReferenceCopiedDetail>("reference-copied", {
					bubbles: true,
					composed: true,
					detail: { reference: canonicalReference }
				})
			);
		} catch {
			if (!this.isConnected || (this.reference ?? "").trim() !== canonicalReference) return;
			this.copyState = "error";
		}

		this.scheduleReset();
	};

	protected get iconName(): LogbookIconName {
		if (this.copyState === "copied") return "check";
		if (this.copyState === "error") return "error";
		return "copy";
	}

	protected get statusMessage(): string {
		const canonicalReference = (this.reference ?? "").trim();
		if (this.copyState === "copied") return `Copied ${canonicalReference}`;
		if (this.copyState === "error") return `Failed to copy ${canonicalReference}`;
		return "";
	}

	override render() {
		const canonicalReference = (this.reference ?? "").trim();
		if (!canonicalReference) return nothing;

		const visibleReference = (this.displayReference ?? "").trim() || canonicalReference;
		const iconSize = this.compact ? 12 : 14;

		return html`
		<button
			aria-label=${`Copy reference ${canonicalReference}`}
			class=${classMap({ "ref-copy-button": true, compact: this.compact })}
			data-copy-state=${this.copyState}
			title=${`Copy ${canonicalReference}`}
			type="button"
			@click=${this.onCopy}
		>
			<span class="ref-text">${visibleReference}</span>
			<span class="ref-icon">${renderIcon(this.iconName, { size: iconSize })}</span>
			${when(
				this.copyState === "copied",
				() => html`<span class="ref-feedback">Copied</span>`,
				() => when(
					this.copyState === "error",
					() => html`<span class="ref-feedback">Copy failed</span>`,
					() => nothing
				)
			)}
		</button>
		<span aria-live="polite" class="sr-only" role="status">${this.statusMessage}</span>
		`;
	}

	static styles = css`
	:host {
		display: inline-flex;
		max-width: 100%;
		vertical-align: middle;
	}

	.ref-copy-button {
		display: inline-flex;
		align-items: center;
		gap: 6px;
		max-width: 100%;
		min-height: 26px;
		padding: 3px 8px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface-muted);
		color: var(--muted);
		cursor: pointer;
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
		font-size: 0.75rem;
		font-weight: 600;
		line-height: 1.2;
		transition: border-color 120ms ease, background-color 120ms ease, color 120ms ease;
	}

	.ref-copy-button.compact {
		min-height: 22px;
		gap: 4px;
		padding: 2px 6px;
		font-size: 0.7rem;
	}

	.ref-copy-button:hover {
		border-color: var(--accent);
		background: var(--surface);
		color: var(--text);
	}

	.ref-copy-button:focus-visible {
		outline: 2px solid var(--focus-ring);
		outline-offset: 2px;
	}

	.ref-copy-button[data-copy-state="copied"] {
		border-color: var(--success);
		background: var(--success-bg);
		color: var(--success);
	}

	.ref-copy-button[data-copy-state="error"] {
		border-color: var(--danger);
		background: var(--danger-bg);
		color: var(--danger);
	}

	.ref-text {
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}

	.ref-icon {
		display: inline-flex;
		flex-shrink: 0;
		align-items: center;
	}

	.ref-feedback {
		flex-shrink: 0;
		font-family: inherit;
		font-weight: 700;
	}

	.sr-only {
		position: absolute;
		width: 1px;
		height: 1px;
		padding: 0;
		margin: -1px;
		overflow: hidden;
		clip: rect(0, 0, 0, 0);
		white-space: nowrap;
		border: 0;
	}
	`;
}

if (!customElements.get("agent-logbook-reference-copy")) {
	customElements.define("agent-logbook-reference-copy", ReferenceCopyButton);
}

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-reference-copy": ReferenceCopyButton;
	}
	interface HTMLElementEventMap {
		"reference-copied": CustomEvent<ReferenceCopiedDetail>;
	}
}
