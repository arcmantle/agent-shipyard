import { afterEach, describe, expect, it, vi } from "vitest";
import { CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, resetThemeEngineForTest, type ThemeApiClient } from "theme-studio";

import { startCanvasLiveReload } from "./canvas-live-reload.js";
import { createLogbookThemeApiClient } from "./theme-client.js";

function fakeSource() {
	const source = { onmessage: null as ((message: MessageEvent<string>) => void) | null, onerror: null, close: vi.fn() };
	return source;
}

describe("canvas live reload", () => {
	afterEach(() => resetThemeEngineForTest());

	it("reports editor support from /site-config.json only when the host sets localEditor", async () => {
		const respond = (body: unknown) => vi.fn(async () => new Response(JSON.stringify(body), { status: 200 }));
		const local = createLogbookThemeApiClient({ fetch: respond({ localEditor: true }) as unknown as typeof fetch, getSession: () => undefined });
		const remote = createLogbookThemeApiClient({ fetch: respond({ currentTenant: "t" }) as unknown as typeof fetch, getSession: () => undefined });

		expect(await local.getExternalEditorSupport!()).toBe(true);
		expect(await remote.getExternalEditorSupport!()).toBe(false);
	});

	it("opens no event stream on a host without the local editor bridge", async () => {
		const create = vi.fn();
		const client = { getExternalEditorSupport: async () => false } as unknown as ThemeApiClient;

		await startCanvasLiveReload(client, { createEventSource: create });

		expect(create).not.toHaveBeenCalled();
	});

	it("loads the saved script again on a canvas-script-changed event and ignores other events", async () => {
		const source = fakeSource();
		const getCanvasScript = vi.fn(async (id: string) => ({ id, sourceTs: "export function render() { /* v2 */ }" }));
		const client = { getExternalEditorSupport: async () => true, getCanvasScript } as unknown as ThemeApiClient;
		const updates: Array<{ scriptId: string; sourceTs: string }> = [];
		window.addEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, (event) => updates.push((event as CustomEvent).detail), { once: true });

		const stop = await startCanvasLiveReload(client, { createEventSource: () => source as never });
		source.onmessage!({ data: JSON.stringify({ type: "snapshot-changed" }) } as MessageEvent<string>);
		source.onmessage!({ data: "not json" } as MessageEvent<string>);
		source.onmessage!({ data: JSON.stringify({ type: "canvas-script-changed", scriptId: "sc-9" }) } as MessageEvent<string>);
		await vi.waitFor(() => expect(updates).toHaveLength(1));

		expect(getCanvasScript).toHaveBeenCalledTimes(1);
		expect(updates[0]).toEqual({ scriptId: "sc-9", sourceTs: "export function render() { /* v2 */ }" });
		stop();
		expect(source.close).toHaveBeenCalled();
	});
});
