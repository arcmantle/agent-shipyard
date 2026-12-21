import { afterEach, beforeEach, describe, expect, expectTypeOf, it, vi } from "vitest";
import {
	CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT,
	DESIGN_TOKENS,
	THEME_CHANGED_EVENT,
	THEME_COMMITTED_EVENT,
	THEME_MODE_CHANGED_EVENT,
	applyCachedThemeSync,
	applyExternalCanvasScriptUpdate,
	applyTheme,
	buildDefaultTokens,
	clearAppliedTheme,
	configureThemeEngine,
	formatSizeTokenValue,
	getCurrentTheme,
	getThemeModePreference,
	hasCommittedTheme,
	loadActiveTheme,
	normalizeColorInput,
	parseSizeTokenValue,
	resetThemeEngineForTest,
	resolveThemeMode,
	setThemeModePreference,
	type CanvasScriptExternalUpdateDetail,
	type ColorTokenMeta,
	type DesignTokenGroup,
	type DesignTokenMeta,
	type ParsedSizeTokenValue,
	type SizeTokenMeta,
	type SizeTokenUnit,
	type TextTokenMeta,
	type ThemeApiClient,
	type ThemeItem,
	type ThemeTokenBridgeContext
} from "./index.js";

function makeTheme(overrides: Partial<ThemeItem> = {}): ThemeItem {
	return {
		id: "theme-1",
		name: "Slate Dark",
		slug: "slate-dark",
		baseMode: "dark",
		isSystem: false,
		isActive: true,
		tokens: {
			"--bg-canvas": "#0f141d",
			"--bg-surface": "#1b2433",
			"--bg-elevated": "#243145",
			"--bg-hover": "#2e3d55",
			"--bg-active": "#1b314e",
			"--text-primary": "#edf2f8",
			"--text-secondary": "#9aaac0",
			"--text-muted": "#7b8ea9",
			"--accent": "#2e70e5",
			"--accent-hover": "#4285f4",
			"--accent-soft": "rgba(108, 180, 255, 0.16)",
			"--success": "#6ee7a8",
			"--warning": "#f3cb74",
			"--danger": "#ff9b91",
			"--border-subtle": "#202b3c",
			"--border-strong": "#4d6280"
		},
		backgroundMode: "none",
		backgroundImageId: null,
		backgroundImageUrl: null,
		canvasScriptId: null,
		canvasScriptName: null,
		canvasScriptSource: null,
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14,
		...overrides
	};
}

function mockMatchMedia(prefersDark: boolean) {
	const listeners = new Set<(event: MediaQueryListEvent) => void>();
	const mql = {
		matches: prefersDark,
		media: "(prefers-color-scheme: dark)",
		onchange: null,
		addEventListener: (_type: string, listener: (event: MediaQueryListEvent) => void) => {
			listeners.add(listener);
		},
		removeEventListener: (_type: string, listener: (event: MediaQueryListEvent) => void) => {
			listeners.delete(listener);
		},
		addListener: () => {},
		removeListener: () => {},
		dispatchEvent: () => true
	} as unknown as MediaQueryList;

	const spy = vi.spyOn(window, "matchMedia").mockReturnValue(mql);
	return {
		mql,
		spy,
		trigger(nextDark: boolean) {
			(mql as { matches: boolean }).matches = nextDark;
			for (const listener of listeners) {
				listener({ matches: nextDark, media: mql.media } as MediaQueryListEvent);
			}
		}
	};
}

