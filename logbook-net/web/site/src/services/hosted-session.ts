import {
	ErrorResponse,
	ErrorTimeout,
	UserManager,
	WebStorageStateStore,
	type User,
	type UserManagerSettings
} from "oidc-client-ts";

import { DEV_USER_HEADER_NAME, DEV_USER_STORAGE_KEY, TENANT_HEADER_NAME } from "../tenancy/tenant-header.js";

export type HostedSession = {
	account: { name?: string; username: string };
	signOut: () => Promise<void>;
	getAuthHeaders?: () => Promise<Record<string, string>>;
};

export type LocalSession = {
	osUser: string;
	builtInDevUsers: readonly string[];
};

export type OidcUser = Pick<User, "access_token" | "expired" | "profile" | "state">;

export type OidcUserManager = {
	getUser: () => Promise<OidcUser | null>;
	signinRedirect: (args?: { state?: unknown }) => Promise<void>;
	signinCallback: (url?: string) => Promise<OidcUser | undefined>;
	signinSilent: () => Promise<OidcUser | null>;
	signoutRedirect: () => Promise<void>;
};

type HostedWindow = Pick<Window, "fetch" | "location"> & {
	EventSource: typeof EventSource;
	history?: Pick<History, "replaceState">;
	sessionStorage?: Storage;
};

type HostedSessionOptions = {
	win?: HostedWindow;
	createClient?: (settings: UserManagerSettings) => OidcUserManager;
};

type DiscoveryAuth = {
	provider?: string;
	issuer?: string;
	clientId?: string;
	cliClientId?: string;
	scopes?: unknown;
	audience?: string;
	user?: string;
	devUsers?: unknown;
};

const DEFAULT_OIDC_SCOPES = ["openid", "profile", "email"] as const;
const INTERACTION_REQUIRED_ERRORS = new Set([
	"interaction_required",
	"login_required",
	"consent_required",
	"account_selection_required",
	"invalid_grant"
]);
const OIDC_CALLBACK_PARAMS = ["code", "state", "session_state", "iss", "error", "error_description"];
const never = <T>() => new Promise<T>(() => {});

let current: HostedSession | undefined;
let localSession: LocalSession | undefined;
let localDevUser: string | null = null;
let localSessionStorage: Storage | undefined;
const sessionEndedListeners = new Set<() => void>();
const devUserListeners = new Set<(devUser: string | null) => void>();

export function getHostedSession(): HostedSession | undefined {
	return current;
}

export function getLocalSession(): LocalSession | undefined {
	return current ? undefined : localSession;
}

export function getLocalDevUser(): string | null {
	return current || !localSession ? null : localDevUser;
}

export function setLocalDevUser(name: string | null): boolean {
	if (current || !localSession) {
		return false;
	}
	let normalized: string | null = null;
	if (name !== null) {
		if (typeof name !== "string") {
			return false;
		}
		const validation = validateLocalDevUserName(name);
		if (!validation.ok) {
			return false;
		}
		normalized = validation.value;
	}
	if (normalized === localDevUser) {
		return true;
	}
	localDevUser = normalized;
	writeStoredDevUser(localSessionStorage, normalized);
	notifyDevUserChanged(normalized);
	return true;
}

export function onHostedSessionEnded(listener: () => void): () => void {
	sessionEndedListeners.add(listener);
	return () => {
		sessionEndedListeners.delete(listener);
	};
}

export function onLocalDevUserChanged(listener: (devUser: string | null) => void): () => void {
	devUserListeners.add(listener);
	return () => {
		devUserListeners.delete(listener);
	};
}

function notifyHostedSessionEnded(): void {
	for (const listener of Array.from(sessionEndedListeners)) {
		listener();
	}
}

function notifyDevUserChanged(devUser: string | null): void {
	for (const listener of Array.from(devUserListeners)) {
		listener(devUser);
	}
}

export const MAX_DEV_USER_NAME_LENGTH = 128;
const HEADER_SAFE_ASCII = /^[\x20-\x7e]+$/;

export type LocalDevUserValidation =
	| { ok: true; value: string }
	| { ok: false; error: string };

