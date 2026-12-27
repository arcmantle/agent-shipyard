import { backgroundModeUsesCanvas, backgroundModeUsesImage } from "./backgrounds.js";
import { createHttpThemeApiClient } from "./theme-api.js";
import type {
	FrostedSurfaceMetrics,
	ThemeApiClient,
	ThemeBaseMode,
	ThemeEngineConfig,
	ThemeItem,
	ThemeModeChangedDetail,
	ThemeModePreference,
	ThemeTokenBridge
} from "./types.js";

export type DesignTokenGroup =
	| "Surfaces"
	| "Text"
	| "Accent & Status"
	| "Borders"
	| "Sizing"
	| "Typography"
	| "Layout";

export type SizeTokenUnit = "px" | "rem" | "em" | "%" | "";

export interface ColorTokenMeta {
	readonly key: string;
	readonly label: string;
	readonly group: DesignTokenGroup | (string & {});
	readonly kind: "color";
}

export interface TextTokenMeta {
	readonly key: string;
	readonly label: string;
	readonly group: DesignTokenGroup | (string & {});
	readonly kind: "text";
}

export interface SizeTokenMeta {
	readonly key: string;
	readonly label: string;
	readonly group: DesignTokenGroup | (string & {});
	readonly kind: "size";
	readonly min: number;
	readonly max: number;
	readonly step: number;
	readonly unit: SizeTokenUnit;
	readonly default?: number | string;
}

export type DesignTokenMeta = ColorTokenMeta | TextTokenMeta | SizeTokenMeta;

export interface ParsedSizeTokenValue {
	readonly numeric: number;
	readonly isExpression: boolean;
	readonly isValid: boolean;
}

export const DESIGN_TOKENS: readonly DesignTokenMeta[] = [
	{ key: "--bg-canvas", label: "Canvas Background", group: "Surfaces", kind: "color" },
	{ key: "--bg-surface", label: "Surface / Sidebar", group: "Surfaces", kind: "color" },
	{ key: "--bg-elevated", label: "Elevated Controls", group: "Surfaces", kind: "color" },
	{ key: "--bg-hover", label: "Hover Fill", group: "Surfaces", kind: "color" },
	{ key: "--bg-active", label: "Active / Selected", group: "Surfaces", kind: "color" },

	{ key: "--text-primary", label: "Primary Text", group: "Text", kind: "color" },
	{ key: "--text-secondary", label: "Secondary Text", group: "Text", kind: "color" },
	{ key: "--text-muted", label: "Muted Text", group: "Text", kind: "color" },

	{ key: "--accent", label: "Primary Accent", group: "Accent & Status", kind: "color" },
	{ key: "--accent-hover", label: "Accent Hover", group: "Accent & Status", kind: "color" },
	{ key: "--accent-soft", label: "Accent Soft Tint", group: "Accent & Status", kind: "text" },
	{ key: "--success", label: "Success", group: "Accent & Status", kind: "color" },
	{ key: "--warning", label: "Warning", group: "Accent & Status", kind: "color" },
	{ key: "--danger", label: "Danger", group: "Accent & Status", kind: "color" },

	{ key: "--border-subtle", label: "Subtle Border", group: "Borders", kind: "text" },
	{ key: "--border-strong", label: "Strong Border", group: "Borders", kind: "text" }
];

export const DEFAULT_LIGHT_TOKENS: Readonly<Record<string, string>> = {
	"--bg-canvas": "#f0f4f9",
	"--bg-surface": "#ffffff",
	"--bg-elevated": "#f6f9fc",
	"--bg-hover": "#e8eff8",
	"--bg-active": "#e2edfc",
	"--text-primary": "#0f1c2e",
	"--text-secondary": "#465870",
	"--text-muted": "#556882",
	"--accent": "#8a6410",
	"--accent-hover": "#755309",
	"--accent-soft": "rgba(138, 100, 16, 0.14)",
	"--success": "#186342",
	"--warning": "#85550e",
	"--danger": "#b42b2b",
	"--border-subtle": "#dfe7f1",
	"--border-strong": "#94a7c0"
};

