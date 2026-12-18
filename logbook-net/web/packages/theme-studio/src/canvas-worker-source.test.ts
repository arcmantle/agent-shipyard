import { describe, expect, it } from "vitest";
import { buildCanvasWorkerSource, scriptUsesThree, validateCanvasScript, type BuildCanvasWorkerOptions } from "./index.js";

interface HarnessMessage {
	type?: string;
	error?: string;
	rendered?: boolean;
	time?: number;
	state?: unknown;
	parameters?: Array<{ key: string; type: string; default: unknown }>;
}

function runWorkerScript(sourceTs: string, options?: BuildCanvasWorkerOptions) {
	const workerSource = buildCanvasWorkerSource(sourceTs, options);
	const posted: HarnessMessage[] = [];
	const listeners: Array<(event: { data: unknown }) => void> = [];
	const rafCallbacks: Array<{ id: number; cb: (now: number) => void }> = [];
	let nextRafId = 1;

	const sandboxGlobal: Record<string, unknown> = {
		Object,
		Array,
		Number,
		String,
		Boolean,
		Math,
		Date,
		Set,
		Map,
		Error,
		JSON,
		Infinity,
		NaN,
		performance: { now: () => 1000 },
		fetch: () => "SHOULD_NOT_RUN",
		XMLHttpRequest: function ShouldNotRun() {},
		WebSocket: function ShouldNotRun() {},
		EventSource: function ShouldNotRun() {},
		importScripts: () => "SHOULD_NOT_RUN",
		BroadcastChannel: function ShouldNotRun() {},
		Worker: function ShouldNotRun() {},
		SharedWorker: function ShouldNotRun() {},
		indexedDB: {},
		caches: {},
		postMessage: () => "SHOULD_NOT_RUN"
	};

	const mockSelf = {
		postMessage(message: HarnessMessage) {
			posted.push(message);
		},
		addEventListener(type: string, handler: (event: { data: unknown }) => void) {
			if (type === "message") {
				listeners.push(handler);
			}
		},
		requestAnimationFrame(cb: (now: number) => void) {
			const id = nextRafId++;
			rafCallbacks.push({ id, cb });
			return id;
		},
		cancelAnimationFrame(id: number) {
			const index = rafCallbacks.findIndex((entry) => entry.id === id);
			if (index !== -1) {
				rafCallbacks.splice(index, 1);
			}
		},
		setTimeout,
		clearTimeout
	};

	const runner = new Function("self", "globalThis", workerSource) as (
		selfObj: typeof mockSelf,
		globalObj: Record<string, unknown>
	) => void;
	runner(mockSelf, sandboxGlobal);

	return {
		posted,
		sandboxGlobal,
		pendingRafCount: () => rafCallbacks.length,
		send(data: unknown) {
			for (const listener of listeners) {
				listener({ data });
			}
		},
		tickFrame(nowMs: number) {
			const next = rafCallbacks.shift();
			if (next) {
				next.cb(nowMs);
			}
		}
	};
}

function makeFakeCanvas() {
	const transforms: number[][] = [];
	const ctx = {
		setTransform: (...args: number[]) => transforms.push(args),
		clearRect: () => {},
		fillRect: () => {}
	};
	return {
		width: 0,
		height: 0,
		transforms,
		getContext: (kind: string) => (kind === "2d" ? ctx : null)
	};
}

