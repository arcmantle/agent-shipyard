export const TENANT_HEADER_NAME = "x-agent-logbook-tenant";
export const SELECTED_TENANT_STORAGE_KEY = "agent-logbook-selected-tenant";

type ActiveTenantListener = (tenantId: string | null) => void;

let activeTenant: string | null = null;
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
		const value = globalThis.localStorage?.getItem(SELECTED_TENANT_STORAGE_KEY)?.trim();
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
			globalThis.localStorage.setItem(SELECTED_TENANT_STORAGE_KEY, tenantId);
		} else {
			globalThis.localStorage.removeItem(SELECTED_TENANT_STORAGE_KEY);
		}
	} catch {
		// Ignore storage access errors.
	}
}

export function getActiveTenant(): string | null {
	return activeTenant ?? readUrlTenant() ?? readStoredTenant();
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
