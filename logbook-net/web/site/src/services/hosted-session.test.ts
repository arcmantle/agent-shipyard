import { ErrorResponse, ErrorTimeout, type UserManagerSettings } from "oidc-client-ts";
import { afterEach, describe, expect, it, vi } from "vitest";

import { DEV_USER_HEADER_NAME, DEV_USER_STORAGE_KEY } from "../tenancy/tenant-header.js";
import {
	getHostedSession,
	getLocalDevUser,
	getLocalSession,
	onLocalDevUserChanged,
	setLocalDevUser,
	startHostedSession,
	type OidcUser,
	type OidcUserManager
} from "./hosted-session.js";

const ISSUER = "https://auth.example.com";
const CLIENT = "312345678901234567";
const SCOPES = ["openid", "profile", "email", "offline_access"];
const ORIGIN = "https://logbook.example";

type FakeClient = OidcUserManager & { settings?: UserManagerSettings };

function makeUser(options: {
	username?: string;
	name?: string;
	token?: string;
	expired?: boolean;
	state?: unknown;
} = {}): OidcUser {
	const username = options.username ?? "ada@example.com";
	return {
		access_token: options.token ?? "token",
		expired: options.expired ?? false,
		state: options.state,
		profile: {
			sub: `sub-${username}`,
			iss: ISSUER,
			aud: CLIENT,
			exp: Math.floor(Date.now() / 1000) + 3600,
			iat: Math.floor(Date.now() / 1000),
			preferred_username: username,
			email: username,
			name: options.name ?? username
		}
	};
}

function fakeClient(options: {
	account?: string;
	token?: string;
	expired?: boolean;
	renewedToken?: string;
	callbackUser?: OidcUser | undefined;
	silentCallback?: boolean;
} = {}) {
	const initialUser = options.account
		? makeUser({ username: options.account, token: options.token, expired: options.expired })
		: null;
	const client = {
		getUser: vi.fn(async () => initialUser),
		signinRedirect: vi.fn(async () => {}),
		signinCallback: vi.fn(async () => {
			if (options.silentCallback) {
				return undefined;
			}
			return options.callbackUser ?? initialUser ?? makeUser({ username: "ada@example.com", token: options.token });
		}),
		signinSilent: vi.fn(async () => makeUser({
			username: options.account ?? "ada@example.com",
			token: options.renewedToken ?? options.token ?? "renewed-token",
			expired: false
		})),
		signoutRedirect: vi.fn(async () => {})
	};
	return client as unknown as FakeClient & typeof client;
}

function fakeWindow(routes: Record<string, (init?: RequestInit) => Response>, url = `${ORIGIN}/#page=list&target=issue`) {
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
	const replaceState = vi.fn((_data: unknown, _unused: string, nextUrl?: string | URL | null) => {
		if (nextUrl) {
			win.location = new URL(String(nextUrl), ORIGIN) as unknown as Location;
		}
	});
	const win = {
		location: new URL(url) as unknown as Location,
		history: { replaceState } as unknown as History,
		EventSource: undefined as unknown as typeof EventSource,
		sessionStorage,
		fetch: vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const parsed = new URL(String(input), ORIGIN);
			const headers = new Headers(init?.headers);
			calls.push({
				url: parsed.href,
				authorization: headers.get("authorization"),
				devUser: headers.get(DEV_USER_HEADER_NAME),
				tenant: headers.get("x-agent-logbook-tenant")
			});
			const route = routes[parsed.origin === ORIGIN ? parsed.pathname : parsed.href];
			return route ? route(init) : new Response("missing", { status: 404 });
		}) as unknown as typeof fetch
	};
	return { win, calls, sessionStorage, replaceState };
}

const discovery = () => Response.json({
	auth: {
		provider: "oidc",
		issuer: ISSUER,
		clientId: CLIENT,
		scopes: SCOPES,
		audience: "agent-logbook-api"
	}
});
const localDiscovery = () => Response.json({ auth: { provider: "local", user: "roen", devUsers: ["alice", "bob"] } });

afterEach(() => {
	vi.useRealTimers();
});

