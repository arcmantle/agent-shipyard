import { applyExternalCanvasScriptUpdate, type ThemeApiClient } from "@arcmantle/theme-studio";

import { themeClientOfSelection } from "../tenancy/tenant-theme.js";
import { onLocalDevUserChanged } from "./hosted-session.js";
import { getActiveTenant, subscribeActiveTenant } from "./tenant-storage.js";

export interface CanvasLiveReloadOptions {
	eventsUrl?: string;
	createEventSource?: (url: string) => Pick<EventSource, "close" | "onmessage" | "onerror">;
}

function buildCanvasEventsUrl(tenant: string | null): string {
	return tenant ? `/events?${new URLSearchParams({ tenant })}` : "/events";
}

/**
 * On the Local API host, listens to the /events stream for canvas scripts that an external editor (Zed or VS Code) saved.
 * Each save loads the stored script again and reloads the active canvas backdrop and any open Theme Studio.
 * Reconnects to the active tenant's stream whenever the selected tenant changes.
 * A host without the local editor bridge opens no stream. Returns a function that stops the listener.
 */
export async function startCanvasLiveReload(client: ThemeApiClient, options: CanvasLiveReloadOptions = {}): Promise<() => void> {
	if (!(await client.getExternalEditorSupport?.())) {
		return () => {};
	}

	const createSource = options.createEventSource ?? ((url: string) => new EventSource(url));
	const handleMessage = (message: MessageEvent<string>) => {
		let event: { type?: string; scriptId?: string };
		try {
			event = JSON.parse(message.data) as { type?: string; scriptId?: string };
		} catch {
			return;
		}
		if (event.type !== "canvas-script-changed" || !event.scriptId) {
			return;
		}
		void themeClientOfSelection(client)
			.getCanvasScript(event.scriptId)
			.then((script) => applyExternalCanvasScriptUpdate(script.id, script.sourceTs))
			.catch(() => {
				// The next save reloads the script again.
			});
	};

	let stopped = false;
	let currentUrl: string | null = null;
	let source: Pick<EventSource, "close" | "onmessage" | "onerror"> | null = null;

	const connect = (tenant: string | null, force = false) => {
		if (stopped) {
			return;
		}
		const url = options.eventsUrl ?? buildCanvasEventsUrl(tenant);
		if (!force && source && url === currentUrl) {
			return;
		}
		source?.close();
		currentUrl = url;
		source = createSource(url);
		source.onmessage = handleMessage;
	};

	connect(getActiveTenant());
	const unsubscribeTenant = options.eventsUrl
		? () => {}
		: subscribeActiveTenant((tenant) => {
			connect(tenant);
		});
	const unsubscribeDevUser = onLocalDevUserChanged(() => {
		connect(getActiveTenant(), true);
	});

	return () => {
		stopped = true;
		unsubscribeTenant();
		unsubscribeDevUser();
		source?.close();
		source = null;
	};
}