export const DEFAULT_DARK_TOKENS: Readonly<Record<string, string>> = {
	"--bg-canvas": "#0f141d",
	"--bg-surface": "#1b2433",
	"--bg-elevated": "#243145",
	"--bg-hover": "#2e3d55",
	"--bg-active": "#1b314e",
	"--text-primary": "#edf2f8",
	"--text-secondary": "#9aaac0",
	"--text-muted": "#7b8ea9",
	"--accent": "#d6ad4f",
	"--accent-hover": "#e8c46a",
	"--accent-soft": "rgba(214, 173, 79, 0.16)",
	"--success": "#6ee7a8",
	"--warning": "#f3cb74",
	"--danger": "#ff9b91",
	"--border-subtle": "#202b3c",
	"--border-strong": "#4d6280"
};

export const THEME_CHANGED_EVENT = "theme-studio:theme-changed";
export const THEME_COMMITTED_EVENT = "theme-studio:theme-committed";
export const THEME_MODE_CHANGED_EVENT = "theme-studio:mode-changed";
export const CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT = "theme-studio:canvas-script-external-update";

const DEFAULT_CACHE_KEY = "theme-studio.activeTheme.v1";
const DEFAULT_MODE_KEY = "theme-studio.mode.v1";

const CORE_MANAGED_PROPERTIES = [
	"--bg-base",
	"--bg-canvas",
	"--bg-surface",
	"--bg-elevated",
	"--bg-hover",
	"--bg-active",
	"--text-primary",
	"--text-secondary",
	"--text-muted",
	"--accent",
	"--accent-hover",
	"--accent-soft",
	"--success",
	"--warning",
	"--danger",
	"--border-subtle",
	"--border-strong",
	"--surface-backdrop"
] as const;

let cacheStorageKey = DEFAULT_CACHE_KEY;
let modeStorageKey = DEFAULT_MODE_KEY;
let apiClient: ThemeApiClient = createHttpThemeApiClient();
let tokenBridge: ThemeTokenBridge | null = null;
let defaultTokens: Record<string, string> = {};
let onModeApplied: ((mode: ThemeBaseMode, preference: ThemeModePreference) => void) | null = null;

let currentTheme: ThemeItem | null = null;
let committedThemeApplied = false;
let activeUserPreview = false;
let committedGeneration = 0;
let modePreference: ThemeModePreference = "system";

const appliedCustomTokenKeys = new Set<string>();
const appliedBridgeKeys = new Set<string>();

let systemMediaQuery: MediaQueryList | null = null;
const handleSystemColorSchemeChange = (): void => {
	if (modePreference !== "system") {
		return;
	}
	const resolved = resolveThemeMode("system");
	applyDocumentModeAttributes(resolved, "system");
	onModeApplied?.(resolved, "system");
	dispatchModeChanged("system", resolved);
};

function detachSystemMediaListener(): void {
	if (systemMediaQuery) {
		systemMediaQuery.removeEventListener("change", handleSystemColorSchemeChange);
		systemMediaQuery = null;
	}
}

function attachSystemMediaListener(): void {
	detachSystemMediaListener();
	if (typeof window === "undefined" || typeof window.matchMedia !== "function") {
		return;
	}
	systemMediaQuery = window.matchMedia("(prefers-color-scheme: dark)");
	systemMediaQuery.addEventListener("change", handleSystemColorSchemeChange);
}

function readStorage(key: string): string | null {
	try {
		return globalThis.localStorage?.getItem(key) ?? null;
	} catch {
		return null;
	}
}

function writeStorage(key: string, value: string): void {
	try {
		globalThis.localStorage?.setItem(key, value);
	} catch {
		// Ignore unavailable storage or quota errors.
	}
}

function applyDocumentModeAttributes(resolved: ThemeBaseMode, preference?: ThemeModePreference): void {
	if (typeof document === "undefined") {
		return;
	}
	const root = document.documentElement;
	root.dataset.theme = resolved;
	root.dataset.themeMode = resolved;
	if (preference) {
		root.dataset.themePreference = preference;
	}
	root.style.colorScheme = resolved;
}

function dispatchModeChanged(preference: ThemeModePreference, resolved: ThemeBaseMode): void {
	if (typeof window === "undefined") {
		return;
	}
	window.dispatchEvent(
		new CustomEvent<ThemeModeChangedDetail>(THEME_MODE_CHANGED_EVENT, {
			detail: { preference, resolved }
		})
	);
}

export function resolveThemeMode(preference: ThemeModePreference): ThemeBaseMode {
	if (preference === "light" || preference === "dark") {
		return preference;
	}
	if (typeof window !== "undefined" && typeof window.matchMedia === "function") {
		return window.matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light";
	}
	return "light";
}

export function getThemeModePreference(): ThemeModePreference {
	const stored = readStorage(modeStorageKey);
	if (stored === "light" || stored === "dark" || stored === "system") {
		modePreference = stored;
	}
	return modePreference;
}

