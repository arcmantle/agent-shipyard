import { DEFAULT_DARK_TOKENS, DEFAULT_LIGHT_TOKENS } from "./theme-engine.js";
import type { ThemeBaseMode, ThemeModePreference } from "./types.js";

export const DEFAULT_BOOTSTRAP_CACHE_KEY = "theme-studio.activeTheme.v1";
export const DEFAULT_BOOTSTRAP_MODE_KEY = "theme-studio.mode.v1";

export interface PrePaintBootstrapScriptOptions {
	readonly cacheStorageKey?: string;
	readonly modeStorageKey?: string;
	readonly legacyModeStorageKey?: string | null;
	readonly lightTokens?: Readonly<Record<string, string>>;
	readonly darkTokens?: Readonly<Record<string, string>>;
}

export interface PrePaintBootstrapOptions extends PrePaintBootstrapScriptOptions {
	readonly root?: HTMLElement | null;
	readonly doc?: Document | null;
	readonly storage?: Pick<Storage, "getItem"> | null;
	readonly matchMedia?: ((query: string) => { matches: boolean }) | null;
}

export interface PrePaintBootstrapResult {
	readonly mode: ThemeBaseMode;
	readonly preference: ThemeModePreference;
	readonly hasBackdrop: boolean;
	readonly cachedThemeId: string | null;
}

interface CachedThemeSnapshot {
	id: string;
	baseMode?: string;
	tokens?: Record<string, string>;
	backgroundMode?: string;
	backgroundImageUrl?: string | null;
	canvasScriptSource?: string | null;
	surfaceOpacity?: number;
	surfaceBlurPx?: number;
}

function readStorageValue(storage: Pick<Storage, "getItem"> | null | undefined, key: string): string | null {
	try {
		return storage ? storage.getItem(key) : null;
	} catch {
		return null;
	}
}

function resolveBootstrapMode(
	preference: ThemeModePreference,
	matchMediaFn: ((query: string) => { matches: boolean }) | null | undefined
): ThemeBaseMode {
	if (preference === "light" || preference === "dark") {
		return preference;
	}
	if (typeof matchMediaFn === "function" && matchMediaFn("(prefers-color-scheme: dark)").matches) {
		return "dark";
	}
	return "light";
}

function safeJson(value: unknown): string {
	return JSON.stringify(value).replace(/</g, "\\u003c");
}

/**
 * Synchronously applies cached theme tokens and mode attributes to the document root
 * before first paint to prevent a light-to-dark flash.
 */
