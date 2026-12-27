import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	CANVAS_ERROR_EVENT,
	CANVAS_PARAMETERS_EVENT,
	type CanvasWorkerLike,
	type ThemeItem
} from "./index.js";
import {
	CANVAS_BACKDROP_TAG_NAME,
	ThemeCanvasBackdrop,
	defineCanvasBackdrop
} from "./element.js";

function makeTheme(overrides: Partial<ThemeItem> = {}): ThemeItem {
	return {
		id: "theme-canvas",
		name: "Canvas Dark",
		slug: "canvas-dark",
		baseMode: "dark",
		isSystem: false,
		isActive: true,
		tokens: {
			"--bg-canvas": "#0f141d",
			"--bg-surface": "#1b2433",
			"--accent": "#2e70e5",
			"--text-primary": "#edf2f8"
		},
		backgroundMode: "canvas",
		backgroundImageId: null,
		backgroundImageUrl: null,
		canvasScriptId: "script-1",
		canvasScriptName: "Waves",
		canvasScriptSource: "export function render() {}",
		canvasScriptParams: { waves: 4 },
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14,
		...overrides
	};
}

class FakeWorker implements CanvasWorkerLike {
	onmessage: ((event: MessageEvent) => void) | null = null;
	onerror: ((event: ErrorEvent) => void) | null = null;
	messages: unknown[] = [];
	terminated = false;

	postMessage(message: unknown): void {
		this.messages.push(message);
	}

	terminate(): void {
		this.terminated = true;
	}

	emit(data: unknown): void {
		this.onmessage?.({ data } as MessageEvent);
	}
}