describe("theme-engine", () => {
	beforeEach(() => {
		localStorage.clear();
		resetThemeEngineForTest();
	});

	afterEach(() => {
		vi.restoreAllMocks();
		clearAppliedTheme();
		resetThemeEngineForTest();
		localStorage.clear();
	});

	it("resolves system, light, and dark mode preferences and updates document state", () => {
		const media = mockMatchMedia(true);
		const events: Array<{ preference: string; resolved: string }> = [];
		const onMode = (event: Event) => {
			events.push((event as CustomEvent<{ preference: string; resolved: string }>).detail);
		};
		window.addEventListener(THEME_MODE_CHANGED_EVENT, onMode);

		expect(resolveThemeMode("system")).toBe("dark");
		expect(resolveThemeMode("light")).toBe("light");
		expect(resolveThemeMode("dark")).toBe("dark");

		const resolved = setThemeModePreference("system");
		expect(resolved).toBe("dark");
		expect(getThemeModePreference()).toBe("system");
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.themeMode).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("system");
		expect(document.documentElement.style.colorScheme).toBe("dark");

		media.trigger(false);
		expect(document.documentElement.dataset.theme).toBe("light");
		expect(document.documentElement.dataset.themeMode).toBe("light");
		expect(events.at(-1)).toEqual({ preference: "system", resolved: "light" });

		setThemeModePreference("dark");
		media.trigger(false);
		expect(document.documentElement.dataset.theme).toBe("dark");

		window.removeEventListener(THEME_MODE_CHANGED_EVENT, onMode);
	});

	it("applies DESIGN_TOKENS, computes frosted glass backdrop metrics, invokes tokenBridge, and clears managed properties", () => {
		const bridgeCalls: ThemeTokenBridgeContext[] = [];
		configureThemeEngine({
			tokenBridge(context) {
				bridgeCalls.push(context);
				context.root.style.setProperty("--app-surface", context.surfaces.effectiveSurface);
				context.root.style.setProperty("--app-accent", context.tokens["--accent"] ?? "");
				return ["--app-surface", "--app-accent"];
			}
		});

		const changedEvents: ThemeItem[] = [];
		const committedEvents: ThemeItem[] = [];
		const onChanged = (e: Event) => changedEvents.push((e as CustomEvent<ThemeItem>).detail);
		const onCommitted = (e: Event) => committedEvents.push((e as CustomEvent<ThemeItem>).detail);
		window.addEventListener(THEME_CHANGED_EVENT, onChanged);
		window.addEventListener(THEME_COMMITTED_EVENT, onCommitted);

		const solidTheme = makeTheme({ backgroundMode: "none" });
		applyTheme(solidTheme);

		const root = document.documentElement;
		expect(DESIGN_TOKENS).toHaveLength(16);
		expect(root.style.getPropertyValue("--bg-base")).toBe("#0f141d");
		expect(root.style.getPropertyValue("--bg-surface")).toBe("#1b2433");
		expect(root.style.getPropertyValue("--surface-backdrop")).toBe("none");
		expect(root.style.getPropertyValue("--app-surface")).toBe("#1b2433");
		expect(root.style.getPropertyValue("--app-accent")).toBe("#2e70e5");
		expect(hasCommittedTheme()).toBe(true);
		expect(changedEvents).toHaveLength(1);
		expect(committedEvents).toHaveLength(1);

		const frostedTheme = makeTheme({
			backgroundMode: "canvas",
			canvasScriptSource: "export function render() {}",
			surfaceOpacity: 0.86,
			surfaceBlurPx: 14
		});
		applyTheme(frostedTheme);

		expect(root.style.getPropertyValue("--bg-canvas")).toBe("color-mix(in srgb, #0f141d 28%, transparent)");
		expect(root.style.getPropertyValue("--bg-surface")).toBe("color-mix(in srgb, #1b2433 86%, transparent)");
		expect(root.style.getPropertyValue("--bg-elevated")).toBe("color-mix(in srgb, #243145 92%, transparent)");
		expect(root.style.getPropertyValue("--surface-backdrop")).toBe("blur(14px)");
		expect(root.style.getPropertyValue("--app-surface")).toBe("color-mix(in srgb, #1b2433 86%, transparent)");
		expect(bridgeCalls.at(-1)?.hasBackdrop).toBe(true);

		clearAppliedTheme();
		expect(getCurrentTheme()).toBeNull();
		expect(hasCommittedTheme()).toBe(false);
		expect(root.style.getPropertyValue("--bg-surface")).toBe("");
		expect(root.style.getPropertyValue("--surface-backdrop")).toBe("");
		expect(root.style.getPropertyValue("--app-surface")).toBe("");
		expect(root.style.getPropertyValue("--app-accent")).toBe("");

		window.removeEventListener(THEME_CHANGED_EVENT, onChanged);
		window.removeEventListener(THEME_COMMITTED_EVENT, onCommitted);
	});

	it("synchronously restores cached theme from localStorage and loads active theme without clobbering active user preview", async () => {
		const cached = makeTheme({ id: "cached-1", name: "Cached Light", baseMode: "light" });
		applyTheme(cached);
		clearAppliedTheme();

		const restored = applyCachedThemeSync();
		expect(restored?.id).toBe("cached-1");
		expect(document.documentElement.dataset.themeMode).toBe("light");
		expect(hasCommittedTheme()).toBe(false);

		const serverTheme = makeTheme({ id: "server-1", name: "Server Dark", baseMode: "dark" });
		let resolveFetch!: (theme: ThemeItem) => void;
		const apiClient = {
			getActiveTheme: vi.fn(
				() =>
					new Promise<ThemeItem>((resolve) => {
						resolveFetch = resolve;
					})
			)
		} as unknown as ThemeApiClient;

		configureThemeEngine({ apiClient });
		const pendingLoad = loadActiveTheme();

		const previewTheme = makeTheme({ id: "preview-1", name: "Preview Light", baseMode: "light" });
		applyTheme(previewTheme, { persistCache: false, isPreview: true });

		resolveFetch(serverTheme);
		const loaded = await pendingLoad;

		expect(loaded?.id).toBe("server-1");
		expect(getCurrentTheme()?.id).toBe("preview-1");
		expect(hasCommittedTheme()).toBe(true);
		const cachedAfter = JSON.parse(localStorage.getItem("theme-studio.activeTheme.v1") ?? "null") as ThemeItem | null;
		expect(cachedAfter?.id).toBe("server-1");
	});

	it("falls back to mode preference when cache is empty and normalizes color inputs", () => {
		mockMatchMedia(true);
		setThemeModePreference("system");
		clearAppliedTheme();

		const restored = applyCachedThemeSync();
		expect(restored).toBeNull();
		expect(document.documentElement.dataset.themeMode).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("system");
		expect(normalizeColorInput("#abc")).toBe("#aabbcc");
		expect(normalizeColorInput("#123456")).toBe("#123456");
		expect(normalizeColorInput("invalid", "#112233")).toBe("#112233");
	});

	it("applies stored system preference on applyCachedThemeSync and dispatches external canvas script updates", () => {
		const media = mockMatchMedia(true);
		const cachedLight = makeTheme({
			id: "cached-light",
			baseMode: "light",
			backgroundMode: "canvas",
			canvasScriptId: "sc-1",
			canvasScriptSource: "export function render() {}"
		});
		localStorage.setItem("theme-studio.activeTheme.v1", JSON.stringify(cachedLight));
		localStorage.setItem("theme-studio.mode.v1", "system");

		const restored = applyCachedThemeSync();
		expect(restored?.id).toBe("cached-light");
		expect(document.documentElement.dataset.themePreference).toBe("system");
		expect(document.documentElement.dataset.themeMode).toBe("dark");

		media.trigger(false);
		expect(document.documentElement.dataset.themeMode).toBe("light");

		const extEvents: CanvasScriptExternalUpdateDetail[] = [];
		const onExt = (e: Event) => extEvents.push((e as CustomEvent<CanvasScriptExternalUpdateDetail>).detail);
		window.addEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, onExt);

		applyExternalCanvasScriptUpdate("sc-1", "export function render() { /* updated */ }");
		expect(getCurrentTheme()?.canvasScriptSource).toBe("export function render() { /* updated */ }");
		expect(extEvents).toEqual([{ scriptId: "sc-1", sourceTs: "export function render() { /* updated */ }" }]);

		window.removeEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, onExt);
	});

	it("discriminates DesignTokenMeta by kind across color, text, and size tokens with extensible groups", () => {
		for (const token of DESIGN_TOKENS) {
			expect(token.kind === "color" || token.kind === "text").toBe(true);
			expect("isColor" in token).toBe(false);
		}

		const textKeys = DESIGN_TOKENS.filter((token) => token.kind === "text").map((token) => token.key);
		expect(textKeys).toEqual(["--accent-soft", "--border-subtle", "--border-strong"]);
		expect(DESIGN_TOKENS.filter((token) => token.kind === "color")).toHaveLength(13);

		expectTypeOf<DesignTokenMeta>().toEqualTypeOf<ColorTokenMeta | TextTokenMeta | SizeTokenMeta>();
		expectTypeOf<SizeTokenUnit>().toEqualTypeOf<"px" | "rem" | "em" | "%" | "">();
		expectTypeOf<DesignTokenGroup>().toEqualTypeOf<
			"Surfaces" | "Text" | "Accent & Status" | "Borders" | "Sizing" | "Typography" | "Layout"
		>();

		const hostTokens: readonly DesignTokenMeta[] = [
			{ key: "--host-brand", label: "Brand", group: "Accent & Status", kind: "color" },
			{ key: "--host-shadow", label: "Shadow", group: "Host Custom Group", kind: "text" },
			{
				key: "--radius-md",
				label: "Medium Radius",
				group: "Sizing",
				kind: "size",
				min: 0,
				max: 24,
				step: 1,
				unit: "px",
				default: 8
			},
			{
				key: "--space-card",
				label: "Card Spacing",
				group: "Layout",
				kind: "size",
				min: 0,
				max: 4,
				step: 0.25,
				unit: "rem",
				default: "calc(var(--grid-unit) * 2)"
			},
			{
				key: "--line-height-base",
				label: "Base Line Height",
				group: "Typography",
				kind: "size",
				min: 1,
				max: 2,
				step: 0.05,
				unit: ""
			}
		];

		for (const meta of hostTokens) {
			switch (meta.kind) {
				case "color":
					expectTypeOf(meta).toEqualTypeOf<ColorTokenMeta>();
					break;
				case "text":
					expectTypeOf(meta).toEqualTypeOf<TextTokenMeta>();
					break;
				case "size":
					expectTypeOf(meta).toEqualTypeOf<SizeTokenMeta>();
					expectTypeOf(meta.min).toBeNumber();
					expectTypeOf(meta.max).toBeNumber();
					expectTypeOf(meta.step).toBeNumber();
					expectTypeOf(meta.unit).toEqualTypeOf<SizeTokenUnit>();
					expectTypeOf(meta.default).toEqualTypeOf<number | string | undefined>();
					break;
			}
		}
	});

	it("applies configured defaultTokens fallbacks for missing or empty theme tokens and exposes them to ThemeTokenBridge", () => {
		const bridgeTokens: Record<string, string>[] = [];
		configureThemeEngine({
			defaultTokens: {
				"--radius-md": "8px",
				"--space-card": "calc(var(--grid-unit) * 2)",
				"--empty-default": "",
				"--blank-default": "   ",
				"not-a-var": "12px"
			},
			tokenBridge(context) {
				bridgeTokens.push({ ...context.tokens });
			}
		});

		const theme = makeTheme({
			tokens: {
				"--space-card": ""
			}
		});
		applyTheme(theme);

		const root = document.documentElement;
		expect(root.style.getPropertyValue("--radius-md")).toBe("8px");
		expect(root.style.getPropertyValue("--space-card")).toBe("calc(var(--grid-unit) * 2)");
		expect(root.style.getPropertyValue("--bg-canvas")).toBe("#0f141d");
		expect(root.style.getPropertyValue("--empty-default")).toBe("");
		expect(root.style.getPropertyValue("--blank-default")).toBe("");
		expect(root.style.getPropertyValue("not-a-var")).toBe("");

		expect(bridgeTokens).toHaveLength(1);
		expect(bridgeTokens[0]["--radius-md"]).toBe("8px");
		expect(bridgeTokens[0]["--space-card"]).toBe("calc(var(--grid-unit) * 2)");
		expect(bridgeTokens[0]["--bg-canvas"]).toBe("#0f141d");
		expect("--empty-default" in bridgeTokens[0]).toBe(false);
		expect("--blank-default" in bridgeTokens[0]).toBe(false);
		expect("not-a-var" in bridgeTokens[0]).toBe(false);
	});

	it("lets explicit theme.tokens override defaultTokens while allowing defaultTokens to override built-in defaults", () => {
		const bridgeTokens: Record<string, string>[] = [];
		configureThemeEngine({
			defaultTokens: {
				"--radius-md": "8px",
				"--accent": "#112233",
				"--border-subtle": "#334455"
			},
			tokenBridge(context) {
				bridgeTokens.push({ ...context.tokens });
			}
		});

		applyTheme(
			makeTheme({
				tokens: {
					"--radius-md": "16px",
					"--accent": "#abcdef",
					"--border-subtle": "   "
				}
			})
		);

		const root = document.documentElement;
		expect(root.style.getPropertyValue("--radius-md")).toBe("16px");
		expect(root.style.getPropertyValue("--accent")).toBe("#abcdef");
		expect(root.style.getPropertyValue("--border-subtle")).toBe("#334455");
		expect(root.style.getPropertyValue("--bg-surface")).toBe("#1b2433");

		expect(bridgeTokens).toHaveLength(1);
		expect(bridgeTokens[0]["--radius-md"]).toBe("16px");
		expect(bridgeTokens[0]["--accent"]).toBe("#abcdef");
		expect(bridgeTokens[0]["--border-subtle"]).toBe("#334455");
		expect(bridgeTokens[0]["--bg-surface"]).toBe("#1b2433");
	});

	it("removes applied defaultTokens in clearAppliedTheme and clears configured defaultTokens in resetThemeEngineForTest", () => {
		configureThemeEngine({
			defaultTokens: {
				"--radius-md": "8px",
				"--space-sm": "4px"
			}
		});

		const baseTheme = makeTheme({ tokens: {} });
		applyTheme(baseTheme);

		const root = document.documentElement;
		expect(root.style.getPropertyValue("--radius-md")).toBe("8px");
		expect(root.style.getPropertyValue("--space-sm")).toBe("4px");

		configureThemeEngine({ defaultTokens: { "--radius-md": "10px" } });
		applyTheme(baseTheme);
		expect(root.style.getPropertyValue("--radius-md")).toBe("10px");
		expect(root.style.getPropertyValue("--space-sm")).toBe("");

		configureThemeEngine({ defaultTokens: null });
		applyTheme(baseTheme);
		expect(root.style.getPropertyValue("--radius-md")).toBe("");

		configureThemeEngine({ defaultTokens: { "--radius-md": "10px" } });
		applyTheme(baseTheme);
		expect(root.style.getPropertyValue("--radius-md")).toBe("10px");

		clearAppliedTheme();
		expect(root.style.getPropertyValue("--radius-md")).toBe("");

		// Configured defaultTokens still apply after clearAppliedTheme until reset or cleared.
		applyTheme(baseTheme);
		expect(root.style.getPropertyValue("--radius-md")).toBe("10px");

		resetThemeEngineForTest();
		expect(root.style.getPropertyValue("--radius-md")).toBe("");

		applyTheme(baseTheme);
		expect(root.style.getPropertyValue("--radius-md")).toBe("");
	});

	it("parses plain numeric size values with matching unit, bare numbers, unitless scales, and clamping", () => {
		const pxMeta: SizeTokenMeta = {
			key: "--radius-md",
			label: "Medium Radius",
			group: "Sizing",
			kind: "size",
			min: 0,
			max: 24,
			step: 1,
			unit: "px",
			default: 8
		};
		const unitlessMeta: SizeTokenMeta = {
			key: "--line-height",
			label: "Line Height",
			group: "Typography",
			kind: "size",
			min: 1,
			max: 2,
			step: 0.05,
			unit: "",
			default: 1.5
		};

		expectTypeOf(parseSizeTokenValue("8px", pxMeta)).toEqualTypeOf<ParsedSizeTokenValue>();
		expect(parseSizeTokenValue("8px", pxMeta)).toEqual({ numeric: 8, isExpression: false, isValid: true });
		expect(parseSizeTokenValue(" 12 ", pxMeta)).toEqual({ numeric: 12, isExpression: false, isValid: true });
		expect(parseSizeTokenValue("40px", pxMeta)).toEqual({ numeric: 24, isExpression: false, isValid: true });
		expect(parseSizeTokenValue("-6px", pxMeta)).toEqual({ numeric: 0, isExpression: false, isValid: true });
		expect(parseSizeTokenValue("1.25", unitlessMeta)).toEqual({ numeric: 1.25, isExpression: false, isValid: true });
	});

	it("treats arbitrary CSS expressions and mismatched units as valid expressions with clamped fallback numeric", () => {
		const pxMeta: SizeTokenMeta = {
			key: "--radius-md",
			label: "Medium Radius",
			group: "Sizing",
			kind: "size",
			min: 0,
			max: 24,
			step: 1,
			unit: "px",
			default: 8
		};
		const clampedDefaultMeta: SizeTokenMeta = {
			key: "--space-card",
			label: "Card Spacing",
			group: "Layout",
			kind: "size",
			min: 4,
			max: 16,
			step: 1,
			unit: "px",
			default: 32
		};
		const exprDefaultMeta: SizeTokenMeta = {
			key: "--space-grid",
			label: "Grid Spacing",
			group: "Layout",
			kind: "size",
			min: 4,
			max: 32,
			step: 2,
			unit: "px",
			default: "calc(var(--grid-unit) * 2)"
		};

		for (const expr of [
			"calc(var(--grid-unit) * 2)",
			"var(--space-base)",
			"clamp(4px, 2vw, 24px)",
			"1.5rem",
			"fit-content"
		]) {
			expect(parseSizeTokenValue(expr, pxMeta)).toEqual({ numeric: 8, isExpression: true, isValid: true });
		}

		expect(parseSizeTokenValue("var(--custom-space)", clampedDefaultMeta)).toEqual({
			numeric: 16,
			isExpression: true,
			isValid: true
		});
		expect(parseSizeTokenValue("min(10vw, 20px)", exprDefaultMeta)).toEqual({
			numeric: 4,
			isExpression: true,
			isValid: true
		});
	});

	it("treats missing or empty size values as invalid non-expressions with clamped fallback numeric", () => {
		const withDefault: SizeTokenMeta = {
			key: "--radius-md",
			label: "Medium Radius",
			group: "Sizing",
			kind: "size",
			min: 0,
			max: 24,
			step: 1,
			unit: "px",
			default: "10px"
		};
		const withoutDefault: SizeTokenMeta = {
			key: "--gap-sm",
			label: "Small Gap",
			group: "Layout",
			kind: "size",
			min: 2,
			max: 16,
			step: 1,
			unit: "px"
		};

		expect(parseSizeTokenValue(undefined, withDefault)).toEqual({ numeric: 10, isExpression: false, isValid: false });
		expect(parseSizeTokenValue("", withDefault)).toEqual({ numeric: 10, isExpression: false, isValid: false });
		expect(parseSizeTokenValue("   ", withoutDefault)).toEqual({ numeric: 2, isExpression: false, isValid: false });
	});

	it("formats size token values with clamping, step decimal precision rounding, and unit handling", () => {
		const pxMeta: SizeTokenMeta = {
			key: "--radius-md",
			label: "Medium Radius",
			group: "Sizing",
			kind: "size",
			min: 0,
			max: 24,
			step: 1,
			unit: "px"
		};
		const scaleMeta: SizeTokenMeta = {
			key: "--line-height",
			label: "Line Height",
			group: "Typography",
			kind: "size",
			min: 1,
			max: 2,
			step: 0.05,
			unit: ""
		};
		const remMeta: SizeTokenMeta = {
			key: "--space-md",
			label: "Medium Space",
			group: "Layout",
			kind: "size",
			min: 0,
			max: 4,
			step: 0.1,
			unit: "rem"
		};

		expect(formatSizeTokenValue(8, pxMeta)).toBe("8px");
		expect(formatSizeTokenValue(40, pxMeta)).toBe("24px");
		expect(formatSizeTokenValue(-4, pxMeta)).toBe("0px");
		expect(formatSizeTokenValue(1.1 + 0.05, scaleMeta)).toBe("1.15");
		expect(formatSizeTokenValue(1.1000000000000001, scaleMeta)).toBe("1.1");
		expect(formatSizeTokenValue(0.1 + 0.2, remMeta)).toBe("0.3rem");
		expect(formatSizeTokenValue(Number.NaN, scaleMeta)).toBe("1");
	});

	it("builds default token maps from DesignTokenMeta entries without shipping built-in sizing presets", () => {
		const hostTokens: readonly DesignTokenMeta[] = [
			{ key: "--host-brand", label: "Brand", group: "Accent & Status", kind: "color" },
			{ key: "--host-shadow", label: "Shadow", group: "Borders", kind: "text" },
			{
				key: "--radius-md",
				label: "Medium Radius",
				group: "Sizing",
				kind: "size",
				min: 0,
				max: 24,
				step: 1,
				unit: "px",
				default: 8
			},
			{
				key: "--line-height",
				label: "Line Height",
				group: "Typography",
				kind: "size",
				min: 1,
				max: 2,
				step: 0.05,
				unit: "",
				default: 1.1 + 0.05
			},
			{
				key: "--space-card",
				label: "Card Spacing",
				group: "Layout",
				kind: "size",
				min: 0,
				max: 4,
				step: 0.25,
				unit: "rem",
				default: "calc(var(--grid-unit) * 2)"
			},
			{
				key: "--gap-optional",
				label: "Optional Gap",
				group: "Layout",
				kind: "size",
				min: 0,
				max: 32,
				step: 2,
				unit: "px"
			},
			{
				key: "--gap-blank",
				label: "Blank Default Gap",
				group: "Layout",
				kind: "size",
				min: 0,
				max: 32,
				step: 2,
				unit: "px",
				default: "   "
			}
		];

		expect(buildDefaultTokens(hostTokens)).toEqual({
			"--radius-md": "8px",
			"--line-height": "1.15",
			"--space-card": "calc(var(--grid-unit) * 2)"
		});
		expect(buildDefaultTokens(DESIGN_TOKENS)).toEqual({});
	});
});