export function validateLocalDevUserName(name: string): LocalDevUserValidation {
	const trimmed = name.trim();
	if (trimmed.length === 0) {
		return { ok: false, error: "Enter a Dev user name." };
	}
	if (trimmed.length > MAX_DEV_USER_NAME_LENGTH) {
		return { ok: false, error: `Use at most ${MAX_DEV_USER_NAME_LENGTH} characters.` };
	}
	if (!HEADER_SAFE_ASCII.test(trimmed)) {
		return { ok: false, error: "Use printable ASCII characters only." };
	}
	return { ok: true, value: trimmed };
}

function readStoredDevUser(storage: Storage | undefined): string | null {
	try {
		const raw = storage?.getItem(DEV_USER_STORAGE_KEY);
		if (typeof raw !== "string") {
			return null;
		}
		const validation = validateLocalDevUserName(raw);
		return validation.ok ? validation.value : null;
	} catch {
		return null;
	}
}

function writeStoredDevUser(storage: Storage | undefined, value: string | null): void {
	try {
		if (!storage) {
			return;
		}
		if (value) {
			storage.setItem(DEV_USER_STORAGE_KEY, value);
		} else {
			storage.removeItem(DEV_USER_STORAGE_KEY);
		}
	} catch {
		// Ignore storage access errors.
	}
}

function clearLocalSession(): void {
	const hadDevUser = localDevUser !== null;
	localSession = undefined;
	localDevUser = null;
	localSessionStorage = undefined;
	if (hadDevUser) {
		notifyDevUserChanged(null);
	}
}

function isProtectedPath(pathname: string): boolean {
	return pathname === "/site-config.json" || pathname === "/events" || pathname.startsWith("/api/");
}

function parseIssuerUrl(issuer: unknown): string | undefined {
	if (typeof issuer !== "string") {
		return undefined;
	}
	const trimmed = issuer.trim();
	if (trimmed.length === 0) {
		return undefined;
	}
	try {
		const parsed = new URL(trimmed);
		return parsed.protocol === "https:" || parsed.protocol === "http:" ? trimmed : undefined;
	} catch {
		return undefined;
	}
}

function parseScopes(scopes: unknown): string[] {
	if (!Array.isArray(scopes)) {
		return [...DEFAULT_OIDC_SCOPES];
	}
	const normalized = scopes
		.filter((entry): entry is string => typeof entry === "string" && entry.trim().length > 0)
		.map((entry) => entry.trim());
	return normalized.length > 0 ? normalized : [...DEFAULT_OIDC_SCOPES];
}

function isOidcRedirectCallback(location: Location): boolean {
	const params = new URLSearchParams(location.search);
	return params.has("state") && (params.has("code") || params.has("error"));
}

function resolveReturnUrl(location: Location, state: unknown): string {
	if (typeof state === "string" && state.startsWith("/") && !state.startsWith("//")) {
		return state;
	}
	const params = new URLSearchParams(location.search);
	for (const key of OIDC_CALLBACK_PARAMS) {
		params.delete(key);
	}
	const search = params.toString();
	return `${location.pathname}${search ? `?${search}` : ""}${location.hash}`;
}

function isInteractionRequiredError(error: unknown): boolean {
	if (error instanceof ErrorTimeout) {
		return true;
	}
	if (error instanceof ErrorResponse) {
		return INTERACTION_REQUIRED_ERRORS.has(error.error ?? "");
	}
	return false;
}

function toAccount(user: OidcUser): { name?: string; username: string } {
	const profile = user.profile;
	const name = typeof profile?.name === "string" && profile.name.trim().length > 0 ? profile.name.trim() : undefined;
	const username =
		[profile?.preferred_username, profile?.email, profile?.sub]
			.find((value): value is string => typeof value === "string" && value.trim().length > 0)
			?.trim() ?? "user";
	return name ? { name, username } : { username };
}

/**
 * Signs the browser in through standard OIDC Authorization Code + PKCE when the serving host
 * advertises provider "oidc", or activates local loopback session metadata (with Dev user header
 * forwarding) when the host advertises provider "local".
 */
