import type { ReactiveController, ReactiveControllerHost } from "lit";

import { getHostedSession, onHostedSessionEnded, type HostedSession } from "./hosted-session.js";
import { TENANT_HEADER_NAME, getActiveTenant } from "./tenant-storage.js";

const PROJECT_GROUP_ICON_PATH = /^\/api\/project-groups\/[^/]+\/icon$/;
const THEME_BACKGROUND_PATH = /^\/api\/themes\/backgrounds\/[^/]+$/;

export interface AuthenticatedImageCacheOptions {
	fetch?: typeof fetch;
	getSession?: () => HostedSession | undefined;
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
		this.getTenant = options.getTenant ?? getActiveTenant;
		this.getBaseHref = options.getBaseHref ?? defaultBaseHref;
		this.createObjectUrl = options.createObjectUrl ?? defaultCreateObjectUrl;
		this.revokeObjectUrl = options.revokeObjectUrl ?? defaultRevokeObjectUrl;
		this.entries = new Map();
	}

	protected readonly fetchImpl: typeof fetch | null;
	protected readonly getSession: () => HostedSession | undefined;
	protected readonly getTenant: () => string | null;
	protected readonly getBaseHref: () => string;
	protected readonly createObjectUrl: (blob: Blob) => string;
	protected readonly revokeObjectUrl: (url: string) => void;
	protected readonly entries: Map<string, CacheEntry>;

	public shouldUseBlobUrl(url: string | null | undefined): boolean {
		return Boolean(url && this.getSession() && isProtectedImageUrl(url, this.getBaseHref()));
	}

	public getResolvedUrl(url: string): string | null {
		return this.entries.get(url)?.objectUrl ?? null;
	}

	public acquire(url: string, listener: () => void): void {
		let entry = this.entries.get(url);
		if (!entry) {
			entry = {
				objectUrl: null,
				refCount: 0,
				failed: false,
				promise: null,
				abortController: null,
				listeners: new Set()
			};
			this.entries.set(url, entry);
		}
		entry.refCount += 1;
		entry.listeners.add(listener);

		if (entry.objectUrl !== null || entry.promise !== null || entry.failed) {
			return;
		}

		const abortController = typeof AbortController === "function" ? new AbortController() : null;
		entry.abortController = abortController;
		entry.promise = this.loadEntry(url, entry, abortController);
	}

	public release(url: string, listener: () => void): void {
		const entry = this.entries.get(url);
		if (!entry) {
			return;
		}
		entry.listeners.delete(listener);
		entry.refCount -= 1;
		if (entry.refCount > 0) {
			return;
		}
		this.disposeEntry(url, entry);
	}

	public clear(): void {
		for (const [url, entry] of this.entries) {
			this.disposeEntry(url, entry);
		}
		this.entries.clear();
	}

	protected disposeEntry(url: string, entry: CacheEntry): void {
		entry.refCount = 0;
		entry.listeners.clear();
		entry.abortController?.abort();
		entry.abortController = null;
		entry.promise = null;
		if (entry.objectUrl) {
			this.revokeObjectUrl(entry.objectUrl);
			entry.objectUrl = null;
		}
		this.entries.delete(url);
	}

	protected async buildHeaders(): Promise<Headers> {
		const headers = new Headers();
		const session = this.getSession();
		if (session?.getAuthHeaders) {
			const authHeaders = await session.getAuthHeaders();
			for (const [key, value] of Object.entries(authHeaders)) {
				headers.set(key, value);
			}
		}
		const tenant = this.getTenant();
		if (tenant) {
			headers.set(TENANT_HEADER_NAME, tenant);
		}
		return headers;
	}

	protected async loadEntry(url: string, entry: CacheEntry, abortController: AbortController | null): Promise<void> {
		try {
			const headers = await this.buildHeaders();
			if (this.entries.get(url) !== entry || entry.refCount <= 0) {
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
			if (this.entries.get(url) !== entry || entry.refCount <= 0) {
				return;
			}
			const objectUrl = this.createObjectUrl(blob);
			if (!objectUrl) {
				entry.failed = true;
				return;
			}
			if (this.entries.get(url) !== entry || entry.refCount <= 0) {
				this.revokeObjectUrl(objectUrl);
				return;
			}
			entry.objectUrl = objectUrl;
			for (const notify of Array.from(entry.listeners)) {
				notify();
			}
		} catch {
			if (this.entries.get(url) === entry && entry.refCount > 0) {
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

export function clearAuthenticatedImageCache(): void {
	authenticatedImageCache.clear();
}

export class AuthenticatedImageController implements ReactiveController {
	constructor(host: ReactiveControllerHost, cache: AuthenticatedImageCache = authenticatedImageCache) {
		this.host = host;
		this.cache = cache;
		this.heldUrls = new Set();
		this.usedInRender = new Set();
		this.onImageResolved = () => {
			this.host.requestUpdate();
		};
		this.host.addController(this);
	}

	protected readonly host: ReactiveControllerHost;
	protected readonly cache: AuthenticatedImageCache;
	protected readonly heldUrls: Set<string>;
	protected readonly usedInRender: Set<string>;
	protected readonly onImageResolved: () => void;

	public hostUpdate(): void {
		this.usedInRender.clear();
	}

	public hostUpdated(): void {
		for (const url of this.heldUrls) {
			if (!this.usedInRender.has(url)) {
				this.heldUrls.delete(url);
				this.cache.release(url, this.onImageResolved);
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
		this.usedInRender.add(url);
		if (!this.heldUrls.has(url)) {
			this.heldUrls.add(url);
			this.cache.acquire(url, this.onImageResolved);
		}
		return this.cache.getResolvedUrl(url);
	}

	protected releaseAll(): void {
		for (const url of this.heldUrls) {
			this.cache.release(url, this.onImageResolved);
		}
		this.heldUrls.clear();
		this.usedInRender.clear();
	}
}
