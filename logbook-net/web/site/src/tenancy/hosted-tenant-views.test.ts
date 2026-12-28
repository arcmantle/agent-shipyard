import { resetThemeEngineForTest, type ThemeItem } from "@arcmantle/theme-studio";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import "../agent-logbook-app.js";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { getHostedSession } from "../services/hosted-session.js";
import { setActiveTenant } from "../services/tenant-storage.js";
import { initializeLogbookTheme, THEME_CACHE_STORAGE_KEY } from "../services/theme-bootstrap.js";
import { createLogbookThemeApiClient } from "../services/theme-client.js";
import { createFakeHostedServer } from "./fake-hosted-server.test-support.js";

vi.mock("../services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("../services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

let server: ReturnType<typeof createFakeHostedServer>;

/** Starts the site at an address, as main.ts does. */
async function startSite(hash: string) {
	window.history.replaceState({}, "", `/${hash}`);
	initializeLogbookTheme({ apiClient: createLogbookThemeApiClient({ getSession: () => undefined }) });
	const app = document.createElement("agent-logbook-app");
	app.store = new AgentLogbookStore();
	document.body.appendChild(app);
	await vi.waitFor(() => expect(app.store.selectedTenant.get()).not.toBeNull());
	await app.updateComplete;
	return app;
}

/** Waits for the element. */
async function find<T extends Element>(root: Element, selector: string): Promise<T> {
	return await vi.waitFor(() => {
		const element = root.shadowRoot!.querySelector<T>(selector);
		expect(element, selector).not.toBeNull();
		return element!;
	});
}

async function changeAddress(app: HTMLElementTagNameMap["agent-logbook-app"], hash: string) {
	window.history.replaceState({}, "", `/${hash}`);
	await app.store.onPopState();
	await app.updateComplete;
}

const accent = () => document.documentElement.style.getPropertyValue("--accent");

beforeEach(() => {
	server = createFakeHostedServer();
	vi.spyOn(globalThis, "fetch").mockImplementation(server.fetch);
	vi.mocked(getHostedSession).mockReturnValue({ account: { username: "ada@example.com" }, signOut: async () => {} });
});

afterEach(() => {
	document.body.replaceChildren();
	setActiveTenant(null);
	window.localStorage.clear();
	window.history.replaceState({}, "", "/");
	resetThemeEngineForTest();
	vi.restoreAllMocks();
});

describe("views of a hosted tenant", () => {
	it("shows the theme of the new tenant when Theme Studio of the previous one closes with an unsaved preview", async () => {
		const app = await startSite("#tenant=t-team&page=themes");
		const studio = await find(app, "theme-studio");
		const themesTab = await find(studio, "theme-studio-themes-tab");
		const input = await find<HTMLInputElement>(themesTab, 'input[type="text"][data-token-key="--accent"]');
		await vi.waitFor(() => expect(input.value).toBe("#222222"));
		input.value = "#ff5500";
		input.dispatchEvent(new Event("input"));
		expect(accent()).toBe("#ff5500");

		await changeAddress(app, "#tenant=t-ada&page=themes");

		await vi.waitFor(() => expect(studio.isConnected).toBe(false));
		await vi.waitFor(() => expect(accent()).toBe("#111111"));
		const backdrop = await find<Element & { theme: ThemeItem }>(app, "theme-canvas-backdrop");
		await vi.waitFor(() => expect(backdrop.theme.backgroundMode).toBe("none"));
	});

	it.each([
		{ operation: "activate", type: "theme-activate", detail: { id: "theme-team" }, held: "/api/themes/theme-team/activate" },
		{ operation: "save and activate", type: "theme-save", detail: { activate: true }, held: "/api/themes/theme-team" },
		{ operation: "delete", type: "theme-delete", detail: null, held: "/api/themes/theme-team" }
	])("drops a slow theme answer that arrives after the tenant changed: $operation", async ({ type, detail, held }) => {
		vi.stubGlobal("confirm", () => true);
		const app = await startSite("#tenant=t-team&page=themes");
		const ready = async (value: string) => {
			const studio = await find(app, "theme-studio");
			const themesTab = await find(studio, "theme-studio-themes-tab");
			const input = await find<HTMLInputElement>(themesTab, 'input[type="text"][data-token-key="--accent"]');
			await vi.waitFor(() => expect(input.value).toBe(value));
			await vi.waitFor(() => expect(accent()).toBe(value));
			return themesTab;
		};
		const themesTab = await ready("#222222");
		let release: (() => void) | undefined;
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			const response = server.fetch(input, init);
			if (String(input) === held && init?.method) await new Promise<void>((resolve) => { release = resolve; });
			return response;
		});

		themesTab.dispatchEvent(new CustomEvent(type, { detail }));
		await vi.waitFor(() => expect(release).toBeDefined());
		await changeAddress(app, "#tenant=t-ada&page=themes");
		await ready("#111111");
		server.calls.length = 0;
		release!();
		await new Promise((resolve) => setTimeout(resolve));

		expect(accent()).toBe("#111111");
		expect(JSON.parse(window.localStorage.getItem(THEME_CACHE_STORAGE_KEY)!)).toMatchObject({ tenantId: "t-ada", tokens: { "--accent": "#111111" } });
		// No further read, and no write in the new tenant.
		expect(server.calls).toEqual([]);
	});

	it("loads the theme of the new tenant when Theme Studio of the previous one closes with a live preview", async () => {
		const app = await startSite("#tenant=t-team&page=themes");
		await vi.waitFor(() => expect(accent()).toBe("#222222"));
		const studio = await find(app, "theme-studio");
		await find(studio, "theme-studio-themes-tab");
		(studio as unknown as { controller: { toggleLivePreview(): void } }).controller.toggleLivePreview();
		let release: (() => void) | undefined;
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			const response = server.fetch(input, init);
			if (String(input).startsWith("/api/themes/active")) await new Promise<void>((resolve) => { release = resolve; });
			return response;
		});

		await changeAddress(app, "#tenant=t-ada&page=themes");
		await vi.waitFor(() => expect(studio.isConnected).toBe(false));
		await vi.waitFor(() => expect(release).toBeDefined());
		release!();

		await vi.waitFor(() => expect(accent()).toBe("#111111"));
	});

	it("keeps a theme that the user activates while the theme of the new tenant still loads", async () => {
		const app = await startSite("#tenant=t-ada");
		await vi.waitFor(() => expect(accent()).toBe("#111111"));
		let release: (() => void) | undefined;
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			if (!String(input).startsWith("/api/themes/active")) return server.fetch(input, init);
			await new Promise<void>((resolve) => { release = resolve; });
			return Response.json({ id: "theme-old", name: "Old", baseMode: "dark", tokens: { "--accent": "#999999" }, backgroundMode: "none" });
		});

		await changeAddress(app, "#tenant=t-team&page=themes");
		await vi.waitFor(() => expect(release).toBeDefined());
		const themesTab = await find(await find(app, "theme-studio"), "theme-studio-themes-tab");
		themesTab.dispatchEvent(new CustomEvent("theme-activate", { detail: { id: "theme-team" } }));
		await vi.waitFor(() => expect(accent()).toBe("#222222"));
		release!();
		await new Promise((resolve) => setTimeout(resolve));

		expect(accent()).toBe("#222222");
	});

	it("never keeps the cached theme of another tenant when the theme of a tenant does not load", async () => {
		await startSite("#tenant=t-team");
		await vi.waitFor(() => expect(accent()).toBe("#222222"));
		document.body.replaceChildren();
		setActiveTenant(null, { persist: false });
		resetThemeEngineForTest();
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) =>
			String(input).startsWith("/api/themes/active") ? Response.json({ error: "No theme." }, { status: 500 }) : server.fetch(input, init));

		const app = await startSite("#tenant=t-ada");
		await vi.waitFor(() => expect(app.store.syncLabel.get()).not.toMatch(/loading|connecting/));

		expect(app.store.selectedTenant.get()).toBe("t-ada");
		expect(accent()).not.toBe("#222222");
	});

	it.each([
		{ next: "Themes", page: "themes" },
		{ next: "another instruction category", page: "instructions" },
		{ next: "Reset All", page: "instructions" }
	])("leaves a lost tenant when the draft that held it is discarded to open $next", async ({ next, page }) => {
		const app = await startSite("#tenant=t-team");
		await app.store.openInstructions();
		const view = await find(app, "agent-logbook-instructions-view");
		(view as unknown as { dirty: boolean }).dirty = true;
		server.tenant("t-team").members = [];
		await app.store.refreshTenants();
		(await find<HTMLButtonElement>(view, "[data-cancel-navigation]")).click();
		await vi.waitFor(() => expect(view.shadowRoot!.querySelector("[data-discard-navigation]")).toBeNull());
		app.store.tenantNotice.set(null);
		expect(app.store.selectedTenant.get()).toBe("t-team");

		if (next === "Themes") app.store.openThemes();
		else if (next === "Reset All") (view as unknown as { requestReset(all: boolean): void }).requestReset(true);
		else app.store.selectInstructionCategory("skill");
		(await find<HTMLButtonElement>(view, "[data-discard-navigation]")).click();

		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-ada"));
		expect(app.store.activePage.get()).toBe(page);
		expect(app.store.tenantNotice.get()).toBe('You have no access to the tenant "Team". Your personal tenant is selected.');
	});

	it.each([{ stored: true }, { stored: false }])(
		"finishes a project group save in its own tenant and leaves the dialog of the next one alone (icon stored: $stored)",
		async ({ stored }) => {
			const app = await startSite("#tenant=t-team");
			const upload = vi.spyOn(app.store, "uploadProjectGroupIcon");
			let release: (() => void) | undefined;
			vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
				if (String(input).startsWith("/api/project-groups/create")) await new Promise<void>((resolve) => { release = resolve; });
				const response = await server.fetch(input, init);
				const upload = init?.method === "POST" && String(input).includes("/icon?");
				return upload && !stored ? Response.json({ error: "The icon was not stored." }, { status: 500 }) : response;
			});
			const openDialog = async () => {
				(await find<HTMLButtonElement>(app, "[data-create-project-group]")).click();
				return await find<HTMLElement & { group: unknown; error: string; saving: boolean }>(app, "agent-logbook-project-group-dialog");
			};
			(await openDialog()).dispatchEvent(new CustomEvent("project-group-save", {
				detail: { mode: "create", request: { name: "Team roadmap" }, customIconFile: new File(["png"], "icon.png") }
			}));
			await vi.waitFor(() => expect(release).toBeDefined());

			await changeAddress(app, "#tenant=t-ada");
			const next = await openDialog();
			release!();

			const icon = "/api/project-groups/new-1/icon";
			await vi.waitFor(() => expect(upload).toHaveBeenCalled());
			// The end of the save, after which the app has had its turn with the dialog.
			await Promise.allSettled(upload.mock.results.map((result) => result.value));
			await new Promise((resolve) => setTimeout(resolve));
			await app.updateComplete;
			expect(server.callsTo(icon).map((call) => [call.tenant, call.query.get("tenant")])).toEqual([["t-team", "t-team"]]);
			expect(app.shadowRoot!.querySelector("agent-logbook-project-group-dialog")).toBe(next);
			expect([next.group, next.error, next.saving]).toEqual([null, "", false]);
		}
	);
});