export async function startHostedSession(options: HostedSessionOptions = {}): Promise<HostedSession | undefined> {
	const win = options.win ?? window;
	const discovery = await win.fetch("/.well-known/agent-logbook", { cache: "no-store" }).catch(() => undefined);
	if (!discovery?.ok) {
		clearLocalSession();
		if (current) {
			current = undefined;
			notifyHostedSessionEnded();
		}
		return undefined;
	}
	const auth = ((await discovery.json().catch(() => undefined)) as { auth?: DiscoveryAuth } | undefined)?.auth;
	const storage = win.sessionStorage ?? (typeof sessionStorage !== "undefined" ? sessionStorage : undefined);
	if (auth?.provider === "local") {
		if (current) {
			current = undefined;
			notifyHostedSessionEnded();
		}
		const osUser = typeof auth.user === "string" && auth.user.trim().length > 0 ? auth.user.trim() : "local";
		const builtInDevUsers = Array.isArray(auth.devUsers)
			? auth.devUsers
				.filter((entry): entry is string => typeof entry === "string" && entry.trim().length > 0)
				.map((entry) => entry.trim())
			: [];
		localSession = { osUser, builtInDevUsers };
		localSessionStorage = storage;
		const restored = readStoredDevUser(storage);
		const changed = restored !== localDevUser;
		localDevUser = restored;
		if (changed) {
			notifyDevUserChanged(restored);
		}

		const origin = win.location.origin;
		const baseFetch = win.fetch.bind(win);
		const localFetch: typeof fetch = (input, init) => {
			const url = new URL(input instanceof Request ? input.url : String(input), win.location.href);
			if (url.origin !== origin || !isProtectedPath(url.pathname)) return baseFetch(input, init);
			const devUser = getLocalDevUser();
			if (!devUser) return baseFetch(input, init);
			const headers = new Headers(init?.headers ?? (input instanceof Request ? input.headers : undefined));
			if (!headers.has(DEV_USER_HEADER_NAME)) {
				headers.set(DEV_USER_HEADER_NAME, devUser);
			}
			return baseFetch(input, { ...init, headers });
		};
		win.fetch = localFetch;
		win.EventSource = createAuthorizedEventSource(localFetch);
		return undefined;
	}

	const issuer = parseIssuerUrl(auth?.issuer);
	const clientId = typeof auth?.clientId === "string" ? auth.clientId.trim() : "";
	if (auth?.provider !== "oidc" || !issuer || clientId.length === 0) {
		clearLocalSession();
		if (current) {
			current = undefined;
			notifyHostedSessionEnded();
		}
		return undefined;
	}

	clearLocalSession();

	const origin = win.location.origin;
	const scopes = parseScopes(auth.scopes);
	const settings: UserManagerSettings = {
		authority: issuer,
		client_id: clientId,
		redirect_uri: `${origin}/`,
		post_logout_redirect_uri: `${origin}/`,
		response_type: "code",
		scope: scopes.join(" "),
		// Per-tab storage keeps one person's token out of another browser profile or tab session.
		...(storage ? { userStore: new WebStorageStateStore({ store: storage }) } : {})
	};
	const client = (options.createClient ?? ((s) => new UserManager(s)))(settings);

	const returnUrl = () => `${win.location.pathname}${win.location.hash}`;
	let pendingRedirect: Promise<void> | undefined;
	const renewInteractively = async (): Promise<never> => {
		if (!pendingRedirect) {
			pendingRedirect = client.signinRedirect({ state: returnUrl() }).finally(() => {
				pendingRedirect = undefined;
			});
		}
		await pendingRedirect;
		return never();
	};

	let handledRedirect = false;
	let user: OidcUser | null;
	if (isOidcRedirectCallback(win.location)) {
		const callbackUser = await client.signinCallback(win.location.href);
		if (!callbackUser) {
			return never();
		}
		user = callbackUser;
		handledRedirect = true;
		const cleanUrl = resolveReturnUrl(win.location, user.state);
		win.history?.replaceState?.(null, "", cleanUrl);
	} else {
		user = await client.getUser();
	}

	if (!user) {
		return renewInteractively();
	}

	let activeUser: OidcUser = user;
	let pendingRenewal: Promise<OidcUser | null> | undefined;
	const renewSilently = (): Promise<OidcUser | null> => {
		if (!pendingRenewal) {
			pendingRenewal = client.signinSilent().finally(() => {
				pendingRenewal = undefined;
			});
		}
		return pendingRenewal;
	};

	const accessToken = async (): Promise<string> => {
		const stored = (await client.getUser()) ?? activeUser;
		if (stored && !stored.expired && stored.access_token) {
			activeUser = stored;
			return stored.access_token;
		}
		try {
			const renewed = await renewSilently();
			if (!renewed?.access_token) {
				return renewInteractively();
			}
			activeUser = renewed;
			return renewed.access_token;
		} catch (error) {
			if (isInteractionRequiredError(error)) {
				return renewInteractively();
			}
			throw error;
		}
	};

	if (activeUser.expired) {
		await accessToken();
	}

	const baseFetch = win.fetch.bind(win);
	const authorizedFetch: typeof fetch = async (input, init) => {
		const url = new URL(input instanceof Request ? input.url : String(input), win.location.href);
		if (url.origin !== origin || !isProtectedPath(url.pathname)) return baseFetch(input, init);
		const headers = new Headers(init?.headers ?? (input instanceof Request ? input.headers : undefined));
		headers.set("authorization", `Bearer ${await accessToken()}`);
		const response = await baseFetch(input, { ...init, headers });
		// A token rejected right after sign-in means access is denied; another redirect would loop.
		if (response.status === 401 && !handledRedirect) return renewInteractively();
		return response;
	};
	win.fetch = authorizedFetch;
	win.EventSource = createAuthorizedEventSource(authorizedFetch);

	current = {
		account: toAccount(activeUser),
		signOut: async () => {
			notifyHostedSessionEnded();
			await client.signoutRedirect();
		},
		getAuthHeaders: async () => ({ authorization: `Bearer ${await accessToken()}` })
	};
	return current;
}

