import {
	THEME_COMMITTED_EVENT,
	applyCachedThemeSync,
	applyTheme,
	getThemeApiClient,
	type ThemeApiClient,
	type ThemeItem
} from "@arcmantle/theme-studio";

import { getActiveTenant, getActiveTenantSlug, getTenantSelection, subscribeActiveTenant } from "../services/tenant-storage.js";

// The one owner of the theme of the selected tenant. The theme engine is global and does not know tenants: it has one
// current theme and one cache entry. So a theme client belongs to one selection, each theme names its tenant (also in the
// cache), and a new selection replaces the theme of the previous one at once.

export type TenantTheme = ThemeItem & { tenantId?: string; tenantSlug?: string };

/**
 * The client of the current selection. After another tenant is selected it sends no request, and each request that still
 * runs fails. So an operation of the previous tenant can not apply, cache or write anything.
 */
export function themeClientOfSelection(client: ThemeApiClient): ThemeApiClient {
	const tenant = getActiveTenant();
	const tenantSlug = getActiveTenantSlug();
	const selection = getTenantSelection();
	const assertSelected = () => {
		if (selection !== getTenantSelection()) throw new Error("Another tenant is selected.");
	};
	const ofTenant = (value: unknown) => tenant && value && typeof value === "object"
		? { ...value, tenantId: tenant, ...(tenantSlug ? { tenantSlug } : {}) }
		: value;

	return new Proxy(client, {
		get(target, name) {
			const member: unknown = Reflect.get(target, name);
			if (typeof member !== "function") return member;
			return async (...args: unknown[]) => {
				assertSelected();
				let result: unknown;
				try {
					result = await member.apply(target, args);
				} finally {
					assertSelected();
				}
				return Array.isArray(result) ? result.map(ofTenant) : ofTenant(result);
			};
		}
	});
}

/** Applies the cached theme only when it is a theme of the selected tenant. */
export function applyCachedTenantTheme(cacheStorageKey: string): ThemeItem | null {
	try {
		const cached = JSON.parse(globalThis.localStorage?.getItem(cacheStorageKey) ?? "null") as TenantTheme | null;
		const active = getActiveTenant();
		const matches = cached !== null && ((cached.tenantId ?? null) === active || (active !== null && cached.tenantSlug === active));
		return matches ? applyCachedThemeSync() : null;
	} catch {
		return null;
	}
}

let stopFollowing: (() => void) | null = null;

/**
 * On each tenant selection, replaces the theme and the cache entry of the previous tenant by the default theme, then loads
 * the theme of the new one. The default theme is a committed one, so a Theme Studio that is still open for the previous
 * tenant has nothing old to restore when it closes. A theme that is committed while the load runs, for example one that
 * the user activates, is newer and wins.
 */
export function followSelectedTenantTheme(defaultTheme: () => ThemeItem): void {
	stopFollowing?.();
	stopFollowing = subscribeActiveTenant((tenant) => {
		const tenantSlug = getActiveTenantSlug();
		const theme: TenantTheme = { ...defaultTheme(), ...(tenant ? { tenantId: tenant } : {}), ...(tenant && tenantSlug ? { tenantSlug } : {}) };
		applyTheme(theme);
		let overtaken = false;
		// A default theme is never newer: a Theme Studio of the previous tenant commits this one again when it closes.
		const onCommitted = (event: Event) => {
			overtaken ||= !(event as CustomEvent<ThemeItem>).detail.id.startsWith("fallback-");
		};
		window.addEventListener(THEME_COMMITTED_EVENT, onCommitted);
		// Not loadActiveTheme: it does not apply the theme while a preview is open.
		void themeClientOfSelection(getThemeApiClient())
			.getActiveTheme()
			.then((active) => {
				if (!overtaken) applyTheme(active);
			})
			.catch(() => {
				// The default theme stays.
			})
			.finally(() => window.removeEventListener(THEME_COMMITTED_EVENT, onCommitted));
	});
}
