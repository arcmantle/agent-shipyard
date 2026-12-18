import { LitElement, css, html, type TemplateResult } from "lit";
import { when } from "lit/directives/when.js";
import type { CanvasParameterEntry } from "../canvas-parameters.js";
import { buildCanvasWorkerSource, scriptUsesThree } from "../canvas-worker-source.js";
import { loadThreeBundleSource } from "../three-loader.js";
import { DEFAULT_DARK_TOKENS, DEFAULT_LIGHT_TOKENS } from "../theme-engine.js";
import type {
	CanvasParamValues,
	CanvasPointer,
	CanvasThemeInfo,
	ThemeItem
} from "../types.js";

export const CANVAS_ERROR_EVENT = "theme-studio:canvas-error";
export const CANVAS_PARAMETERS_EVENT = "theme-studio:canvas-parameters";
export const CANVAS_STATE_STORAGE_KEY = "theme-studio.canvasState.v1";

const MAX_SAVED_SCRIPTS = 4;
const MAX_SAVED_STATE_CHARS = 256 * 1024;
const STORAGE_WRITE_INTERVAL_MS = 1000;

interface StoredCanvasEntry {
	time: number;
	state?: unknown;
	updatedAt: number;
}

function hashScriptSource(sourceTs: string): string {
	let h1 = 0x811c9dc5;
	let h2 = 0x01000193;
	for (let i = 0; i < sourceTs.length; i++) {
		const code = sourceTs.charCodeAt(i);
		h1 ^= code;
		h1 = Math.imul(h1, 0x01000193);
		h2 ^= code;
		h2 = Math.imul(h2, 0x85ebca6b);
	}

	const part1 = (h1 >>> 0).toString(16).padStart(8, "0");
	const part2 = (h2 >>> 0).toString(16).padStart(8, "0");

	return `${part1}${part2}-${sourceTs.length.toString(16)}`;
}

function getSessionStorage(): Storage | null {
	try {
		return globalThis.sessionStorage ?? null;
	} catch {
		return null;
	}
}

function readStoredCanvasMap(): Record<string, StoredCanvasEntry> {
	try {
		const raw = getSessionStorage()?.getItem(CANVAS_STATE_STORAGE_KEY);
		if (!raw) {
			return {};
		}

		const parsed = JSON.parse(raw) as unknown;
		if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
			return {};
		}

		return parsed as Record<string, StoredCanvasEntry>;
	} catch {
		return {};
	}
}

function readSavedCanvasState(signature: string): { time: number; state: unknown } | null {
	const map = readStoredCanvasMap();
	const entry = map[signature];
	if (!entry || typeof entry !== "object") {
		return null;
	}

	const time = typeof entry.time === "number" && Number.isFinite(entry.time) && entry.time >= 0 ? entry.time : 0;

	return {
		time,
		state: entry.state !== undefined ? entry.state : null
	};
}

function writeSavedCanvasState(signature: string, time: number, state: unknown, hasState: boolean): void {
	const storage = getSessionStorage();
	if (!storage) {
		return;
	}

	const safeTime = Number.isFinite(time) && time >= 0 ? time : 0;
	let includeState = hasState && state !== undefined;
	if (includeState) {
		try {
			const serializedState = JSON.stringify(state);
			if (serializedState === undefined || serializedState.length > MAX_SAVED_STATE_CHARS) {
				includeState = false;
			}
		} catch {
			includeState = false;
		}
	}

	const entry: StoredCanvasEntry = includeState
		? { time: safeTime, state, updatedAt: Date.now() }
		: { time: safeTime, updatedAt: Date.now() };

	const map = readStoredCanvasMap();
	map[signature] = entry;

	const keys = Object.keys(map);
	if (keys.length > MAX_SAVED_SCRIPTS) {
		keys.sort((a, b) => (map[b]?.updatedAt ?? 0) - (map[a]?.updatedAt ?? 0));
		for (const staleKey of keys.slice(MAX_SAVED_SCRIPTS)) {
			delete map[staleKey];
		}
	}

	try {
		storage.setItem(CANVAS_STATE_STORAGE_KEY, JSON.stringify(map));
	} catch {
		try {
			storage.setItem(CANVAS_STATE_STORAGE_KEY, JSON.stringify({ [signature]: entry }));
		} catch {
			try {
				storage.setItem(
					CANVAS_STATE_STORAGE_KEY,
					JSON.stringify({ [signature]: { time: safeTime, updatedAt: Date.now() } })
				);
			} catch {
				// Ignore unavailable storage or quota errors.
			}
		}
	}
}

