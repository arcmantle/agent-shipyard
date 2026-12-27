import { LitElement, css, html, type TemplateResult } from "lit";
import { map } from "lit/directives/map.js";
import { styleMap } from "lit/directives/style-map.js";
import { when } from "lit/directives/when.js";
import {
	MIN_BACKGROUND_CROP_SIZE,
	normalizeBackgroundImageCrop,
	type ThemeBackgroundImageCrop
} from "@arcmantle/theme-studio";
import { AuthenticatedImageController } from "../../services/authenticated-image.js";
import { themeStudioBaseStyles } from "./studio-styles.js";

export interface CropChangeDetail {
	crop: ThemeBackgroundImageCrop | null;
}

interface Point {
	x: number;
	y: number;
}

interface CropDrag {
	pointerId: number;
	start: Point;
	startCrop: ThemeBackgroundImageCrop;
	/** The corner that stays fixed while the user resizes or draws. Null moves the area. */
	anchor: Point | null;
}

const FULL_CROP: ThemeBackgroundImageCrop = { x: 0, y: 0, width: 1, height: 1 };
const HANDLES = ["nw", "ne", "sw", "se"] as const;
const KEY_STEP = 0.02;
const KEY_DIRECTIONS: Record<string, Point> = {
	ArrowLeft: { x: -1, y: 0 },
	ArrowRight: { x: 1, y: 0 },
	ArrowUp: { x: 0, y: -1 },
	ArrowDown: { x: 0, y: 1 }
};

export class ThemeImageCropper extends LitElement {
	static properties = {
		src: { type: String },
		crop: { attribute: false },
		disabled: { type: Boolean }
	};

	constructor() {
		super();
		this.src = "";
		this.crop = null;
		this.disabled = false;
		this.drag = null;
		this.authImages = new AuthenticatedImageController(this);
	}

	public src: string;
	public crop: ThemeBackgroundImageCrop | null;
	public disabled: boolean;

	protected drag: CropDrag | null;
	protected readonly authImages: AuthenticatedImageController;

	protected emitCrop(crop: ThemeBackgroundImageCrop): void {
		this.dispatchEvent(
			new CustomEvent<CropChangeDetail>("crop-change", {
				detail: { crop: normalizeBackgroundImageCrop(crop) }
			})
		);
	}

	protected pointFromEvent(event: PointerEvent): Point {
		const rect = (event.currentTarget as HTMLElement).getBoundingClientRect();
		const fraction = (value: number, size: number): number =>
			size > 0 ? Math.min(1, Math.max(0, value / size)) : 0;

		return {
			x: fraction(event.clientX - rect.left, rect.width),
			y: fraction(event.clientY - rect.top, rect.height)
		};
	}

	protected handlePointerDown(event: PointerEvent): void {
		if (this.disabled || event.button !== 0) {
			return;
		}
		event.preventDefault();

		const target = event.target as HTMLElement;
		const crop = this.crop ?? FULL_CROP;
		const start = this.pointFromEvent(event);
		const handle = target.dataset.handle;

		let anchor: Point | null = start;
		if (handle) {
			anchor = {
				x: handle.endsWith("w") ? crop.x + crop.width : crop.x,
				y: handle.startsWith("n") ? crop.y + crop.height : crop.y
			};
		} else if (this.crop && target.classList.contains("selection")) {
			anchor = null;
		}

		this.drag = { pointerId: event.pointerId, start, startCrop: crop, anchor };
		(event.currentTarget as HTMLElement).setPointerCapture?.(event.pointerId);
	}

	protected handlePointerMove(event: PointerEvent): void {
		const drag = this.drag;
		if (!drag || drag.pointerId !== event.pointerId) {
			return;
		}

		const point = this.pointFromEvent(event);
		const { anchor, start, startCrop } = drag;
		if (!anchor) {
			this.emitCrop({
				...startCrop,
				x: startCrop.x + point.x - start.x,
				y: startCrop.y + point.y - start.y
			});
			return;
		}

		// A click without movement must not shrink the area to the minimum size.
		if (Math.hypot(point.x - start.x, point.y - start.y) < 0.01) {
			return;
		}

		const width = Math.max(MIN_BACKGROUND_CROP_SIZE, Math.abs(point.x - anchor.x));
		const height = Math.max(MIN_BACKGROUND_CROP_SIZE, Math.abs(point.y - anchor.y));
		this.emitCrop({
			x: point.x < anchor.x ? anchor.x - width : anchor.x,
			y: point.y < anchor.y ? anchor.y - height : anchor.y,
			width,
			height
		});
	}

