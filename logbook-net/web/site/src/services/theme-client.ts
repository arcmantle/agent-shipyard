import { createHttpThemeApiClient, type ThemeApiClient } from "theme-studio";

import { getHostedSession, type HostedSession } from "./hosted-session.js";

export interface LogbookThemeApiClientOptions {
	baseUrl?: string;
	fetch?: typeof fetch;
	getSession?: () => HostedSession | undefined;
}

/**
 * Logbook's thin ThemeApiClient adapter over Theme Studio's HTTP client.
 * Includes the bearer Authorization header when an Entra hosted session is active.
 */
export function createLogbookThemeApiClient(options: LogbookThemeApiClientOptions = {}): ThemeApiClient {
	const readSession = options.getSession ?? getHostedSession;

	const getHeaders = async (): Promise<Record<string, string>> => {
		const session = readSession();
		if (!session?.getAuthHeaders) {
			return {};
		}
		return await session.getAuthHeaders();
	};
	const fetchImpl = options.fetch ?? ((input: RequestInfo | URL, init?: RequestInit) => globalThis.fetch(input, init));
	let editorSupport: Promise<boolean> | undefined;

	const http = createHttpThemeApiClient({
		baseUrl: options.baseUrl ?? "/api/themes",
		fetch: options.fetch,
		getHeaders
	});

	return {
		...http,
		// Only the Local API host sets localEditor in /site-config.json. A remote production host never does, so its UI hides the editor buttons.
		getExternalEditorSupport() {
			editorSupport ??= (async () => {
				try {
					const response = await fetchImpl("/site-config.json", { cache: "no-store", headers: await getHeaders() });
					if (!response.ok) {
						return false;
					}
					return ((await response.json()) as { localEditor?: unknown }).localEditor === true;
				} catch {
					return false;
				}
			})();
			return editorSupport;
		}
	};
}
