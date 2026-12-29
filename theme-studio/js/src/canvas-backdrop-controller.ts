import { backgroundModeUsesCanvas } from "./backgrounds.js";
import type { CanvasParameterEntry } from "./canvas-parameters.js";
import { buildCanvasWorkerSource, scriptUsesThree, scriptUsesWebGpu } from "./canvas-worker-source.js";
import { createSandboxedIframeWorker } from "./sandboxed-iframe-worker.js";
import { DEFAULT_DARK_TOKENS, DEFAULT_LIGHT_TOKENS } from "./theme-engine.js";
import { loadThreeBundleSource } from "./three-loader.js";
import type {
	CanvasParamValues,
	CanvasPointer,
	CanvasThemeInfo,
	ThemeItem
} from "./types.js";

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

function readStoredCanvasMap(storageKey: string): Record<string, StoredCanvasEntry> {
	try {
		const raw = getSessionStorage()?.getItem(storageKey);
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

function readSavedCanvasState(storageKey: string, signature: string): { time: number; state: unknown } | null {
	const map = readStoredCanvasMap(storageKey);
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

function writeSavedCanvasState(
	storageKey: string,
	signature: string,
	time: number,
	state: unknown,
	hasState: boolean
): void {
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

	const map = readStoredCanvasMap(storageKey);
	map[signature] = entry;

	const keys = Object.keys(map);
	if (keys.length > MAX_SAVED_SCRIPTS) {
		keys.sort((a, b) => (map[b]?.updatedAt ?? 0) - (map[a]?.updatedAt ?? 0));
		for (const staleKey of keys.slice(MAX_SAVED_SCRIPTS)) {
			delete map[staleKey];
		}
	}

	try {
		storage.setItem(storageKey, JSON.stringify(map));
	} catch {
		try {
			storage.setItem(storageKey, JSON.stringify({ [signature]: entry }));
		} catch {
			try {
				storage.setItem(
					storageKey,
					JSON.stringify({ [signature]: { time: safeTime, updatedAt: Date.now() } })
				);
			} catch {
				// Ignore unavailable storage or quota errors.
			}
		}
	}
}

function clearSavedCanvasState(storageKey: string, signature: string): void {
	const storage = getSessionStorage();
	if (!storage) {
		return;
	}

	const map = readStoredCanvasMap(storageKey);
	if (!(signature in map)) {
		return;
	}

	delete map[signature];
	try {
		if (Object.keys(map).length === 0) {
			storage.removeItem(storageKey);
		} else {
			storage.setItem(storageKey, JSON.stringify(map));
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

export interface CanvasBackdropErrorDetail {
	error: string | null;
}

export interface CanvasBackdropParametersDetail {
	source: string;
	parameters: CanvasParameterEntry[];
}

export interface CanvasBackdropUpdatePatch {
	theme?: ThemeItem | null;
	previewScriptSource?: string | null;
	previewParams?: CanvasParamValues | null;
}

export interface CanvasBackdropControllerOptions {
	container?: HTMLElement | null;
	theme?: ThemeItem | null;
	previewScriptSource?: string | null;
	previewParams?: CanvasParamValues | null;
	stateStorageKey?: string;
	dispatchWindowEvents?: boolean;
	workerFactory?: CanvasWorkerFactory | null;
	sandboxUrl?: string | null;
	onError?: (error: string | null) => void;
	onParameters?: (detail: CanvasBackdropParametersDetail) => void;
}

export class CanvasBackdropController {
	protected container: HTMLElement | null;
	protected _theme: ThemeItem | null;
	protected _previewScriptSource: string | null;
	protected _previewParams: CanvasParamValues | null;
	protected _workerFactory: CanvasWorkerFactory | null;
	protected _sandboxUrl: string | null;
	protected readonly stateStorageKey: string;
	protected readonly dispatchWindowEvents: boolean;
	protected readonly onErrorCallback?: (error: string | null) => void;
	protected readonly onParametersCallback?: (detail: CanvasBackdropParametersDetail) => void;

	protected mounted = false;
	protected lastError: string | null = null;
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

	constructor(options: CanvasBackdropControllerOptions = {}) {
		this.container = options.container ?? null;
		this._theme = options.theme ?? null;
		this._previewScriptSource = options.previewScriptSource ?? null;
		this._previewParams = options.previewParams ?? null;
		this._workerFactory = options.workerFactory ?? null;
		this._sandboxUrl = options.sandboxUrl ?? null;
		this.stateStorageKey = options.stateStorageKey ?? CANVAS_STATE_STORAGE_KEY;
		this.dispatchWindowEvents = options.dispatchWindowEvents ?? true;
		this.onErrorCallback = options.onError;
		this.onParametersCallback = options.onParameters;
	}

	get workerFactory(): CanvasWorkerFactory | null {
		return this._workerFactory;
	}

	set workerFactory(value: CanvasWorkerFactory | null) {
		const next = value ?? null;
		if (this._workerFactory === next) {
			return;
		}
		this._workerFactory = next;
		if (this.mounted) {
			this.failedSignature = "";
			this.stopCanvas();
			this.sync();
		}
	}

	get sandboxUrl(): string | null {
		return this._sandboxUrl;
	}

	set sandboxUrl(value: string | null) {
		const next = value && value.length > 0 ? value : null;
		if (this._sandboxUrl === next) {
			return;
		}
		this._sandboxUrl = next;
		if (this.mounted) {
			this.failedSignature = "";
			this.stopCanvas();
			this.sync();
		}
	}

	get theme(): ThemeItem | null {
		return this._theme;
	}

	set theme(value: ThemeItem | null) {
		this._theme = value;
		if (this.mounted) {
			this.sync();
		}
	}

	get previewScriptSource(): string | null {
		return this._previewScriptSource;
	}

	set previewScriptSource(value: string | null) {
		this._previewScriptSource = value;
		if (this.mounted) {
			this.sync();
		}
	}

	get previewParams(): CanvasParamValues | null {
		return this._previewParams;
	}

	set previewParams(value: CanvasParamValues | null) {
		this._previewParams = value;
		if (this.mounted) {
			this.sync();
		}
	}

	get isMounted(): boolean {
		return this.mounted;
	}

	get error(): string | null {
		return this.lastError;
	}

	get effectiveScriptSource(): string | null {
		if (this._previewScriptSource !== null) {
			return this._previewScriptSource;
		}
		if (backgroundModeUsesCanvas(this._theme?.backgroundMode) && this._theme?.canvasScriptSource) {
			return this._theme.canvasScriptSource;
		}
		return null;
	}

	get effectiveParams(): CanvasParamValues {
		if (this._previewScriptSource !== null && this._previewParams !== null) {
			return this._previewParams;
		}
		return this._theme?.canvasScriptParams ?? {};
	}

	mount(container?: HTMLElement): void {
		if (container) {
			if (this.mounted && this.container !== container) {
				this.unmount();
			}
			this.container = container;
		}

		if (this.mounted) {
			this.sync();
			return;
		}

		if (typeof window === "undefined" || typeof document === "undefined") {
			return;
		}

		this.mounted = true;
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

		this.sync();
	}

	update(patch?: CanvasBackdropUpdatePatch): void {
		if (patch) {
			if (patch.theme !== undefined) {
				this._theme = patch.theme;
			}
			if (patch.previewScriptSource !== undefined) {
				this._previewScriptSource = patch.previewScriptSource;
			}
			if (patch.previewParams !== undefined) {
				this._previewParams = patch.previewParams;
			}
		}

		if (this.mounted) {
			this.sync();
		}
	}

	unmount(): void {
		if (!this.mounted) {
			return;
		}
		this.mounted = false;

		if (typeof window !== "undefined") {
			window.removeEventListener("resize", this.handleResize);
			window.removeEventListener("pointermove", this.handlePointerMove);
			window.removeEventListener("pointerleave", this.handlePointerLeave);
			window.removeEventListener("pagehide", this.handlePageHide);
			window.removeEventListener("beforeunload", this.handlePageHide);
		}
		if (typeof document !== "undefined") {
			document.removeEventListener("visibilitychange", this.handleVisibility);
		}
		this.reducedMotionQuery?.removeEventListener("change", this.handleReducedMotionChange);
		this.reducedMotionQuery = null;
		this.failedSignature = "";
		this.stopCanvas();
	}

	destroy(): void {
		this.unmount();
	}

	protected sync(): void {
		if (!this.mounted) {
			return;
		}

		const source = this.effectiveScriptSource;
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

			const params = this.effectiveParams;
			const paramsSig = JSON.stringify(params);
			if (paramsSig !== this.lastParamsSignature) {
				this.lastParamsSignature = paramsSig;
				this.worker.postMessage({ type: "params", params });
			}
		}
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

	protected buildThemeInfo(): CanvasThemeInfo {
		const baseMode = this._theme?.baseMode === "light" ? "light" : "dark";
		const defaults = baseMode === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS;
		const tokens = this._theme?.tokens ?? {};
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
		if (!this.container) {
			return null;
		}
		const canvas = document.createElement("canvas");
		this.container.replaceChildren(canvas);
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
			if (!this.mounted || generation !== this.startGeneration) {
				return;
			}
			this.compiledSignature = "";
			this.failedSignature = sourceTs;
			this.reportError(error);
			return;
		}

		if (!this.mounted || generation !== this.startGeneration) {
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

		let offscreen: OffscreenCanvas | null = null;
		let created: { worker: CanvasWorkerLike; revokeUrl?: () => void };
		if (this._workerFactory) {
			const canvas = this.mountFreshCanvas();
			if (!canvas) {
				return;
			}

			if (typeof canvas.transferControlToOffscreen !== "function") {
				this.failedSignature = sourceTs;
				this.reportError(new Error("OffscreenCanvas is not supported in this browser."));
				return;
			}

			try {
				offscreen = canvas.transferControlToOffscreen();
			} catch (error) {
				this.failedSignature = sourceTs;
				this.reportError(error);
				return;
			}

			try {
				created = this._workerFactory(workerSource);
			} catch (error) {
				this.failedSignature = sourceTs;
				this.reportError(error);
				return;
			}
		} else {
			if (!this.container) {
				return;
			}
			this.container.replaceChildren();
			try {
				created = createSandboxedIframeWorker(workerSource, {
					...(this._sandboxUrl ? { sandboxUrl: this._sandboxUrl } : {}),
					mountTarget: this.container,
					embedCanvas: true,
					runInWindow: scriptUsesWebGpu(sourceTs)
				});
			} catch (error) {
				this.failedSignature = sourceTs;
				this.reportError(error);
				return;
			}
		}

		const worker = created.worker;
		const stateSignature = hashScriptSource(sourceTs);
		const saved = readSavedCanvasState(this.stateStorageKey, stateSignature);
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
					const detail: CanvasBackdropParametersDetail = {
						source: sourceTs,
						parameters: msg.parameters
					};
					this.onParametersCallback?.(detail);
					if (this.dispatchWindowEvents && typeof window !== "undefined") {
						window.dispatchEvent(
							new CustomEvent<CanvasBackdropParametersDetail>(CANVAS_PARAMETERS_EVENT, { detail })
						);
					}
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
					clearSavedCanvasState(this.stateStorageKey, stateSignature);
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
				clearSavedCanvasState(this.stateStorageKey, stateSignature);
			}
			this.workerReady = false;
			this.failedSignature = sourceTs;
			this.reportError(event.message || "Canvas worker execution failed.");
			this.stopCanvas();
		};

		const themeInfo = this.buildThemeInfo();
		this.lastThemeSignature = JSON.stringify(themeInfo);
		const params = this.effectiveParams;
		this.lastParamsSignature = JSON.stringify(params);
		const initPayload = {
			type: "init",
			...(offscreen ? { canvas: offscreen } : {}),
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
		};
		if (offscreen) {
			worker.postMessage(initPayload, [offscreen]);
		} else {
			worker.postMessage(initPayload);
		}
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
			this.stateStorageKey,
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
		this.container?.replaceChildren();
	}

	protected reportError(err: unknown): void {
		const message = err ? (err instanceof Error ? err.message : String(err)) : null;
		this.lastError = message;
		this.onErrorCallback?.(message);
		if (this.dispatchWindowEvents && typeof window !== "undefined") {
			window.dispatchEvent(
				new CustomEvent<CanvasBackdropErrorDetail>(CANVAS_ERROR_EVENT, {
					detail: { error: message }
				})
			);
		}
	}
}

declare global {
	interface WindowEventMap {
		"theme-studio:canvas-error": CustomEvent<CanvasBackdropErrorDetail>;
		"theme-studio:canvas-parameters": CustomEvent<CanvasBackdropParametersDetail>;
	}
}
