import { resetThemeEngineForTest } from "@arcmantle/theme-studio";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import "../agent-logbook-app.js";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import {
	getHostedSession,
	getLocalDevUser,
	getLocalSession,
	onLocalDevUserChanged,
	setLocalDevUser,
	type HostedSession,
	type LocalSession
} from "../services/hosted-session.js";
import { setActiveTenant } from "../services/tenant-storage.js";
import { initializeLogbookTheme } from "../services/theme-bootstrap.js";
import { createLogbookThemeApiClient } from "../services/theme-client.js";
import { createFakeHostedServer, fakeTenant } from "./fake-hosted-server.test-support.js";
import { DEV_USER_HEADER_NAME, TENANT_HEADER_NAME } from "./tenant-header.js";

const mockState = vi.hoisted(() => ({
	hostedSession: undefined as HostedSession | undefined,
	localSession: { osUser: "roen", builtInDevUsers: ["alice", "bob"] } as LocalSession | undefined,
	devUser: null as string | null,
	listeners: new Set<(devUser: string | null) => void>()
}));

vi.mock("../services/hosted-session.js", async (importOriginal) => {
	const original = await importOriginal<typeof import("../services/hosted-session.js")>();
	return {
		...original,
		getHostedSession: vi.fn(() => mockState.hostedSession),
		getLocalSession: vi.fn(() => (mockState.hostedSession ? undefined : mockState.localSession)),
		getLocalDevUser: vi.fn(() => (mockState.hostedSession || !mockState.localSession ? null : mockState.devUser)),
		setLocalDevUser: vi.fn((name: string | null) => {
			if (mockState.hostedSession || !mockState.localSession) return false;
			let normalized: string | null = null;
			if (name !== null) {
				const validation = original.validateLocalDevUserName(name);
				if (!validation.ok) return false;
				normalized = validation.value;
			}
			if (normalized === mockState.devUser) return true;
			mockState.devUser = normalized;
			for (const listener of Array.from(mockState.listeners)) {
				listener(normalized);
			}
			return true;
		}),
		onLocalDevUserChanged: vi.fn((listener: (devUser: string | null) => void) => {
			mockState.listeners.add(listener);
			return () => {
				mockState.listeners.delete(listener);
			};
		})
	};
});

class RecordingEventSource {
	public static opened: RecordingEventSource[] = [];
	public readyState = 0;
	public closed = false;
	public onopen: (() => void) | null = null;
	public onmessage: (() => void) | null = null;
	public onerror: (() => void) | null = null;
	public readonly devUser: string | null;

	public constructor(public readonly url: string) {
		this.devUser = getLocalDevUser();
		RecordingEventSource.opened.push(this);
	}

	public close() {
		this.closed = true;
	}
}

function createMultiUserLocalServer() {
	const adminServer = createFakeHostedServer();
	const aliceServer = createFakeHostedServer();
	aliceServer.tenants.splice(0, aliceServer.tenants.length, fakeTenant("t-alice", "Alice personal", "reader", { kind: "personal" }));
	aliceServer.isInstanceAdmin = false;
	const charlieServer = createFakeHostedServer();
	charlieServer.tenants.splice(0, charlieServer.tenants.length, fakeTenant("t-charlie", "Charlie personal", "admin", { kind: "personal" }));
	charlieServer.isInstanceAdmin = false;

	const recorded: Array<{ path: string; devUser: string | null; tenant: string | null }> = [];
	const fetchImpl: typeof fetch = async (input, init) => {
		const url = new URL(String(input), "http://localhost/");
		const headers = new Headers(init?.headers);
		const devUser = headers.get(DEV_USER_HEADER_NAME);
		const tenant = headers.get(TENANT_HEADER_NAME);
		recorded.push({ path: url.pathname, devUser, tenant });

		const target = devUser === "alice" ? aliceServer : devUser === "charlie" ? charlieServer : adminServer;
		return target.fetch(input, init);
	};

	return { adminServer, aliceServer, charlieServer, recorded, fetch: fetchImpl };
}

