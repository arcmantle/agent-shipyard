import { afterEach, describe, expect, it, vi } from "vitest";

import {
	AuthenticatedImageCache,
	isProtectedImageUrl
} from "./authenticated-image.js";
import type { HostedSession } from "./hosted-session.js";
import { DEV_USER_HEADER_NAME, TENANT_HEADER_NAME } from "./tenant-storage.js";

function createHostedSession(token = "token-123"): HostedSession {
	return {
		account: { name: "Ada", username: "ada@example.com" },
		signOut: vi.fn(async () => {}),
		getAuthHeaders: vi.fn(async () => ({ authorization: `Bearer ${token}` }))
	};
}

afterEach(() => {
	vi.restoreAllMocks();
});

describe("AuthenticatedImageCache", () => {
	it("identifies protected project-group icon and theme background URLs only", () => {
		expect(isProtectedImageUrl("/api/project-groups/grp-1/icon?v=abc&tenant=demo")).toBe(true);
		expect(isProtectedImageUrl("/api/themes/backgrounds/bg-1")).toBe(true);
		expect(isProtectedImageUrl("blob:https://logbook.example/1234")).toBe(false);
		expect(isProtectedImageUrl("data:image/png;base64,AAAA")).toBe(false);
		expect(isProtectedImageUrl("https://other.example/api/themes/backgrounds/bg-1")).toBe(false);
		expect(isProtectedImageUrl("/api/project-summary")).toBe(false);
	});

	it("returns direct URLs without fetching in local no-auth mode", () => {
		const fetchSpy = vi.fn();
		const createObjectUrl = vi.fn();
		const cache = new AuthenticatedImageCache({
			fetch: fetchSpy as unknown as typeof fetch,
			getSession: () => undefined,
			createObjectUrl
		});

		expect(cache.shouldUseBlobUrl("/api/project-groups/grp-1/icon?v=h1")).toBe(false);
		expect(cache.shouldUseBlobUrl("/api/themes/backgrounds/bg-1")).toBe(false);
		expect(fetchSpy).not.toHaveBeenCalled();
		expect(createObjectUrl).not.toHaveBeenCalled();
	});

	it("fetches protected images with Bearer auth in hosted mode, shares blobs, and revokes on release or clear", async () => {
		const calls: Array<{ url: string; auth: string | null }> = [];
		let blobCounter = 0;
		const revoked: string[] = [];
		const cache = new AuthenticatedImageCache({
			fetch: (async (input: RequestInfo | URL, init?: RequestInit) => {
				calls.push({
					url: String(input),
					auth: new Headers(init?.headers).get("authorization")
				});
				return new Response(new Blob(["png"], { type: "image/png" }), { status: 200 });
			}) as typeof fetch,
			getSession: () => createHostedSession("token-ada"),
			createObjectUrl: () => `blob:test-${++blobCounter}`,
			revokeObjectUrl: (url) => {
				revoked.push(url);
			}
		});

		const url = "/api/project-groups/grp-1/icon?v=h1";
		const listenerA = vi.fn();
		const listenerB = vi.fn();

		cache.acquire(url, listenerA);
		cache.acquire(url, listenerB);

		await vi.waitFor(() => {
			expect(cache.getResolvedUrl(url)).toBe("blob:test-1");
		});
		expect(calls).toEqual([{ url, auth: "Bearer token-ada" }]);
		expect(listenerA).toHaveBeenCalledTimes(1);
		expect(listenerB).toHaveBeenCalledTimes(1);

		// Releasing one of two holders keeps the blob URL alive.
		cache.release(url, listenerA);
		expect(revoked).toEqual([]);
		expect(cache.getResolvedUrl(url)).toBe("blob:test-1");

		// Releasing the last holder revokes the blob URL.
		cache.release(url, listenerB);
		expect(revoked).toEqual(["blob:test-1"]);
		expect(cache.getResolvedUrl(url)).toBeNull();

		// Acquiring again and clearing (e.g. sign-out) revokes all active blob URLs.
		cache.acquire("/api/themes/backgrounds/bg-1", listenerA);
		await vi.waitFor(() => {
			expect(cache.getResolvedUrl("/api/themes/backgrounds/bg-1")).toBe("blob:test-2");
		});
		cache.clear();
		expect(revoked).toEqual(["blob:test-1", "blob:test-2"]);
		expect(cache.getResolvedUrl("/api/themes/backgrounds/bg-1")).toBeNull();
	});

	it("discards late in-flight responses after release and skips blob creation on HTTP errors", async () => {
		let resolveSlow!: (response: Response) => void;
		const createObjectUrl = vi.fn(() => "blob:late");
		const cache = new AuthenticatedImageCache({
			fetch: (async (input: RequestInfo | URL) => {
				if (String(input).includes("slow")) {
					return await new Promise<Response>((resolve) => {
						resolveSlow = resolve;
					});
				}
				return new Response("Unauthorized", { status: 401 });
			}) as typeof fetch,
			getSession: () => createHostedSession("token-ada"),
			createObjectUrl,
			revokeObjectUrl: vi.fn()
		});

		const listener = vi.fn();
		cache.acquire("/api/themes/backgrounds/slow", listener);
		await vi.waitFor(() => {
			expect(resolveSlow).toBeTypeOf("function");
		});
		cache.release("/api/themes/backgrounds/slow", listener);

		resolveSlow(new Response(new Blob(["img"]), { status: 200 }));
		await Promise.resolve();
		await Promise.resolve();
		expect(createObjectUrl).not.toHaveBeenCalled();
		expect(listener).not.toHaveBeenCalled();

		cache.acquire("/api/themes/backgrounds/missing", listener);
		await vi.waitFor(() => {
			expect(cache.getResolvedUrl("/api/themes/backgrounds/missing")).toBeNull();
		});
		expect(createObjectUrl).not.toHaveBeenCalled();
		cache.release("/api/themes/backgrounds/missing", listener);
	});

	it("fetches protected images with x-agent-logbook-dev-user in local Dev user mode and never sends it in Entra mode", async () => {
		const calls: Array<{ url: string; auth: string | null; devUser: string | null; tenant: string | null }> = [];
		let devUser: string | null = "alice";
		let blobCounter = 0;
		const revoked: string[] = [];
		const localCache = new AuthenticatedImageCache({
			fetch: (async (input: RequestInfo | URL, init?: RequestInit) => {
				const headers = new Headers(init?.headers);
				calls.push({
					url: String(input),
					auth: headers.get("authorization"),
					devUser: headers.get(DEV_USER_HEADER_NAME),
					tenant: headers.get(TENANT_HEADER_NAME)
				});
				return new Response(new Blob(["png"], { type: "image/png" }), { status: 200 });
			}) as typeof fetch,
			getSession: () => undefined,
			getLocalSession: () => ({ osUser: "roen", builtInDevUsers: ["alice", "bob"] }),
			getDevUser: () => devUser,
			getTenant: () => "t-team",
			createObjectUrl: () => `blob:dev-${++blobCounter}`,
			revokeObjectUrl: (url) => {
				revoked.push(url);
			}
		});

		const url = "/api/project-groups/grp-1/icon?v=h1";
		expect(localCache.shouldUseBlobUrl(url)).toBe(true);
		localCache.acquire(url, vi.fn());
		await vi.waitFor(() => {
			expect(localCache.getResolvedUrl(url)).toBe("blob:dev-1");
		});
		expect(calls).toEqual([{ url, auth: null, devUser: "alice", tenant: "t-team" }]);

		// Switching Dev user isolates cache keys and fetches with the new Dev user header.
		devUser = "bob";
		expect(localCache.getResolvedUrl(url)).toBeNull();
		localCache.acquire(url, vi.fn());
		await vi.waitFor(() => {
			expect(localCache.getResolvedUrl(url)).toBe("blob:dev-2");
		});
		expect(calls.at(-1)).toEqual({ url, auth: null, devUser: "bob", tenant: "t-team" });

		// Default OS user in local mode also uses blob URLs so x-agent-logbook-tenant is sent for shared tenants.
		devUser = null;
		expect(localCache.shouldUseBlobUrl(url)).toBe(true);
		localCache.acquire(url, vi.fn());
		await vi.waitFor(() => {
			expect(localCache.getResolvedUrl(url)).toBe("blob:dev-3");
		});
		expect(calls.at(-1)).toEqual({ url, auth: null, devUser: null, tenant: "t-team" });
		localCache.clear();
		expect(revoked).toEqual(["blob:dev-1", "blob:dev-2", "blob:dev-3"]);

		// Hosted Entra mode never sends x-agent-logbook-dev-user even if getDevUser returns a value.
		calls.length = 0;
		const hostedCache = new AuthenticatedImageCache({
			fetch: (async (input: RequestInfo | URL, init?: RequestInit) => {
				const headers = new Headers(init?.headers);
				calls.push({
					url: String(input),
					auth: headers.get("authorization"),
					devUser: headers.get(DEV_USER_HEADER_NAME),
					tenant: headers.get(TENANT_HEADER_NAME)
				});
				return new Response(new Blob(["png"], { type: "image/png" }), { status: 200 });
			}) as typeof fetch,
			getSession: () => createHostedSession("token-ada"),
			getDevUser: () => "alice",
			getTenant: () => "t-ada",
			createObjectUrl: () => `blob:hosted-${++blobCounter}`
		});
		hostedCache.acquire(url, vi.fn());
		await vi.waitFor(() => {
			expect(hostedCache.getResolvedUrl(url)).toBe("blob:hosted-4");
		});
		expect(calls).toEqual([{ url, auth: "Bearer token-ada", devUser: null, tenant: "t-ada" }]);
		hostedCache.clear();
	});
});
