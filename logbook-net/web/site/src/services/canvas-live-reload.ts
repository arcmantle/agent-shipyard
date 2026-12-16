import { applyExternalCanvasScriptUpdate, type ThemeApiClient } from "theme-studio";

export interface CanvasLiveReloadOptions {
	eventsUrl?: string;
	createEventSource?: (url: string) => Pick<EventSource, "close" | "onmessage" | "onerror">;
}

/**
 * On the Local API host, listens to the /events stream for canvas scripts that an external editor (Zed or VS Code) saved.
 * Each save loads the stored script again and reloads the active canvas backdrop and any open Theme Studio.
 * A host without the local editor bridge opens no stream. Returns a function that stops the listener.
 */
export async function startCanvasLiveReload(client: ThemeApiClient, options: CanvasLiveReloadOptions = {}): Promise<() => void> {
	if (!(await client.getExternalEditorSupport?.())) {
		return () => {};
	}

	const source = (options.createEventSource ?? ((url: string) => new EventSource(url)))(options.eventsUrl ?? "/events");
	source.onmessage = (message: MessageEvent<string>) => {
		let event: { type?: string; scriptId?: string };
		try {
			event = JSON.parse(message.data) as { type?: string; scriptId?: string };
		} catch {
			return;
		}
		if (event.type !== "canvas-script-changed" || !event.scriptId) {
			return;
		}
		void client
			.getCanvasScript(event.scriptId)
			.then((script) => applyExternalCanvasScriptUpdate(script.id, script.sourceTs))
			.catch(() => {
				// The next save reloads the script again.
			});
	};
	return () => source.close();
}
