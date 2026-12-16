import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	CANVAS_ERROR_EVENT,
	CANVAS_PARAMETERS_EVENT,
	CANVAS_STATE_STORAGE_KEY,
	setCanvasWorkerFactoryForTest,
	type CanvasWorkerLike,
	type ThemeCanvasBackdrop,
	type ThemeItem
} from "../index.js";

function makeCanvasTheme(overrides: Partial<ThemeItem> = {}): ThemeItem {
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

describe("theme-canvas-backdrop", () => {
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
		setCanvasWorkerFactoryForTest(undefined);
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

	it("mounts OffscreenCanvas worker, forwards pointer, resize, theme, params, visibility, and reduced-motion events, and cleans up", async () => {
		const workers: FakeWorker[] = [];
		const revoked = vi.fn();
		setCanvasWorkerFactoryForTest(() => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker, revokeUrl: revoked };
		});

		const mqlListeners = new Set<(e: MediaQueryListEvent) => void>();
		vi.spyOn(window, "matchMedia").mockReturnValue({
			matches: false,
			media: "(prefers-reduced-motion: reduce)",
			addEventListener: (_t: string, fn: (e: MediaQueryListEvent) => void) => mqlListeners.add(fn),
			removeEventListener: (_t: string, fn: (e: MediaQueryListEvent) => void) => mqlListeners.delete(fn)
		} as unknown as MediaQueryList);

		const paramEvents: unknown[] = [];
		const onParams = (e: Event) => paramEvents.push((e as CustomEvent).detail);
		window.addEventListener(CANVAS_PARAMETERS_EVENT, onParams);

		const el = document.createElement("theme-canvas-backdrop") as ThemeCanvasBackdrop;
		el.theme = makeCanvasTheme();
		document.body.append(el);
		await el.updateComplete;

		expect(workers).toHaveLength(1);
		const worker = workers[0]!;
		expect(worker.messages[0]).toMatchObject({
			type: "init",
			params: { waves: 4 },
			reducedMotion: false
		});

		worker.emit({
			type: "ready",
			rendered: true,
			parameters: [{ key: "waves", type: "number", label: "Waves", default: 4 }]
		});
		expect(revoked).toHaveBeenCalledTimes(1);
		expect(paramEvents).toHaveLength(1);

		window.dispatchEvent(new PointerEvent("pointermove", { clientX: 120, clientY: 240 }));
		window.dispatchEvent(new PointerEvent("pointerleave"));
		window.dispatchEvent(new Event("resize"));
		document.dispatchEvent(new Event("visibilitychange"));

		for (const fn of mqlListeners) {
			fn({ matches: true } as MediaQueryListEvent);
		}

		el.theme = makeCanvasTheme({
			tokens: { "--accent": "#ff0000" },
			canvasScriptParams: { waves: 8 }
		});
		await el.updateComplete;

		const types = worker.messages.map((m) => (m as { type: string }).type);
		expect(types).toContain("pointer");
		expect(types).toContain("resize");
		expect(types).toContain("visibility");
		expect(types).toContain("reducedMotion");
		expect(types).toContain("theme");
		expect(types).toContain("params");

		el.remove();
		expect(worker.terminated).toBe(true);
		expect(worker.messages.at(-1)).toEqual({ type: "stop" });

		window.removeEventListener(CANVAS_PARAMETERS_EVENT, onParams);
	});

	it("persists and restores canvas session state and clears corrupt saved state if script errors before first frame", async () => {
		const workers: FakeWorker[] = [];
		setCanvasWorkerFactoryForTest(() => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		});

		const el1 = document.createElement("theme-canvas-backdrop") as ThemeCanvasBackdrop;
		el1.theme = makeCanvasTheme({ canvasScriptSource: "export function render() { /* state-test */ }" });
		document.body.append(el1);
		await el1.updateComplete;

		workers[0]!.emit({ type: "ready", rendered: true, parameters: [] });
		workers[0]!.emit({ type: "state", time: 12.5, state: { seed: 99 }, rendered: true });
		el1.remove();

		expect(sessionStorage.getItem(CANVAS_STATE_STORAGE_KEY)).toContain('"seed":99');

		const errors: Array<string | null> = [];
		const onErr = (e: Event) => errors.push((e as CustomEvent<{ error: string | null }>).detail.error);
		window.addEventListener(CANVAS_ERROR_EVENT, onErr);

		const el2 = document.createElement("theme-canvas-backdrop") as ThemeCanvasBackdrop;
		el2.theme = makeCanvasTheme({ canvasScriptSource: "export function render() { /* state-test */ }" });
		document.body.append(el2);
		await el2.updateComplete;

		expect(workers[1]!.messages[0]).toMatchObject({
			type: "init",
			initialTime: 12.5,
			savedState: { seed: 99 }
		});

		// Simulate crash before first frame renders -> clears saved state so next mount recovers.
		workers[1]!.emit({ type: "error", error: "Corrupt restored state" });
		expect(errors).toContain("Corrupt restored state");
		expect(sessionStorage.getItem(CANVAS_STATE_STORAGE_KEY)).toBeNull();

		window.removeEventListener(CANVAS_ERROR_EVENT, onErr);
	});

	it("renders background image with opacity and blur when backgroundMode is image", async () => {
		const el = document.createElement("theme-canvas-backdrop") as ThemeCanvasBackdrop;
		el.theme = makeCanvasTheme({
			backgroundMode: "image",
			backgroundImageId: "bg-1",
			backgroundImageUrl: "/api/themes/backgrounds/bg-1",
			canvasScriptSource: null,
			backgroundOpacity: 0.7,
			backgroundBlurPx: 6
		});
		document.body.append(el);
		await el.updateComplete;

		const img = el.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
		expect(img).not.toBeNull();
		expect(img?.getAttribute("src")).toBe("/api/themes/backgrounds/bg-1");
		expect(img?.getAttribute("style")).toContain("opacity:0.7");
		expect(img?.getAttribute("style")).toContain("blur(6px)");
	});
});
