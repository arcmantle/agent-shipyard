import { getHostedSession } from "./hosted-session.js";

const TOKEN_HEADER = "x-asana-access-token";
const STORAGE_KEY_PREFIX = "agent-logbook-asana-token:";

/** Per signed-in user, so a second login in the same tab never sends the first user's token. A local site has no key. */
function storageKey(): string | undefined {
	const session = getHostedSession();
	return session && `${STORAGE_KEY_PREFIX}${session.account.username}`;
}

/** The Asana Personal Access Token that the signed-in user of a hosted site keeps in this tab, or null. */
export function readAsanaToken(): string | null {
	const key = storageKey();
	if (!key) return null;
	try {
		return sessionStorage.getItem(key);
	} catch {
		return null;
	}
}

/** Keeps the token in this tab. Null or a blank token removes it. A local site keeps nothing. */
export function writeAsanaToken(token: string | null): void {
	const key = storageKey();
	if (!key) return;
	const value = token?.trim();
	if (!value) {
		sessionStorage.removeItem(key);
		return;
	}
	// Anything else cannot travel in a request header.
	if (!/^[!-~]+$/.test(value)) {
		throw new Error("This is not an Asana token: it has spaces or other characters that a token cannot have.");
	}
	sessionStorage.setItem(key, value);
}

export function addAsanaTokenHeader(headers: Headers): void {
	const token = readAsanaToken();
	if (token) headers.set(TOKEN_HEADER, token);
}
