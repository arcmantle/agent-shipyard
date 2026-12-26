import {
	CANVAS_ERROR_EVENT,
	CANVAS_PARAMETERS_EVENT,
	CanvasBackdropController,
	type CanvasBackdropErrorDetail,
	type CanvasBackdropParametersDetail,
	type CanvasWorkerFactory
} from "./canvas-backdrop-controller.js";
import type { CanvasParamValues, ThemeItem } from "./types.js";

export const CANVAS_BACKDROP_TAG_NAME = "theme-canvas-backdrop";

const BACKDROP_STYLES = `
:host {
	position: fixed;
	inset: 0;
	pointer-events: none;
	overflow: hidden;
	background: var(--bg-base);
}
.bg-image {
	position: absolute;
	inset: -24px;
	width: calc(100% + 48px);
	height: calc(100% + 48px);
	object-fit: cover;
	transition: opacity 0.25s ease, filter 0.25s ease;
}
.canvas-slot {
	position: absolute;
	inset: 0;
	width: 100%;
	height: 100%;
}
.canvas-slot canvas {
	position: absolute;
	inset: 0;
	width: 100%;
	height: 100%;
	display: block;
}
`;

const BaseHTMLElement: typeof HTMLElement =
	typeof HTMLElement !== "undefined"
		? HTMLElement
		: (class {} as unknown as typeof HTMLElement);

function parseOptionalNumber(value: string | null): number | null {
	if (value === null || value.trim() === "") {
		return null;
	}
	const parsed = Number(value);
	return Number.isFinite(parsed) ? parsed : null;
}

export class ThemeCanvasBackdrop extends BaseHTMLElement {
	static readonly observedAttributes = [
		"preview-script-source",
		"background-image-url",
		"background-opacity",
		"background-blur-px",
		"sandbox-url"
	] as const;

	protected readonly root: ShadowRoot;
	protected readonly canvasSlot: HTMLDivElement;
	protected readonly controller: CanvasBackdropController;
	protected imageEl: HTMLImageElement | null = null;
	protected _theme: ThemeItem | null = null;
	protected _previewScriptSource: string | null = null;
	protected _previewParams: CanvasParamValues | null = null;
	protected _workerFactory: CanvasWorkerFactory | null = null;
	protected _sandboxUrl: string | null = null;
	protected _backgroundImageUrlAttr: string | null = null;
	protected _backgroundOpacityAttr: number | null = null;
	protected _backgroundBlurPxAttr: number | null = null;

	constructor() {
		super();
		this.root = this.attachShadow({ mode: "open" });

		const style = document.createElement("style");
		style.textContent = BACKDROP_STYLES;

		this.canvasSlot = document.createElement("div");
		this.canvasSlot.className = "canvas-slot";
		this.root.append(style, this.canvasSlot);

		this.controller = new CanvasBackdropController({
			container: this.canvasSlot,
			onError: (error) => {
				this.dispatchEvent(
					new CustomEvent<CanvasBackdropErrorDetail>(CANVAS_ERROR_EVENT, {
						detail: { error },
						bubbles: false,
						composed: true
					})
				);
			},
			onParameters: (detail) => {
				this.dispatchEvent(
					new CustomEvent<CanvasBackdropParametersDetail>(CANVAS_PARAMETERS_EVENT, {
						detail,
						bubbles: false,
						composed: true
					})
				);
			}
		});
	}

	get theme(): ThemeItem | null {
		return this._theme;
	}

	set theme(value: ThemeItem | null) {
		this._theme = value ?? null;
		this.controller.theme = this._theme;
		this.renderBackdrop();
	}

	get previewScriptSource(): string | null {
		return this._previewScriptSource;
	}

	set previewScriptSource(value: string | null) {
		this._previewScriptSource = value ?? null;
		this.controller.previewScriptSource = this._previewScriptSource;
		this.renderBackdrop();
	}

	get previewParams(): CanvasParamValues | null {
		return this._previewParams;
	}

	set previewParams(value: CanvasParamValues | null) {
		this._previewParams = value ?? null;
		this.controller.previewParams = this._previewParams;
		this.renderBackdrop();
	}

