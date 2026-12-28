import { createHttpThemeApiClient, type ThemeApiClient } from "@arcmantle/theme-studio";

import { getHostedSession, type HostedSession } from "./hosted-session.js";
import { TENANT_HEADER_NAME, getActiveTenant } from "./tenant-storage.js";

export interface LogbookThemeApiClientOptions {
	baseUrl?: string;
	fetch?: typeof fetch;
	getSession?: () => HostedSession | undefined;
	getTenant?: () => string | null;
}

/**
 * Logbook's thin ThemeApiClient adapter over Theme Studio's HTTP client.
 * Includes the bearer Authorization header when an Entra hosted session is active,
 * and the x-agent-logbook-tenant header when a local tenant is selected.
 */
export function createLogbookThemeApiClient(options: LogbookThemeApiClientOptions = {}): ThemeApiClient {
	const readSession = options.getSession ?? getHostedSession;
	const readTenant = options.getTenant ?? getActiveTenant;

	const getAuthHeaders = async (): Promise<Record<string, string>> => {
		const session = readSession();
		if (!session?.getAuthHeaders) {
			return {};
		}
		return await session.getAuthHeaders();
	};

	const getHeaders = async (): Promise<Record<string, string>> => {
		// Read before the token request: a switch during that request must not move this one to another tenant.
		const tenant = readTenant();
		const headers = await getAuthHeaders();
		if (tenant) {
			return { ...headers, [TENANT_HEADER_NAME]: tenant };
		}
		return headers;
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
					const response = await fetchImpl("/site-config.json", { cache: "no-store", headers: await getAuthHeaders() });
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
