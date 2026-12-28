import {
	DEFAULT_DARK_TOKENS,
	DEFAULT_LIGHT_TOKENS,
	applyTheme,
	configureThemeEngine,
	getCurrentTheme,
	getThemeModePreference,
	loadActiveTheme,
	resolveThemeMode,
	setThemeModePreference,
	type ThemeApiClient,
	type ThemeBaseMode,
	type ThemeItem,
	type ThemeModePreference
} from "@arcmantle/theme-studio";
import {
	DEFAULT_BOOTSTRAP_CACHE_KEY,
	DEFAULT_BOOTSTRAP_MODE_KEY
} from "@arcmantle/theme-studio/bootstrap";

import { applyCachedTenantTheme, followSelectedTenantTheme, themeClientOfSelection } from "../tenancy/tenant-theme.js";
import { LOGBOOK_DEFAULT_SIZE_TOKENS, applyLogbookTokenBridge } from "./theme-bridge.js";
import { createLogbookThemeApiClient } from "./theme-client.js";

export const THEME_CACHE_STORAGE_KEY = DEFAULT_BOOTSTRAP_CACHE_KEY;
export const THEME_MODE_STORAGE_KEY = DEFAULT_BOOTSTRAP_MODE_KEY;
export const LEGACY_THEME_STORAGE_KEY = "agent-logbook-theme";

function createFallbackTheme(mode: ThemeBaseMode): ThemeItem {
	return {
		id: `fallback-${mode}`,
		name: mode === "light" ? "Light" : "Dark",
		slug: mode,
		baseMode: mode,
		isSystem: true,
		isActive: true,
		tokens: {
			...(mode === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS),
			...LOGBOOK_DEFAULT_SIZE_TOKENS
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
		surfaceBlurPx: 14
	};
}

function migrateLegacyThemePreference(): void {
	try {
		if (!globalThis.localStorage) {
			return;
		}
		if (globalThis.localStorage.getItem(THEME_MODE_STORAGE_KEY) !== null) {
			return;
		}
		const legacy = globalThis.localStorage.getItem(LEGACY_THEME_STORAGE_KEY);
		if (legacy === "light" || legacy === "dark") {
			globalThis.localStorage.setItem(THEME_MODE_STORAGE_KEY, legacy);
		}
	} catch {
		// Ignore storage access errors.
	}
}

export function initializeLogbookTheme(options: { apiClient?: ThemeApiClient; loadRemote?: boolean } = {}): ThemeApiClient {
	migrateLegacyThemePreference();
	const client = options.apiClient ?? createLogbookThemeApiClient();
	let applyingFallback = false;

	configureThemeEngine({
		apiClient: client,
		tokenBridge: applyLogbookTokenBridge,
		defaultTokens: LOGBOOK_DEFAULT_SIZE_TOKENS,
		cacheStorageKey: THEME_CACHE_STORAGE_KEY,
		modeStorageKey: THEME_MODE_STORAGE_KEY,
		onModeApplied: (mode) => {
			if (applyingFallback) {
				return;
			}
			const active = getCurrentTheme();
			if (!active || (active.id.startsWith("fallback-") && active.baseMode !== mode)) {
				applyingFallback = true;
				try {
					applyTheme(createFallbackTheme(mode), { persistCache: false, isPreview: true, fromCache: true });
				} finally {
					applyingFallback = false;
				}
			}
		}
	});

	const defaultTheme = () => createFallbackTheme(resolveThemeMode(getThemeModePreference()));
	const cached = applyCachedTenantTheme(THEME_CACHE_STORAGE_KEY);
	if (!cached) {
		applyTheme(defaultTheme(), { persistCache: false, isPreview: true, fromCache: true });
	}
	followSelectedTenantTheme(defaultTheme);

	if (options.loadRemote !== false) {
		void loadActiveTheme(themeClientOfSelection(client));
	}

	return client;
}

export function switchLogbookThemeMode(preference: ThemeModePreference): ThemeBaseMode {
	const resolved = setThemeModePreference(preference);
	const current = getCurrentTheme();
	const base = current ?? createFallbackTheme(resolved);
	const defaults = resolved === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS;
	const tokens = current && current.baseMode === resolved ? current.tokens : { ...defaults };

	applyTheme(
		{
			...base,
			baseMode: resolved,
			tokens
		},
		{
			persistCache: Boolean(current && !current.id.startsWith("fallback-")),
			isPreview: true,
			fromCache: true,
			modeOverride: preference
		}
	);
	return resolved;
}