function clearSavedCanvasState(signature: string): void {
	const storage = getSessionStorage();
	if (!storage) {
		return;
	}

	const map = readStoredCanvasMap();
	if (!(signature in map)) {
		return;
	}

	delete map[signature];
	try {
		if (Object.keys(map).length === 0) {
			storage.removeItem(CANVAS_STATE_STORAGE_KEY);
		} else {
			storage.setItem(CANVAS_STATE_STORAGE_KEY, JSON.stringify(map));
		}
	} catch {
		// Ignore unavailable storage errors.
	}
}

export interface CanvasWorkerLike {
	onmessage: ((event: MessageEvent) => void) | null;
	onerror: ((event: ErrorEvent) => void) | null;
	postMessage(message: unknown, transfer?: Transferable[]): void;
	terminate(): void;
}

export type CanvasWorkerFactory = (workerSource: string) => { worker: CanvasWorkerLike; revokeUrl?: () => void };

let testWorkerFactory: CanvasWorkerFactory | undefined;

export function setCanvasWorkerFactoryForTest(factory: CanvasWorkerFactory | undefined): void {
	testWorkerFactory = factory;
}

function createBlobCanvasWorker(workerSource: string): { worker: CanvasWorkerLike; revokeUrl?: () => void } {
	if (testWorkerFactory) {
		return testWorkerFactory(workerSource);
	}

	if (typeof Worker === "undefined" || typeof Blob === "undefined" || typeof URL.createObjectURL !== "function") {
		throw new Error("OffscreenCanvas Web Worker is not supported in this browser.");
	}

	const blob = new Blob([workerSource], { type: "text/javascript" });
	const blobUrl = URL.createObjectURL(blob);
	let revoked = false;
	const revokeUrl = () => {
		if (revoked) {
			return;
		}
		revoked = true;
		URL.revokeObjectURL(blobUrl);
	};
	try {
		const worker = new Worker(blobUrl);
		return { worker, revokeUrl };
	} catch (error) {
		revokeUrl();
		throw error;
	}
}

export class ThemeCanvasBackdrop extends LitElement {
	static properties = {
		theme: { attribute: false },
		previewScriptSource: { attribute: false },
		previewParams: { attribute: false }
	};

	public theme: ThemeItem | null = null;
	public previewScriptSource: string | null = null;
	public previewParams: CanvasParamValues | null = null;

	protected worker: CanvasWorkerLike | null = null;
	protected revokeWorkerUrl: (() => void) | null = null;
	protected pointer: CanvasPointer = { x: 0, y: 0, active: false };
	protected compiledSignature = "";
	protected failedSignature = "";
	protected lastThemeSignature = "";
	protected lastParamsSignature = "";
	protected startGeneration = 0;
	protected reducedMotionQuery: MediaQueryList | null = null;
	protected prefersReducedMotion = false;
	protected activeStateSignature = "";
	protected workerReady = false;
	protected restoredWithSavedState = false;
	protected restoredStateVerified = true;
	protected lastSavedTime = 0;
	protected lastSavedTimeAt = 0;
	protected lastSavedState: unknown = undefined;
	protected hasLastSavedState = false;
	protected lastStorageWriteAt = 0;

	override connectedCallback(): void {
		super.connectedCallback();
		window.addEventListener("resize", this.handleResize);
		window.addEventListener("pointermove", this.handlePointerMove, { passive: true });
		window.addEventListener("pointerleave", this.handlePointerLeave, { passive: true });
		window.addEventListener("pagehide", this.handlePageHide);
		window.addEventListener("beforeunload", this.handlePageHide);
		document.addEventListener("visibilitychange", this.handleVisibility);
		if (typeof window.matchMedia === "function") {
			this.reducedMotionQuery = window.matchMedia("(prefers-reduced-motion: reduce)");
			this.prefersReducedMotion = this.reducedMotionQuery.matches;
			this.reducedMotionQuery.addEventListener("change", this.handleReducedMotionChange);
		}
		if (this.hasUpdated && !this.worker && this.effectiveScriptSource()) {
			this.requestUpdate();
		}
	}

	override disconnectedCallback(): void {
		super.disconnectedCallback();
		window.removeEventListener("resize", this.handleResize);
		window.removeEventListener("pointermove", this.handlePointerMove);
		window.removeEventListener("pointerleave", this.handlePointerLeave);
		window.removeEventListener("pagehide", this.handlePageHide);
		window.removeEventListener("beforeunload", this.handlePageHide);
		document.removeEventListener("visibilitychange", this.handleVisibility);
		this.reducedMotionQuery?.removeEventListener("change", this.handleReducedMotionChange);
		this.reducedMotionQuery = null;
		this.failedSignature = "";
		this.stopCanvas();
	}