	get workerFactory(): CanvasWorkerFactory | null {
		return this._workerFactory;
	}

	set workerFactory(value: CanvasWorkerFactory | null) {
		this._workerFactory = value ?? null;
		this.controller.workerFactory = this._workerFactory;
	}

	get sandboxUrl(): string | null {
		return this._sandboxUrl;
	}

	set sandboxUrl(value: string | null) {
		this._sandboxUrl = value && value.length > 0 ? value : null;
		this.controller.sandboxUrl = this._sandboxUrl;
	}

	get error(): string | null {
		return this.controller.error;
	}

	connectedCallback(): void {
		this.upgradeProperty("theme");
		this.upgradeProperty("previewScriptSource");
		this.upgradeProperty("previewParams");
		this.upgradeProperty("workerFactory");
		this.upgradeProperty("sandboxUrl");
		this.renderBackdrop();
		this.controller.mount(this.canvasSlot);
	}

	disconnectedCallback(): void {
		this.controller.unmount();
	}

	attributeChangedCallback(name: string, oldValue: string | null, newValue: string | null): void {
		if (oldValue === newValue) {
			return;
		}

		switch (name) {
			case "preview-script-source":
				this.previewScriptSource = newValue;
				break;
			case "background-image-url":
				this._backgroundImageUrlAttr = newValue && newValue.length > 0 ? newValue : null;
				this.renderBackdrop();
				break;
			case "background-opacity":
				this._backgroundOpacityAttr = parseOptionalNumber(newValue);
				this.renderBackdrop();
				break;
			case "background-blur-px":
				this._backgroundBlurPxAttr = parseOptionalNumber(newValue);
				this.renderBackdrop();
				break;
			case "sandbox-url":
				this.sandboxUrl = newValue && newValue.length > 0 ? newValue : null;
				break;
		}
	}

	protected upgradeProperty<
		K extends
			| "theme"
			| "previewScriptSource"
			| "previewParams"
			| "workerFactory"
			| "sandboxUrl"
	>(prop: K): void {
		if (Object.prototype.hasOwnProperty.call(this, prop)) {
			const value = this[prop];
			delete (this as unknown as Record<string, unknown>)[prop];
			this[prop] = value;
		}
	}

	protected renderBackdrop(): void {
		const showCanvas = this.controller.effectiveScriptSource !== null;
		const themeImageUrl =
			this._theme?.backgroundMode === "image" && this._theme.backgroundImageUrl
				? this._theme.backgroundImageUrl
				: null;
		const imageUrl = !showCanvas ? (this._backgroundImageUrlAttr ?? themeImageUrl) : null;

		const opacity = this._backgroundOpacityAttr ?? this._theme?.backgroundOpacity ?? 0.85;
		const blurPx = this._backgroundBlurPxAttr ?? this._theme?.backgroundBlurPx ?? 0;

		if (imageUrl) {
			if (!this.imageEl) {
				this.imageEl = document.createElement("img");
				this.imageEl.className = "bg-image";
				this.imageEl.alt = "";
				this.root.insertBefore(this.imageEl, this.canvasSlot);
			}
			if (this.imageEl.getAttribute("src") !== imageUrl) {
				this.imageEl.setAttribute("src", imageUrl);
			}
			const filter = blurPx > 0 ? `blur(${blurPx}px)` : "none";
			this.imageEl.setAttribute("style", `opacity:${opacity};filter:${filter}`);
		} else if (this.imageEl) {
			this.imageEl.remove();
			this.imageEl = null;
		}

		this.canvasSlot.style.display = showCanvas ? "block" : "none";
		this.canvasSlot.style.opacity = String(opacity);
	}
}

export function defineCanvasBackdrop(tagName = CANVAS_BACKDROP_TAG_NAME): void {
	if (typeof customElements === "undefined" || customElements.get(tagName)) {
		return;
	}

	const ctor =
		tagName === CANVAS_BACKDROP_TAG_NAME
			? ThemeCanvasBackdrop
			: class extends ThemeCanvasBackdrop {};
	customElements.define(tagName, ctor);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-canvas-backdrop": ThemeCanvasBackdrop;
	}
}
