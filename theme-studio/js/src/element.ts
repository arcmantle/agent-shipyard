import {
	backgroundModeUsesImage,
	normalizeBackgroundImageCrop,
	normalizeBackgroundImageFit
} from "./backgrounds.js";
import {
	CANVAS_ERROR_EVENT,
	CANVAS_PARAMETERS_EVENT,
	CanvasBackdropController,
	type CanvasBackdropErrorDetail,
	type CanvasBackdropParametersDetail,
	type CanvasWorkerFactory
} from "./canvas-backdrop-controller.js";
import type {
	CanvasParamValues,
	ThemeBackgroundImageCrop,
	ThemeBackgroundImageFit,
	ThemeItem
} from "./types.js";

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
.canvas-slot canvas,
.canvas-slot iframe {
	position: absolute;
	inset: 0;
	width: 100%;
	height: 100%;
	border: 0;
	display: block;
	pointer-events: none;
	background: transparent;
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

const IMAGE_OBJECT_FIT: Record<ThemeBackgroundImageFit, string> = {
	cover: "cover",
	contain: "contain",
	stretch: "fill",
	center: "none",
	tile: "none"
};

const IMAGE_ASPECT_RATIO: Partial<Record<ThemeBackgroundImageFit, string>> = {
	cover: "xMidYMid slice",
	contain: "xMidYMid meet",
	stretch: "none"
};

const SVG_NS = "http://www.w3.org/2000/svg";

function createSvgElement<K extends keyof SVGElementTagNameMap>(
	tag: K,
	attributes: Record<string, string> = {}
): SVGElementTagNameMap[K] {
	const element = document.createElementNS(SVG_NS, tag);
	setAttributes(element, attributes);
	return element;
}

function setAttributes(element: Element, attributes: Record<string, string | number>): void {
	for (const [name, value] of Object.entries(attributes)) {
		if (element.getAttribute(name) !== String(value)) {
			element.setAttribute(name, String(value));
		}
	}
}

function createCroppedImageElement(): SVGSVGElement {
	const svg = createSvgElement("svg", { class: "bg-image", "aria-hidden": "true" });

	const defs = createSvgElement("defs");
	const clip = createSvgElement("clipPath", { id: "bg-crop" });
	clip.append(createSvgElement("rect"));
	const pattern = createSvgElement("pattern", { id: "bg-tile", patternUnits: "userSpaceOnUse" });
	pattern.append(createSvgElement("image"));
	defs.append(clip, pattern);

	const placed = createSvgElement("svg", { class: "placed", overflow: "visible" });
	const group = createSvgElement("g");
	group.append(createSvgElement("image", { "clip-path": "url(#bg-crop)" }));
	placed.append(group);

	svg.append(
		defs,
		placed,
		createSvgElement("rect", { class: "tiles", width: "100%", height: "100%", fill: "url(#bg-tile)" })
	);
	return svg;
}

function updateCroppedImageElement(
	svg: SVGSVGElement,
	url: string,
	fit: ThemeBackgroundImageFit,
	crop: ThemeBackgroundImageCrop,
	naturalWidth: number,
	naturalHeight: number
): void {
	const x = crop.x * naturalWidth;
	const y = crop.y * naturalHeight;
	const width = crop.width * naturalWidth;
	const height = crop.height * naturalHeight;

	for (const image of svg.querySelectorAll("image")) {
		setAttributes(image, { href: url, width: naturalWidth, height: naturalHeight });
	}
	setAttributes(svg.querySelector("clipPath rect")!, { x, y, width, height });
	setAttributes(svg.querySelector("pattern")!, { width, height });
	setAttributes(svg.querySelector("pattern image")!, { x: -x, y: -y });

	const aspectRatio = IMAGE_ASPECT_RATIO[fit];
	if (aspectRatio) {
		setAttributes(svg, { viewBox: `${x} ${y} ${width} ${height}`, preserveAspectRatio: aspectRatio });
	} else {
		svg.removeAttribute("viewBox");
		svg.removeAttribute("preserveAspectRatio");
	}

	const centered = fit === "center";
	const placed = svg.querySelector<SVGSVGElement>(".placed")!;
	setAttributes(placed, { x: centered ? "50%" : "0", y: centered ? "50%" : "0" });
	setAttributes(placed.querySelector("g")!, {
		transform: centered ? `translate(${-(x + width / 2)} ${-(y + height / 2)})` : "translate(0 0)"
	});
	placed.style.display = fit === "tile" ? "none" : "";
	svg.querySelector<SVGRectElement>(".tiles")!.style.display = fit === "tile" ? "" : "none";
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
	protected croppedImageEl: SVGSVGElement | null = null;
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
			backgroundModeUsesImage(this._theme?.backgroundMode) && this._theme?.backgroundImageUrl
				? this._theme.backgroundImageUrl
				: null;
		// A running canvas replaces the image unless the theme layers both.
		const hideImage = showCanvas && this._theme?.backgroundMode !== "image-canvas";
		const imageUrl = hideImage ? null : (this._backgroundImageUrlAttr ?? themeImageUrl);

		const opacity = this._backgroundOpacityAttr ?? this._theme?.backgroundOpacity ?? 0.85;
		const blurPx = this._backgroundBlurPxAttr ?? this._theme?.backgroundBlurPx ?? 0;

		if (imageUrl) {
			// The crop and fit belong to the theme image, not to an attribute override.
			const isThemeImage = imageUrl === themeImageUrl;
			this.renderImage(
				imageUrl,
				normalizeBackgroundImageFit(isThemeImage ? this._theme?.backgroundImageFit : undefined),
				isThemeImage ? normalizeBackgroundImageCrop(this._theme?.backgroundImageCrop) : null,
				opacity,
				blurPx
			);
		} else {
			this.imageEl?.remove();
			this.imageEl = null;
			this.croppedImageEl?.remove();
			this.croppedImageEl = null;
		}

		this.canvasSlot.style.display = showCanvas ? "block" : "none";
		this.canvasSlot.style.opacity = String(opacity);
	}

	protected renderImage(
		url: string,
		fit: ThemeBackgroundImageFit,
		crop: ThemeBackgroundImageCrop | null,
		opacity: number,
		blurPx: number
	): void {
		if (!this.imageEl) {
			this.imageEl = document.createElement("img");
			this.imageEl.className = "bg-image";
			this.imageEl.alt = "";
			this.imageEl.addEventListener("load", () => this.renderBackdrop());
			this.root.insertBefore(this.imageEl, this.canvasSlot);
		}
		if (this.imageEl.getAttribute("src") !== url) {
			this.imageEl.setAttribute("src", url);
		}

		const filter = blurPx > 0 ? `blur(${blurPx}px)` : "none";
		// The image bleeds past the viewport to hide soft blur edges. That would cut off
		// part of an image that must stay fully visible.
		const bleed = fit === "cover" || fit === "tile" || (fit === "stretch" && blurPx > 0);
		const style =
			`opacity:${opacity};filter:${filter}` + (bleed ? "" : ";inset:0;width:100%;height:100%");

		// A plain <img> cannot tile or show only part of its source, so those cases use SVG.
		const needsSvg = crop !== null || fit === "tile";
		this.imageEl.setAttribute(
			"style",
			needsSvg ? "display:none" : `${style};object-fit:${IMAGE_OBJECT_FIT[fit]}`
		);

		const { naturalWidth, naturalHeight } = this.imageEl;
		if (!needsSvg || !naturalWidth || !naturalHeight) {
			this.croppedImageEl?.remove();
			this.croppedImageEl = null;
			return;
		}

		if (!this.croppedImageEl) {
			this.croppedImageEl = createCroppedImageElement();
			this.root.insertBefore(this.croppedImageEl, this.canvasSlot);
		}
		this.croppedImageEl.setAttribute("style", style);
		updateCroppedImageElement(
			this.croppedImageEl,
			url,
			fit,
			crop ?? { x: 0, y: 0, width: 1, height: 1 },
			naturalWidth,
			naturalHeight
		);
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