	protected handlePointerEnd(): void {
		this.drag = null;
	}

	protected handleKeyDown(event: KeyboardEvent): void {
		const direction = KEY_DIRECTIONS[event.key];
		if (!direction || this.disabled) {
			return;
		}
		event.preventDefault();

		const crop = this.crop ?? FULL_CROP;
		const dx = direction.x * KEY_STEP;
		const dy = direction.y * KEY_STEP;
		this.emitCrop(
			event.shiftKey
				? { ...crop, width: crop.width + dx, height: crop.height + dy }
				: { ...crop, x: crop.x + dx, y: crop.y + dy }
		);
	}

	protected handleReset(): void {
		this.emitCrop(FULL_CROP);
	}

	override render(): TemplateResult {
		const crop = this.crop ?? FULL_CROP;
		const percent = (value: number): string => `${value * 100}%`;
		const resolvedSrc = this.authImages.resolve(this.src);

		return html`
		<div
			class="stage"
			@pointerdown=${this.handlePointerDown}
			@pointermove=${this.handlePointerMove}
			@pointerup=${this.handlePointerEnd}
			@pointercancel=${this.handlePointerEnd}
		>
			${when(
				resolvedSrc,
				(src) => html`
				<img
					alt="Background image to crop"
					draggable="false"
					src=${src}
				/>
				`
			)}
			<div
				class="selection"
				tabindex="0"
				role="group"
				aria-label="Crop area. Use arrow keys to move it, and Shift with arrow keys to resize it."
				style=${styleMap({
					left: percent(crop.x),
					top: percent(crop.y),
					width: percent(crop.width),
					height: percent(crop.height)
				})}
				@keydown=${this.handleKeyDown}
			>
			${map(HANDLES, (handle) => html`
				<span
					class=${`handle ${handle}`}
					data-handle=${handle}
				></span>
			`)}
			</div>
		</div>
		<div class="toolbar">
			<span class="hint">Drag on the image to select the part to show.</span>
			<button
				type="button"
				class="button compact-btn"
				data-action="reset-crop"
				?disabled=${this.disabled || this.crop === null}
				@click=${this.handleReset}
			>
				Reset Crop
			</button>
		</div>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		css`
		:host {
			display: block;
		}
		.stage {
			position: relative;
			width: fit-content;
			max-width: 100%;
			margin: 0 auto;
			overflow: hidden;
			touch-action: none;
			cursor: crosshair;
			user-select: none;
		}
		.stage img {
			display: block;
			max-width: 100%;
			max-height: 320px;
		}
		.selection {
			position: absolute;
			border: 1px solid #fff;
			box-shadow: 0 0 0 9999px rgba(0, 0, 0, 0.55);
			cursor: move;
		}
		.handle {
			position: absolute;
			width: 14px;
			height: 14px;
			border: 2px solid #fff;
			background: var(--accent);
		}
		.handle.nw {
			top: 0;
			left: 0;
			cursor: nwse-resize;
		}
		.handle.ne {
			top: 0;
			right: 0;
			cursor: nesw-resize;
		}
		.handle.sw {
			bottom: 0;
			left: 0;
			cursor: nesw-resize;
		}
		.handle.se {
			right: 0;
			bottom: 0;
			cursor: nwse-resize;
		}
		.toolbar {
			display: flex;
			align-items: center;
			justify-content: space-between;
			gap: 10px;
			margin-top: 8px;
		}
		.hint {
			font-size: 12px;
			color: var(--text-muted);
		}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-image-cropper")) {
	customElements.define("theme-image-cropper", ThemeImageCropper);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-image-cropper": ThemeImageCropper;
	}
}