async function mountApp() {
	const app = document.createElement("agent-logbook-app");
	app.store = new AgentLogbookStore();
	document.body.appendChild(app);
	await vi.waitFor(() => expect(app.store.syncLabel.get()).not.toMatch(/loading|connecting/));
	await app.updateComplete;
	return app;
}

beforeEach(() => {
	mockState.hostedSession = undefined;
	mockState.localSession = { osUser: "roen", builtInDevUsers: ["alice", "bob"] };
	mockState.devUser = null;
	mockState.listeners.clear();
	RecordingEventSource.opened = [];
	vi.stubGlobal("EventSource", RecordingEventSource);
	window.history.replaceState({}, "", "/");
	window.localStorage.clear();
	setActiveTenant(null, { persist: false });
});

afterEach(() => {
	document.body.replaceChildren();
	setActiveTenant(null, { persist: false });
	window.localStorage.clear();
	window.history.replaceState({}, "", "/");
	resetThemeEngineForTest();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

describe("local mode hosted-parity tenancy and Dev user picker", () => {
	it("loads authorized tenants from /api/tenants and opens Tenants / Access in local mode", async () => {
		const local = createMultiUserLocalServer();
		vi.spyOn(globalThis, "fetch").mockImplementation(local.fetch);

		const app = await mountApp();

		expect(getHostedSession()).toBeUndefined();
		expect(getLocalSession()).toEqual({ osUser: "roen", builtInDevUsers: ["alice", "bob"] });
		expect(app.store.tenantOptions.get().map((tenant) => tenant.displayName)).toEqual(["Ada personal", "Team"]);
		expect(app.store.canManageTenants.get()).toBe(true);
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-sign-out]")).toBeNull();
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-dev-user-picker]")).not.toBeNull();

		const openTenants = app.shadowRoot!.querySelector<HTMLButtonElement>("agent-logbook-nav-rail [data-open-tenants]");
		expect(openTenants).not.toBeNull();
		openTenants!.click();
		await vi.waitFor(() => expect(app.shadowRoot!.querySelector("agent-logbook-tenants-view")).not.toBeNull());
	});

	it("switches Dev user via built-in persona and custom input, sends x-agent-logbook-dev-user across API/Theme/SSE, and isolates state", async () => {
		const local = createMultiUserLocalServer();
		vi.spyOn(globalThis, "fetch").mockImplementation(local.fetch);
		initializeLogbookTheme({ apiClient: createLogbookThemeApiClient(), loadRemote: false });

		const app = await mountApp();
		await app.store.selectTenant("t-team");
		await app.store.selectProject("PROJ-team");
		expect(RecordingEventSource.opened.at(-1)).toMatchObject({ url: "/events?tenant=t-team&project=PROJ-team", devUser: null });

		local.recorded.length = 0;

		// Switch to built-in persona "alice" via nav-rail Dev user picker.
		const aliceButton = app.shadowRoot!.querySelector<HTMLButtonElement>('agent-logbook-nav-rail [data-dev-user-option="alice"]');
		expect(aliceButton).not.toBeNull();
		aliceButton!.click();

		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-alice"));
		expect(app.store.activeDevUser.get()).toBe("alice");
		expect(app.store.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-alice"]);
		expect(app.store.canManageTenants.get()).toBe(false);
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-open-tenants]")).toBeNull();
		expect(RecordingEventSource.opened.at(-1)?.closed).toBe(true);

		// Verify x-agent-logbook-dev-user was sent on /api/tenants, /api/projects, and /api/themes/active.
		await vi.waitFor(() => expect(local.recorded.some((call) => call.path === "/api/themes/active" && call.devUser === "alice")).toBe(true));
		expect(local.recorded.some((call) => call.path === "/api/tenants" && call.devUser === "alice")).toBe(true);
		expect(local.recorded.some((call) => call.path === "/api/projects" && call.devUser === "alice")).toBe(true);

		await app.store.selectProject("PROJ-alice");
		expect(RecordingEventSource.opened.at(-1)).toMatchObject({ url: "/events?tenant=t-alice&project=PROJ-alice", devUser: "alice" });

		// Switch to custom Dev user "charlie" via the custom form in the nav rail.
		const customInput = app.shadowRoot!.querySelector<HTMLInputElement>("agent-logbook-nav-rail [data-dev-user-custom-input]");
		const customForm = app.shadowRoot!.querySelector<HTMLFormElement>("agent-logbook-nav-rail [data-dev-user-custom-form]");
		expect(customInput).not.toBeNull();
		expect(customForm).not.toBeNull();
		customInput!.value = " charlie ";
		customInput!.dispatchEvent(new Event("input"));
		customForm!.dispatchEvent(new Event("submit", { cancelable: true }));

		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-charlie"));
		expect(app.store.activeDevUser.get()).toBe("charlie");
		expect(app.store.canManageTenants.get()).toBe(true);

		// Switch back to default OS user: restores OS user's stored tenant ("t-team") and sends no dev-user header.
		local.recorded.length = 0;
		const defaultButton = app.shadowRoot!.querySelector<HTMLButtonElement>('agent-logbook-nav-rail [data-dev-user-option=""]');
		defaultButton!.click();

		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-team"));
		expect(app.store.activeDevUser.get()).toBeNull();
		expect(app.store.canManageTenants.get()).toBe(true);
		expect(local.recorded.filter((call) => call.devUser !== null)).toEqual([]);
	});

	it("lets a blocked local Dev user switch back to the default OS user", async () => {
		const local = createMultiUserLocalServer();
		local.aliceServer.tenant("t-alice").status = "archived";
		vi.spyOn(globalThis, "fetch").mockImplementation(local.fetch);

		const app = await mountApp();
		await app.store.selectDevUser("alice");
		await app.updateComplete;

		const blockedButton = app.shadowRoot!.querySelector<HTMLButtonElement>("[data-tenant-blocked] button");
		expect(blockedButton?.textContent?.trim()).toBe("Switch to roen");
		blockedButton!.click();

		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-ada"));
		expect(app.store.tenantBlocked.get()).toBeNull();
		expect(app.store.activeDevUser.get()).toBeNull();
	});

	it("resets standalone pages (tenants and instructions) to list and clears TenantsAccessView instance state on Dev user switch", async () => {
		const local = createMultiUserLocalServer();
		local.adminServer.isInstanceAdmin = true;
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = new URL(String(input), "http://localhost/");
			if (url.pathname === "/api/instructions") {
				return Response.json({ items: [], version: "1", supportedKinds: ["agent", "skill", "fragment"] });
			}
			return local.fetch(input, init);
		});

		const app = await mountApp();

		// Open Tenants / Access as instance admin (roen), wait for instance tenants to load.
		app.store.openTenants();
		await vi.waitFor(() => {
			const view = app.shadowRoot!.querySelector("agent-logbook-tenants-view") as (HTMLElement & { instanceTenants: unknown[] | null }) | null;
			expect(view).not.toBeNull();
			expect(view!.instanceTenants).toHaveLength(2);
		});
		expect(window.location.hash).toContain("page=tenants");

		// Also keep a standalone TenantsAccessView mounted directly to verify in-place state reset on user switch.
		const standaloneView = document.createElement("agent-logbook-tenants-view") as HTMLElement & {
			store: AgentLogbookStore;
			instanceTenants: unknown[] | null;
			instanceUsers: unknown[];
			updateComplete: Promise<boolean>;
		};
		standaloneView.store = app.store;
		document.body.appendChild(standaloneView);
		await vi.waitFor(() => expect(standaloneView.instanceTenants).toHaveLength(2));

		// Switch from tenants page to non-admin persona "alice".
		await app.store.selectDevUser("alice");
		await app.updateComplete;
		await standaloneView.updateComplete;

		expect(app.store.activePage.get()).toBe("list");
		expect(window.location.hash).not.toContain("page=tenants");
		expect(app.shadowRoot!.querySelector("agent-logbook-tenants-view")).toBeNull();
		expect(standaloneView.instanceTenants).toBeNull();
		expect(standaloneView.instanceUsers).toEqual([]);

		// Open Instructions as "alice", then switch to "charlie".
		await app.store.openInstructions();
		await app.updateComplete;
		expect(app.store.activePage.get()).toBe("instructions");
		expect(window.location.hash).toContain("page=instructions");

		await app.store.selectDevUser("charlie");
		await app.updateComplete;

		expect(app.store.activePage.get()).toBe("list");
		expect(app.store.selectedTenant.get()).toBe("t-charlie");
		expect(window.location.hash).not.toContain("page=instructions");
		expect(app.shadowRoot!.querySelector("agent-logbook-instructions-view")).toBeNull();
	});

	it("keeps active Dev user and shows inline validation error when an invalid custom Dev user is submitted", async () => {
		const local = createMultiUserLocalServer();
		vi.spyOn(globalThis, "fetch").mockImplementation(local.fetch);

		const app = await mountApp();
		await app.store.selectDevUser("alice");
		await app.store.selectProject("PROJ-alice");
		await app.updateComplete;

		const activeStream = RecordingEventSource.opened.at(-1);
		expect(activeStream?.closed).toBe(false);
		local.recorded.length = 0;

		const customInput = app.shadowRoot!.querySelector<HTMLInputElement>("agent-logbook-nav-rail [data-dev-user-custom-input]")!;
		const customForm = app.shadowRoot!.querySelector<HTMLFormElement>("agent-logbook-nav-rail [data-dev-user-custom-form]")!;

		// Submit non-ASCII custom Dev user while alice is active.
		customInput.value = "emoji-🚀";
		customInput.dispatchEvent(new Event("input"));
		customForm.dispatchEvent(new Event("submit", { cancelable: true }));
		await app.updateComplete;

		const errorEl = app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-dev-user-custom-error]");
		expect(errorEl?.textContent?.trim()).toBe("Use printable ASCII characters only.");
		expect(app.store.activeDevUser.get()).toBe("alice");
		expect(app.store.selectedTenant.get()).toBe("t-alice");
		expect(app.store.selectedProjectId.get()).toBe("PROJ-alice");
		expect(activeStream?.closed).toBe(false);
		expect(local.recorded).toEqual([]);

		// Editing the input clears the inline validation error.
		customInput.value = "   ";
		customInput.dispatchEvent(new Event("input"));
		await app.updateComplete;
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-dev-user-custom-error]")).toBeNull();

		// Submitting blank input shows an error and keeps alice active.
		customForm.dispatchEvent(new Event("submit", { cancelable: true }));
		await app.updateComplete;
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-dev-user-custom-error]")?.textContent?.trim()).toBe("Enter a Dev user name.");
		expect(app.store.activeDevUser.get()).toBe("alice");

		// Direct store.selectDevUser with invalid inputs also keeps alice active without wiping state.
		await app.store.selectDevUser("alice\nadmin");
		await app.store.selectDevUser("emoji-🚀");
		await app.store.selectDevUser("a".repeat(129));
		expect(app.store.activeDevUser.get()).toBe("alice");
		expect(app.store.selectedTenant.get()).toBe("t-alice");
		expect(app.store.selectedProjectId.get()).toBe("PROJ-alice");
		expect(activeStream?.closed).toBe(false);
		expect(local.recorded).toEqual([]);
	});

	it("hides and disables the Dev user picker when hosted Entra mode is active", async () => {
		mockState.hostedSession = { account: { username: "ada@example.com" }, signOut: async () => {} };
		const local = createMultiUserLocalServer();
		vi.spyOn(globalThis, "fetch").mockImplementation(local.fetch);

		const app = await mountApp();

		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-dev-user-picker]")).toBeNull();
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail [data-sign-out]")).not.toBeNull();

		await app.store.selectDevUser("alice");
		setLocalDevUser("alice");
		expect(app.store.activeDevUser.get()).toBeNull();
		expect(local.recorded.filter((call) => call.devUser !== null)).toEqual([]);
		expect(onLocalDevUserChanged).toBeDefined();
	});
});
