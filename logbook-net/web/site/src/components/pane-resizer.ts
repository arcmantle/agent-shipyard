import { LitElement, css, html } from "lit";

export type PaneResizeDetail = { width: number };

const KEY_STEP = 16;
const KEY_STEP_LARGE = 64;

/**
 * Vertical drag handle for the master pane. It reports width changes and leaves clamping and
 * persistence to its owner. Double-click resets, and the arrow, Home and End keys resize it.
 */
export class PaneResizer extends LitElement {
	static properties = {
		value: { type: Number },
		min: { type: Number },
		max: { type: Number },
		label: { type: String },
		dragging: { type: Boolean, reflect: true }
	};

	declare value: number;
	declare min: number;
	declare max: number;
	declare label: string;
	declare dragging: boolean;

	protected startX = 0;
	protected startValue = 0;

	constructor() {
		super();
		this.value = 0;
		this.min = 0;
		this.max = 0;
		this.label = "Resize list pane";
		this.dragging = false;
	}

	protected emitResize(width: number) {
		const clamped = Math.min(this.max, Math.max(this.min, Math.round(width)));
		this.dispatchEvent(new CustomEvent<PaneResizeDetail>("pane-resize", { detail: { width: clamped }, bubbles: true, composed: true }));
	}

	protected onPointerDown = (event: PointerEvent) => {
		if (event.button !== 0) {
			return;
		}

		event.preventDefault();
		this.startX = event.clientX;
		this.startValue = this.value;
		this.dragging = true;
		const handle = event.currentTarget as HTMLElement;
		handle.setPointerCapture?.(event.pointerId);
		handle.focus();
	};

	protected onPointerMove = (event: PointerEvent) => {
		if (!this.dragging) {
			return;
		}

		this.emitResize(this.startValue + event.clientX - this.startX);
	};

	protected onPointerEnd = (event: PointerEvent) => {
		if (!this.dragging) {
			return;
		}

		this.dragging = false;
		(event.currentTarget as HTMLElement).releasePointerCapture?.(event.pointerId);
	};

	protected onDoubleClick = () => {
		this.dispatchEvent(new CustomEvent("pane-reset", { bubbles: true, composed: true }));
	};

	protected onKeyDown = (event: KeyboardEvent) => {
		const step = event.shiftKey ? KEY_STEP_LARGE : KEY_STEP;
		if (event.key === "ArrowLeft") {
			this.emitResize(this.value - step);
		} else if (event.key === "ArrowRight") {
			this.emitResize(this.value + step);
		} else if (event.key === "Home") {
			this.emitResize(this.min);
		} else if (event.key === "End") {
			this.emitResize(this.max);
		} else if (event.key === "Enter") {
			this.onDoubleClick();
		} else {
			return;
		}

		event.preventDefault();
	};

	render() {
		return html`
		<div
			aria-label=${this.label}
			aria-orientation="vertical"
			aria-valuemax=${String(this.max)}
			aria-valuemin=${String(this.min)}
			aria-valuenow=${String(this.value)}
			class="handle"
			role="separator"
			tabindex="0"
			title="Drag to resize. Double-click to reset."
			@dblclick=${this.onDoubleClick}
			@keydown=${this.onKeyDown}
			@pointercancel=${this.onPointerEnd}
			@pointerdown=${this.onPointerDown}
			@pointermove=${this.onPointerMove}
			@pointerup=${this.onPointerEnd}
		>
			<span class="grip"></span>
		</div>
		`;
	}

	static styles = css`
	:host {
		position: absolute;
		top: 0;
		right: 0;
		bottom: 0;
		z-index: 6;
		width: 8px;
	}
	.handle {
		display: flex;
		align-items: center;
		justify-content: center;
		width: 100%;
		height: 100%;
		cursor: col-resize;
		touch-action: none;
		user-select: none;
	}
	.grip {
		width: 2px;
		height: 100%;
		background: transparent;
		transition: background 120ms ease;
	}
	.handle:hover .grip,
	.handle:focus-visible .grip,
	:host([dragging]) .grip {
		background: var(--accent);
	}
	.handle:focus-visible {
		outline: 2px solid var(--focus-ring);
		outline-offset: -2px;
	}
	@media (prefers-reduced-motion: reduce) {
		.grip {
			transition: none;
		}
	}
	`;
}

customElements.define("agent-logbook-pane-resizer", PaneResizer);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-pane-resizer": PaneResizer;
	}
}