export function setThemeModePreference(
	preference: ThemeModePreference,
	options?: { persist?: boolean }
): ThemeBaseMode {
	modePreference = preference;
	if (options?.persist !== false) {
		writeStorage(modeStorageKey, preference);
	}
	if (preference === "system") {
		attachSystemMediaListener();
	} else {
		detachSystemMediaListener();
	}
	const resolved = resolveThemeMode(preference);
	applyDocumentModeAttributes(resolved, preference);
	onModeApplied?.(resolved, preference);
	dispatchModeChanged(preference, resolved);
	return resolved;
}

function hasNonEmptyValue(value: unknown): value is string {
	return typeof value === "string" && value.trim().length > 0;
}

function normalizeDefaultTokens(tokens: Readonly<Record<string, string>> | null): Record<string, string> {
	const normalized: Record<string, string> = {};
	if (!tokens) {
		return normalized;
	}
	for (const [key, value] of Object.entries(tokens)) {
		if (key.startsWith("--") && hasNonEmptyValue(value)) {
			normalized[key] = value;
		}
	}
	return normalized;
}

export function configureThemeEngine(config: ThemeEngineConfig): void {
	if (config.apiClient !== undefined) {
		apiClient = config.apiClient ?? createHttpThemeApiClient();
	}
	if (config.tokenBridge !== undefined) {
		tokenBridge = config.tokenBridge;
	}
	if (config.defaultTokens !== undefined) {
		defaultTokens = normalizeDefaultTokens(config.defaultTokens);
	}
	if (config.cacheStorageKey !== undefined) {
		cacheStorageKey = config.cacheStorageKey;
	}
	if (config.modeStorageKey !== undefined) {
		modeStorageKey = config.modeStorageKey;
	}
	if (config.onModeApplied !== undefined) {
		onModeApplied = config.onModeApplied;
	}
}

export function setThemeApiClient(client: ThemeApiClient): void {
	apiClient = client;
}

export function getThemeApiClient(): ThemeApiClient {
	return apiClient;
}

export function setTokenBridge(bridge: ThemeTokenBridge | null): void {
	tokenBridge = bridge;
}

export function getCurrentTheme(): ThemeItem | null {
	return currentTheme;
}

export function hasCommittedTheme(): boolean {
	return committedThemeApplied;
}

export function persistCachedTheme(theme: ThemeItem): void {
	writeStorage(cacheStorageKey, JSON.stringify(theme));
}

export function computeFrostedSurfaceMetrics(
	theme: ThemeItem,
	resolvedTokens: Record<string, string>
): FrostedSurfaceMetrics {
	const hasBackdrop =
		(backgroundModeUsesImage(theme.backgroundMode) && Boolean(theme.backgroundImageUrl)) ||
		(backgroundModeUsesCanvas(theme.backgroundMode) && Boolean(theme.canvasScriptSource));

	const surfacePct = Math.round(Math.min(1, Math.max(0.35, theme.surfaceOpacity ?? 0.86)) * 100);
	const canvasPct = Math.max(8, Math.min(45, Math.round((surfacePct - 35) * 0.55)));
	const elevatedPct = Math.min(94, surfacePct + 6);
	const chromePct = Math.min(95, surfacePct + 12);
	const subtlePct = Math.max(46, surfacePct - 6);
	const inputPct = Math.min(92, surfacePct + 4);

	const rawCanvas = resolvedTokens["--bg-canvas"];
	const rawSurface = resolvedTokens["--bg-surface"];
	const rawElevated = resolvedTokens["--bg-elevated"];

	const effectiveCanvas = hasBackdrop
		? `color-mix(in srgb, ${rawCanvas} ${canvasPct}%, transparent)`
		: rawCanvas;
	const effectiveSurface = hasBackdrop
		? `color-mix(in srgb, ${rawSurface} ${surfacePct}%, transparent)`
		: rawSurface;
	const effectiveElevated = hasBackdrop
		? `color-mix(in srgb, ${rawElevated} ${elevatedPct}%, transparent)`
		: rawElevated;
	const surfaceBackdrop =
		hasBackdrop && (theme.surfaceBlurPx ?? 0) > 0 ? `blur(${theme.surfaceBlurPx}px)` : "none";

	return {
		hasBackdrop,
		surfacePct,
		canvasPct,
		elevatedPct,
		chromePct,
		subtlePct,
		inputPct,
		effectiveCanvas,
		effectiveSurface,
		effectiveElevated,
		surfaceBackdrop
	};
}

