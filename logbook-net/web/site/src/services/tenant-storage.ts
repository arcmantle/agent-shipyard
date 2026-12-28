import { SELECTED_TENANT_STORAGE_KEY, TENANT_HEADER_NAME } from "../tenancy/tenant-header.js";
import { getHostedSession } from "./hosted-session.js";

export { SELECTED_TENANT_STORAGE_KEY, TENANT_HEADER_NAME };

/** A hosted site keeps its storage entries for each signed-in user of this browser. */
function userStorageKey(key: string): string {
	const username = getHostedSession()?.account.username.trim().toLowerCase();
	return username ? `${key}:${username}` : key;
}

type ActiveTenantListener = (tenantId: string | null) => void;

let activeTenant: string | null = null;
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

export function setActiveTenant(tenantId: string | null, options: { persist?: boolean } = {}): void {
	const previous = getActiveTenant();
	activeTenant = tenantId;
	if (options.persist !== false) {
		writeStoredTenant(tenantId);
	}
	const next = getActiveTenant();
	if (next !== previous) {
		selection++;
		for (const listener of tenantListeners) {
			listener(next);
		}
	}
}

export function buildTenantHeaders(tenantId: string | null, existing?: HeadersInit): Headers {
	const headers = new Headers(existing);
	if (tenantId) {
		headers.set(TENANT_HEADER_NAME, tenantId);
	}
	return headers;
}
