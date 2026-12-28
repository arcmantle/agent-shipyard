import { afterEach, describe, expect, it, vi } from "vitest";
import { CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, resetThemeEngineForTest, type ThemeApiClient } from "@arcmantle/theme-studio";

import { startCanvasLiveReload } from "./canvas-live-reload.js";
import { SELECTED_TENANT_STORAGE_KEY, setActiveTenant } from "./tenant-storage.js";
import { createLogbookThemeApiClient } from "./theme-client.js";

function fakeSource() {
	const source = { onmessage: null as ((message: MessageEvent<string>) => void) | null, onerror: null, close: vi.fn() };
	return source;
}

describe("canvas live reload", () => {
	afterEach(() => {
		window.history.replaceState({}, "", "/");
		window.localStorage.clear();
		setActiveTenant(null);
		resetThemeEngineForTest();
	});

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

	it("applies no script of the previous tenant when the tenant changes while it loads", async () => {
		window.history.replaceState({}, "", "/#tenant=work");
		const source = fakeSource();
		let release: (() => void) | undefined;
		const client = {
			getExternalEditorSupport: async () => true,
			getCanvasScript: async (id: string) => {
				await new Promise<void>((resolve) => { release = resolve; });
				return { id, sourceTs: "export function render() {}" };
			}
		} as unknown as ThemeApiClient;
		const update = vi.fn();
		window.addEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, update);

		const stop = await startCanvasLiveReload(client, { createEventSource: () => source as never });
		source.onmessage!({ data: JSON.stringify({ type: "canvas-script-changed", scriptId: "sc-9" }) } as MessageEvent<string>);
		await vi.waitFor(() => expect(release).toBeDefined());
		setActiveTenant("personal");
		release!();
		await new Promise((resolve) => setTimeout(resolve));

		expect(update).not.toHaveBeenCalled();
		window.removeEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, update);
		stop();
	});

	it("opens the URL hash tenant stream when it differs from localStorage and reconnects on tenant changes", async () => {
		window.localStorage.setItem(SELECTED_TENANT_STORAGE_KEY, "default");
		window.history.replaceState({}, "", "/#tenant=work");
		const opened: Array<{ url: string; source: ReturnType<typeof fakeSource> }> = [];
		const createEventSource = vi.fn((url: string) => {
			const source = fakeSource();
			opened.push({ url, source });
			return source as never;
		});
		const client = { getExternalEditorSupport: async () => true } as unknown as ThemeApiClient;

		const stop = await startCanvasLiveReload(client, { createEventSource });
		expect(opened.map((entry) => entry.url)).toEqual(["/events?tenant=work"]);

		setActiveTenant("personal");
		expect(opened[0]!.source.close).toHaveBeenCalledTimes(1);
		expect(opened.map((entry) => entry.url)).toEqual(["/events?tenant=work", "/events?tenant=personal"]);

		stop();
		expect(opened[1]!.source.close).toHaveBeenCalledTimes(1);

		setActiveTenant("default");
		expect(opened).toHaveLength(2);
	});
});