export function clearAppliedTheme(): void {
	committedGeneration++;
	currentTheme = null;
	committedThemeApplied = false;
	activeUserPreview = false;
	if (typeof document === "undefined") {
		return;
	}

	const root = document.documentElement;
	delete root.dataset.theme;
	delete root.dataset.themeMode;
	delete root.dataset.themePreference;
	root.style.colorScheme = "";

	for (const key of appliedCustomTokenKeys) {
		root.style.removeProperty(key);
	}
	appliedCustomTokenKeys.clear();

	for (const key of appliedBridgeKeys) {
		root.style.removeProperty(key);
	}
	appliedBridgeKeys.clear();

	for (const key of CORE_MANAGED_PROPERTIES) {
		root.style.removeProperty(key);
	}
}

export interface ApplyThemeOptions {
	persistCache?: boolean;
	isPreview?: boolean;
	fromCache?: boolean;
	modeOverride?: ThemeModePreference;
}

export function applyTheme(theme: ThemeItem, options?: ApplyThemeOptions): void {
	const isPreview = Boolean(options?.isPreview);
	const fromCache = Boolean(options?.fromCache);
	currentTheme = theme;
	if (!isPreview && !fromCache) {
		committedGeneration++;
		committedThemeApplied = true;
		activeUserPreview = false;
	} else if (isPreview && !fromCache) {
		activeUserPreview = true;
	}
	if (typeof document === "undefined") {
		return;
	}

	const root = document.documentElement;
	const modeOverride = options?.modeOverride;
	const mode: ThemeBaseMode = modeOverride
		? resolveThemeMode(modeOverride)
		: theme.baseMode === "light"
			? "light"
			: "dark";

	if (modeOverride) {
		modePreference = modeOverride;
		if (modeOverride === "system") {
			attachSystemMediaListener();
		} else {
			detachSystemMediaListener();
		}
	} else if (!isPreview && !fromCache) {
		modePreference = mode;
		detachSystemMediaListener();
	}

	applyDocumentModeAttributes(mode, modeOverride ?? (fromCache ? mode : undefined));
	onModeApplied?.(mode, modeOverride ?? mode);

	const defaults = mode === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS;
	const rawTokens = theme.tokens ?? {};
	const resolvedTokens: Record<string, string> = {};
	for (const meta of DESIGN_TOKENS) {
		const rawValue = rawTokens[meta.key];
		resolvedTokens[meta.key] =
			(hasNonEmptyValue(rawValue) ? rawValue : undefined) ??
			defaultTokens[meta.key] ??
			defaults[meta.key];
	}
	for (const [key, value] of Object.entries(defaultTokens)) {
		if (!(key in resolvedTokens)) {
			resolvedTokens[key] = value;
		}
	}
	for (const [key, value] of Object.entries(rawTokens)) {
		if (!key.startsWith("--")) {
			continue;
		}
		if (key in resolvedTokens) {
			if (hasNonEmptyValue(value)) {
				resolvedTokens[key] = value;
			}
		} else {
			resolvedTokens[key] = value;
		}
	}

	const surfaces = computeFrostedSurfaceMetrics(theme, resolvedTokens);

	root.style.setProperty("--bg-base", resolvedTokens["--bg-canvas"]);

	for (const previousKey of appliedCustomTokenKeys) {
		if (!(previousKey in resolvedTokens)) {
			root.style.removeProperty(previousKey);
			appliedCustomTokenKeys.delete(previousKey);
		}
	}

	for (const [key, value] of Object.entries(resolvedTokens)) {
		if (!key.startsWith("--")) {
			continue;
		}
		if (key in rawTokens || key in defaultTokens) {
			appliedCustomTokenKeys.add(key);
		}
		if (surfaces.hasBackdrop && key === "--bg-canvas") {
			root.style.setProperty(key, surfaces.effectiveCanvas);
		} else if (surfaces.hasBackdrop && key === "--bg-surface") {
			root.style.setProperty(key, surfaces.effectiveSurface);
		} else if (surfaces.hasBackdrop && key === "--bg-elevated") {
			root.style.setProperty(key, surfaces.effectiveElevated);
		} else {
			root.style.setProperty(key, value);
		}
	}

	root.style.setProperty("--bg-canvas", surfaces.effectiveCanvas);
	root.style.setProperty("--bg-surface", surfaces.effectiveSurface);
	root.style.setProperty("--bg-elevated", surfaces.effectiveElevated);
	root.style.setProperty("--surface-backdrop", surfaces.surfaceBackdrop);

	const previousBridgeKeys = new Set(appliedBridgeKeys);
	appliedBridgeKeys.clear();
	if (tokenBridge) {
		const bridgedKeys = tokenBridge({
			root,
			theme,
			mode,
			hasBackdrop: surfaces.hasBackdrop,
			tokens: resolvedTokens,
			surfaces,
			isPreview,
			fromCache
		});
		if (bridgedKeys) {
			for (const key of bridgedKeys) {
				if (key.startsWith("--")) {
					appliedBridgeKeys.add(key);
					previousBridgeKeys.delete(key);
				}
			}
		}
	}
	for (const staleKey of previousBridgeKeys) {
		root.style.removeProperty(staleKey);
	}

	const metaTheme = document.querySelector<HTMLMetaElement>('meta[name="theme-color"]');
	if (metaTheme) {
		metaTheme.content = resolvedTokens["--bg-canvas"];
	}

	if (options?.persistCache !== false) {
		persistCachedTheme(theme);
	}

	if (typeof window !== "undefined") {
		window.dispatchEvent(new CustomEvent<ThemeItem>(THEME_CHANGED_EVENT, { detail: theme }));
		if (!isPreview && !fromCache) {
			window.dispatchEvent(new CustomEvent<ThemeItem>(THEME_COMMITTED_EVENT, { detail: theme }));
		}
	}
}