describe("@arcmantle/theme-studio/element", () => {
	let origTransfer: unknown;

	beforeEach(() => {
		sessionStorage.clear();
		origTransfer = (HTMLCanvasElement.prototype as unknown as Record<string, unknown>)
			.transferControlToOffscreen;
		(HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen = () => ({
			width: 0,
			height: 0
		});
	});

	afterEach(() => {
		document.body.replaceChildren();
		sessionStorage.clear();
		vi.restoreAllMocks();
		if (origTransfer === undefined) {
			delete (HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen;
		} else {
			(HTMLCanvasElement.prototype as unknown as Record<string, unknown>).transferControlToOffscreen =
				origTransfer;
		}
	});

	it("does not register theme-canvas-backdrop on import and registers idempotently on defineCanvasBackdrop()", () => {
		expect(customElements.get(CANVAS_BACKDROP_TAG_NAME)).toBeUndefined();

		defineCanvasBackdrop();
		expect(customElements.get(CANVAS_BACKDROP_TAG_NAME)).toBe(ThemeCanvasBackdrop);

		// Idempotent repeat call does not throw.
		expect(() => defineCanvasBackdrop()).not.toThrow();

		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME);
		expect(el).toBeInstanceOf(ThemeCanvasBackdrop);

		// Custom tag name registration is also supported and idempotent.
		defineCanvasBackdrop("custom-canvas-backdrop");
		expect(customElements.get("custom-canvas-backdrop")).toBeDefined();
		expect(() => defineCanvasBackdrop("custom-canvas-backdrop")).not.toThrow();

		const customEl = document.createElement("custom-canvas-backdrop");
		expect(customEl).toBeInstanceOf(ThemeCanvasBackdrop);
	});

	it("renders canvas scripts via CanvasBackdropController and forwards property updates and events", () => {
		defineCanvasBackdrop();
		const workers: FakeWorker[] = [];

		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		};
		const elementParamEvents: unknown[] = [];
		const elementErrorEvents: Array<string | null> = [];
		const windowErrorEvents: Array<string | null> = [];
		const onWindowError = (e: Event) =>
			windowErrorEvents.push((e as CustomEvent<{ error: string | null }>).detail.error);
		el.addEventListener(CANVAS_PARAMETERS_EVENT, (e) => elementParamEvents.push((e as CustomEvent).detail));
		el.addEventListener(CANVAS_ERROR_EVENT, (e) =>
			elementErrorEvents.push((e as CustomEvent<{ error: string | null }>).detail.error)
		);
		window.addEventListener(CANVAS_ERROR_EVENT, onWindowError);

		el.theme = makeTheme({ backgroundOpacity: 0.75 });
		document.body.append(el);

		const slot = el.shadowRoot?.querySelector<HTMLElement>(".canvas-slot");
		expect(slot).not.toBeNull();
		expect(slot?.style.display).toBe("block");
		expect(slot?.style.opacity).toBe("0.75");
		expect(slot?.querySelector("canvas")).not.toBeNull();

		expect(workers).toHaveLength(1);
		expect(workers[0]!.messages[0]).toMatchObject({
			type: "init",
			params: { waves: 4 }
		});

		workers[0]!.emit({
			type: "ready",
			rendered: true,
			parameters: [{ key: "waves", type: "number", label: "Waves", default: 4 }]
		});
		expect(elementParamEvents).toHaveLength(1);
		expect(elementErrorEvents).toEqual([null]);
		expect(windowErrorEvents).toEqual([null]);

		// Updating theme tokens and params forwards to the active worker without restarting it.
		el.theme = makeTheme({
			tokens: { "--accent": "#ff0000" },
			canvasScriptParams: { waves: 8 },
			backgroundOpacity: 0.6
		});
		expect(workers).toHaveLength(1);
		expect(slot?.style.opacity).toBe("0.6");
		const messageTypes = workers[0]!.messages.map((m) => (m as { type: string }).type);
		expect(messageTypes).toContain("theme");
		expect(messageTypes).toContain("params");

		// Setting previewScriptSource and previewParams starts a new worker with preview params.
		el.previewParams = { speed: 2 };
		el.previewScriptSource = "export function render() { /* preview */ }";
		expect(workers).toHaveLength(2);
		expect(workers[0]!.terminated).toBe(true);
		expect(workers[1]!.messages[0]).toMatchObject({
			type: "init",
			params: { speed: 2 }
		});

		workers[1]!.emit({ type: "error", error: "Script boom" });
		expect(el.error).toBe("Script boom");
		expect(elementErrorEvents).toContain("Script boom");
		expect(windowErrorEvents).toContain("Script boom");

		window.removeEventListener(CANVAS_ERROR_EVENT, onWindowError);
	});

	it("renders image backgrounds with opacity and blur and toggles cleanly between image, canvas, and none", () => {
		defineCanvasBackdrop();
		const workers: FakeWorker[] = [];

		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		};
		el.theme = makeTheme({
			backgroundMode: "image",
			backgroundImageId: "bg-1",
			backgroundImageUrl: "/api/themes/backgrounds/bg-1",
			canvasScriptSource: null,
			backgroundOpacity: 0.7,
			backgroundBlurPx: 6
		});
		document.body.append(el);

		const img = el.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
		const slot = el.shadowRoot?.querySelector<HTMLElement>(".canvas-slot");
		expect(img).not.toBeNull();
		expect(img?.getAttribute("src")).toBe("/api/themes/backgrounds/bg-1");
		expect(img?.getAttribute("alt")).toBe("");
		expect(img?.getAttribute("style")).toContain("opacity:0.7");
		expect(img?.getAttribute("style")).toContain("blur(6px)");
		expect(slot?.style.display).toBe("none");
		expect(workers).toHaveLength(0);

		// Switching to canvas mode removes the image and starts the canvas worker.
		el.theme = makeTheme({
			backgroundMode: "canvas",
			canvasScriptSource: "export function render() {}"
		});
		expect(el.shadowRoot?.querySelector("img.bg-image")).toBeNull();
		expect(slot?.style.display).toBe("block");
		expect(workers).toHaveLength(1);

		// Switching to none stops the worker, hides the canvas slot, and keeps no image.
		el.theme = makeTheme({
			backgroundMode: "none",
			backgroundImageUrl: null,
			canvasScriptSource: null
		});
		expect(el.shadowRoot?.querySelector("img.bg-image")).toBeNull();
		expect(slot?.style.display).toBe("none");
		expect(workers[0]!.terminated).toBe(true);
	});

	it("responds to observed HTML attribute updates and removals", () => {
		defineCanvasBackdrop();
		const workers: FakeWorker[] = [];

		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		};
		el.setAttribute("background-image-url", "/images/hero.png");
		el.setAttribute("background-opacity", "0.5");
		el.setAttribute("background-blur-px", "10");
		document.body.append(el);

		const img = el.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
		expect(img?.getAttribute("src")).toBe("/images/hero.png");
		expect(img?.getAttribute("style")).toContain("opacity:0.5");
		expect(img?.getAttribute("style")).toContain("blur(10px)");

		// Setting preview-script-source attribute starts canvas mode and hides image.
		el.setAttribute("preview-script-source", "export function render() { /* attr */ }");
		expect(workers).toHaveLength(1);
		expect(el.shadowRoot?.querySelector("img.bg-image")).toBeNull();
		const slot = el.shadowRoot?.querySelector<HTMLElement>(".canvas-slot");
		expect(slot?.style.display).toBe("block");
		expect(slot?.style.opacity).toBe("0.5");

		// Removing preview-script-source stops the worker and restores the image attribute.
		el.removeAttribute("preview-script-source");
		expect(workers[0]!.terminated).toBe(true);
		const restoredImg = el.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
		expect(restoredImg?.getAttribute("src")).toBe("/images/hero.png");

		// Removing opacity and blur attributes falls back to defaults.
		el.removeAttribute("background-opacity");
		el.removeAttribute("background-blur-px");
		expect(restoredImg?.getAttribute("style")).toContain("opacity:0.85");
		expect(restoredImg?.getAttribute("style")).toContain("filter:none");

		// Removing background-image-url removes the image element.
		el.removeAttribute("background-image-url");
		expect(el.shadowRoot?.querySelector("img.bg-image")).toBeNull();
	});

	it("layers the image under the canvas and applies the fit and crop settings", () => {
		defineCanvasBackdrop();
		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => ({ worker: new FakeWorker() });
		const theme = makeTheme({
			backgroundMode: "image-canvas",
			backgroundImageId: "bg-1",
			backgroundImageUrl: "/images/hero.png",
			backgroundImageFit: "contain"
		});
		el.theme = theme;
		document.body.append(el);
		const root = el.shadowRoot!;

		const img = root.querySelector<HTMLImageElement>("img.bg-image")!;
		expect(img.getAttribute("style")).toContain("object-fit:contain");
		expect(img.nextElementSibling).toBe(root.querySelector(".canvas-slot"));
		expect(root.querySelector<HTMLElement>(".canvas-slot")?.style.display).toBe("block");

		// A crop needs the natural image size, so the SVG appears after the image loads.
		el.theme = { ...theme, backgroundImageCrop: { x: 0.25, y: 0.5, width: 0.5, height: 0.25 } };
		expect(root.querySelector("svg.bg-image")).toBeNull();
		Object.defineProperties(img, { naturalWidth: { value: 800 }, naturalHeight: { value: 400 } });
		img.dispatchEvent(new Event("load"));

		const svg = root.querySelector("svg.bg-image")!;
		expect(img.getAttribute("style")).toBe("display:none");
		expect(svg.getAttribute("viewBox")).toBe("200 200 400 100");
		expect(svg.getAttribute("preserveAspectRatio")).toBe("xMidYMid meet");

		el.theme = { ...el.theme!, backgroundImageFit: "tile" };
		expect(svg.hasAttribute("viewBox")).toBe(false);
		expect(svg.querySelector("pattern")?.getAttribute("width")).toBe("400");
		expect(svg.querySelector("pattern image")?.getAttribute("x")).toBe("-200");

		el.theme = { ...theme, backgroundMode: "canvas" };
		expect(root.querySelector(".bg-image")).toBeNull();
	});

	it("cleans up worker and listeners on disconnect and restarts cleanly on reconnect", () => {
		defineCanvasBackdrop();
		const workers: FakeWorker[] = [];

		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		};
		el.theme = makeTheme();
		document.body.append(el);

		expect(workers).toHaveLength(1);
		const firstWorker = workers[0]!;
		const slot = el.shadowRoot?.querySelector<HTMLElement>(".canvas-slot");
		expect(slot?.querySelector("canvas")).not.toBeNull();

		el.remove();
		expect(firstWorker.terminated).toBe(true);
		expect(firstWorker.messages.at(-1)).toEqual({ type: "stop" });
		expect(slot?.querySelector("canvas")).toBeNull();

		const messageCountAfterDisconnect = firstWorker.messages.length;
		window.dispatchEvent(new Event("resize"));
		window.dispatchEvent(new PointerEvent("pointermove", { clientX: 50, clientY: 60 }));
		expect(firstWorker.messages.length).toBe(messageCountAfterDisconnect);

		// Reconnecting mounts a fresh canvas and worker.
		document.body.append(el);
		expect(workers).toHaveLength(2);
		expect(slot?.querySelector("canvas")).not.toBeNull();
		expect(workers[1]!.messages[0]).toMatchObject({ type: "init" });
	});

	it("forwards a public workerFactory property to the underlying controller", () => {
		defineCanvasBackdrop();
		const customWorkers: FakeWorker[] = [];
		const el = document.createElement(CANVAS_BACKDROP_TAG_NAME) as ThemeCanvasBackdrop;
		el.workerFactory = () => {
			const worker = new FakeWorker();
			customWorkers.push(worker);
			return { worker };
		};
		el.theme = makeTheme();
		document.body.append(el);

		expect(customWorkers).toHaveLength(1);
		expect(customWorkers[0]!.messages[0]).toMatchObject({ type: "init" });

		el.remove();
		expect(customWorkers[0]!.terminated).toBe(true);
	});
});
