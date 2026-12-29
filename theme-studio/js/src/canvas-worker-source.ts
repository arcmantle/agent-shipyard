import { transform } from "sucrase";
import { CANVAS_KIT_WORKER_SOURCE } from "./canvas-kit-source.js";

export interface CanvasScriptDiagnostic {
	ok: false;
	message: string;
	line?: number;
	column?: number;
}

export type CanvasScriptValidationResult = { ok: true } | CanvasScriptDiagnostic;

function extractSucraseLocation(error: unknown): { line?: number; column?: number } {
	if (!error || typeof error !== "object") {
		return {};
	}
	const loc = (error as { loc?: { line?: number; column?: number } }).loc;
	if (loc && typeof loc.line === "number") {
		return {
			line: loc.line,
			column: typeof loc.column === "number" ? loc.column : undefined
		};
	}
	const message = error instanceof Error ? error.message : String(error);
	const match = /\((\d+):(\d+)\)/.exec(message);
	if (match) {
		return {
			line: Number(match[1]),
			column: Number(match[2])
		};
	}
	return {};
}

export function validateCanvasScript(sourceTs: string): CanvasScriptValidationResult {
	try {
		transform(sourceTs, {
			transforms: ["typescript", "imports"],
			disableESTransforms: true
		});
		return { ok: true };
	} catch (error) {
		const location = extractSucraseLocation(error);
		return {
			ok: false,
			message: error instanceof Error ? error.message : String(error),
			...(location.line !== undefined ? { line: location.line } : {}),
			...(location.column !== undefined ? { column: location.column } : {})
		};
	}
}

export interface BuildCanvasWorkerOptions {
	threeBundleSource?: string;
}