export interface CanvasScriptExternalUpdateDetail {
	scriptId: string;
	sourceTs: string;
}

/**
 * Applies the source of a canvas script saved by an external editor. When the active theme uses that script,
 * its backdrop reloads immediately and listeners receive a CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT notification.
 */
export function applyExternalCanvasScriptUpdate(scriptId: string, sourceTs: string): void {
	if (currentTheme?.canvasScriptId === scriptId && currentTheme.canvasScriptSource !== sourceTs) {
		const isCommitted = hasCommittedTheme();
		applyTheme(
			{ ...currentTheme, canvasScriptSource: sourceTs },
			{ persistCache: isCommitted, isPreview: !isCommitted, fromCache: !isCommitted }
		);
	}
	if (typeof window !== "undefined") {
		window.dispatchEvent(
			new CustomEvent<CanvasScriptExternalUpdateDetail>(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, {
				detail: { scriptId, sourceTs }
			})
		);
	}
}

export function applyCachedThemeSync(): ThemeItem | null {
	const storedMode = readStorage(modeStorageKey);
	const storedPreference: ThemeModePreference | undefined =
		storedMode === "system" || storedMode === "light" || storedMode === "dark" ? storedMode : undefined;

	try {
		const raw = readStorage(cacheStorageKey);
		if (raw) {
			const parsed = JSON.parse(raw) as ThemeItem;
			if (parsed && typeof parsed === "object" && typeof parsed.id === "string") {
				applyTheme(parsed, {
					persistCache: false,
					isPreview: true,
					fromCache: true,
					...(storedPreference ? { modeOverride: storedPreference } : {})
				});
				return parsed;
			}
		}
	} catch {
		// Ignore malformed cached payloads and fall back to mode preference.
	}

	const preference = storedPreference ?? getThemeModePreference();
	modePreference = preference;
	const resolved = resolveThemeMode(preference);
	applyDocumentModeAttributes(resolved, preference);
	if (preference === "system") {
		attachSystemMediaListener();
	} else {
		detachSystemMediaListener();
	}
	return null;
}

export async function loadActiveTheme(client?: ThemeApiClient): Promise<ThemeItem | null> {
	const startGeneration = committedGeneration;
	try {
		const active = await (client ?? apiClient).getActiveTheme();
		if (committedGeneration !== startGeneration) {
			return currentTheme;
		}

		if (activeUserPreview) {
			committedGeneration++;
			committedThemeApplied = true;
			persistCachedTheme(active);
			return active;
		}

		applyTheme(active);
		return active;
	} catch {
		return null;
	}
}

export function normalizeColorInput(value: string, fallback = "#000000"): string {
	const trimmed = (value ?? "").trim();
	if (/^#[0-9a-fA-F]{6}$/.test(trimmed)) {
		return trimmed;
	}
	if (/^#[0-9a-fA-F]{3}$/.test(trimmed)) {
		return `#${trimmed[1]}${trimmed[1]}${trimmed[2]}${trimmed[2]}${trimmed[3]}${trimmed[3]}`;
	}
	return fallback;
}