	protected handlePointerMove = (event: PointerEvent): void => {
		this.pointer = { x: event.clientX, y: event.clientY, active: true };
		this.worker?.postMessage({ type: "pointer", pointer: this.pointer });
	};

	protected handlePointerLeave = (): void => {
		this.pointer = { ...this.pointer, active: false };
		this.worker?.postMessage({ type: "pointer", pointer: this.pointer });
	};

	protected handleVisibility = (): void => {
		if (document.hidden) {
			this.persistCurrentState(true);
		} else {
			this.lastSavedTimeAt = performance.now();
		}
		this.worker?.postMessage({ type: "visibility", hidden: document.hidden });
	};

	protected handlePageHide = (): void => {
		this.persistCurrentState(true);
	};

	protected handleReducedMotionChange = (event: MediaQueryListEvent): void => {
		this.prefersReducedMotion = event.matches;
		if (this.prefersReducedMotion) {
			this.persistCurrentState(true);
		} else {
			this.lastSavedTimeAt = performance.now();
		}
		this.worker?.postMessage({ type: "reducedMotion", reducedMotion: this.prefersReducedMotion });
	};

	protected handleResize = (): void => {
		if (!this.worker) {
			return;
		}
		this.worker.postMessage({
			type: "resize",
			width: window.innerWidth,
			height: window.innerHeight,
			dpr: Math.min(window.devicePixelRatio || 1, 2)
		});
	};

	protected override updated(): void {
		if (!this.isConnected) {
			return;
		}

		const source = this.effectiveScriptSource();
		if (!source) {
			this.failedSignature = "";
			this.stopCanvas();
			return;
		}

		if (source !== this.failedSignature && (source !== this.compiledSignature || !this.worker)) {
			this.failedSignature = "";
			this.startCanvas(source);
			return;
		}

		if (this.worker) {
			const themeInfo = this.buildThemeInfo();
			const themeSig = JSON.stringify(themeInfo);
			if (themeSig !== this.lastThemeSignature) {
				this.lastThemeSignature = themeSig;
				this.worker.postMessage({ type: "theme", theme: themeInfo });
			}

			const params = this.effectiveParams();
			const paramsSig = JSON.stringify(params);
			if (paramsSig !== this.lastParamsSignature) {
				this.lastParamsSignature = paramsSig;
				this.worker.postMessage({ type: "params", params });
			}
		}
	}

	protected effectiveParams(): CanvasParamValues {
		if (this.previewScriptSource !== null && this.previewParams !== null) {
			return this.previewParams;
		}
		return this.theme?.canvasScriptParams ?? {};
	}

	protected effectiveScriptSource(): string | null {
		if (this.previewScriptSource !== null) {
			return this.previewScriptSource;
		}
		if (this.theme?.backgroundMode === "canvas" && this.theme.canvasScriptSource) {
			return this.theme.canvasScriptSource;
		}
		return null;
	}

	protected buildThemeInfo(): CanvasThemeInfo {
		const baseMode = this.theme?.baseMode === "light" ? "light" : "dark";
		const defaults = baseMode === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS;
		const tokens = this.theme?.tokens ?? {};
		return {
			baseMode,
			accent: tokens["--accent"] || defaults["--accent"],
			bgCanvas: tokens["--bg-canvas"] || defaults["--bg-canvas"],
			bgSurface: tokens["--bg-surface"] || defaults["--bg-surface"],
			textPrimary: tokens["--text-primary"] || defaults["--text-primary"],
			tokens: { ...tokens }
		};
	}

	protected mountFreshCanvas(): HTMLCanvasElement | null {
		const slot = this.renderRoot.querySelector<HTMLElement>(".canvas-slot");
		if (!slot) {
			return null;
		}
		const canvas = document.createElement("canvas");
		slot.replaceChildren(canvas);
		return canvas;
	}

	protected startCanvas(sourceTs: string): void {
		this.stopCanvas();
		const generation = ++this.startGeneration;

		if (scriptUsesThree(sourceTs)) {
			this.compiledSignature = sourceTs;
			void this.startCanvasWithThree(sourceTs, generation);
			return;
		}

		this.launchCanvasWorker(sourceTs);
	}

