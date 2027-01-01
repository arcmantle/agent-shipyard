import { getCurrentTheme, persistCachedTheme, resetThemeEngineForTest } from "@arcmantle/theme-studio";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { AuthenticatedImageCache, AuthenticatedImageController } from "../services/authenticated-image.js";
import { getHostedSession, type HostedSession } from "../services/hosted-session.js";
import { setActiveTenant } from "../services/tenant-storage.js";
import { initializeLogbookTheme } from "../services/theme-bootstrap.js";
import { createLogbookThemeApiClient } from "../services/theme-client.js";
import { createFakeHostedServer, fakeTenant } from "./fake-hosted-server.test-support.js";
import { TENANT_HEADER_NAME } from "./tenant-header.js";

vi.mock("../services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("../services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

const session = (username: string): HostedSession => ({ account: { username }, signOut: async () => {} });

class RecordingEventSource {
	public static opened: RecordingEventSource[] = [];
	public readyState = 0;
	public closed = false;
	public onopen: (() => void) | null = null;
	public onmessage: (() => void) | null = null;
	public onerror: (() => void) | null = null;

	public constructor(public readonly url: string) {
		RecordingEventSource.opened.push(this);
	}

	public close() {
		this.closed = true;
	}
}

let server: ReturnType<typeof createFakeHostedServer>;
const stores: AgentLogbookStore[] = [];

async function open(hash = ""): Promise<AgentLogbookStore> {
	window.history.replaceState({}, "", `/${hash}`);
	setActiveTenant(null, { persist: false });
	const store = new AgentLogbookStore();
	stores.push(store);
	store.connect();
	await vi.waitFor(() => expect(store.syncLabel.get()).not.toMatch(/loading|connecting/));
	return store;
}

beforeEach(() => {
	RecordingEventSource.opened = [];
	vi.stubGlobal("EventSource", RecordingEventSource);
	server = createFakeHostedServer();
	vi.spyOn(globalThis, "fetch").mockImplementation(server.fetch);
	vi.mocked(getHostedSession).mockReturnValue(session("ada@example.com"));
});

afterEach(() => {
	for (const store of stores.splice(0)) store.disconnect();
	setActiveTenant(null);
	window.localStorage.clear();
	window.history.replaceState({}, "", "/");
	resetThemeEngineForTest();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

describe("hosted tenant switching", () => {
	it("lists the authorized active tenants and reloads projects, icons, theme and events for the selected tenant", async () => {
		server.tenants.push(fakeTenant("t-closed", "Closed", "admin", { status: "archived" }), fakeTenant("t-foreign", "Foreign", null));
		initializeLogbookTheme({ apiClient: createLogbookThemeApiClient({ getSession: () => undefined }), loadRemote: false });
		const store = await open();

		expect(store.tenantOptions.get().map((tenant) => tenant.displayName)).toEqual(["Ada personal", "Team"]);
		expect(store.selectedTenant.get()).toBe("t-ada");
		await store.selectProject("PROJ-ada");
		expect(RecordingEventSource.opened.at(-1)?.url).toBe("/events?tenant=t-ada&project=PROJ-ada");
		await vi.waitFor(() => expect(server.callsTo("/api/themes/active")).not.toEqual([]));
		server.calls.length = 0;

		await store.selectTenant("t-team");

		expect(RecordingEventSource.opened.at(-1)?.closed).toBe(true);
		expect(store.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Team project"]);
		expect(store.getProjectGroupIconUrl(store.projectGroups.get()[0]!)).toContain("tenant=t-team");
		await vi.waitFor(() => expect(server.callsTo("/api/themes/active")).toHaveLength(1));
		await store.selectProject("PROJ-team");
		expect(RecordingEventSource.opened.at(-1)?.url).toBe("/events?tenant=t-team&project=PROJ-team");
		expect(server.calls.filter((call) => call.tenant !== "t-team")).toEqual([]);

		// Back to an address of the other tenant.
		window.history.replaceState({}, "", "/#tenant=t-ada&project=PROJ-ada");
		await store.onPopState();
		await vi.waitFor(() => expect(store.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Ada personal project"]));
		expect(RecordingEventSource.opened.filter((source) => !source.closed).map((source) => source.url)).toEqual(["/events?tenant=t-ada&project=PROJ-ada"]);

		// An address of a foreign tenant.
		window.history.replaceState({}, "", "/#tenant=t-foreign&project=PROJ-foreign");
		await store.onPopState();
		expect(store.selectedTenant.get()).toBe("t-ada");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(store.tenantNotice.get()).toContain("personal tenant");
		expect(RecordingEventSource.opened.filter((source) => !source.closed)).toEqual([]);

		// From a project of one tenant to a page without project data of the other: the old data goes.
		await store.selectTenant("t-team");
		await store.selectProject("PROJ-team");
		window.history.replaceState({}, "", "/#tenant=t-ada&project=PROJ-ada&page=themes");
		await store.onPopState();
		expect(store.projectSummary.get()).toBeNull();
	});

	it("remembers the selected tenant for each signed-in user", async () => {
		const first = await open();
		await first.selectTenant("t-team");

		expect((await open()).selectedTenant.get()).toBe("t-team");

		vi.mocked(getHostedSession).mockReturnValue(session("bob@example.com"));
		expect((await open()).selectedTenant.get()).toBe("t-ada");
	});

	it("moves to the personal tenant with a notice when the selected tenant stops being available", async () => {
		const first = await open();
		await first.selectTenant("t-team");
		server.tenant("t-team").status = "archived";

		const reloaded = await open();
		expect(reloaded.selectedTenant.get()).toBe("t-ada");
		expect(reloaded.tenantNotice.get()).toContain("personal tenant");
		expect(reloaded.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-ada"]);

		server.tenant("t-team").status = "active";
		await reloaded.refreshTenants();
		await reloaded.selectTenant("t-team");
		expect(reloaded.tenantNotice.get()).toBeNull();

		// An admin removes the membership while the page is open: the next request is refused.
		server.tenant("t-team").members = [];
		await reloaded.selectProject("PROJ-team");

		await vi.waitFor(() => expect(reloaded.selectedTenant.get()).toBe("t-ada"));
		expect(reloaded.tenantNotice.get()).toContain("Team");
		await vi.waitFor(() => expect(reloaded.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Ada personal project"]));
	});

	it("follows a tenant slug in the address and refuses a foreign tenant in the address", async () => {
		const bySlug = await open("#tenant=team");
		expect(bySlug.selectedTenant.get()).toBe("t-team");
		expect(window.location.hash).toBe("#tenant=team");

		const foreign = await open("#tenant=t-foreign&project=PROJ-foreign");
		expect(foreign.selectedTenant.get()).toBe("t-ada");
		expect(foreign.selectedProjectId.get()).toBeNull();
		expect(foreign.tenantNotice.get()).toContain("personal tenant");
		expect(RecordingEventSource.opened.filter((source) => !source.closed)).toEqual([]);
	});

	it("opens an active shared tenant in a new browser and on reload when the personal tenant is archived", async () => {
		server.tenants.push(fakeTenant("t-other", "Other", "reader"));
		server.tenant("t-ada").status = "archived";

		// New browser (empty storage): selects an active shared tenant cleanly with no error notice.
		const fresh = await open();
		expect(fresh.tenantBlocked.get()).toBeNull();
		expect(fresh.selectedTenant.get()).toBe("t-team");
		expect(fresh.tenantNotice.get()).toBeNull();
		expect(fresh.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-other", "t-team"]);
		expect(fresh.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Team project"]);

		// Reload when stored selection is the archived personal tenant.
		setActiveTenant("t-ada");
		const fromArchivedPersonal = await open();
		expect(fromArchivedPersonal.selectedTenant.get()).toBe("t-team");
		expect(fromArchivedPersonal.tenantNotice.get()).toBe('You have no access to the tenant "t-ada". The tenant "Team" is selected.');

		// Reload when access to the stored shared tenant was revoked while personal tenant is archived.
		await fromArchivedPersonal.selectTenant("t-other");
		server.tenant("t-other").members = [];
		const fromRevoked = await open();
		expect(fromRevoked.selectedTenant.get()).toBe("t-team");
		expect(fromRevoked.tenantNotice.get()).toBe('You have no access to the tenant "t-other". The tenant "Team" is selected.');
	});

	it("blocks the site with a clear message when the user has zero active accessible tenants", async () => {
		server.tenant("t-ada").status = "archived";
		server.tenant("t-team").status = "archived";
		const store = await open();

		expect(store.tenantBlocked.get()).toContain("no active tenants");
		expect(store.tenantOptions.get()).toEqual([]);
		expect(server.callsTo("/api/projects")).toEqual([]);
	});

	it("keeps the tenants of the site configuration on a host without tenant management", async () => {
		vi.mocked(globalThis.fetch).mockImplementation(async (input) => {
			const url = String(input);
			if (url.startsWith("/api/tenants")) return new Response("Not Found", { status: 404 });
			if (url.startsWith("site-config.json")) return Response.json({ availableTenants: [{ id: "only", displayName: "Only" }], currentTenant: "only", dbPath: "" });
			return Response.json({ kind: "available", projects: [] });
		});

		const store = await open();

		expect(store.selectedTenant.get()).toBe("only");
		expect(store.accessibleTenants.get()).toBeNull();
	});

	it("fetches a protected image again with the header of the new tenant and releases the old one", async () => {
		const tenants: Array<string | null> = [];
		const revoked: string[] = [];
		let blobs = 0;
		let tenant = "t-ada";
		const cache = new AuthenticatedImageCache({
			getSession: () => session("ada@example.com"),
			getTenant: () => tenant,
			createObjectUrl: () => `blob:${++blobs}`,
			revokeObjectUrl: (url) => revoked.push(url),
			fetch: async (_input, init) => {
				tenants.push(new Headers(init?.headers).get(TENANT_HEADER_NAME));
				return new Response(new Blob(["png"]));
			}
		});
		const controller = new AuthenticatedImageController(
			{ addController: () => {}, removeController: () => {}, requestUpdate: () => {}, updateComplete: Promise.resolve(true) },
			cache
		);
		const render = () => {
			controller.hostUpdate();
			const source = controller.resolve("/api/themes/backgrounds/bg-1");
			controller.hostUpdated();
			return source;
		};

		await vi.waitFor(() => expect(render()).toBe("blob:1"));
		tenant = "t-team";
		expect(render()).toBeNull();
		expect(revoked).toEqual(["blob:1"]);
		await vi.waitFor(() => expect(render()).toBe("blob:2"));

		expect(tenants).toEqual(["t-ada", "t-team"]);
	});

	it("ignores late answers of the previous tenant", async () => {
		const store = await open("#tenant=t-team");
		await store.selectProject("PROJ-team");
		const held: Array<() => void> = [];
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			if (String(input).startsWith("/api/project-settings/asana")) {
				await new Promise<void>((resolve) => held.push(resolve));
				return Response.json({ revision: 1, settings: {} });
			}
			if (String(input).startsWith("/api/projects") && String(input).includes("t-team")) {
				await new Promise<void>((resolve) => held.push(resolve));
			}
			return server.fetch(input, init);
		});

		const saved = store.saveProjectSettingsAsana("board");
		const chooser = store.returnToProjectChooser();
		await vi.waitFor(() => expect(held).toHaveLength(2));
		await store.selectTenant("t-ada");
		for (const release of held) release();
		await Promise.all([saved, chooser]);

		expect(store.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Ada personal project"]);
		expect(store.projectSettingsCache.get().data).toBeNull();
	});

	it("keeps the selected tenant when its database is not available, so the user can switch away", async () => {
		const first = await open();
		await first.selectTenant("t-team");
		server.unavailable = "t-team";

		const reloaded = await open();

		expect(reloaded.selectedTenant.get()).toBe("t-team");
		expect(reloaded.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-ada", "t-team"]);
		expect(reloaded.tenantNotice.get()).toBeNull();
		await reloaded.selectTenant("t-ada");
		expect(reloaded.availableProjects.get().map((entry) => entry.project.title)).toEqual(["Ada personal project"]);
	});

	it("applies the theme of the last selected tenant when theme loads overlap", async () => {
		initializeLogbookTheme({ apiClient: createLogbookThemeApiClient({ getSession: () => undefined }), loadRemote: false });
		const store = await open();
		const held: Array<() => void> = [];
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			if (!String(input).startsWith("/api/themes/active")) return server.fetch(input, init);
			const tenant = new Headers(init?.headers).get(TENANT_HEADER_NAME);
			await new Promise<void>((resolve) => held.push(resolve));
			return Response.json({ id: `theme-${tenant}`, name: "Theme", baseMode: "dark", tokens: {}, backgroundMode: "none" });
		});

		await store.selectTenant("t-team");
		await vi.waitFor(() => expect(held).toHaveLength(1));
		await store.selectTenant("t-ada");
		await vi.waitFor(() => expect(held).toHaveLength(2));
		held[1]!();
		await vi.waitFor(() => expect(getCurrentTheme()?.id).toBe("theme-t-ada"));
		held[0]!();
		await new Promise((resolve) => setTimeout(resolve));

		expect(getCurrentTheme()?.id).toBe("theme-t-ada");
	});

	it("shows the default theme, not the previous tenant's, for a tenant whose database does not answer", async () => {
		const startSite = () => initializeLogbookTheme({ apiClient: createLogbookThemeApiClient({ getSession: () => undefined }) });
		const accent = () => document.documentElement.style.getPropertyValue("--accent");
		startSite();
		const store = await open();
		await vi.waitFor(() => expect(accent()).toBe("#111111"));
		server.unavailable = "t-team";

		await store.selectTenant("t-team");

		expect(accent()).not.toBe("#111111");
		expect(getCurrentTheme()?.backgroundMode).toBe("none");

		// A reload starts from the cached theme, which another browser tab can have set to its own tenant.
		for (const cached of [null, { ...getCurrentTheme()!, id: "theme-ada", tenantId: "t-ada", tokens: { "--accent": "#111111" } }]) {
			if (cached) persistCachedTheme(cached);
			store.disconnect();
			resetThemeEngineForTest();
			startSite();
			const reloaded = await open("#tenant=t-team");
			await vi.waitFor(() => expect(accent()).not.toMatch(/^(#111111)?$/));
			expect(reloaded.selectedTenant.get()).toBe("t-team");
		}
	});

	it("restores a selected project after reload and cross-tenant history navigation when the URL holds a short reference", async () => {
		const projectsByTenant: Record<string, { id: string; kind: "project"; reference: string; shortReference: string; title: string; status: string }> = {
			"t-ada": { id: "01960000-0000-7000-8000-000000000001", kind: "project", reference: "ada/PROJ1", shortReference: "PROJ1", title: "Ada project", status: "active" },
			"t-team": { id: "01960000-0000-7000-8000-000000000002", kind: "project", reference: "team/PROJ1", shortReference: "PROJ1", title: "Team project", status: "active" }
		};
		const discoveryCalls: URL[] = [];
		vi.mocked(globalThis.fetch).mockImplementation(async (input, init) => {
			const url = new URL(String(input), window.location.origin);
			const tenant = new Headers(init?.headers).get(TENANT_HEADER_NAME) ?? url.searchParams.get("tenant");
			const project = tenant ? projectsByTenant[tenant] : undefined;
			if (url.pathname === "/api/projects" && project) {
				discoveryCalls.push(url);
				const requestedProject = url.searchParams.get("project");
				if (requestedProject && requestedProject !== project.id) {
					return Response.json({ kind: "unavailable" });
				}
				return Response.json({
					kind: "available",
					projects: [{ project, epicCount: 0, initiativeCount: 0, completedInitiativeCount: 0, groupId: null }],
					groups: []
				});
			}
			if (url.pathname === "/api/project-summary" && project) {
				if (url.searchParams.get("project") !== project.id) {
					return Response.json({ kind: "unavailable" });
				}
				return Response.json({
					kind: "available",
					project,
					projectId: project.id,
					initiatives: [],
					epics: [],
					shared: { context: { exists: false, key: "shared", scopeKind: "default", scopeLabel: "Shared", summary: "", title: "Shared Context" }, terms: [] },
					users: []
				});
			}
			return server.fetch(input, init);
		});

		const first = await open("#tenant=team");
		await first.selectProject(projectsByTenant["t-team"]!.id);
		expect(window.location.hash).toBe("#tenant=team&project=PROJ1&page=project");

		discoveryCalls.length = 0;
		const reloaded = await open(window.location.hash);
		expect(discoveryCalls).toHaveLength(1);
		expect(discoveryCalls[0]!.searchParams.get("project")).toBeNull();
		expect(reloaded.projectDiscovery.get()?.kind).toBe("available");
		expect(reloaded.selectedTenant.get()).toBe("t-team");
		expect(reloaded.selectedProjectId.get()).toBe(projectsByTenant["t-team"]!.id);
		expect(reloaded.projectSummary.get()?.kind).toBe("available");

		// Cross-tenant history navigation with a shortReference resolves against the target tenant's discovery.
		window.history.replaceState({}, "", "/#tenant=ada&project=PROJ1&page=project");
		await reloaded.onPopState();
		expect(reloaded.projectDiscovery.get()?.kind).toBe("available");
		expect(reloaded.selectedTenant.get()).toBe("t-ada");
		expect(reloaded.selectedProjectId.get()).toBe(projectsByTenant["t-ada"]!.id);
		expect(reloaded.projectSummary.get()?.kind).toBe("available");

		// Reloading a missing project falls back to the tenant's project chooser without marking the tenant unavailable.
		const missing = await open("#tenant=team&project=PROJ404&page=project");
		expect(missing.selectedProjectId.get()).toBeNull();
		expect(missing.projectDiscovery.get()?.kind).toBe("available");
		expect(missing.availableProjects.get().map((entry) => entry.project.id)).toEqual([projectsByTenant["t-team"]!.id]);
	});

	it("keeps the name of a lost tenant while a draft holds the switch, and reports the switch after Discard", async () => {
		const store = await open("#tenant=t-team");
		await store.openInstructions();
		let discard: (() => void) | undefined;
		store.instructionNavigationGuard = (navigate) => {
			discard ??= navigate;
			return false;
		};
		server.tenant("t-team").members = [];

		// The second refusal comes while the first switch still waits.
		await store.refreshTenants();
		await store.refreshTenants();

		expect(store.selectedTenant.get()).toBe("t-team");
		expect(store.selectedTenantDisplayName.get()).toBe("Team");
		expect(store.tenantNotice.get()).toContain('no access to the tenant "Team"');
		expect(store.tenantNotice.get()).not.toContain("is selected");

		store.instructionNavigationGuard = null;
		discard!();

		expect(store.selectedTenant.get()).toBe("t-ada");
		expect(store.tenantNotice.get()).toBe('You have no access to the tenant "Team". Your personal tenant is selected.');
	});
});