describe("startHostedSession", () => {
	it("leaves the site unauthenticated when discovery is missing or invalid", async () => {
		const missing = fakeWindow({});
		const originalFetch = missing.win.fetch;
		const createClient = vi.fn();

		await expect(startHostedSession({ win: missing.win, createClient })).resolves.toBeUndefined();
		expect(createClient).not.toHaveBeenCalled();
		expect(missing.win.fetch).toBe(originalFetch);

		const invalid = fakeWindow({
			"/.well-known/agent-logbook": () => Response.json({ auth: { provider: "oidc", issuer: "not-a-url", clientId: CLIENT } })
		});
		await expect(startHostedSession({ win: invalid.win, createClient })).resolves.toBeUndefined();
		expect(createClient).not.toHaveBeenCalled();
	});

	it("starts standard OIDC PKCE sign-in with advertised issuer, clientId, and scopes and saves the return path", async () => {
		const { win } = fakeWindow({ "/.well-known/agent-logbook": discovery });
		const client = fakeClient();

		void startHostedSession({ win, createClient: (settings) => Object.assign(client, { settings }) });
		await vi.waitFor(() => expect(client.signinRedirect).toHaveBeenCalledWith({ state: "/#page=list&target=issue" }));
		expect(client.settings).toMatchObject({
			authority: ISSUER,
			client_id: CLIENT,
			redirect_uri: `${ORIGIN}/`,
			post_logout_redirect_uri: `${ORIGIN}/`,
			response_type: "code",
			scope: SCOPES.join(" ")
		});
		expect(client.settings?.userStore).toBeDefined();
		expect(JSON.stringify(client.settings)).not.toMatch(/secret/i);
	});

	it("completes the OIDC redirect callback, cleans the URL, restores the return hash, and does not redirect again on 401", async () => {
		const callbackUrl = `${ORIGIN}/?code=abc123&state=xyz789`;
		const { win, replaceState } = fakeWindow(
			{
				"/.well-known/agent-logbook": discovery,
				"/api/project-summary": () => new Response("", { status: 401 })
			},
			callbackUrl
		);
		const client = fakeClient({
			callbackUser: makeUser({ username: "eve@example.com", name: "Eve", token: "token-eve", state: "/#page=list&target=issue" })
		});

		const session = await startHostedSession({ win, createClient: () => client });

		expect(client.signinCallback).toHaveBeenCalledWith(callbackUrl);
		expect(replaceState).toHaveBeenCalledWith(null, "", "/#page=list&target=issue");
		expect(session?.account).toEqual({ name: "Eve", username: "eve@example.com" });
		await expect(win.fetch("/api/project-summary")).resolves.toMatchObject({ status: 401 });
		expect(client.signinRedirect).not.toHaveBeenCalled();
	});

	it("keeps a silent iframe callback pending without redirecting or mounting the app", async () => {
		const callbackUrl = `${ORIGIN}/?code=silent123&state=silent789`;
		const { win, replaceState } = fakeWindow({ "/.well-known/agent-logbook": discovery }, callbackUrl);
		const client = fakeClient({ silentCallback: true });

		let settled = false;
		void startHostedSession({ win, createClient: () => client }).then(() => {
			settled = true;
		});

		await vi.waitFor(() => expect(client.signinCallback).toHaveBeenCalledWith(callbackUrl));
		await Promise.resolve();
		expect(settled).toBe(false);
		expect(replaceState).not.toHaveBeenCalled();
		expect(client.signinRedirect).not.toHaveBeenCalled();
	});

	it("authorizes same-origin data requests only, renews expired tokens silently, and falls back to interactive sign-in when required", async () => {
		const { win, calls } = fakeWindow({
			"/.well-known/agent-logbook": discovery,
			"/api/project-summary": () => Response.json({ ok: true }),
			"/api/rejected": () => new Response("", { status: 401 }),
			"https://elsewhere.example/data": () => Response.json({})
		});
		const client = fakeClient({ account: "ada@example.com", token: "token-ada", renewedToken: "token-ada-v2" });
		const session = await startHostedSession({ win, createClient: () => client });

		expect(session?.account.username).toBe("ada@example.com");
		await win.fetch("/api/project-summary?tenant=x");
		await win.fetch("https://elsewhere.example/data");
		expect(calls.slice(-2).map((call) => call.authorization)).toEqual(["Bearer token-ada", null]);

		// When the stored token expires, concurrent requests share one silent renewal.
		client.getUser.mockResolvedValueOnce(makeUser({ username: "ada@example.com", token: "token-ada", expired: true }));
		client.getUser.mockResolvedValueOnce(makeUser({ username: "ada@example.com", token: "token-ada", expired: true }));
		await Promise.all([win.fetch("/api/project-summary"), win.fetch("/api/project-summary")]);
		expect(client.signinSilent).toHaveBeenCalledTimes(1);
		expect(calls.slice(-2).map((call) => call.authorization)).toEqual(["Bearer token-ada-v2", "Bearer token-ada-v2"]);

		// Concurrent 401s share one interactive sign-in redirect instead of racing PKCE state.
		let finishRedirect!: () => void;
		client.signinRedirect.mockImplementationOnce(() => new Promise<void>((resolve) => { finishRedirect = resolve; }));
		void win.fetch("/api/rejected");
		void win.fetch("/api/rejected");
		await vi.waitFor(() => expect(client.signinRedirect).toHaveBeenCalledTimes(1));
		finishRedirect();
		await Promise.resolve();

		// An OIDC interaction-required error during silent renewal triggers interactive sign-in.
		client.getUser.mockResolvedValueOnce(makeUser({ username: "ada@example.com", token: "token-ada", expired: true }));
		client.signinSilent.mockRejectedValueOnce(new ErrorResponse({ error: "login_required", error_description: "Sign-in is required." }));
		void win.fetch("/api/project-summary");
		await vi.waitFor(() => expect(client.signinRedirect).toHaveBeenCalledTimes(2));

		// A silent renewal timeout also triggers interactive sign-in.
		client.getUser.mockResolvedValueOnce(makeUser({ username: "ada@example.com", token: "token-ada", expired: true }));
		client.signinSilent.mockRejectedValueOnce(new ErrorTimeout("Silent renew timed out"));
		void win.fetch("/api/project-summary");
		await vi.waitFor(() => expect(client.signinRedirect).toHaveBeenCalledTimes(3));

		// A transient network error during silent renewal rethrows without redirecting.
		client.getUser.mockResolvedValueOnce(makeUser({ username: "ada@example.com", token: "token-ada", expired: true }));
		client.signinSilent.mockRejectedValueOnce(new Error("network"));
		await expect(win.fetch("/api/project-summary")).rejects.toThrow("network");
		expect(client.signinRedirect).toHaveBeenCalledTimes(3);

		await session!.signOut();
		expect(client.signoutRedirect).toHaveBeenCalledTimes(1);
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

	it("never activates local Dev user state or sends x-agent-logbook-dev-user in hosted OIDC mode", async () => {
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