	protected async startCanvasWithThree(sourceTs: string, generation: number): Promise<void> {
		let threeBundleSource: string;
		try {
			threeBundleSource = await loadThreeBundleSource();
		} catch (error) {
			if (!this.isConnected || generation !== this.startGeneration) {
				return;
			}
			this.compiledSignature = "";
			this.failedSignature = sourceTs;
			this.reportError(error);
			return;
		}

		if (!this.isConnected || generation !== this.startGeneration) {
			return;
		}
		this.launchCanvasWorker(sourceTs, threeBundleSource);
	}

	protected launchCanvasWorker(sourceTs: string, threeBundleSource?: string): void {
		let workerSource: string;
		try {
			workerSource = buildCanvasWorkerSource(sourceTs, threeBundleSource ? { threeBundleSource } : undefined);
		} catch (error) {
			this.compiledSignature = "";
			this.failedSignature = sourceTs;
			this.reportError(error);
			return;
		}

		const canvas = this.mountFreshCanvas();
		if (!canvas) {
			return;
		}

		if (typeof canvas.transferControlToOffscreen !== "function") {
			this.failedSignature = sourceTs;
			this.reportError(new Error("OffscreenCanvas is not supported in this browser."));
			return;
		}

		let offscreen: OffscreenCanvas;
		try {
			offscreen = canvas.transferControlToOffscreen();
		} catch (error) {
			this.failedSignature = sourceTs;
			this.reportError(error);
			return;
		}

		let created: { worker: CanvasWorkerLike; revokeUrl?: () => void };
		try {
			created = createBlobCanvasWorker(workerSource);
		} catch (error) {
			this.failedSignature = sourceTs;
			this.reportError(error);
			return;
		}

		const worker = created.worker;
		const stateSignature = hashScriptSource(sourceTs);
		const saved = readSavedCanvasState(stateSignature);
		this.worker = worker;
		this.compiledSignature = sourceTs;
		this.revokeWorkerUrl = created.revokeUrl ?? null;
		this.activeStateSignature = stateSignature;
		this.workerReady = false;
		this.restoredWithSavedState = Boolean(saved && saved.state !== null && saved.state !== undefined);
		this.restoredStateVerified = !this.restoredWithSavedState;
		this.lastSavedTime = saved?.time ?? 0;
		this.lastSavedTimeAt = performance.now();
		this.lastSavedState = saved?.state;
		this.hasLastSavedState = this.restoredWithSavedState;
		this.lastStorageWriteAt = 0;

		worker.onmessage = (event: MessageEvent) => {
			if (this.worker !== worker) {
				return;
			}
			const msg = event.data as {
				type?: string;
				error?: string;
				time?: number;
				state?: unknown;
				rendered?: boolean;
				parameters?: CanvasParameterEntry[];
			} | null;
			if (!msg || typeof msg !== "object") {
				return;
			}
			if (msg.type === "ready") {
				this.workerReady = true;
				if (msg.rendered) {
					this.restoredStateVerified = true;
				}
				this.lastSavedTimeAt = performance.now();
				this.failedSignature = "";
				this.revokeWorkerUrl?.();
				this.revokeWorkerUrl = null;
				this.reportError(null);
				if (Array.isArray(msg.parameters)) {
					window.dispatchEvent(
						new CustomEvent<{ source: string; parameters: CanvasParameterEntry[] }>(
							CANVAS_PARAMETERS_EVENT,
							{ detail: { source: sourceTs, parameters: msg.parameters } }
						)
					);
				}
			} else if (msg.type === "state") {
				if (msg.rendered) {
					this.restoredStateVerified = true;
				}
				if (typeof msg.time === "number" && Number.isFinite(msg.time) && msg.time >= 0) {
					this.lastSavedTime = msg.time;
					this.lastSavedTimeAt = performance.now();
				}
				if ("state" in msg && msg.state !== undefined) {
					this.lastSavedState = msg.state;
					this.hasLastSavedState = true;
				}
				this.persistCurrentState(this.lastStorageWriteAt === 0 || document.hidden);
			} else if (msg.type === "error") {
				if (this.restoredWithSavedState && !this.restoredStateVerified) {
					clearSavedCanvasState(stateSignature);
				}
				this.workerReady = false;
				this.failedSignature = sourceTs;
				this.reportError(msg.error ?? "Canvas script error.");
				this.stopCanvas();
			}
		};

		worker.onerror = (event: ErrorEvent) => {
			if (this.worker !== worker) {
				return;
			}
			event.preventDefault?.();
			if (this.restoredWithSavedState && !this.restoredStateVerified) {
				clearSavedCanvasState(stateSignature);
			}
			this.workerReady = false;
			this.failedSignature = sourceTs;
			this.reportError(event.message || "Canvas worker execution failed.");
			this.stopCanvas();
		};

		const themeInfo = this.buildThemeInfo();
		this.lastThemeSignature = JSON.stringify(themeInfo);
		const params = this.effectiveParams();
		this.lastParamsSignature = JSON.stringify(params);
		worker.postMessage(
			{
				type: "init",
				canvas: offscreen,
				width: window.innerWidth,
				height: window.innerHeight,
				dpr: Math.min(window.devicePixelRatio || 1, 2),
				theme: themeInfo,
				params,
				pointer: this.pointer,
				reducedMotion: this.prefersReducedMotion,
				hidden: document.hidden,
				initialTime: saved?.time ?? 0,
				savedState: saved?.state ?? null
			},
			[offscreen]
		);
	}