describe("canvas-worker-source", () => {
	it("transpiles TypeScript and runs setup, resize, onParamsChange, render, saveState, and cleanup lifecycle", () => {
		const sourceTs = `
			export const parameters = {
				speed: { type: 'number', label: 'Speed', default: 2, min: 1, max: 5 }
			};
			let log: string[] = [];
			export function setup(api: { savedState: { count: number } | null; params: { speed: number } }): void {
				log.push('setup:' + (api.savedState?.count ?? 0) + ':' + api.params.speed);
			}
			export function resize(api: { width: number; previousWidth: number }): void {
				log.push('resize:' + api.previousWidth + '->' + api.width);
			}
			export function onParamsChange(api: { params: { speed: number }; previousParams: { speed: number } }): void {
				log.push('params:' + api.previousParams.speed + '->' + api.params.speed);
			}
			export function render(frame: { time: number; pointer: { active: boolean } }): void {
				log.push('render:' + frame.pointer.active);
			}
			export function saveState(): { log: string[] } {
				return { log: [...log] };
			}
			export function cleanup(): void {
				log.push('cleanup');
			}
		`;

		const harness = runWorkerScript(sourceTs);
		const canvas = makeFakeCanvas();

		harness.send({
			type: "init",
			canvas,
			width: 800,
			height: 600,
			dpr: 2,
			params: { speed: 4 },
			initialTime: 3.5,
			savedState: { count: 7 },
			reducedMotion: false,
			hidden: false
		});

		expect(harness.posted[0]?.type).toBe("ready");
		expect(harness.posted[0]?.parameters?.[0]).toMatchObject({ key: "speed", type: "number", default: 2 });
		expect(canvas.width).toBe(1600);
		expect(canvas.height).toBe(1200);

		harness.send({ type: "pointer", pointer: { x: 10, y: 20, active: true } });
		harness.tickFrame(1016);
		harness.send({ type: "resize", width: 1024, height: 768, dpr: 1 });
		harness.send({ type: "params", params: { speed: 5 } });
		harness.send({ type: "stop" });

		const lastState = [...harness.posted].reverse().find((m) => m.type === "state");
		expect(lastState?.rendered).toBe(true);
		expect(lastState?.state).toEqual({
			log: ["setup:7:4", "render:true", "resize:800->1024", "render:true", "params:4->5"]
		});
	});

	it.each([
		"fetch('https://example.com')",
		"new XMLHttpRequest()",
		"new WebSocket('wss://example.com')",
		"new EventSource('/events')",
		"importScripts('evil.js')",
		"new BroadcastChannel('ch')",
		"new Worker('w.js')",
		"new SharedWorker('w.js')",
		"indexedDB()",
		"caches()",
		"postMessage({ hacked: true })",
		"globalThis.postMessage({ hacked: true })"
	])("blocks sandboxed global call: %s", (expression) => {
		const harness = runWorkerScript(`
			export function setup() {
				${expression};
			}
		`);

		harness.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 400,
			height: 300,
			dpr: 1
		});

		const errorMsg = harness.posted.find((m) => m.type === "error");
		expect(errorMsg?.error).toContain("disabled in canvas backdrop scripts");
	});

	it("validates TypeScript syntax diagnostics and rejects scripts without render or setup exports", () => {
		expect(validateCanvasScript("export function render(frame: { width: number }) { void frame; }")).toEqual({
			ok: true
		});

		const invalid = validateCanvasScript("export function render( {");
		expect(invalid.ok).toBe(false);
		if (!invalid.ok) {
			expect(invalid.message.length).toBeGreaterThan(0);
		}

		const noExports = runWorkerScript("export const value: number = 42;");
		expect(noExports.posted[0]?.type).toBe("error");
		expect(noExports.posted[0]?.error).toContain("render(frame)");
	});

	it("pauses animation loop on hidden visibility, handles reducedMotion, and redraws setup-only scripts on theme update", () => {
		let renderCount = 0;
		const harness = runWorkerScript(`
			let frames = 0;
			export function render() { frames++; }
			export function saveState() { return frames; }
		`);
		harness.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 400,
			height: 300,
			dpr: 1,
			reducedMotion: false,
			hidden: false
		});
		expect(harness.pendingRafCount()).toBe(1);

		harness.send({ type: "visibility", hidden: true });
		expect(harness.pendingRafCount()).toBe(0);

		harness.send({ type: "visibility", hidden: false });
		expect(harness.pendingRafCount()).toBe(1);
		harness.tickFrame(1016);

		harness.send({ type: "reducedMotion", reducedMotion: true });
		expect(harness.pendingRafCount()).toBe(0);
		renderCount = Number([...harness.posted].reverse().find((m) => m.type === "state")?.state ?? 0);
		expect(renderCount).toBeGreaterThanOrEqual(2);

		// Setup-only script redraws when theme changes.
		const setupOnly = runWorkerScript(`
			let accents: string[] = [];
			export function setup(api: { theme: { accent: string } }) { accents.push(api.theme.accent); }
			export function saveState() { return [...accents]; }
		`);
		setupOnly.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 400,
			height: 300,
			dpr: 1,
			theme: { baseMode: "dark", accent: "#111111", bgCanvas: "#000", bgSurface: "#111", textPrimary: "#fff", tokens: {} }
		});
		setupOnly.send({
			type: "theme",
			theme: { baseMode: "light", accent: "#222222", bgCanvas: "#fff", bgSurface: "#eee", textPrimary: "#000", tokens: {} }
		});
		setupOnly.send({ type: "stop" });
		const setupState = [...setupOnly.posted].reverse().find((m) => m.type === "state");
		expect(setupState?.state).toEqual(["#111111", "#222222"]);
	});

	it("detects THREE usage and lazily injects Three.js into the worker only when supplied", () => {
		expect(scriptUsesThree("export function render() {}")).toBe(false);
		expect(scriptUsesThree("export function render() { return new THREE.Scene(); }")).toBe(true);

		const harness = runWorkerScript(
			`
			let seenRevision = '';
			export function render() { seenRevision = THREE.REVISION; }
			export function saveState() { return seenRevision; }
			`,
			{ threeBundleSource: "globalThis.__THEME_STUDIO_THREE__ = { REVISION: '187-test' };" }
		);
		harness.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 320,
			height: 240,
			dpr: 1,
			reducedMotion: false,
			hidden: false
		});
		harness.tickFrame(1016);
		harness.send({ type: "stop" });
		const stateMsg = [...harness.posted].reverse().find((m) => m.type === "state");
		expect(stateMsg?.state).toBe("187-test");
	});

	it("acquires a direct webgl2 context when contextType is 'webgl2' and falls back to 2d when unavailable", () => {
		const fakeGl = { isWebGl2Mock: true };
		const webglCanvas = {
			width: 0,
			height: 0,
			getContext: (kind: string) => (kind === "webgl2" ? fakeGl : null)
		};

		const harness = runWorkerScript(`
			export const contextType = 'webgl2';
			let seen: string[] = [];
			export function setup(api: { gl?: unknown; ctx: unknown }) {
				seen.push('setup:' + Boolean(api.gl) + ':' + Boolean(api.ctx));
			}
			export function render(frame: { gl?: unknown; ctx: unknown }) {
				seen.push('render:' + Boolean(frame.gl) + ':' + Boolean(frame.ctx));
			}
			export function saveState() { return seen; }
		`);

		harness.send({
			type: "init",
			canvas: webglCanvas,
			width: 640,
			height: 480,
			dpr: 2,
			reducedMotion: false,
			hidden: false
		});
		harness.tickFrame(1016);
		harness.send({ type: "stop" });
		const glState = [...harness.posted].reverse().find((m) => m.type === "state");
		expect(glState?.state).toEqual(["setup:true:false", "render:true:false"]);

		// Fallback to 2d when webgl2 context returns null.
		const fallbackHarness = runWorkerScript(`
			export const contextType = 'webgl2';
			let seen = '';
			export function setup(api: { gl?: unknown; ctx: unknown }) {
				seen = Boolean(api.gl) + ':' + Boolean(api.ctx);
			}
			export function saveState() { return seen; }
		`);
		fallbackHarness.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 320,
			height: 240,
			dpr: 1
		});
		fallbackHarness.send({ type: "stop" });
		const fbState = [...fallbackHarness.posted].reverse().find((m) => m.type === "state");
		expect(fbState?.state).toBe("false:true");
	});

	it("exposes CanvasKit base classes and helpers inside canvas worker scripts", () => {
		const harness = runWorkerScript(`
			class DemoAnim extends CanvasKit.CanvasAnimation<string> {
				private palette = new CanvasKit.ThemePalette();
				private pointer = new CanvasKit.SmoothPointer();
				private result = '';

				override render(frame: { width: number; height: number; dt: number; theme: { accent: string; bgCanvas: string; baseMode: 'dark' | 'light' }; pointer: { x: number; y: number; active: boolean } }) {
					const rand = CanvasKit.createRng(42);
					const p = this.palette.resolve(frame.theme.accent, frame.theme.bgCanvas, frame.theme.baseMode === 'dark');
					this.pointer.update(frame.pointer, frame.width, frame.height, frame.dt, true);
					this.result = (rand() > 0 && p.accent.length === 3 && this.pointer.active > 0) ? 'ok' : 'fail';
				}

				override saveState() {
					return this.result;
				}
			}

			const anim = new DemoAnim();
			export function render(frame: any) { anim.render(frame); }
			export function saveState() { return anim.saveState(); }
		`);

		harness.send({
			type: "init",
			canvas: makeFakeCanvas(),
			width: 400,
			height: 300,
			dpr: 1,
			pointer: { x: 200, y: 150, active: true },
			reducedMotion: false,
			hidden: false
		});
		harness.tickFrame(1016);
		harness.send({ type: "stop" });

		const stateMsg = [...harness.posted].reverse().find((m) => m.type === "state");
		expect(stateMsg?.state).toBe("ok");
	});
});