const THREE_USAGE_REGEX = /\bTHREE\b/;
const WEBGPU_CONTEXT_REGEX = /\bexport\s+(?:const|let|var)\s+contextType\b[^=;]*=\s*["']webgpu["']/;

export function scriptUsesThree(sourceTs: string): boolean {
	return THREE_USAGE_REGEX.test(sourceTs);
}

export function scriptUsesWebGpu(sourceTs: string): boolean {
	return WEBGPU_CONTEXT_REGEX.test(sourceTs);
}

/**
 * Transpiles user TypeScript/JavaScript canvas code via sucrase and wraps it in a
 * self-contained dedicated Web Worker script that drives an OffscreenCanvas 2D or WebGL2 context.
 * Network, storage, and worker-spawning globals are disabled before user code runs.
 * When `options.threeBundleSource` is supplied, Three.js is injected lazily as `THREE`.
 */
export function buildCanvasWorkerSource(sourceTs: string, options: BuildCanvasWorkerOptions = {}): string {
	const transformed = transform(sourceTs, {
		transforms: ["typescript", "imports"],
		disableESTransforms: true
	});
	const threeBootstrap = options.threeBundleSource
		? `
	let __THREE = undefined;
	try {
${options.threeBundleSource}
		__THREE = globalThis.__THEME_STUDIO_THREE__;
	} catch (err) {
		__postMessage({ type: 'error', error: err instanceof Error ? err.message : String(err) });
		return;
	}
`
		: `
	const __THREE = undefined;
`;

	return `"use strict";
(function __themeStudioCanvasWorkerBootstrap() {
	const __sandboxBridge = globalThis.__themeStudioSandboxBridge || null;
	if (__sandboxBridge) {
		try {
			delete globalThis.__themeStudioSandboxBridge;
		} catch {
			globalThis.__themeStudioSandboxBridge = undefined;
		}
	}
	const __postMessage = __sandboxBridge
		? __sandboxBridge.postMessage
		: self.postMessage.bind(self);
	const __addEventListener = __sandboxBridge
		? __sandboxBridge.addEventListener
		: self.addEventListener.bind(self);
	const __setTimeout = self.setTimeout.bind(self);
	const __clearTimeout = self.clearTimeout.bind(self);
	const __raf = typeof self.requestAnimationFrame === 'function'
		? self.requestAnimationFrame.bind(self)
		: (cb) => __setTimeout(() => cb(performance.now()), 16);
	const __caf = typeof self.cancelAnimationFrame === 'function'
		? self.cancelAnimationFrame.bind(self)
		: (id) => __clearTimeout(id);

	// Neuter network, storage, messaging, and worker-spawning APIs across the
	// global and navigator prototype chains before evaluating user script.
	const __blocked = function () {
		throw new Error('Network and storage APIs are disabled in canvas backdrop scripts.');
	};
	const __hasOwn = typeof Object.hasOwn === 'function'
		? Object.hasOwn
		: (target, key) => Object.prototype.hasOwnProperty.call(target, key);
	const __replaceBlockedProperty = (target, name) => {
		try {
			Object.defineProperty(target, name, {
				value: __blocked,
				writable: false,
				configurable: false,
			});
		} catch {
			try {
				target[name] = __blocked;
			} catch {
				// Ignore non-configurable, non-writable runtime properties.
			}
		}
	};
	const __neuterPrototypeChain = (roots, names, defineOnRoot) => {
		const visited = new Set();
		for (const root of roots) {
			if (!root || (typeof root !== 'object' && typeof root !== 'function')) continue;
			let current = root;
			let isRoot = true;
			while (current !== null) {
				if (!visited.has(current)) {
					visited.add(current);
					for (const name of names) {
						if ((isRoot && defineOnRoot) || __hasOwn(current, name)) {
							__replaceBlockedProperty(current, name);
						}
					}
				}
				current = Object.getPrototypeOf(current);
				isRoot = false;
			}
		}
	};

	const __blockedGlobalNames = [
		'fetch',
		'XMLHttpRequest',
		'WebSocket',
		'WebSocketStream',
		'WebTransport',
		'EventSource',
		'importScripts',
		'BroadcastChannel',
		'Worker',
		'SharedWorker',
		'indexedDB',
		'caches',
		'CacheStorage',
		'IDBFactory',
		'StorageManager',
		'StorageBucketManager',
		'StorageBucket',
		'postMessage',
		'MessageChannel',
		'MessagePort',
		'FileReaderSync',
		'FileReader',
		'FontFace',
		'FontFaceSet',
		'fonts',
		'storage',
		'localStorage',
		'sessionStorage',
		'cookieStore',
		'webkitRequestFileSystem',
		'webkitRequestFileSystemSync',
		'requestFileSystem',
		'requestFileSystemSync',
	];
	const __blockedNavigatorNames = [
		'sendBeacon',
		'storage',
		'storageBuckets',
		'locks',
		'serviceWorker',
		'credentials',
		'permissions',
	];

	__neuterPrototypeChain([globalThis, self], __blockedGlobalNames, true);
	const __navigatorRoots = [];
	try {
		if (globalThis && globalThis.navigator) __navigatorRoots.push(globalThis.navigator);
	} catch {
		// Ignore inaccessible navigator getter.
	}
	try {
		if (self && self.navigator && !__navigatorRoots.includes(self.navigator)) {
			__navigatorRoots.push(self.navigator);
		}
	} catch {
		// Ignore inaccessible navigator getter.
	}
	__neuterPrototypeChain(__navigatorRoots, __blockedNavigatorNames, true);

${threeBootstrap}
${CANVAS_KIT_WORKER_SOURCE}
	const __userExports = {};
	try {
		(function (
			exports,
			THREE,
			CanvasKit,
			fetch,
			XMLHttpRequest,
			WebSocket,
			WebSocketStream,
			WebTransport,
			EventSource,
			importScripts,
			BroadcastChannel,
			Worker,
			SharedWorker,
			indexedDB,
			caches,
			postMessage,
			MessageChannel,
			FileReaderSync,
			FontFace,
			localStorage,
			sessionStorage,
		) {
${transformed.code}
		})(
			__userExports,
			__THREE,
			__CanvasKit,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
			__blocked,
		);
	} catch (err) {
		__postMessage({ type: 'error', error: err instanceof Error ? err.message : String(err) });
		return;
	}

	const __requestedContextType =
		__userExports.contextType === 'webgpu'
			? 'webgpu'
			: __userExports.contextType === 'webgl2'
				? 'webgl2'
				: '2d';
	const __setup = typeof __userExports.setup === 'function' ? __userExports.setup : undefined;
	const __resize = typeof __userExports.resize === 'function' ? __userExports.resize : undefined;
	const __onParamsChange = typeof __userExports.onParamsChange === 'function' ? __userExports.onParamsChange : undefined;
	const __render = typeof __userExports.render === 'function'
		? __userExports.render
		: typeof __userExports.default === 'function'
			? __userExports.default
			: undefined;
	const __saveState = typeof __userExports.saveState === 'function' ? __userExports.saveState : undefined;
	const __cleanup = typeof __userExports.cleanup === 'function' ? __userExports.cleanup : undefined;

	if (!__setup && !__render) {
		__postMessage({ type: 'error', error: 'Script must export a \`render(frame)\` or \`setup(api)\` function.' });
		return;
	}

	function __normalizeParameters(raw) {
		if (!raw || typeof raw !== 'object' || Array.isArray(raw)) return [];
		const entries = [];
		for (const [rawKey, rawDef] of Object.entries(raw)) {
			if (entries.length >= 64) break;
			const key = String(rawKey).trim();
			if (!key || key.length > 64 || !rawDef || typeof rawDef !== 'object' || Array.isArray(rawDef)) continue;
			const type = rawDef.type;
			const label = typeof rawDef.label === 'string' && rawDef.label.trim() ? rawDef.label.trim() : key;
			const description = typeof rawDef.description === 'string' && rawDef.description.trim()
				? rawDef.description.trim()
				: undefined;
			if (type === 'boolean') {
				entries.push({
					key,
					type: 'boolean',
					label,
					...(description ? { description } : {}),
					default: Boolean(rawDef.default),
				});
			} else if (type === 'number') {
				const min = typeof rawDef.min === 'number' && Number.isFinite(rawDef.min) ? rawDef.min : undefined;
				const max = typeof rawDef.max === 'number' && Number.isFinite(rawDef.max) ? rawDef.max : undefined;
				const step = typeof rawDef.step === 'number' && Number.isFinite(rawDef.step) && rawDef.step > 0
					? rawDef.step
					: undefined;
				let defVal = typeof rawDef.default === 'number' && Number.isFinite(rawDef.default)
					? rawDef.default
					: (min ?? 0);
				if (min !== undefined && defVal < min) defVal = min;
				if (max !== undefined && defVal > max) defVal = max;
				entries.push({
					key,
					type: 'number',
					label,
					...(description ? { description } : {}),
					default: defVal,
					...(min !== undefined ? { min } : {}),
					...(max !== undefined ? { max } : {}),
					...(step !== undefined ? { step } : {}),
				});
			} else if (type === 'select') {
				const rawOpts = Array.isArray(rawDef.options) ? rawDef.options : [];
				const seen = new Set();
				const options = [];
				for (const item of rawOpts) {
					if (typeof item === 'string' && !seen.has(item)) {
						seen.add(item);
						options.push({ value: item, label: item });
					} else if (item && typeof item === 'object' && typeof item.value === 'string' && !seen.has(item.value)) {
						seen.add(item.value);
						const optLabel = typeof item.label === 'string' && item.label.trim() ? item.label.trim() : item.value;
						options.push({ value: item.value, label: optLabel });
					}
				}
				if (options.length === 0) continue;
				const rawDefault = typeof rawDef.default === 'string' ? rawDef.default : options[0].value;
				const validDefault = options.some((o) => o.value === rawDefault) ? rawDefault : options[0].value;
				entries.push({ key, type: 'select', label, ...(description ? { description } : {}), default: validDefault, options });
			} else if (type === 'color') {
				const defVal = typeof rawDef.default === 'string' && rawDef.default.trim() ? rawDef.default.trim() : '#d6ad4f';
				entries.push({ key, type: 'color', label, ...(description ? { description } : {}), default: defVal });
			} else if (type === 'string') {
				const defVal = typeof rawDef.default === 'string' ? rawDef.default : '';
				const placeholder = typeof rawDef.placeholder === 'string' && rawDef.placeholder.trim()
					? rawDef.placeholder.trim()
					: undefined;
				entries.push({
					key,
					type: 'string',
					label,
					...(description ? { description } : {}),
					default: defVal,
					...(placeholder ? { placeholder } : {}),
				});
			}
		}
		return entries;
	}

	function __resolveParams(defs, overrides) {
		const out = {};
		const src = overrides && typeof overrides === 'object' && !Array.isArray(overrides) ? overrides : {};
		for (const def of defs) {
			const val = src[def.key];
			if (val === undefined) {
				out[def.key] = def.default;
			} else if (def.type === 'boolean') {
				out[def.key] = typeof val === 'boolean' ? val : def.default;
			} else if (def.type === 'number') {
				const num = typeof val === 'number'
					? val
					: (typeof val === 'string' && val.trim() !== '' ? Number(val) : Number.NaN);
				if (!Number.isFinite(num)) {
					out[def.key] = def.default;
				} else {
					let clamped = num;
					if (def.min !== undefined && clamped < def.min) clamped = def.min;
					if (def.max !== undefined && clamped > def.max) clamped = def.max;
					out[def.key] = clamped;
				}
			} else if (def.type === 'select') {
				out[def.key] = typeof val === 'string' && def.options.some((o) => o.value === val) ? val : def.default;
			} else if (def.type === 'color') {
				out[def.key] = typeof val === 'string' && val.trim() ? val.trim() : def.default;
			} else {
				out[def.key] = typeof val === 'string' ? val : def.default;
			}
		}
		return out;
	}

	const __parameterDefs = __normalizeParameters(__userExports.parameters);
	let __params = __resolveParams(__parameterDefs, null);

	const __STATE_POST_INTERVAL_MS = 400;

	let __canvas = null;
	let __ctx = null;
	let __gl = null;
	let __gpu = null;
	let __initializing = false;
	let __initSeq = 0;
	let __width = 1;
	let __height = 1;
	let __dpr = 1;
	let __theme = {
		baseMode: 'dark',
		accent: '#d6ad4f',
		bgCanvas: '#0f141d',
		bgSurface: '#1b2433',
		textPrimary: '#edf2f8',
		tokens: {},
	};
	let __pointer = { x: 0, y: 0, active: false };
	let __reducedMotion = false;
	let __hidden = false;
	let __rafId = null;
	let __elapsedTime = 0;
	let __lastTimestamp = 0;
	let __lastStatePostAt = -Infinity;
	let __renderedFirstFrame = false;
	let __stopped = false;

	function __reportError(err) {
		__stopLoop();
		__postMessage({ type: 'error', error: err instanceof Error ? err.message : String(err) });
	}

	function __stopLoop() {
		if (__rafId !== null) {
			__caf(__rafId);
			__rafId = null;
		}
	}

	function __emitState(now, force) {
		if (__stopped) return;
		if (!force && (now - __lastStatePostAt) < __STATE_POST_INTERVAL_MS) return;
		__lastStatePostAt = now;
		let state;
		let hasState = false;
		if (__saveState) {
			try {
				state = __saveState();
				hasState = state !== undefined;
			} catch {
				hasState = false;
			}
		}
		try {
			__postMessage(hasState
				? { type: 'state', time: __elapsedTime, state, rendered: __renderedFirstFrame }
				: { type: 'state', time: __elapsedTime, rendered: __renderedFirstFrame });
		} catch {
			__postMessage({ type: 'state', time: __elapsedTime, rendered: __renderedFirstFrame });
		}
	}

	function __buildBaseApi() {
		if (!__canvas || (!__ctx && !__gl && !__gpu)) return null;
		return {
			canvas: __canvas,
			ctx: __ctx,
			gl: __gl,
			gpu: __gpu,
			width: __width,
			height: __height,
			dpr: __dpr,
			theme: __theme,
			tokens: __theme.tokens || {},
			params: { ...__params },
		};
	}

	function __configureCanvas() {
		if (!__canvas || (!__ctx && !__gl && !__gpu)) return null;
		if (__ctx) {
			__canvas.width = Math.max(1, Math.floor(__width * __dpr));
			__canvas.height = Math.max(1, Math.floor(__height * __dpr));
			__ctx.setTransform(__dpr, 0, 0, __dpr, 0, 0);
		}
		return __buildBaseApi();
	}

	function __renderFrame(time, dt) {
		if (__stopped || __initializing || !__canvas || (!__ctx && !__gl && !__gpu) || !__render) return true;
		if (__ctx) {
			__ctx.setTransform(__dpr, 0, 0, __dpr, 0, 0);
		}
		try {
			__render({
				canvas: __canvas,
				ctx: __ctx,
				gl: __gl,
				gpu: __gpu,
				width: __width,
				height: __height,
				dpr: __dpr,
				time,
				dt,
				theme: __theme,
				tokens: __theme.tokens || {},
				params: { ...__params },
				pointer: __pointer,
			});
			return true;
		} catch (err) {
			__stopped = true;
			__reportError(err);
			return false;
		}
	}

	function __acquireWebGl2() {
		return __canvas
			? __canvas.getContext('webgl2', {
				alpha: true,
				antialias: false,
				depth: false,
				stencil: false,
				premultipliedAlpha: true,
				preserveDrawingBuffer: false,
				powerPreference: 'default',
			})
			: null;
	}

	async function __acquireWebGpu() {
		const nav = (globalThis && globalThis.navigator) || (typeof navigator !== 'undefined' ? navigator : null);
		if (!__canvas || !nav || !nav.gpu || typeof nav.gpu.requestAdapter !== 'function') {
			return null;
		}
		const retryDelays = [0, 120, 250];
		for (let attempt = 0; attempt < retryDelays.length; attempt++) {
			if (retryDelays[attempt] > 0) {
				await new Promise((resolve) => __setTimeout(resolve, retryDelays[attempt]));
				if (__stopped) return null;
			}
			let device = null;
			try {
				let adapter = await nav.gpu.requestAdapter({ powerPreference: 'high-performance' });
				if (!adapter) {
					adapter = await nav.gpu.requestAdapter();
				}
				if (!adapter || typeof adapter.requestDevice !== 'function') {
					continue;
				}
				device = await adapter.requestDevice();
				if (!device) {
					continue;
				}
				__canvas.width = Math.max(64, Math.min(2560, Math.round(__width * __dpr)));
				__canvas.height = Math.max(64, Math.min(1600, Math.round(__height * __dpr)));
				const context = __canvas.getContext('webgpu');
				if (!context || typeof context.configure !== 'function') {
					if (typeof device.destroy === 'function') device.destroy();
					continue;
				}
				const format = typeof nav.gpu.getPreferredCanvasFormat === 'function'
					? nav.gpu.getPreferredCanvasFormat()
					: 'bgra8unorm';
				context.configure({
					device,
					format,
					alphaMode: 'premultiplied',
				});
				if (device.lost && typeof device.lost.then === 'function') {
					device.lost.then((info) => {
						if (__gpu && __gpu.device === device) {
							__gpu = null;
							if (!__stopped && (!info || info.reason !== 'destroyed')) {
								__stopped = true;
								__reportError(new Error((info && info.message) || 'WebGPU device lost.'));
							}
						}
					}).catch(() => {});
				}
				return { adapter, device, context, format };
			} catch {
				if (device && typeof device.destroy === 'function') {
					try {
						device.destroy();
					} catch {
						// Ignore cleanup errors on failed WebGPU init attempt.
					}
				}
			}
		}
		return null;
	}

	function __finishInit(initialSavedState) {
		__initializing = false;
		if (__stopped) return;
		if (!__ctx && !__gl && !__gpu) {
			__reportError(new Error('OffscreenCanvas context is unavailable.'));
			return;
		}
		const api = __configureCanvas();
		try {
			if (__setup && api) {
				__setup({
					...api,
					time: __elapsedTime,
					savedState: initialSavedState,
				});
			}
		} catch (err) {
			__stopped = true;
			__reportError(err);
			return;
		}
		const now = performance.now();
		__lastTimestamp = now;
		if (!__render) {
			__renderedFirstFrame = true;
			__postMessage({ type: 'ready', rendered: true, parameters: __parameterDefs });
			if (__saveState) __emitState(now, true);
		} else if (__reducedMotion) {
			if (__renderFrame(__elapsedTime, 0)) {
				__renderedFirstFrame = true;
				__postMessage({ type: 'ready', rendered: true, parameters: __parameterDefs });
				if (__saveState) __emitState(now, true);
			}
		} else {
			__postMessage({ type: 'ready', rendered: false, parameters: __parameterDefs });
			__scheduleLoop();
		}
	}

	function __scheduleLoop() {
		if (__stopped || __reducedMotion || __hidden || __rafId !== null || !__render) return;
		const __tick = (now) => {
			if (__stopped || __reducedMotion || __hidden) {
				__rafId = null;
				return;
			}
			__rafId = __raf(__tick);
			const dt = Math.min(0.1, Math.max(0.001, (now - __lastTimestamp) / 1000));
			__lastTimestamp = now;
			__elapsedTime += dt;
			if (__renderFrame(__elapsedTime, dt)) {
				const wasFirst = !__renderedFirstFrame;
				__renderedFirstFrame = true;
				__emitState(now, wasFirst);
			}
		};
		__rafId = __raf(__tick);
	}

	__addEventListener('message', (event) => {
		const msg = event.data;
		if (!msg || typeof msg !== 'object') return;

		if (msg.type === 'init') {
			__canvas = msg.canvas;
			__width = Math.max(1, Number(msg.width) || 1);
			__height = Math.max(1, Number(msg.height) || 1);
			__dpr = Math.min(2, Math.max(1, Number(msg.dpr) || 1));
			if (msg.theme) __theme = msg.theme;
			if (msg.pointer) __pointer = msg.pointer;
			__params = __resolveParams(__parameterDefs, msg.params);
			__reducedMotion = Boolean(msg.reducedMotion);
			__hidden = Boolean(msg.hidden);
			const initialTime = Number(msg.initialTime);
			__elapsedTime = Number.isFinite(initialTime) && initialTime >= 0 ? initialTime : 0;
			const initialSavedState = msg.savedState !== undefined ? msg.savedState : null;
			__renderedFirstFrame = false;
			__ctx = null;
			__gl = null;
			if (__gpu && __gpu.device && typeof __gpu.device.destroy === 'function') {
				try {
					__gpu.device.destroy();
				} catch {
					// Ignore device destroy errors during re-init.
				}
			}
			__gpu = null;
			const seq = ++__initSeq;
			if (__requestedContextType === 'webgpu') {
				__initializing = true;
				__acquireWebGpu().then((gpuInfo) => {
					if (__stopped || seq !== __initSeq) {
						if (gpuInfo && gpuInfo.device && typeof gpuInfo.device.destroy === 'function') {
							try {
								gpuInfo.device.destroy();
							} catch {
								// Ignore stale device destroy errors.
							}
						}
						return;
					}
					if (gpuInfo) {
						__gpu = gpuInfo;
					} else {
						__ctx = __canvas ? __canvas.getContext('2d') : null;
					}
					__finishInit(initialSavedState);
				}).catch((err) => {
					if (__stopped || seq !== __initSeq) return;
					__initializing = false;
					__stopped = true;
					__reportError(err);
				});
				return;
			}
			if (__requestedContextType === 'webgl2') {
				__gl = __acquireWebGl2();
				if (!__gl) {
					__ctx = __canvas ? __canvas.getContext('2d') : null;
				}
			} else {
				__ctx = __canvas ? __canvas.getContext('2d') : null;
			}
			__finishInit(initialSavedState);
			return;
		}

		if (__stopped) return;

		if (msg.type === 'resize') {
			const prevWidth = __width;
			const prevHeight = __height;
			__width = Math.max(1, Number(msg.width) || 1);
			__height = Math.max(1, Number(msg.height) || 1);
			__dpr = Math.min(2, Math.max(1, Number(msg.dpr) || 1));
			if (__initializing) return;
			const api = __configureCanvas();
			try {
				if (__resize && api) {
					__resize({
						...api,
						previousWidth: prevWidth,
						previousHeight: prevHeight,
						time: __elapsedTime,
					});
				} else if (!__render && __setup && api) {
					__setup({
						...api,
						time: __elapsedTime,
						savedState: null,
					});
				}
				if (__render) {
					if (!__gpu || __reducedMotion) {
						if (__renderFrame(__elapsedTime, 0)) {
							__renderedFirstFrame = true;
							__emitState(performance.now(), true);
						}
					}
				} else {
					__emitState(performance.now(), true);
				}
			} catch (err) {
				__stopped = true;
				__reportError(err);
			}
			return;
		}

		if (msg.type === 'theme') {
			if (msg.theme) __theme = msg.theme;
			if (__initializing) return;
			try {
				if (__render && __reducedMotion) {
					__renderFrame(__elapsedTime, 0);
				} else if (!__render && __setup) {
					const api = __configureCanvas();
					if (api) {
						__setup({
							...api,
							time: __elapsedTime,
							savedState: null,
						});
					}
				}
			} catch (err) {
				__stopped = true;
				__reportError(err);
			}
			return;
		}

		if (msg.type === 'params') {
			const previousParams = { ...__params };
			__params = __resolveParams(__parameterDefs, msg.params);
			if (__initializing) return;
			try {
				if (__onParamsChange) {
					const api = __buildBaseApi();
					if (api) {
						__onParamsChange({
							...api,
							previousParams,
							time: __elapsedTime,
						});
					}
				}
				if (__render && __reducedMotion) {
					__renderFrame(__elapsedTime, 0);
				} else if (!__render && __setup) {
					const api = __configureCanvas();
					if (api) {
						__setup({
							...api,
							time: __elapsedTime,
							savedState: null,
						});
					}
				}
			} catch (err) {
				__stopped = true;
				__reportError(err);
			}
			return;
		}

		if (msg.type === 'pointer') {
			if (msg.pointer) __pointer = msg.pointer;
			return;
		}

		if (msg.type === 'reducedMotion') {
			__reducedMotion = Boolean(msg.reducedMotion);
			if (__initializing) return;
			if (__reducedMotion) {
				__stopLoop();
				if (__renderFrame(__elapsedTime, 0)) {
					__emitState(performance.now(), true);
				}
			} else {
				__lastTimestamp = performance.now();
				__scheduleLoop();
			}
			return;
		}

		if (msg.type === 'visibility') {
			__hidden = Boolean(msg.hidden);
			if (__initializing) return;
			if (__hidden) {
				__stopLoop();
				__emitState(performance.now(), true);
			} else {
				__lastTimestamp = performance.now();
				__scheduleLoop();
			}
			return;
		}

		if (msg.type === 'stop') {
			__emitState(performance.now(), true);
			__stopped = true;
			__initializing = false;
			__stopLoop();
			try {
				if (__cleanup) __cleanup();
			} catch {
				// Ignore cleanup errors on stop.
			}
			if (__gpu) {
				if (__gpu.context && typeof __gpu.context.unconfigure === 'function') {
					try {
						__gpu.context.unconfigure();
					} catch {
						// Ignore context unconfigure errors on stop.
					}
				}
				if (__gpu.device && typeof __gpu.device.destroy === 'function') {
					try {
						__gpu.device.destroy();
					} catch {
						// Ignore device destroy errors on stop.
					}
				}
			}
			__gpu = null;
		}
	});
})();
`;
}