	protected persistCurrentState(force: boolean): void {
		if (!this.activeStateSignature || !this.workerReady || !this.restoredStateVerified) {
			return;
		}
		const now = performance.now();
		if (!force && this.lastStorageWriteAt > 0 && now - this.lastStorageWriteAt < STORAGE_WRITE_INTERVAL_MS) {
			return;
		}
		this.lastStorageWriteAt = now;
		let effectiveTime = this.lastSavedTime;
		if (!this.hasLastSavedState && !document.hidden && !this.prefersReducedMotion && this.lastSavedTimeAt > 0) {
			const elapsedSec = Math.min(2, Math.max(0, (now - this.lastSavedTimeAt) / 1000));
			effectiveTime += elapsedSec;
		}
		writeSavedCanvasState(
			this.activeStateSignature,
			effectiveTime,
			this.lastSavedState,
			this.hasLastSavedState
		);
	}

	protected stopCanvas(): void {
		this.startGeneration++;
		if (this.worker && this.workerReady) {
			this.persistCurrentState(true);
		}
		const active = this.worker;
		this.worker = null;
		this.compiledSignature = "";
		this.lastThemeSignature = "";
		this.lastParamsSignature = "";
		this.activeStateSignature = "";
		this.workerReady = false;
		this.restoredWithSavedState = false;
		this.restoredStateVerified = true;
		this.lastSavedTime = 0;
		this.lastSavedTimeAt = 0;
		this.lastSavedState = undefined;
		this.hasLastSavedState = false;
		this.lastStorageWriteAt = 0;
		if (active) {
			active.onmessage = null;
			active.onerror = null;
			try {
				active.postMessage({ type: "stop" });
			} catch {
				// Ignore errors on already-closing worker.
			}
			active.terminate();
		}
		this.revokeWorkerUrl?.();
		this.revokeWorkerUrl = null;
		this.renderRoot.querySelector<HTMLElement>(".canvas-slot")?.replaceChildren();
	}

	protected reportError(err: unknown): void {
		const message = err ? (err instanceof Error ? err.message : String(err)) : null;
		window.dispatchEvent(
			new CustomEvent<{ error: string | null }>(CANVAS_ERROR_EVENT, {
				detail: { error: message }
			})
		);
	}

	override render(): TemplateResult {
		const showCanvas = this.effectiveScriptSource() !== null;
		const showImage =
			!showCanvas && this.theme?.backgroundMode === "image" && Boolean(this.theme.backgroundImageUrl);

		const opacity = this.theme?.backgroundOpacity ?? 0.85;
		const blurPx = this.theme?.backgroundBlurPx ?? 0;
		const imageStyle = `opacity:${opacity};filter:${blurPx > 0 ? `blur(${blurPx}px)` : "none"}`;
		const canvasStyle = `display:${showCanvas ? "block" : "none"};opacity:${opacity}`;

		return html`
			${when(
				showImage,
				() => html`
					<img
						class="bg-image"
						src=${this.theme?.backgroundImageUrl ?? ""}
						alt=""
						style=${imageStyle}
					/>
				`
			)}
			<div class="canvas-slot" style=${canvasStyle}></div>
		`;
	}

	static override styles = css`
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
}

if (typeof customElements !== "undefined" && !customElements.get("theme-canvas-backdrop")) {
	customElements.define("theme-canvas-backdrop", ThemeCanvasBackdrop);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-canvas-backdrop": ThemeCanvasBackdrop;
	}
	interface WindowEventMap {
		"theme-studio:canvas-error": CustomEvent<{ error: string | null }>;
		"theme-studio:canvas-parameters": CustomEvent<{ source: string; parameters: CanvasParameterEntry[] }>;
	}
}
