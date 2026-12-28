// @vitest-environment happy-dom
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	DEFAULT_DARK_TOKENS,
	DEFAULT_LIGHT_TOKENS,
	applyTheme,
	clearAppliedTheme,
	resetThemeEngineForTest,
	type ThemeItem
} from "@arcmantle/theme-studio";
import { createPrePaintBootstrapScript } from "@arcmantle/theme-studio/bootstrap";

import { createTenantPrePaintScript } from "../tenancy/pre-paint-theme.js";
import {
	LEGACY_THEME_STORAGE_KEY,
	THEME_CACHE_STORAGE_KEY,
	THEME_MODE_STORAGE_KEY,
	initializeLogbookTheme,
	switchLogbookThemeMode
} from "./theme-bootstrap.js";
import { createLogbookThemeApiClient } from "./theme-client.js";

const bootstrapScriptSource = createPrePaintBootstrapScript({
	cacheStorageKey: THEME_CACHE_STORAGE_KEY,
	modeStorageKey: THEME_MODE_STORAGE_KEY,
	legacyModeStorageKey: LEGACY_THEME_STORAGE_KEY
});

function makeTheme(overrides: Partial<ThemeItem> = {}): ThemeItem {
	return {
		id: "theme-1",
		name: "Ocean Glass",
		slug: "ocean-glass",
		baseMode: "dark",
		isSystem: false,
		isActive: true,
		tokens: { ...DEFAULT_DARK_TOKENS, "--accent": "#38bdf8" },
		backgroundMode: "none",
		backgroundImageId: null,
		backgroundImageUrl: null,
		canvasScriptId: null,
		canvasScriptName: null,
		canvasScriptSource: null,
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.82,
		surfaceBlurPx: 16,
		...overrides
	};
}

describe("createLogbookThemeApiClient", () => {
	it("includes Authorization headers when a hosted session is active and omits them in local mode", async () => {
		const captured: Array<string | null> = [];
		const mockFetch: typeof fetch = vi.fn(async (_input, init) => {
			captured.push(new Headers(init?.headers).get("authorization"));
			return Response.json(makeTheme());
		});

		const localClient = createLogbookThemeApiClient({
			fetch: mockFetch,
			getSession: () => undefined
		});
		await localClient.getActiveTheme();

		const hostedClient = createLogbookThemeApiClient({
			fetch: mockFetch,
			getSession: () => ({
				account: { username: "ada@example.com" },
				signOut: async () => {},
				getAuthHeaders: async () => ({ authorization: "Bearer entra-token" })
			})
		});
		await hostedClient.getActiveTheme();

		expect(captured).toEqual([null, "Bearer entra-token"]);
	});

	it("sends a request to the tenant that was selected when it started, also when its token arrives later", async () => {
		const tenants: Array<string | null> = [];
		let selected = "t-team";
		let release: (() => void) | undefined;
		const client = createLogbookThemeApiClient({
			getTenant: () => selected,
			getSession: () => ({
				account: { username: "ada@example.com" },
				signOut: async () => {},
				getAuthHeaders: async () => {
					await new Promise<void>((resolve) => { release = resolve; });
					return {};
				}
			}),
			fetch: async (_input, init) => {
				tenants.push(new Headers(init?.headers).get("x-agent-logbook-tenant"));
				return Response.json(makeTheme());
			}
		});

		const request = client.activateTheme("theme-1");
		await vi.waitFor(() => expect(release).toBeDefined());
		selected = "t-ada";
		release!();
		await request;

		expect(tenants).toEqual(["t-team"]);
	});
});

describe("pre-paint theme of a tenant", () => {
	afterEach(() => {
		window.localStorage.clear();
		window.history.replaceState({}, "", "/");
		delete (window as { __THEME_STUDIO_BOOTSTRAP__?: unknown }).__THEME_STUDIO_BOOTSTRAP__;
		clearAppliedTheme();
	});

	it.each([
		{ address: "/#tenant=t-team", stored: "t-ada", painted: "#38bdf8" },
		{ address: "/?tenant=t-ada", stored: null, painted: "" },
		{ address: "/#tenant=t-ada", stored: "t-team", painted: "" },
		{ address: "/", stored: null, painted: "#38bdf8" },
		{ address: "/", stored: "t-team", painted: "#38bdf8" },
		{ address: "/", stored: "t-ada", painted: "" }
	])("paints the cached theme only for its own tenant: $address, stored $stored", ({ address, stored, painted }) => {
		window.history.replaceState({}, "", address);
		window.localStorage.setItem(THEME_CACHE_STORAGE_KEY, JSON.stringify({ ...makeTheme(), tenantId: "t-team" }));
		if (stored) window.localStorage.setItem("agent-logbook-selected-tenant:ada@example.com", stored);

		new Function(createTenantPrePaintScript())();

		const accent = document.documentElement.style.getPropertyValue("--accent");
		expect(accent === "#38bdf8" ? accent : "").toBe(painted);
	});
});