const MAX_STREAM_RETRIES = 8;

/** EventSource cannot send an Authorization header, so hosted change events use a streamed fetch. */
function createAuthorizedEventSource(fetchEvents: typeof fetch): typeof EventSource {
	class AuthorizedEventSource extends EventTarget {
		public static readonly CONNECTING = 0;
		public static readonly OPEN = 1;
		public static readonly CLOSED = 2;

		public constructor(url: string) {
			super();
			this.url = url;
			void this.read();
		}

		public readonly url: string;
		public readonly CONNECTING = 0;
		public readonly OPEN = 1;
		public readonly CLOSED = 2;
		public readonly withCredentials = false;
		public readyState = 0;
		public onopen: ((event: Event) => void) | null = null;
		public onmessage: ((event: MessageEvent<string>) => void) | null = null;
		public onerror: ((event: Event) => void) | null = null;
		protected readonly controller = new AbortController();
		protected failures = 0;
		protected retryTimer: ReturnType<typeof setTimeout> | undefined;

		public close() {
			this.readyState = 2;
			clearTimeout(this.retryTimer);
			this.controller.abort();
		}

		protected emit(event: Event) {
			if (event.type === "open") this.onopen?.(event);
			if (event.type === "error") this.onerror?.(event);
			if (event instanceof MessageEvent) this.onmessage?.(event);
			this.dispatchEvent(event);
		}

		protected async read() {
			try {
				const headers: Record<string, string> = { accept: "text/event-stream" };
				// The stream address names its tenant, because a native EventSource cannot send headers. This one can.
				const tenant = new URL(this.url, "http://localhost/").searchParams.get("tenant");
				if (tenant) headers[TENANT_HEADER_NAME] = tenant;
				const response = await fetchEvents(this.url, { cache: "no-store", headers, signal: this.controller.signal });
				if (!response.ok || !response.body) throw new Error("Change events are unavailable.");
				this.readyState = 1;
				this.failures = 0;
				this.emit(new Event("open"));
				const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
				let buffer = "";
				for (;;) {
					const { done, value } = await reader.read();
					if (done) break;
					buffer = (buffer + value).replaceAll("\r\n", "\n");
					for (let end = buffer.indexOf("\n\n"); end >= 0; end = buffer.indexOf("\n\n")) {
						const data = buffer.slice(0, end).split("\n").filter((line) => line.startsWith("data:")).map((line) => line.slice(5).replace(/^ /, "")).join("\n");
						buffer = buffer.slice(end + 2);
						if (data) this.emit(new MessageEvent("message", { data }));
					}
				}
				throw new Error("Change events ended.");
			} catch {
				if (this.readyState === 2) return;
				this.failures += 1;
				// Retry with backoff (1 s up to 30 s). After the last try the stream stays closed.
				const retry = this.failures <= MAX_STREAM_RETRIES;
				this.readyState = retry ? 0 : 2;
				this.emit(new Event("error"));
				if (retry) {
					this.retryTimer = setTimeout(() => { void this.read(); }, Math.min(1000 * 2 ** (this.failures - 1), 30000));
				}
			}
		}
	}
	return AuthorizedEventSource as unknown as typeof EventSource;
}
