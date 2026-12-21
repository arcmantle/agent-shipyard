import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	DEFAULT_BOOTSTRAP_CACHE_KEY,
	DEFAULT_BOOTSTRAP_MODE_KEY,
	applyPrePaintTheme,
	createPrePaintBootstrapScript
} from "./bootstrap.js";
import { DEFAULT_DARK_TOKENS, DEFAULT_LIGHT_TOKENS } from "./theme-engine.js";

function resetDom(): void {
	window.localStorage.clear();
	document.documentElement.removeAttribute("style");
	delete document.documentElement.dataset.theme;
	delete document.documentElement.dataset.themeMode;
	delete document.documentElement.dataset.themePreference;
	delete document.documentElement.dataset.hasBackdrop;
	document.head.querySelectorAll('meta[name="theme-color"]').forEach((el) => el.remove());
	delete (window as unknown as Record<string, unknown>).__THEME_STUDIO_BOOTSTRAP__;
}

function addThemeColorMeta(initial = "#000000"): HTMLMetaElement {
	const meta = document.createElement("meta");
	meta.name = "theme-color";
	meta.content = initial;
	document.head.appendChild(meta);
	return meta;
}

describe("Pre-Paint Bootstrap (./bootstrap)", () => {
	beforeEach(() => {
		resetDom();
	});

	afterEach(() => {
		resetDom();
		vi.restoreAllMocks();
	});

	it("applies a cached dark theme with frosted backdrop and updates theme-color meta tags", () => {
		const metaLight = addThemeColorMeta("#ffffff");
		const metaDark = addThemeColorMeta("#000000");

		window.localStorage.setItem(
			DEFAULT_BOOTSTRAP_CACHE_KEY,
			JSON.stringify({
				id: "theme-1",
				baseMode: "dark",
				tokens: {
					...DEFAULT_DARK_TOKENS,
					"--bg-canvas": "#111827",
					"--bg-surface": "#1f2937",
					"--text-primary": "#f9fafb"
				},
				backgroundMode: "image",
				backgroundImageUrl: "/api/themes/backgrounds/bg-1",
				surfaceOpacity: 0.8,
				surfaceBlurPx: 12
			})
		);

		const result = applyPrePaintTheme();

		expect(result).toEqual({
			mode: "dark",
			preference: "dark",
			hasBackdrop: true,
			cachedThemeId: "theme-1"
		});
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.themeMode).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("dark");
		expect(document.documentElement.dataset.hasBackdrop).toBe("true");
		expect(document.documentElement.style.colorScheme).toBe("dark");
		expect(document.documentElement.style.getPropertyValue("--bg-base")).toBe("#111827");
		expect(document.documentElement.style.getPropertyValue("--bg-canvas")).toContain("color-mix(in srgb, #111827");
		expect(document.documentElement.style.getPropertyValue("--bg-surface")).toContain("color-mix(in srgb, #1f2937 80%, transparent)");
		expect(document.documentElement.style.getPropertyValue("--surface-backdrop")).toBe("blur(12px)");
		expect(document.documentElement.style.getPropertyValue("--surface-blur-px")).toBe("12px");
		expect(document.documentElement.style.getPropertyValue("--page-bg")).toContain("color-mix(in srgb, #111827");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe("#f9fafb");
		expect(metaLight.getAttribute("content")).toBe("#1f2937");
		expect(metaDark.getAttribute("content")).toBe("#1f2937");
	});

	it("uses configurable storage keys and does not read legacy keys unless configured", () => {
		window.localStorage.setItem("agent-logbook-theme", "dark");
		vi.stubGlobal("matchMedia", vi.fn(() => ({ matches: false })));

		const neutralResult = applyPrePaintTheme();
		expect(neutralResult?.mode).toBe("light");
		expect(neutralResult?.preference).toBe("system");

		window.localStorage.setItem(
			"my-app.activeTheme",
			JSON.stringify({
				id: "custom-theme",
				baseMode: "light",
				tokens: { "--bg-canvas": "#fafafa", "--text-primary": "#111111" },
				backgroundMode: "canvas",
				canvasScriptSource: "export function render() {}",
				surfaceOpacity: 0.9,
				surfaceBlurPx: 10
			})
		);
		window.localStorage.setItem("my-app.mode", "dark");

		const customResult = applyPrePaintTheme({
			cacheStorageKey: "my-app.activeTheme",
			modeStorageKey: "my-app.mode"
		});
		expect(customResult).toEqual({
			mode: "dark",
			preference: "dark",
			hasBackdrop: true,
			cachedThemeId: "custom-theme"
		});
		expect(document.documentElement.style.getPropertyValue("--bg-base")).toBe("#fafafa");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe("#111111");

		window.localStorage.removeItem("my-app.mode");
		window.localStorage.removeItem("my-app.activeTheme");
		window.localStorage.setItem("my-app.legacyMode", "dark");

		const legacyResult = applyPrePaintTheme({
			cacheStorageKey: "my-app.activeTheme",
			modeStorageKey: "my-app.mode",
			legacyModeStorageKey: "my-app.legacyMode"
		});
		expect(legacyResult?.mode).toBe("dark");
		expect(legacyResult?.preference).toBe("dark");
	});

	it("falls back cleanly to system mode preference when cache is absent or malformed", () => {
		window.localStorage.setItem(DEFAULT_BOOTSTRAP_CACHE_KEY, "{not-json");
		window.localStorage.setItem(DEFAULT_BOOTSTRAP_MODE_KEY, "system");
		vi.stubGlobal("matchMedia", vi.fn(() => ({ matches: true })));

		const result = applyPrePaintTheme();

		expect(result).toEqual({
			mode: "dark",
			preference: "system",
			hasBackdrop: false,
			cachedThemeId: null
		});
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.hasBackdrop).toBe("false");
		expect(document.documentElement.style.getPropertyValue("--surface-backdrop")).toBe("none");
		expect(document.documentElement.style.getPropertyValue("--surface-blur-px")).toBe("0px");
		expect(document.documentElement.style.getPropertyValue("--page-bg")).toBe(DEFAULT_DARK_TOKENS["--bg-canvas"]);
	});

	it("supports custom lightTokens and darkTokens defaults", () => {
		window.localStorage.setItem(DEFAULT_BOOTSTRAP_MODE_KEY, "light");

		applyPrePaintTheme({
			lightTokens: { "--bg-canvas": "#fff8e7", "--accent": "#2563eb" }
		});

		expect(document.documentElement.style.getPropertyValue("--bg-base")).toBe("#fff8e7");
		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#2563eb");
		expect(document.documentElement.style.getPropertyValue("--bg-surface")).toBe(DEFAULT_LIGHT_TOKENS["--bg-surface"]);
	});

	it("generates a self-contained IIFE script with configurable storage keys", () => {
		window.localStorage.setItem(
			"custom.cache.v1",
			JSON.stringify({
				id: "script-theme",
				baseMode: "dark",
				tokens: { "--bg-canvas": "#101820", "--text-primary": "#eef2ff" },
				backgroundMode: "none",
				surfaceOpacity: 0.86,
				surfaceBlurPx: 14
			})
		);

		const script = createPrePaintBootstrapScript({
			cacheStorageKey: "custom.cache.v1",
			modeStorageKey: "custom.mode.v1",
			legacyModeStorageKey: "custom.legacy.v1"
		});

		new Function(script)();

		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.hasBackdrop).toBe("false");
		expect(document.documentElement.style.getPropertyValue("--bg-base")).toBe("#101820");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe("#eef2ff");
	});

	it("allows runtime configuration via window.__THEME_STUDIO_BOOTSTRAP__ in the standalone script", () => {
		window.localStorage.setItem("runtime.mode", "dark");
		(window as unknown as Record<string, unknown>).__THEME_STUDIO_BOOTSTRAP__ = {
			cacheStorageKey: "runtime.cache",
			modeStorageKey: "runtime.mode"
		};

		const script = createPrePaintBootstrapScript();
		new Function(script)();

		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("dark");
	});
});