describe("Logbook Theme Studio token bridge and bootstrap", () => {
	beforeEach(() => {
		resetThemeEngineForTest();
		window.localStorage.clear();
		document.documentElement.removeAttribute("style");
		delete document.documentElement.dataset.theme;
		delete document.documentElement.dataset.themeMode;
		delete document.documentElement.dataset.themePreference;
		delete document.documentElement.dataset.hasBackdrop;
	});

	afterEach(() => {
		resetThemeEngineForTest();
		vi.restoreAllMocks();
	});

	it("maps Quartermaster tokens onto Logbook semantic, frosted glass, and graph variables across modes", () => {
		initializeLogbookTheme({ loadRemote: false });

		const frostedDark = makeTheme({
			baseMode: "dark",
			backgroundMode: "canvas",
			canvasScriptId: "script-1",
			canvasScriptSource: "export function render() {}",
			surfaceOpacity: 0.78,
			surfaceBlurPx: 14
		});
		applyTheme(frostedDark, { persistCache: false });

		const rootStyle = document.documentElement.style;
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.hasBackdrop).toBe("true");
		expect(rootStyle.getPropertyValue("--surface-backdrop")).toBe("blur(14px)");
		expect(rootStyle.getPropertyValue("--surface-blur-px")).toBe("14px");
		expect(rootStyle.getPropertyValue("--page-bg")).toContain("color-mix(");
		expect(rootStyle.getPropertyValue("--surface")).toContain("color-mix(");
		expect(rootStyle.getPropertyValue("--rail-bg")).toContain("color-mix(");
		expect(rootStyle.getPropertyValue("--entity-surface")).toContain("78%, transparent)");
		expect(rootStyle.getPropertyValue("--text")).toBe(DEFAULT_DARK_TOKENS["--text-primary"]);
		expect(rootStyle.getPropertyValue("--muted")).toBe(`color-mix(in srgb, ${DEFAULT_DARK_TOKENS["--text-muted"]} 80%, ${DEFAULT_DARK_TOKENS["--text-primary"]})`);
		expect(rootStyle.getPropertyValue("--accent")).toBe("#38bdf8");
		expect(rootStyle.getPropertyValue("--graph-initiative")).toBe("#38bdf8");
		expect(rootStyle.getPropertyValue("--graph-adr")).toBeTruthy();
		expect(rootStyle.getPropertyValue("--graph-edge-label-bg")).toContain("color-mix(");

		const solidLight = makeTheme({
			baseMode: "light",
			tokens: { ...DEFAULT_LIGHT_TOKENS },
			backgroundMode: "none",
			canvasScriptSource: null
		});
		applyTheme(solidLight, { persistCache: false });

		expect(document.documentElement.dataset.theme).toBe("light");
		expect(document.documentElement.dataset.hasBackdrop).toBe("false");
		expect(rootStyle.getPropertyValue("--surface-backdrop")).toBe("none");
		expect(rootStyle.getPropertyValue("--surface-blur-px")).toBe("0px");
		expect(rootStyle.getPropertyValue("--entity-surface")).toBe("transparent");
		expect(rootStyle.getPropertyValue("--page-bg")).toBe(DEFAULT_LIGHT_TOKENS["--bg-canvas"]);
		expect(rootStyle.getPropertyValue("--surface")).toBe(DEFAULT_LIGHT_TOKENS["--bg-surface"]);

		clearAppliedTheme();
		expect(rootStyle.getPropertyValue("--page-bg")).toBe("");
		expect(rootStyle.getPropertyValue("--graph-initiative")).toBe("");
		expect(rootStyle.getPropertyValue("--surface-blur-px")).toBe("");
	});

	it("pre-paint bootstrap applies cached theme and system/light/dark fallback synchronously before first paint", () => {
		const cached = makeTheme({
			baseMode: "dark",
			tokens: { ...DEFAULT_DARK_TOKENS, "--bg-canvas": "#111827", "--text-primary": "#f9fafb" },
			backgroundMode: "image",
			backgroundImageUrl: "/api/themes/backgrounds/11111111-1111-4111-8111-111111111111",
			surfaceOpacity: 0.8,
			surfaceBlurPx: 12
		});
		window.localStorage.setItem(THEME_CACHE_STORAGE_KEY, JSON.stringify(cached));

		new Function(bootstrapScriptSource)();

		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.hasBackdrop).toBe("true");
		expect(document.documentElement.style.colorScheme).toBe("dark");
		expect(document.documentElement.style.getPropertyValue("--bg-base")).toBe("#111827");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe("#f9fafb");
		expect(document.documentElement.style.getPropertyValue("--surface-backdrop")).toBe("blur(12px)");

		// Without cached theme, falls back to system/light/dark preference.
		window.localStorage.clear();
		window.localStorage.setItem(THEME_MODE_STORAGE_KEY, "system");
		vi.stubGlobal("matchMedia", vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() })));

		new Function(bootstrapScriptSource)();

		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("system");
		expect(document.documentElement.style.getPropertyValue("--page-bg")).toBe(DEFAULT_DARK_TOKENS["--bg-canvas"]);
	});

	it("persists mode preference and updates bridged tokens on mode switch", () => {
		initializeLogbookTheme({ loadRemote: false });

		expect(switchLogbookThemeMode("dark")).toBe("dark");
		expect(window.localStorage.getItem(THEME_MODE_STORAGE_KEY)).toBe("dark");
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe(DEFAULT_DARK_TOKENS["--text-primary"]);

		expect(switchLogbookThemeMode("light")).toBe("light");
		expect(window.localStorage.getItem(THEME_MODE_STORAGE_KEY)).toBe("light");
		expect(document.documentElement.dataset.theme).toBe("light");
		expect(document.documentElement.style.getPropertyValue("--text")).toBe(DEFAULT_LIGHT_TOKENS["--text-primary"]);
	});
});
