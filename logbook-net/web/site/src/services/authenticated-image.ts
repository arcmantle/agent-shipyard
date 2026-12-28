import type { ReactiveController, ReactiveControllerHost } from "lit";

import {
	getHostedSession,
	getLocalDevUser,
	getLocalSession,
	onHostedSessionEnded,
	onLocalDevUserChanged,
	type HostedSession,
	type LocalSession
} from "./hosted-session.js";
import { DEV_USER_HEADER_NAME, TENANT_HEADER_NAME, getActiveTenant } from "./tenant-storage.js";

const PROJECT_GROUP_ICON_PATH = /^\/api\/project-groups\/[^/]+\/icon$/;
const THEME_BACKGROUND_PATH = /^\/api\/themes\/backgrounds\/[^/]+$/;

export interface AuthenticatedImageCacheOptions {
	fetch?: typeof fetch;
	getSession?: () => HostedSession | undefined;
	getLocalSession?: () => LocalSession | undefined;
	getDevUser?: () => string | null;
	getTenant?: () => string | null;
	getBaseHref?: () => string;
	createObjectUrl?: (blob: Blob) => string;
	revokeObjectUrl?: (url: string) => void;
}

interface CacheEntry {
	objectUrl: string | null;
	refCount: number;
	failed: boolean;
	promise: Promise<void> | null;
	abortController: AbortController | null;
	listeners: Set<() => void>;
}

function defaultBaseHref(): string {
	return typeof window !== "undefined" && window.location?.href ? window.location.href : "http://localhost/";
}

function defaultCreateObjectUrl(blob: Blob): string {
	return typeof URL !== "undefined" && typeof URL.createObjectURL === "function" ? URL.createObjectURL(blob) : "";
}

function defaultRevokeObjectUrl(url: string): void {
	if (typeof URL !== "undefined" && typeof URL.revokeObjectURL === "function") {
		URL.revokeObjectURL(url);
	}
}

export function isProtectedImageUrl(url: string, baseHref: string = defaultBaseHref()): boolean {
	if (!url || url.startsWith("blob:") || url.startsWith("data:")) {
		return false;
	}
	try {
		const base = new URL(baseHref);
		const parsed = new URL(url, base);
		if (parsed.origin !== base.origin) {
			return false;
		}
		return PROJECT_GROUP_ICON_PATH.test(parsed.pathname) || THEME_BACKGROUND_PATH.test(parsed.pathname);
	} catch {
		return false;
	}
}

export class AuthenticatedImageCache {
	constructor(options: AuthenticatedImageCacheOptions = {}) {
		this.fetchImpl = options.fetch ?? null;
		this.getSession = options.getSession ?? getHostedSession;
		this.getLocalSession = options.getLocalSession ?? getLocalSession;
		this.getDevUser = options.getDevUser ?? getLocalDevUser;
		this.getTenant = options.getTenant ?? getActiveTenant;
		this.getBaseHref = options.getBaseHref ?? defaultBaseHref;
		this.createObjectUrl = options.createObjectUrl ?? defaultCreateObjectUrl;
		this.revokeObjectUrl = options.revokeObjectUrl ?? defaultRevokeObjectUrl;
		this.entries = new Map();
	}

	protected readonly fetchImpl: typeof fetch | null;
	protected readonly getSession: () => HostedSession | undefined;
	protected readonly getLocalSession: () => LocalSession | undefined;
	protected readonly getDevUser: () => string | null;
	protected readonly getTenant: () => string | null;
	protected readonly getBaseHref: () => string;
	protected readonly createObjectUrl: (blob: Blob) => string;
	protected readonly revokeObjectUrl: (url: string) => void;
	protected readonly entries: Map<string, CacheEntry>;

	public shouldUseBlobUrl(url: string | null | undefined): boolean {
		return Boolean(url && (this.getSession() || this.getLocalSession() || this.getDevUser()) && isProtectedImageUrl(url, this.getBaseHref()));
	}

	public currentTenant(): string | null {
		return this.getTenant();
	}

	public currentDevUser(): string | null {
		return this.getSession() ? null : this.getDevUser();
	}

	public getResolvedUrl(
		url: string,
		tenant: string | null = this.getTenant(),
		devUser: string | null = this.currentDevUser()
	): string | null {
		return this.entries.get(this.keyFor(url, tenant, devUser))?.objectUrl ?? null;
	}

	/** One address can name another image per tenant or local Dev user, so both are part of the cache key. */
	public keyFor(url: string, tenant: string | null, devUser: string | null = this.currentDevUser()): string {
		return `${devUser ?? ""} ${tenant ?? ""} ${url}`;
	}

	public acquire(
		url: string,
		listener: () => void,
		tenant: string | null = this.getTenant(),
		devUser: string | null = this.currentDevUser()
	): void {
		const key = this.keyFor(url, tenant, devUser);
		let entry = this.entries.get(key);
		if (!entry) {
			entry = {
				objectUrl: null,
				refCount: 0,
				failed: false,
				promise: null,
				abortController: null,
				listeners: new Set()
			};
			this.entries.set(key, entry);
		}
		entry.refCount += 1;
		entry.listeners.add(listener);

		if (entry.objectUrl !== null || entry.promise !== null || entry.failed) {
			return;
		}

		const abortController = typeof AbortController === "function" ? new AbortController() : null;
		entry.abortController = abortController;
		entry.promise = this.loadEntry(key, url, tenant, devUser, entry, abortController);
	}

