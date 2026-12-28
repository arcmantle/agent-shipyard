import { InteractionRequiredAuthError, type Configuration, type IPublicClientApplication } from "@azure/msal-browser";
import { afterEach, describe, expect, it, vi } from "vitest";

import { DEV_USER_HEADER_NAME, DEV_USER_STORAGE_KEY } from "../tenancy/tenant-header.js";
import { getHostedSession, getLocalDevUser, getLocalSession, onLocalDevUserChanged, setLocalDevUser, startHostedSession } from "./hosted-session.js";

const TENANT = "11111111-1111-4111-8111-111111111111";
const CLIENT = "22222222-2222-4222-8222-222222222222";
const ORIGIN = "https://logbook.example";

type FakeClient = IPublicClientApplication & { configuration?: Configuration };

function fakeClient(options: { account?: string; token?: string; silentFails?: boolean } = {}) {
	const account = options.account ? { username: options.account, name: options.account, homeAccountId: options.account } : undefined;
	const client = {
		initialize: vi.fn(async () => {}),
		handleRedirectPromise: vi.fn(async () => null),
		getAllAccounts: vi.fn(() => (account ? [account] : [])),
		setActiveAccount: vi.fn(),
		loginRedirect: vi.fn(async () => {}),
		logoutRedirect: vi.fn(async () => {}),
		acquireTokenRedirect: vi.fn(async () => {}),
		acquireTokenSilent: vi.fn(async () => {
			if (options.silentFails) throw new Error("interaction_required");
			return { accessToken: options.token ?? "token" };
		})
	};
	return client as unknown as FakeClient & typeof client;
}

function fakeWindow(routes: Record<string, (init?: RequestInit) => Response>) {
	const calls: Array<{ url: string; authorization: string | null; devUser: string | null; tenant: string | null }> = [];
	const storage = new Map<string, string>();
	const sessionStorage = {
		getItem: (key: string) => storage.get(key) ?? null,
		setItem: (key: string, value: string) => { storage.set(key, value); },
		removeItem: (key: string) => { storage.delete(key); },
		clear: () => { storage.clear(); },
		key: (index: number) => Array.from(storage.keys())[index] ?? null,
		get length() { return storage.size; }
	} as Storage;
	const win = {
		location: new URL(`${ORIGIN}/#page=list&target=issue`) as unknown as Location,
		EventSource: undefined as unknown as typeof EventSource,
		sessionStorage,
		fetch: vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = new URL(String(input), ORIGIN);
			const headers = new Headers(init?.headers);
			calls.push({
				url: url.href,
				authorization: headers.get("authorization"),
				devUser: headers.get(DEV_USER_HEADER_NAME),
				tenant: headers.get("x-agent-logbook-tenant")
			});
			const route = routes[url.origin === ORIGIN ? url.pathname : url.href];
			return route ? route(init) : new Response("missing", { status: 404 });
		}) as unknown as typeof fetch
	};
	return { win, calls, sessionStorage };
}

const discovery = () => Response.json({ auth: { provider: "entra", tenantId: TENANT, clientId: CLIENT } });
const localDiscovery = () => Response.json({ auth: { provider: "local", user: "roen", devUsers: ["alice", "bob"] } });

afterEach(() => {
	vi.useRealTimers();
});

