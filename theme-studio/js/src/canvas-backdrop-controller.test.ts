import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	CANVAS_ERROR_EVENT,
	CANVAS_PARAMETERS_EVENT,
	CANVAS_STATE_STORAGE_KEY,
	CanvasBackdropController,
	setThreeBundleLoaderForTest,
	type CanvasWorkerLike,
	type ThemeItem
} from "./index.js";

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

describe("CanvasBackdropController", () => {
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
		setThreeBundleLoaderForTest(null);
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

	it("does not register any custom elements on import", () => {
		expect(customElements.get("theme-canvas-backdrop")).toBeUndefined();
		expect(customElements.get("theme-screen-hide-restore")).toBeUndefined();
	});

	it("mounts OffscreenCanvas worker, forwards pointer, resize, theme, params, visibility, and reduced-motion events, and cleans up", () => {
		const workers: FakeWorker[] = [];
		const revoked = vi.fn();
		const workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker, revokeUrl: revoked };
		};

		const mqlListeners = new Set<(e: MediaQueryListEvent) => void>();
		vi.spyOn(window, "matchMedia").mockReturnValue({
			matches: false,
			media: "(prefers-reduced-motion: reduce)",
			addEventListener: (_t: string, fn: (e: MediaQueryListEvent) => void) => mqlListeners.add(fn),
			removeEventListener: (_t: string, fn: (e: MediaQueryListEvent) => void) => mqlListeners.delete(fn)
		} as unknown as MediaQueryList);

		const paramEvents: unknown[] = [];
		const callbackParams: unknown[] = [];
		const onParams = (e: Event) => paramEvents.push((e as CustomEvent).detail);
		window.addEventListener(CANVAS_PARAMETERS_EVENT, onParams);

		const container = document.createElement("div");
		document.body.append(container);

		const controller = new CanvasBackdropController({
			theme: makeCanvasTheme(),
			workerFactory,
			onParameters: (detail) => callbackParams.push(detail)
		});
		controller.mount(container);

		expect(controller.isMounted).toBe(true);
		expect(container.querySelector("canvas")).not.toBeNull();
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
		expect(callbackParams).toHaveLength(1);

		window.dispatchEvent(new PointerEvent("pointermove", { clientX: 120, clientY: 240 }));
		window.dispatchEvent(new PointerEvent("pointerleave"));
		window.dispatchEvent(new Event("resize"));
		document.dispatchEvent(new Event("visibilitychange"));

		for (const fn of mqlListeners) {
			fn({ matches: true } as MediaQueryListEvent);
		}

		controller.update({
			theme: makeCanvasTheme({
				tokens: { "--accent": "#ff0000" },
				canvasScriptParams: { waves: 8 }
			})
		});

		const types = worker.messages.map((m) => (m as { type: string }).type);
		expect(types).toContain("pointer");
		expect(types).toContain("resize");
		expect(types).toContain("visibility");
		expect(types).toContain("reducedMotion");
		expect(types).toContain("theme");
		expect(types).toContain("params");

		controller.unmount();
		expect(controller.isMounted).toBe(false);
		expect(worker.terminated).toBe(true);
		expect(worker.messages.at(-1)).toEqual({ type: "stop" });
		expect(container.children).toHaveLength(0);

		window.removeEventListener(CANVAS_PARAMETERS_EVENT, onParams);
	});

	it("persists and restores canvas session state and clears corrupt saved state if script errors before first frame", () => {
		const workers: FakeWorker[] = [];
		const workerFactory = () => {
			const worker = new FakeWorker();
			workers.push(worker);
			return { worker };
		};

		const container1 = document.createElement("div");
		document.body.append(container1);
		const ctrl1 = new CanvasBackdropController({
			container: container1,
			workerFactory,
			theme: makeCanvasTheme({ canvasScriptSource: "export function render() { /* state-test */ }" })
		});
		ctrl1.mount();

		workers[0]!.emit({ type: "ready", rendered: true, parameters: [] });
		workers[0]!.emit({ type: "state", time: 12.5, state: { seed: 99 }, rendered: true });
		ctrl1.unmount();

		expect(sessionStorage.getItem(CANVAS_STATE_STORAGE_KEY)).toContain('"seed":99');

		const errors: Array<string | null> = [];
		const onErr = (e: Event) => errors.push((e as CustomEvent<{ error: string | null }>).detail.error);
		window.addEventListener(CANVAS_ERROR_EVENT, onErr);

		const container2 = document.createElement("div");
		document.body.append(container2);
		const ctrl2 = new CanvasBackdropController({
			container: container2,
			workerFactory,
			theme: makeCanvasTheme({ canvasScriptSource: "export function render() { /* state-test */ }" })
		});
		ctrl2.mount();

		expect(workers[1]!.messages[0]).toMatchObject({
			type: "init",
			initialTime: 12.5,
			savedState: { seed: 99 }
		});

		workers[1]!.emit({ type: "error", error: "Corrupt restored state" });
		expect(ctrl2.error).toBe("Corrupt restored state");
		expect(errors).toContain("Corrupt restored state");
		expect(sessionStorage.getItem(CANVAS_STATE_STORAGE_KEY)).toBeNull();

		ctrl2.unmount();
		window.removeEventListener(CANVAS_ERROR_EVENT, onErr);
	});

	it("lazily loads Three.js bundle when script references THREE and respects preview overrides", async () => {
		const capturedSources: string[] = [];
		const workers: FakeWorker[] = [];
		setThreeBundleLoaderForTest(async () => "globalThis.__THEME_STUDIO_THREE__ = { REVISION: '187' };");

		const container = document.createElement("div");
		document.body.append(container);

		const controller = new CanvasBackdropController({
			theme: makeCanvasTheme({ backgroundMode: "none", canvasScriptSource: null }),
			previewScriptSource: "export function render() { void THREE; }",
			previewParams: { zoom: 2 },
			workerFactory: (source) => {
				capturedSources.push(source);
				const worker = new FakeWorker();
				workers.push(worker);
				return { worker };
			}
		});
		controller.mount(container);

		await Promise.resolve();
		await Promise.resolve();

		expect(workers).toHaveLength(1);
		expect(capturedSources[0]).toContain("__THEME_STUDIO_THREE__");
		expect(workers[0]!.messages[0]).toMatchObject({
			type: "init",
			params: { zoom: 2 }
		});

		controller.destroy();
		expect(workers[0]!.terminated).toBe(true);
	});

	it("supports a public workerFactory option and restarts cleanly when workerFactory changes", () => {
		const customWorkersA: FakeWorker[] = [];
		const customWorkersB: FakeWorker[] = [];
		const revokeA = vi.fn();

		const container = document.createElement("div");
		document.body.append(container);

		const controller = new CanvasBackdropController({
			theme: makeCanvasTheme(),
			workerFactory: () => {
				const worker = new FakeWorker();
				customWorkersA.push(worker);
				return { worker, revokeUrl: revokeA };
			}
		});
		controller.mount(container);

		expect(customWorkersA).toHaveLength(1);
		customWorkersA[0]!.emit({ type: "ready", rendered: true, parameters: [] });
		expect(revokeA).toHaveBeenCalledTimes(1);

		controller.workerFactory = () => {
			const worker = new FakeWorker();
			customWorkersB.push(worker);
			return { worker };
		};

		expect(customWorkersA[0]!.terminated).toBe(true);
		expect(customWorkersB).toHaveLength(1);
		expect(customWorkersB[0]!.messages[0]).toMatchObject({ type: "init" });

		controller.unmount();
		expect(customWorkersB[0]!.terminated).toBe(true);
	});
});
