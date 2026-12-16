import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	DESIGN_TOKENS,
	THEME_CHANGED_EVENT,
	THEME_COMMITTED_EVENT,
	THEME_MODE_CHANGED_EVENT,
	applyCachedThemeSync,
	applyTheme,
	clearAppliedTheme,
	configureThemeEngine,
	getCurrentTheme,
	getThemeModePreference,
	hasCommittedTheme,
	loadActiveTheme,
	normalizeColorInput,
	resetThemeEngineForTest,
	resolveThemeMode,
	setThemeModePreference,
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

		// User starts previewing a draft theme before server load resolves.
		const previewTheme = makeTheme({ id: "preview-1", name: "Preview Light", baseMode: "light" });
		applyTheme(previewTheme, { persistCache: false, isPreview: true });

		resolveFetch(serverTheme);
		const loaded = await pendingLoad;

		expect(loaded?.id).toBe("server-1");
		// Preview stays active on screen while server theme is persisted to cache.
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

	it("applies stored system preference on applyCachedThemeSync with cached theme and updates data-theme-preference on modeOverride", () => {
		const media = mockMatchMedia(true);
		const cachedLight = makeTheme({ id: "cached-light", baseMode: "light" });
		applyTheme(cachedLight);
		setThemeModePreference("system");
		resetThemeEngineForTest();

		// Re-seed localStorage to simulate a fresh page reload with both keys saved.
		localStorage.setItem("theme-studio.activeTheme.v1", JSON.stringify(cachedLight));
		localStorage.setItem("theme-studio.mode.v1", "system");

		const restored = applyCachedThemeSync();
		expect(restored?.id).toBe("cached-light");
		expect(document.documentElement.dataset.themePreference).toBe("system");
		expect(document.documentElement.dataset.themeMode).toBe("dark");
		expect(document.documentElement.dataset.theme).toBe("dark");

		// Media query listener must be active so OS switch updates document mode immediately.
		media.trigger(false);
		expect(document.documentElement.dataset.themeMode).toBe("light");
		expect(document.documentElement.dataset.theme).toBe("light");

		// applyTheme with explicit modeOverride updates data-theme-preference directly.
		applyTheme(cachedLight, { modeOverride: "dark", persistCache: false });
		expect(document.documentElement.dataset.themePreference).toBe("dark");
		expect(document.documentElement.dataset.themeMode).toBe("dark");
		media.trigger(false);
		expect(document.documentElement.dataset.themeMode).toBe("dark");
	});
});