export function applyPrePaintTheme(options: PrePaintBootstrapOptions = {}): PrePaintBootstrapResult | null {
	const cacheKey = options.cacheStorageKey || DEFAULT_BOOTSTRAP_CACHE_KEY;
	const modeKey = options.modeStorageKey || DEFAULT_BOOTSTRAP_MODE_KEY;
	const legacyModeKey = options.legacyModeStorageKey ?? null;
	const lightTokens: Record<string, string> = { ...DEFAULT_LIGHT_TOKENS, ...options.lightTokens };
	const darkTokens: Record<string, string> = { ...DEFAULT_DARK_TOKENS, ...options.darkTokens };

	try {
		const doc = options.doc ?? (typeof document !== "undefined" ? document : null);
		const root = options.root ?? doc?.documentElement ?? null;
		if (!root) {
			return null;
		}

		let storage: Pick<Storage, "getItem"> | null = null;
		if (options.storage !== undefined) {
			storage = options.storage;
		} else {
			try {
				storage = typeof window !== "undefined" ? window.localStorage : null;
			} catch {
				storage = null;
			}
		}

		const matchMediaFn =
			options.matchMedia !== undefined
				? options.matchMedia
				: typeof window !== "undefined" && typeof window.matchMedia === "function"
					? window.matchMedia.bind(window)
					: null;

		let storedMode = readStorageValue(storage, modeKey);
		if (storedMode !== "system" && storedMode !== "light" && storedMode !== "dark") {
			const legacyMode = legacyModeKey ? readStorageValue(storage, legacyModeKey) : null;
			storedMode = legacyMode === "light" || legacyMode === "dark" ? legacyMode : null;
		}

		let cached: CachedThemeSnapshot | null = null;
		const rawCache = readStorageValue(storage, cacheKey);
		if (rawCache) {
			try {
				const parsed = JSON.parse(rawCache) as Partial<CachedThemeSnapshot> | null;
				if (parsed && typeof parsed === "object" && typeof parsed.id === "string") {
					cached = parsed as CachedThemeSnapshot;
				}
			} catch {
				cached = null;
			}
		}

		const storedPreference: ThemeModePreference | null =
			storedMode === "system" || storedMode === "light" || storedMode === "dark" ? storedMode : null;
		const cachedMode: ThemeBaseMode | null = cached ? (cached.baseMode === "light" ? "light" : "dark") : null;

		const preference: ThemeModePreference = storedPreference ?? cachedMode ?? "system";
		const mode: ThemeBaseMode = storedPreference
			? resolveBootstrapMode(storedPreference, matchMediaFn)
			: cachedMode ?? resolveBootstrapMode("system", matchMediaFn);

		root.dataset.theme = mode;
		root.dataset.themeMode = mode;
		root.dataset.themePreference = preference;
		root.style.colorScheme = mode;

		const defaults = mode === "light" ? lightTokens : darkTokens;
		const rawTokens = cached && cached.tokens && typeof cached.tokens === "object" ? cached.tokens : {};
		const resolved: Record<string, string> = {};
		const keys = Object.keys(defaults);
		for (let i = 0; i < keys.length; i++) {
			const key = keys[i];
			resolved[key] = rawTokens[key] || defaults[key];
		}

		const hasBackdrop = Boolean(
			cached &&
				(((cached.backgroundMode === "image" || cached.backgroundMode === "image-canvas") &&
					cached.backgroundImageUrl) ||
					((cached.backgroundMode === "canvas" || cached.backgroundMode === "image-canvas") &&
						cached.canvasScriptSource))
		);
		const surfaceOpacity = cached && typeof cached.surfaceOpacity === "number" ? cached.surfaceOpacity : 0.86;
		const surfaceBlurPx = cached && typeof cached.surfaceBlurPx === "number" ? cached.surfaceBlurPx : 14;
		const surfacePct = Math.round(Math.min(1, Math.max(0.35, surfaceOpacity)) * 100);
		const canvasPct = Math.max(8, Math.min(45, Math.round((surfacePct - 35) * 0.55)));
		const elevatedPct = Math.min(94, surfacePct + 6);
		const chromePct = Math.min(95, surfacePct + 12);

		const effectiveCanvas = hasBackdrop
			? `color-mix(in srgb, ${resolved["--bg-canvas"]} ${canvasPct}%, transparent)`
			: resolved["--bg-canvas"];
		const effectiveSurface = hasBackdrop
			? `color-mix(in srgb, ${resolved["--bg-surface"]} ${surfacePct}%, transparent)`
			: resolved["--bg-surface"];
		const effectiveElevated = hasBackdrop
			? `color-mix(in srgb, ${resolved["--bg-elevated"]} ${elevatedPct}%, transparent)`
			: resolved["--bg-elevated"];
		const effectiveRail = hasBackdrop
			? `color-mix(in srgb, ${resolved["--bg-surface"]} ${chromePct}%, transparent)`
			: resolved["--bg-canvas"];
		const surfaceBackdrop = hasBackdrop && surfaceBlurPx > 0 ? `blur(${surfaceBlurPx}px)` : "none";

		root.style.setProperty("--bg-base", resolved["--bg-canvas"]);
		for (let j = 0; j < keys.length; j++) {
			const tokenKey = keys[j];
			root.style.setProperty(tokenKey, resolved[tokenKey]);
		}
		root.style.setProperty("--bg-canvas", effectiveCanvas);
		root.style.setProperty("--bg-surface", effectiveSurface);
		root.style.setProperty("--bg-elevated", effectiveElevated);
		root.style.setProperty("--surface-backdrop", surfaceBackdrop);
		root.style.setProperty("--surface-blur-px", `${hasBackdrop ? surfaceBlurPx : 0}px`);
		root.style.setProperty("--page-bg", effectiveCanvas);
		root.style.setProperty("--surface", effectiveSurface);
		root.style.setProperty("--surface-muted", effectiveElevated);
		root.style.setProperty("--rail-bg", effectiveRail);
		root.style.setProperty("--border", resolved["--border-strong"]);
		root.style.setProperty("--border-muted", resolved["--border-subtle"]);
		root.style.setProperty("--text", resolved["--text-primary"]);
		root.style.setProperty("--muted", resolved["--text-muted"]);
		root.dataset.hasBackdrop = hasBackdrop ? "true" : "false";

		if (doc) {
			const themeColorMetas = doc.querySelectorAll('meta[name="theme-color"]');
			for (let k = 0; k < themeColorMetas.length; k++) {
				themeColorMetas[k].setAttribute("content", resolved["--bg-surface"]);
			}
		}

		return {
			mode,
			preference,
			hasBackdrop,
			cachedThemeId: cached ? cached.id : null
		};
	} catch {
		return null;
	}
}