const PLAIN_NUMBER_WITH_SUFFIX_PATTERN = /^([+-]?(?:\d+\.?\d*|\.\d+))(.*)$/;

function clampSizeNumber(value: number, meta: SizeTokenMeta): number {
	const low = Math.min(meta.min, meta.max);
	const high = Math.max(meta.min, meta.max);
	const clamped = Math.min(high, Math.max(low, value));
	return clamped === 0 ? 0 : clamped;
}

function tryParsePlainSizeNumber(trimmed: string, unit: SizeTokenUnit): number | null {
	const match = PLAIN_NUMBER_WITH_SUFFIX_PATTERN.exec(trimmed);
	if (!match) {
		return null;
	}
	const [, rawNumber, suffix] = match;
	if (suffix !== "" && suffix.toLowerCase() !== unit.toLowerCase()) {
		return null;
	}
	const parsed = Number(rawNumber);
	return Number.isFinite(parsed) ? parsed : null;
}

function getFallbackSizeNumeric(meta: SizeTokenMeta): number {
	if (typeof meta.default === "number" && Number.isFinite(meta.default)) {
		return clampSizeNumber(meta.default, meta);
	}
	if (typeof meta.default === "string") {
		const parsedDefault = tryParsePlainSizeNumber(meta.default.trim(), meta.unit);
		if (parsedDefault !== null) {
			return clampSizeNumber(parsedDefault, meta);
		}
	}
	return clampSizeNumber(meta.min, meta);
}

export function parseSizeTokenValue(value: string | undefined, meta: SizeTokenMeta): ParsedSizeTokenValue {
	const fallback = getFallbackSizeNumeric(meta);
	if (value === undefined) {
		return { numeric: fallback, isExpression: false, isValid: false };
	}
	const trimmed = value.trim();
	if (trimmed.length === 0) {
		return { numeric: fallback, isExpression: false, isValid: false };
	}
	const parsed = tryParsePlainSizeNumber(trimmed, meta.unit);
	if (parsed !== null) {
		return { numeric: clampSizeNumber(parsed, meta), isExpression: false, isValid: true };
	}
	return { numeric: fallback, isExpression: true, isValid: true };
}

function getStepDecimalPlaces(step: number): number {
	if (!Number.isFinite(step) || step <= 0) {
		return 0;
	}
	const normalized = step.toString().toLowerCase();
	const expIndex = normalized.indexOf("e");
	if (expIndex !== -1) {
		const mantissa = normalized.slice(0, expIndex);
		const exponent = Number(normalized.slice(expIndex + 1));
		const dotIndex = mantissa.indexOf(".");
		const mantissaDecimals = dotIndex === -1 ? 0 : mantissa.length - dotIndex - 1;
		return Math.max(0, mantissaDecimals - exponent);
	}
	const dotIndex = normalized.indexOf(".");
	return dotIndex === -1 ? 0 : normalized.length - dotIndex - 1;
}

export function formatSizeTokenValue(numericValue: number, meta: SizeTokenMeta): string {
	const safeValue = Number.isNaN(numericValue) ? getFallbackSizeNumeric(meta) : numericValue;
	const clamped = clampSizeNumber(safeValue, meta);
	const decimals = Math.min(20, getStepDecimalPlaces(meta.step));
	const rounded = Number(clamped.toFixed(decimals));
	const normalized = rounded === 0 ? 0 : rounded;
	return `${normalized}${meta.unit}`;
}

export function buildDefaultTokens(tokens: readonly DesignTokenMeta[]): Record<string, string> {
	const result: Record<string, string> = {};
	for (const token of tokens) {
		if (token.kind !== "size" || token.default === undefined) {
			continue;
		}
		if (typeof token.default === "number") {
			if (Number.isFinite(token.default)) {
				result[token.key] = formatSizeTokenValue(token.default, token);
			}
			continue;
		}
		if (hasNonEmptyValue(token.default)) {
			result[token.key] = token.default;
		}
	}
	return result;
}

export function resetThemeEngineForTest(): void {
	detachSystemMediaListener();
	clearAppliedTheme();
	cacheStorageKey = DEFAULT_CACHE_KEY;
	modeStorageKey = DEFAULT_MODE_KEY;
	apiClient = createHttpThemeApiClient();
	tokenBridge = null;
	defaultTokens = {};
	onModeApplied = null;
	modePreference = "system";
	committedGeneration = 0;
}