	public release(
		url: string,
		listener: () => void,
		tenant: string | null = this.getTenant(),
		devUser: string | null = this.currentDevUser()
	): void {
		const key = this.keyFor(url, tenant, devUser);
		const entry = this.entries.get(key);
		if (!entry) {
			return;
		}
		entry.listeners.delete(listener);
		entry.refCount -= 1;
		if (entry.refCount > 0) {
			return;
		}
		this.disposeEntry(key, entry);
	}

	public clear(): void {
		for (const [key, entry] of this.entries) {
			this.disposeEntry(key, entry);
		}
		this.entries.clear();
	}

	protected disposeEntry(key: string, entry: CacheEntry): void {
		entry.refCount = 0;
		entry.listeners.clear();
		entry.abortController?.abort();
		entry.abortController = null;
		entry.promise = null;
		if (entry.objectUrl) {
			this.revokeObjectUrl(entry.objectUrl);
			entry.objectUrl = null;
		}
		this.entries.delete(key);
	}

	protected async buildHeaders(tenant: string | null, devUser: string | null): Promise<Headers> {
		const headers = new Headers();
		const session = this.getSession();
		if (session?.getAuthHeaders) {
			const authHeaders = await session.getAuthHeaders();
			for (const [key, value] of Object.entries(authHeaders)) {
				headers.set(key, value);
			}
		} else if (!session && devUser) {
			headers.set(DEV_USER_HEADER_NAME, devUser);
		}
		if (tenant) {
			headers.set(TENANT_HEADER_NAME, tenant);
		}
		return headers;
	}

	protected async loadEntry(
		key: string,
		url: string,
		tenant: string | null,
		devUser: string | null,
		entry: CacheEntry,
		abortController: AbortController | null
	): Promise<void> {
		try {
			const headers = await this.buildHeaders(tenant, devUser);
			if (this.entries.get(key) !== entry || entry.refCount <= 0) {
				return;
			}
			const runFetch = this.fetchImpl ?? ((input: RequestInfo | URL, init?: RequestInit) => globalThis.fetch(input, init));
			const response = await runFetch(url, {
				headers,
				...(abortController ? { signal: abortController.signal } : {})
			});
			if (!response.ok) {
				entry.failed = true;
				return;
			}
			const blob = await response.blob();
			if (this.entries.get(key) !== entry || entry.refCount <= 0) {
				return;
			}
			const objectUrl = this.createObjectUrl(blob);
			if (!objectUrl) {
				entry.failed = true;
				return;
			}
			if (this.entries.get(key) !== entry || entry.refCount <= 0) {
				this.revokeObjectUrl(objectUrl);
				return;
			}
			entry.objectUrl = objectUrl;
			for (const notify of Array.from(entry.listeners)) {
				notify();
			}
		} catch {
			if (this.entries.get(key) === entry && entry.refCount > 0) {
				entry.failed = true;
			}
		} finally {
			entry.promise = null;
			entry.abortController = null;
		}
	}
}

export const authenticatedImageCache = new AuthenticatedImageCache();

onHostedSessionEnded(() => {
	authenticatedImageCache.clear();
});

onLocalDevUserChanged(() => {
	authenticatedImageCache.clear();
});

export function clearAuthenticatedImageCache(): void {
	authenticatedImageCache.clear();
}

export class AuthenticatedImageController implements ReactiveController {
	constructor(host: ReactiveControllerHost, cache: AuthenticatedImageCache = authenticatedImageCache) {
		this.host = host;
		this.cache = cache;
		this.held = new Map();
		this.usedInRender = new Set();
		this.onImageResolved = () => {
			this.host.requestUpdate();
		};
		this.host.addController(this);
	}

	protected readonly host: ReactiveControllerHost;
	protected readonly cache: AuthenticatedImageCache;
	protected readonly held: Map<string, { url: string; tenant: string | null; devUser: string | null }>;
	protected readonly usedInRender: Set<string>;
	protected readonly onImageResolved: () => void;

	public hostUpdate(): void {
		this.usedInRender.clear();
	}

	public hostUpdated(): void {
		for (const [key, { url, tenant, devUser }] of this.held) {
			if (!this.usedInRender.has(key)) {
				this.held.delete(key);
				this.cache.release(url, this.onImageResolved, tenant, devUser);
			}
		}
	}

	public hostDisconnected(): void {
		this.releaseAll();
	}

	public resolve(url: string | null | undefined): string | null {
		if (!url) {
			return null;
		}
		if (!this.cache.shouldUseBlobUrl(url)) {
			return url;
		}
		const tenant = this.cache.currentTenant();
		const devUser = this.cache.currentDevUser();
		const key = this.cache.keyFor(url, tenant, devUser);
		this.usedInRender.add(key);
		if (!this.held.has(key)) {
			this.held.set(key, { url, tenant, devUser });
			this.cache.acquire(url, this.onImageResolved, tenant, devUser);
		}
		return this.cache.getResolvedUrl(url, tenant, devUser);
	}

	protected releaseAll(): void {
		for (const { url, tenant, devUser } of this.held.values()) {
			this.cache.release(url, this.onImageResolved, tenant, devUser);
		}
		this.held.clear();
		this.usedInRender.clear();
	}
}