describe("startHostedSession", () => {
	it("leaves the local CLI site unauthenticated when no discovery document exists", async () => {
		const { win } = fakeWindow({});
		const originalFetch = win.fetch;
		const createClient = vi.fn();

		await expect(startHostedSession({ win, createClient })).resolves.toBeUndefined();
		expect(createClient).not.toHaveBeenCalled();
		expect(win.fetch).toBe(originalFetch);
	});

	it("starts Entra sign-in with the API scope and returns to the requesting page", async () => {
		const { win } = fakeWindow({ "/.well-known/agent-logbook": discovery });
		const client = fakeClient();

		void startHostedSession({ win, createClient: (configuration) => Object.assign(client, { configuration }) });
		await vi.waitFor(() => expect(client.loginRedirect).toHaveBeenCalledWith({ scopes: [`api://${CLIENT}/access_as_user`] }));
		expect(client.configuration?.auth).toMatchObject({ clientId: CLIENT, authority: `https://login.microsoftonline.com/${TENANT}`, redirectUri: `${ORIGIN}/` });
		expect(client.configuration?.cache?.cacheLocation).toBe("sessionStorage");
		expect(JSON.stringify(client.configuration)).not.toMatch(/secret/i);
	});

	it("authorizes same-origin data requests only, and renews sign-in when access is rejected or expired", async () => {
		const { win, calls } = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/api/project-summary": () => Response.json({ ok: true }),
			"/api/rejected": () => new Response("", { status: 401 }),
			"https://elsewhere.example/data": () => Response.json({})
		});
		const client = fakeClient({ account: "ada@example.com", token: "token-ada" });
		const session = await startHostedSession({ win, createClient: () => client });

		expect(session?.account.username).toBe("ada@example.com");
		await win.fetch("/api/project-summary?tenant=x");
		await win.fetch("https://elsewhere.example/data");
		expect(calls.slice(-2).map((call) => call.authorization)).toEqual(["Bearer token-ada", null]);

		void win.fetch("/api/rejected");
		await vi.waitFor(() => expect(client.acquireTokenRedirect).toHaveBeenCalledTimes(1));

		client.acquireTokenSilent.mockRejectedValueOnce(new InteractionRequiredAuthError("interaction_required", "Sign-in is required."));
		void win.fetch("/api/project-summary");
		await vi.waitFor(() => expect(client.acquireTokenRedirect).toHaveBeenCalledTimes(2));

		client.acquireTokenSilent.mockRejectedValueOnce(new Error("network"));
		await expect(win.fetch("/api/project-summary")).rejects.toThrow("network");
		expect(client.acquireTokenRedirect).toHaveBeenCalledTimes(2);

		await session!.signOut();
		expect(client.logoutRedirect).toHaveBeenCalledWith({ account: expect.objectContaining({ username: "ada@example.com" }) });
	});

	it("reports denied access after a fresh sign-in instead of redirecting again", async () => {
		const { win } = fakeWindow({ "/.well-known/agent-logbook": discovery, "/api/project-summary": () => new Response("", { status: 401 }) });
		const client = fakeClient({ account: "eve@example.com" });
		client.handleRedirectPromise.mockResolvedValueOnce({ account: client.getAllAccounts()[0] } as never);
		await startHostedSession({ win, createClient: () => client });

		await expect(win.fetch("/api/project-summary")).resolves.toMatchObject({ status: 401 });
		expect(client.acquireTokenRedirect).not.toHaveBeenCalled();
	});

	it("keeps each signed-in user's token on that user's own requests and change events", async () => {
		const stream = () => new Response(new ReadableStream({
			start(controller) {
				controller.enqueue(new TextEncoder().encode('retry: 1000\r\ndata: {"type":"snapshot-changed","correlationId":"c1"}\r'));
				controller.enqueue(new TextEncoder().encode("\n\r\n"));
			}
		}), { headers: { "content-type": "text/event-stream" } });
		const ada = fakeWindow({ "/.well-known/agent-logbook": discovery, "/events": stream, "/site-config.json": () => Response.json({}) });
		const bob = fakeWindow({ "/.well-known/agent-logbook": discovery, "/site-config.json": () => Response.json({}) });
		await startHostedSession({ win: ada.win, createClient: () => fakeClient({ account: "ada@example.com", token: "token-ada" }) });
		await startHostedSession({ win: bob.win, createClient: () => fakeClient({ account: "bob@example.com", token: "token-bob" }) });

		await ada.win.fetch("/site-config.json");
		await bob.win.fetch("/site-config.json");
		const events = new ada.win.EventSource("/events");
		const message = await new Promise<string>((resolve) => { events.onmessage = (event) => resolve(event.data); });
		events.close();

		expect(JSON.parse(message)).toMatchObject({ correlationId: "c1" });
		expect(ada.calls.filter((call) => call.authorization).map((call) => call.authorization)).toEqual(["Bearer token-ada", "Bearer token-ada"]);
		expect(bob.calls.filter((call) => call.authorization).map((call) => call.authorization)).toEqual(["Bearer token-bob"]);
	});

	it("sends the tenant of the change stream address in x-agent-logbook-tenant", async () => {
		const tenants: Array<string | null> = [];
		const ada = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/events": (init) => {
				tenants.push(new Headers(init?.headers).get("x-agent-logbook-tenant"));
				return new Response(new ReadableStream({ start() {} }), { headers: { "content-type": "text/event-stream" } });
			}
		});
		await startHostedSession({ win: ada.win, createClient: () => fakeClient({ account: "ada@example.com", token: "token-ada" }) });

		const team = new ada.win.EventSource("/events?tenant=t-team&project=PROJ1");
		const own = new ada.win.EventSource("/events");

		await vi.waitFor(() => expect(tenants).toEqual(["t-team", null]));
		team.close();
		own.close();
	});

	it("opens the change stream again with backoff after an error", async () => {
		vi.useFakeTimers();
		let attempts = 0;
		const ada = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/site-config.json": () => Response.json({}),
			"/events": () => {
				attempts += 1;
				return attempts === 1 ? new Response("no", { status: 503 }) : new Response(new ReadableStream({ start() {} }), { headers: { "content-type": "text/event-stream" } });
			}
		});
		await startHostedSession({ win: ada.win, createClient: () => fakeClient({ account: "ada@example.com", token: "token-ada" }) });
		const events = new ada.win.EventSource("/events");
		const seen: string[] = [];
		events.onerror = () => seen.push("error");
		events.onopen = () => seen.push("open");
		await vi.advanceTimersByTimeAsync(0);
		expect(seen).toContain("error");
		expect(seen).not.toContain("open");
		expect(events.readyState).toBe(0);
		await vi.advanceTimersByTimeAsync(1000);
		expect(seen).toContain("open");
		expect(attempts).toBe(2);
		expect(events.readyState).toBe(1);
		events.close();
	});

	async function openFailingStream(responses: (attempt: number) => Response) {
		vi.useFakeTimers();
		let attempts = 0;
		const ada = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/site-config.json": () => Response.json({}),
			"/events": () => { attempts += 1; return responses(attempts); }
		});
		await startHostedSession({ win: ada.win, createClient: () => fakeClient({ account: "ada@example.com", token: "token-ada" }) });
		const events = new ada.win.EventSource("/events");
		return { events, attempts: () => attempts };
	}
	const fail = () => new Response("no", { status: 503 });
	const live = () => new Response(new ReadableStream({ start() {} }), { headers: { "content-type": "text/event-stream" } });

	it("doubles the retry delay up to the 30 s cap and stops after 8 tries", async () => {
		const { events, attempts } = await openFailingStream(fail);
		await vi.advanceTimersByTimeAsync(0);
		expect(attempts()).toBe(1);
		// Delays after failures 1 to 7: 1, 2, 4, 8, 16, 30, 30 s (32 s is capped).
		let expected = 1;
		for (const delay of [1000, 2000, 4000, 8000, 16000, 30000, 30000]) {
			await vi.advanceTimersByTimeAsync(delay - 1);
			expect(attempts()).toBe(expected);
			await vi.advanceTimersByTimeAsync(1);
			expected += 1;
			expect(attempts()).toBe(expected);
		}
		await vi.advanceTimersByTimeAsync(0);
		expect(expected).toBe(8);
		expect(events.readyState).toBe(0);
		// The 8th failure schedules the last retry; the 9th failure closes the stream.
		await vi.advanceTimersByTimeAsync(30000);
		expect(attempts()).toBe(9);
		expect(events.readyState).toBe(2);
		await vi.advanceTimersByTimeAsync(10 * 60 * 1000);
		expect(attempts()).toBe(9);
	});

	it("resets the failure counter when the stream opens", async () => {
		let release!: () => void;
		const { events, attempts } = await openFailingStream((attempt) => {
			if (attempt === 4) {
				return new Response(new ReadableStream({ start(controller) { release = () => controller.error(new Error("drop")); } }), { headers: { "content-type": "text/event-stream" } });
			}
			return fail();
		});
		await vi.advanceTimersByTimeAsync(0 + 1000 + 2000 + 4000);
		expect(attempts()).toBe(4);
		expect(events.readyState).toBe(1);
		release();
		await vi.advanceTimersByTimeAsync(0);
		expect(events.readyState).toBe(0);
		// The counter was reset, so the next retry waits 1 s, not 8 s.
		await vi.advanceTimersByTimeAsync(999);
		expect(attempts()).toBe(4);
		await vi.advanceTimersByTimeAsync(1);
		expect(attempts()).toBe(5);
		events.close();
	});

	it("clears a pending retry timer when the stream closes", async () => {
		const { events, attempts } = await openFailingStream(fail);
		await vi.advanceTimersByTimeAsync(0);
		expect(attempts()).toBe(1);
		events.close();
		await vi.advanceTimersByTimeAsync(60000);
		expect(attempts()).toBe(1);
		expect(events.readyState).toBe(2);
	});

	it("activates local loopback session metadata and forwards x-agent-logbook-dev-user on same-origin API and SSE requests", async () => {
		const { win, calls, sessionStorage } = fakeWindow({
			"/.well-known/agent-logbook": localDiscovery,
			"/api/tenants": () => Response.json({ tenants: [] }),
			"/site-config.json": () => Response.json({ localEditor: true }),
			"/events": () => new Response(new ReadableStream({ start() {} }), { headers: { "content-type": "text/event-stream" } }),
			"https://elsewhere.example/data": () => Response.json({})
		});

		await expect(startHostedSession({ win })).resolves.toBeUndefined();
		expect(getHostedSession()).toBeUndefined();
		expect(getLocalSession()).toEqual({ osUser: "roen", builtInDevUsers: ["alice", "bob"] });
		expect(getLocalDevUser()).toBeNull();

		await win.fetch("/api/tenants");
		expect(calls.at(-1)?.devUser).toBeNull();

		setLocalDevUser("alice");
		expect(getLocalDevUser()).toBe("alice");
		expect(sessionStorage.getItem(DEV_USER_STORAGE_KEY)).toBe("alice");

		await win.fetch("/api/tenants");
		await win.fetch("/site-config.json");
		await win.fetch("https://elsewhere.example/data");
		const events = new win.EventSource("/events?tenant=t-team&project=PROJ1");
		await vi.waitFor(() => expect(calls.some((call) => call.url.includes("/events"))).toBe(true));
		events.close();

		const apiCall = calls.find((call) => call.url.endsWith("/api/tenants") && call.devUser === "alice");
		const configCall = calls.find((call) => call.url.endsWith("/site-config.json"));
		const externalCall = calls.find((call) => call.url === "https://elsewhere.example/data");
		const eventsCall = calls.find((call) => call.url.includes("/events"));
		expect(apiCall?.devUser).toBe("alice");
		expect(configCall?.devUser).toBe("alice");
		expect(externalCall?.devUser).toBeNull();
		expect(eventsCall).toMatchObject({ devUser: "alice", tenant: "t-team" });

		// Restores persisted Dev user on reload in local mode.
		await startHostedSession({ win });
		expect(getLocalDevUser()).toBe("alice");

		// Rejects invalid non-null Dev user names without overwriting an active Dev user, changing storage, or notifying listeners.
		expect(setLocalDevUser("alice")).toBe(true);
		const listener = vi.fn();
		const unsubscribe = onLocalDevUserChanged(listener);
		try {
			expect(setLocalDevUser("alice\nadmin")).toBe(false);
			expect(setLocalDevUser("emoji-🚀")).toBe(false);
			expect(setLocalDevUser("   ")).toBe(false);
			expect(setLocalDevUser("")).toBe(false);
			expect(setLocalDevUser("a".repeat(129))).toBe(false);
			expect(getLocalDevUser()).toBe("alice");
			expect(sessionStorage.getItem(DEV_USER_STORAGE_KEY)).toBe("alice");
			expect(listener).not.toHaveBeenCalled();

			// Resetting to default OS user explicitly with null clears header, storage, and notifies listeners.
			expect(setLocalDevUser(null)).toBe(true);
			expect(getLocalDevUser()).toBeNull();
			expect(sessionStorage.getItem(DEV_USER_STORAGE_KEY)).toBeNull();
			expect(listener).toHaveBeenCalledTimes(1);
			expect(listener).toHaveBeenCalledWith(null);
		} finally {
			unsubscribe();
		}
		await win.fetch("/api/tenants");
		expect(calls.at(-1)?.devUser).toBeNull();

		// Corrupted stored value is ignored on reload.
		sessionStorage.setItem(DEV_USER_STORAGE_KEY, "emoji-🚀");
		await startHostedSession({ win });
		expect(getLocalDevUser()).toBeNull();
	});

	it("never activates local Dev user state or sends x-agent-logbook-dev-user in hosted Entra mode", async () => {
		const { win, calls, sessionStorage } = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/api/tenants": () => Response.json({ tenants: [] }),
			"/events": () => new Response(new ReadableStream({ start() {} }), { headers: { "content-type": "text/event-stream" } })
		});
		sessionStorage.setItem(DEV_USER_STORAGE_KEY, "alice");

		await startHostedSession({ win, createClient: () => fakeClient({ account: "ada@example.com", token: "token-ada" }) });
		setLocalDevUser("bob");

		expect(getHostedSession()?.account.username).toBe("ada@example.com");
		expect(getLocalSession()).toBeUndefined();
		expect(getLocalDevUser()).toBeNull();

		await win.fetch("/api/tenants");
		const events = new win.EventSource("/events?tenant=t-team");
		await vi.waitFor(() => expect(calls.some((call) => call.url.includes("/events"))).toBe(true));
		events.close();

		expect(calls.filter((call) => call.devUser !== null)).toEqual([]);
	});
});
