import { DEV_USER_HEADER_NAME, SELECTED_TENANT_STORAGE_KEY, TENANT_HEADER_NAME } from "../tenancy/tenant-header.js";
import { getHostedSession, getLocalDevUser, getLocalSession } from "./hosted-session.js";

export { DEV_USER_HEADER_NAME, SELECTED_TENANT_STORAGE_KEY, TENANT_HEADER_NAME };

/** Keeps storage entries isolated per signed-in user or local Dev user of this browser. */
function userStorageKey(key: string): string {
	const username = getHostedSession()?.account.username.trim().toLowerCase();
	if (username) {
		return `${key}:${username}`;
	}
	const devUser = getLocalDevUser()?.trim().toLowerCase();
	if (devUser) {
		return `${key}:dev:${devUser}`;
	}
	const localUser = getLocalSession()?.osUser.trim().toLowerCase();
	return localUser ? `${key}:local:${localUser}` : key;
}

type ActiveTenantListener = (tenantId: string | null) => void;

let activeTenant: string | null = null;
let activeTenantSlug: string | null = null;
let selection = 0;
const tenantListeners = new Set<ActiveTenantListener>();

export function readUrlTenant(): string | null {
	const location = globalThis.location;
	if (!location) {
		return null;
	}
	try {
		const hash = location.hash.startsWith("#") ? location.hash.slice(1) : location.hash;
		const fromHash = new URLSearchParams(hash).get("tenant")?.trim();
		if (fromHash) {
			return fromHash;
		}
		const fromSearch = new URLSearchParams(location.search).get("tenant")?.trim();
		return fromSearch ? fromSearch : null;
	} catch {
		return null;
	}
}

export function readStoredTenant(): string | null {
	try {
		const value = globalThis.localStorage?.getItem(userStorageKey(SELECTED_TENANT_STORAGE_KEY))?.trim();
		return value ? value : null;
	} catch {
		return null;
	}
}

export function writeStoredTenant(tenantId: string | null): void {
	try {
		if (!globalThis.localStorage) {
			return;
		}
		if (tenantId) {
			globalThis.localStorage.setItem(userStorageKey(SELECTED_TENANT_STORAGE_KEY), tenantId);
		} else {
			globalThis.localStorage.removeItem(userStorageKey(SELECTED_TENANT_STORAGE_KEY));
		}
	} catch {
		// Ignore storage access errors.
	}
}

export function getActiveTenant(): string | null {
	return activeTenant ?? readUrlTenant() ?? readStoredTenant();
}

export function getActiveTenantSlug(): string | null {
	return activeTenantSlug;
}

/** Counts the changes of the active tenant, so late work of an earlier selection can tell that it ended. */
export function getTenantSelection(): number {
	return selection;
}

export function subscribeActiveTenant(listener: ActiveTenantListener): () => void {
	tenantListeners.add(listener);
	return () => {
		tenantListeners.delete(listener);
	};
}

export function setActiveTenant(tenantId: string | null, options: { persist?: boolean; slug?: string | null } = {}): void {
	const hadActiveTenant = activeTenant !== null;
	const previous = getActiveTenant();
	const nextSlug = tenantId ? (options.slug ?? null) : null;
	activeTenant = tenantId;
	activeTenantSlug = nextSlug;
	if (options.persist !== false) {
		writeStoredTenant(tenantId);
	}
	const next = getActiveTenant();
	const resolvedInitialSlug = !hadActiveTenant && previous !== null && nextSlug !== null && previous === nextSlug;
	if (next !== previous && !resolvedInitialSlug) {
		selection++;
		for (const listener of tenantListeners) {
			listener(next);
		}
	}
}

/** Clears the in-memory active tenant without notifying listeners (used before switching Dev user). */
export function clearActiveTenantSilent(): void {
	activeTenant = null;
	activeTenantSlug = null;
}

/** Resets the in-memory active tenant and bumps the selection counter so theme and live streams refresh on user switch. */
export function resetActiveTenantSelection(): void {
	activeTenant = null;
	activeTenantSlug = null;
	selection++;
	const next = getActiveTenant();
	for (const listener of tenantListeners) {
		listener(next);
	}
}

export function buildTenantHeaders(tenantId: string | null, existing?: HeadersInit): Headers {
	const headers = new Headers(existing);
	if (tenantId) {
		headers.set(TENANT_HEADER_NAME, tenantId);
	}
	if (!getHostedSession()) {
		const devUser = getLocalDevUser();
		if (devUser && !headers.has(DEV_USER_HEADER_NAME)) {
			headers.set(DEV_USER_HEADER_NAME, devUser);
		}
	}
	return headers;
}