/**
 * Generates a self-contained, dependency-free synchronous IIFE script string suitable for
 * inline `<head>` injection or serving as a static pre-paint script asset.
 *
 * When served as a static script, callers may also configure storage keys via
 * `data-cache-key`, `data-mode-key`, and `data-legacy-mode-key` attributes on the
 * `<script>` tag or via `window.__THEME_STUDIO_BOOTSTRAP__`.
 */
export function createPrePaintBootstrapScript(options: PrePaintBootstrapScriptOptions = {}): string {
	const cacheKey = options.cacheStorageKey || DEFAULT_BOOTSTRAP_CACHE_KEY;
	const modeKey = options.modeStorageKey || DEFAULT_BOOTSTRAP_MODE_KEY;
	const legacyModeKey = options.legacyModeStorageKey ?? null;
	const lightTokens: Record<string, string> = { ...DEFAULT_LIGHT_TOKENS, ...options.lightTokens };
	const darkTokens: Record<string, string> = { ...DEFAULT_DARK_TOKENS, ...options.darkTokens };

	return `/* Synchronous pre-paint theme bootstrap. Runs before first paint to avoid light-to-dark flash. */
(function () {
	var scriptEl = typeof document !== "undefined" ? document.currentScript : null;
	var globalCfg = (typeof window !== "undefined" && window.__THEME_STUDIO_BOOTSTRAP__ && typeof window.__THEME_STUDIO_BOOTSTRAP__ === "object")
		? window.__THEME_STUDIO_BOOTSTRAP__
		: null;

	function pickAttr(name) {
		try {
			return scriptEl && typeof scriptEl.getAttribute === "function" ? scriptEl.getAttribute(name) : null;
		} catch (_err) {
			return null;
		}
	}

	var CACHE_KEY = pickAttr("data-cache-key") || (globalCfg && globalCfg.cacheStorageKey) || ${safeJson(cacheKey)};
	var MODE_KEY = pickAttr("data-mode-key") || (globalCfg && globalCfg.modeStorageKey) || ${safeJson(modeKey)};
	var LEGACY_MODE_KEY = pickAttr("data-legacy-mode-key") || (globalCfg && globalCfg.legacyModeStorageKey) || ${safeJson(legacyModeKey)};

	var LIGHT_TOKENS = ${safeJson(lightTokens)};
	var DARK_TOKENS = ${safeJson(darkTokens)};

	if (globalCfg && globalCfg.lightTokens && typeof globalCfg.lightTokens === "object") {
		var lKeys = Object.keys(globalCfg.lightTokens);
		for (var li = 0; li < lKeys.length; li++) {
			LIGHT_TOKENS[lKeys[li]] = globalCfg.lightTokens[lKeys[li]];
		}
	}
	if (globalCfg && globalCfg.darkTokens && typeof globalCfg.darkTokens === "object") {
		var dKeys = Object.keys(globalCfg.darkTokens);
		for (var di = 0; di < dKeys.length; di++) {
			DARK_TOKENS[dKeys[di]] = globalCfg.darkTokens[dKeys[di]];
		}
	}

	function readStorage(key) {
		try {
			return window.localStorage ? window.localStorage.getItem(key) : null;
		} catch (_err) {
			return null;
		}
	}

	function resolveMode(preference) {
		if (preference === "light" || preference === "dark") {
			return preference;
		}
		if (typeof window.matchMedia === "function" && window.matchMedia("(prefers-color-scheme: dark)").matches) {
			return "dark";
		}
		return "light";
	}

	try {
		var root = document.documentElement;
		if (!root) {
			return;
		}

		var storedMode = readStorage(MODE_KEY);
		if (storedMode !== "system" && storedMode !== "light" && storedMode !== "dark") {
			var legacyMode = LEGACY_MODE_KEY ? readStorage(LEGACY_MODE_KEY) : null;
			storedMode = legacyMode === "light" || legacyMode === "dark" ? legacyMode : null;
		}

		var cached = null;
		var rawCache = readStorage(CACHE_KEY);
		if (rawCache) {
			try {
				var parsed = JSON.parse(rawCache);
				if (parsed && typeof parsed === "object" && typeof parsed.id === "string") {
					cached = parsed;
				}
			} catch (_parseErr) {
				cached = null;
			}
		}

		var preference = storedMode || (cached ? (cached.baseMode === "light" ? "light" : "dark") : "system");
		var mode = storedMode
			? resolveMode(storedMode)
			: cached
				? (cached.baseMode === "light" ? "light" : "dark")
				: resolveMode("system");

		root.dataset.theme = mode;
		root.dataset.themeMode = mode;
		root.dataset.themePreference = preference;
		root.style.colorScheme = mode;

		var defaults = mode === "light" ? LIGHT_TOKENS : DARK_TOKENS;
		var rawTokens = (cached && cached.tokens && typeof cached.tokens === "object") ? cached.tokens : {};
		var resolved = {};
		var keys = Object.keys(defaults);
		for (var i = 0; i < keys.length; i++) {
			var key = keys[i];
			resolved[key] = rawTokens[key] || defaults[key];
		}

		var hasBackdrop = Boolean(
			cached && (
				((cached.backgroundMode === "image" || cached.backgroundMode === "image-canvas") && cached.backgroundImageUrl) ||
				((cached.backgroundMode === "canvas" || cached.backgroundMode === "image-canvas") && cached.canvasScriptSource)
			)
		);
		var surfaceOpacity = cached && typeof cached.surfaceOpacity === "number" ? cached.surfaceOpacity : 0.86;
		var surfaceBlurPx = cached && typeof cached.surfaceBlurPx === "number" ? cached.surfaceBlurPx : 14;
		var surfacePct = Math.round(Math.min(1, Math.max(0.35, surfaceOpacity)) * 100);
		var canvasPct = Math.max(8, Math.min(45, Math.round((surfacePct - 35) * 0.55)));
		var elevatedPct = Math.min(94, surfacePct + 6);
		var chromePct = Math.min(95, surfacePct + 12);

		var effectiveCanvas = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-canvas"] + " " + canvasPct + "%, transparent)"
			: resolved["--bg-canvas"];
		var effectiveSurface = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-surface"] + " " + surfacePct + "%, transparent)"
			: resolved["--bg-surface"];
		var effectiveElevated = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-elevated"] + " " + elevatedPct + "%, transparent)"
			: resolved["--bg-elevated"];
		var effectiveRail = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-surface"] + " " + chromePct + "%, transparent)"
			: resolved["--bg-canvas"];
		var surfaceBackdrop = hasBackdrop && surfaceBlurPx > 0 ? "blur(" + surfaceBlurPx + "px)" : "none";

		root.style.setProperty("--bg-base", resolved["--bg-canvas"]);
		for (var j = 0; j < keys.length; j++) {
			var tokenKey = keys[j];
			root.style.setProperty(tokenKey, resolved[tokenKey]);
		}
		root.style.setProperty("--bg-canvas", effectiveCanvas);
		root.style.setProperty("--bg-surface", effectiveSurface);
		root.style.setProperty("--bg-elevated", effectiveElevated);
		root.style.setProperty("--surface-backdrop", surfaceBackdrop);
		root.style.setProperty("--surface-blur-px", (hasBackdrop ? surfaceBlurPx : 0) + "px");
		root.style.setProperty("--page-bg", effectiveCanvas);
		root.style.setProperty("--surface", effectiveSurface);
		root.style.setProperty("--surface-muted", effectiveElevated);
		root.style.setProperty("--rail-bg", effectiveRail);
		root.style.setProperty("--border", resolved["--border-strong"]);
		root.style.setProperty("--border-muted", resolved["--border-subtle"]);
		root.style.setProperty("--text", resolved["--text-primary"]);
		root.style.setProperty("--muted", resolved["--text-muted"]);
		root.dataset.hasBackdrop = hasBackdrop ? "true" : "false";
		var themeColorMetas = document.querySelectorAll('meta[name="theme-color"]');
		for (var k = 0; k < themeColorMetas.length; k++) {
			themeColorMetas[k].setAttribute("content", resolved["--bg-surface"]);
		}
	} catch (_err) {
		// Keep default stylesheet fallbacks if bootstrap fails.
	}
})();
`;
}
