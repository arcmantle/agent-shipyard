import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { readFileSync } from "node:fs";
import { IDLE_HIDE_TIMEOUT_MS, resetThemeEngineForTest, type ThemeApiClient, type ThemeItem } from "@arcmantle/theme-studio";
import type { LogbookSearchSelect } from "./components/theme-studio/index.js";

import "./agent-logbook-app.js";
import { graphNodeButtons, graphNodeById } from "./components/relationship-graph.test-support.js";
import type { ContextDetails, Entity, InitiativeBundle, ProjectDiscovery, ProjectGroupRecord, ProjectRollup, ProjectSummary, SiteConfig, Snapshot } from "./models.js";
import { deepText, settleNested } from "./components/deep-text.test-support.js";
import { AgentLogbookStore } from "./services/agent-logbook-store.js";
import { settleNavigation } from "./services/navigation.test-support.js";
import { getHostedSession } from "./services/hosted-session.js";
import { MASTER_WIDTH_DEFAULT, MASTER_WIDTH_MAX, MASTER_WIDTH_MIN, SHELL_LAYOUT_STORAGE_KEY } from "./services/shell-layout.js";
import { THEME_CACHE_STORAGE_KEY, THEME_MODE_STORAGE_KEY } from "./services/theme-bootstrap.js";

function makeEntity(overrides: Partial<Entity> & Pick<Entity, "id">): Entity {
	return {
		body: "",
		createdAt: "2026-01-01T00:00:00.000Z",
		kind: "initiative",
		status: "draft",
		title: `Title for ${overrides.id}`,
		updatedAt: "2026-01-01T00:00:00.000Z",
		...overrides
	};
}

function makeBundle(initiative: Entity, overrides: Partial<InitiativeBundle> = {}): InitiativeBundle {
	return {
		adrs: [],
		blockerLinks: [],
		constrainsLinks: [],
		entities: [initiative],
		fixLinks: [],
		initiative,
		issues: [],
		prds: [],
		subIssueLinks: [],
		userStories: [],
		...overrides
	};
}

function makeSharedContext(): ContextDetails {
	return {
		context: {
			createdAt: null,
			exists: false,
			key: "shared",
			scopeEntityId: null,
			scopeKind: "default",
			scopeLabel: "Shared",
			summary: "",
			title: "Shared Context",
			updatedAt: null
		},
		terms: []
	};
}

function makeSnapshot(overrides: Partial<Snapshot> = {}): Snapshot {
	const initiatives = overrides.initiatives ?? [];
	const relations = overrides.relations ?? [];
	const ownedInitiativeIds = new Set(relations.filter((relation) => relation.type === "contains").map((relation) => relation.toId));
	const defaultEpic = makeEntity({ id: "EPIC0", kind: "epic", status: "active", title: "Default Epic" });
	const defaultEpicRelations = initiatives
		.filter((bundle) => !ownedInitiativeIds.has(bundle.initiative.id))
		.map((bundle) => ({
			createdAt: "2026-01-01T00:00:00.000Z",
			fromId: defaultEpic.id,
			toId: bundle.initiative.id,
			type: "contains"
		}));
	const entities = defaultEpicRelations.length > 0 ? [defaultEpic, ...(overrides.entities ?? [])] : overrides.entities ?? [];

	return {
		...overrides,
		contexts: overrides.contexts ?? { initiatives: [], shared: makeSharedContext() },
		entities,
		generatedAt: overrides.generatedAt ?? "2026-01-01T00:00:00.000Z",
		initiatives,
		issueComments: overrides.issueComments ?? {},
		orphans: overrides.orphans ?? [],
		projectAdrs: overrides.projectAdrs ?? [],
		relations: [...relations, ...defaultEpicRelations],
		users: overrides.users ?? []
	};
}

function makeConfig(overrides: Partial<SiteConfig> = {}): SiteConfig {
	return {
		availableTenants: [{ displayName: "Demo", id: "demo" }],
		currentTenant: "demo",
		dbPath: "/tmp/agent-logbook.db",
		...overrides
	};
}

function makeProjectDiscovery(projects: ProjectRollup[], groups?: ProjectGroupRecord[]): ProjectDiscovery {
	return { kind: "available", projects, ...(groups ? { groups } : {}) };
}

function makeProjectSummary(snapshot: Snapshot): ProjectSummary {
	const toSummary = ({ body, bodySource, ...entity }: Entity) => entity;
	const project = snapshot.entities.find((entity) => entity.kind === "project") ?? makeEntity({ id: "PROJ1", kind: "project", title: "Console Viewer" });
	const bundlesByInitiativeId = new Map(snapshot.initiatives.map((bundle) => [bundle.initiative.id, bundle]));
	const epics = snapshot.entities
		.filter((entity) => entity.kind === "epic")
		.map((epic) => ({
			epic: toSummary(epic),
			initiatives: snapshot.relations
				.filter((relation) => relation.type === "contains" && relation.fromId === epic.id)
				.map((relation) => bundlesByInitiativeId.get(relation.toId))
				.filter((bundle): bundle is InitiativeBundle => Boolean(bundle))
				.map((bundle) => ({
					initiative: toSummary(bundle.initiative),
					issueCount: bundle.issues.length,
					completedIssueCount: bundle.issues.filter((issue) => issue.status === "done").length,
					userStoryCount: bundle.userStories.length
				}))
		}))
		.filter((group) => group.initiatives.length > 0);
	const initiatives = epics.flatMap((group) => group.initiatives);

	return {
		kind: "available",
		project: toSummary(project),
		epics,
		counts: {
			completedInitiatives: initiatives.filter((rollup) => rollup.initiative.status === "done").length,
			epics: epics.length,
			initiatives: initiatives.length
		}
	};
}

function makeStore(config: SiteConfig, snapshot: Snapshot): AgentLogbookStore {
	const store = new AgentLogbookStore();
	store.connected = true;
	store.config.set(config);
	store.snapshot.set(snapshot);
	store.projectSummary.set(makeProjectSummary(snapshot));
	store.selectedTenant.set(config.currentTenant);
	store.selectedProjectId.set("PROJ1");
	return store;
}

vi.mock("./services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("./services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

async function mountApp(store: AgentLogbookStore) {
	const app = document.createElement("agent-logbook-app");
	app.store = store;
	document.body.appendChild(app);
	await app.updateComplete;
	return app;
}

beforeEach(() => {
	window.history.replaceState({}, "", "/");
});

afterEach(() => {
	document.body.replaceChildren();
	resetThemeEngineForTest();
	document.documentElement.removeAttribute("data-theme");
	window.localStorage.removeItem("agent-logbook-theme");
	window.localStorage.removeItem(SHELL_LAYOUT_STORAGE_KEY);
	window.localStorage.removeItem(THEME_MODE_STORAGE_KEY);
	window.localStorage.removeItem(THEME_CACHE_STORAGE_KEY);
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

describe("three-pane console shell", () => {
	it.each(["page", "owner", "browser Back", "section", "entity", "initiative", "search result"])("protects pending instructions when %s navigation is cancelled", async (navigation) => {
		const source = { type: "default", revision: 1, contentHash: "default" };
		const items = [
			{ key: "agent/agent-logbook", kind: "agent", body: "Agent instructions", source },
			{ key: "fragment/rules", kind: "fragment", body: "Rules", source }
		];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = new URL(String(input), window.location.origin);
			if (url.pathname.endsWith("catalog")) return Response.json({ version: "0.2.0", items, owner: { type: "cloud", tenantId: "demo", userId: "author" } });
			if (url.pathname === "/api/projects") return Response.json({ kind: "available", projects: [] });
			return Response.json({ ...items.find((item) => item.key === url.searchParams.get("key")), version: "0.2.0" });
		});
		const store = makeStore(makeConfig({ availableTenants: [{ id: "demo", displayName: "Demo" }, { id: "other", displayName: "Other" }] }), makeSnapshot());
		await store.openInstructions();
		await store.selectInstruction("agent/agent-logbook");
		const app = await mountApp(store);
		const view = app.shadowRoot!.querySelector("agent-logbook-instructions-view")!;
		await view.updateComplete;
		const editor = view.shadowRoot!.querySelector("agent-logbook-instruction-editor")!;
		await vi.waitFor(() => expect(editor.shadowRoot?.querySelector('[contenteditable="true"]')).toBeTruthy());
		editor.shadowRoot!.querySelector<HTMLButtonElement>("[data-insert-fragment]")!.click();
		await editor.updateComplete;
		editor.shadowRoot!.querySelector<HTMLButtonElement>("[data-fragment-key]")!.click();
		await vi.waitFor(() => expect(view.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-instruction]")!.disabled).toBe(false));
		const pending = await editor.readMarkdown();
		const route = window.location.hash;
		fetchMock.mockClear();
		if (navigation === "page") app.shadowRoot!.querySelector<HTMLButtonElement>("[data-open-project-chooser]")!.click();
		else if (navigation === "owner") await store.selectTenant("other");
		else if (navigation === "section") store.selectSection("context");
		else if (navigation === "entity") store.selectEntity("ISS-other");
		else if (navigation === "initiative") store.selectInitiative("INIT-other");
		else if (navigation === "search result") await store.openSearchTarget({ type: "context" });
		else {
			window.history.replaceState({}, "", "#tenant=other&page=instructions&category=fragment");
			await store.onPopState();
		}
		await view.updateComplete;
		expect(view.shadowRoot!.querySelector('[role="dialog"]')).toBeTruthy();
		view.shadowRoot!.querySelector<HTMLButtonElement>("[data-cancel-navigation]")!.click();
		await view.updateComplete;
		expect(store.activePage.get()).toBe("instructions");
		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedInstructionKey.get()).toBe("agent/agent-logbook");
		expect(window.location.hash).toBe(route);
		expect(await editor.readMarkdown()).toBe(pending);
		expect(fetchMock).not.toHaveBeenCalled();
	});

	it("opens personal instructions without a project and browses searchable categories", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const source = { type: "default", revision: 1, contentHash: "default-hash" };
		const items = [
			{ key: "agent/agent-logbook", kind: "agent", body: "# Agent", source },
			{ key: "skill/prepare", kind: "skill", body: "# Personal prepare", source: { ...source, type: "override", defaultVersion: "0.1.0" },
				releaseChanges: { defaultVersion: "0.2.0", newerDefaultAvailable: true, defaultChanged: true, dependencies: { added: [], removed: [], changed: [] } } },
			{ key: "skill/tdd", kind: "skill", body: "# TDD", source },
			{ key: "fragment/rules", kind: "fragment", body: "Rules", source }
		];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = new URL(String(input), window.location.origin);
			expect(url.searchParams.has("project")).toBe(false);
			if (url.pathname === "/api/instructions/catalog") {
				return new Response(JSON.stringify({ version: "0.2.0", items, owner: { type: "local" } }));
			}
			const item = items.find((candidate) => candidate.key === url.searchParams.get("key"));
			return new Response(JSON.stringify({ ...item, version: "0.2.0" }));
		});
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		store.projectDiscovery.set({ kind: "available", projects: [] });
		const app = await mountApp(store);
		const open = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-open-instructions]");
		expect(open).not.toBeNull();
		open?.click();
		await vi.waitFor(() => expect(app.shadowRoot?.querySelector("agent-logbook-instructions-view")).not.toBeNull());
		const view = app.shadowRoot!.querySelector("agent-logbook-instructions-view")!;
		await vi.waitFor(() => expect(view.shadowRoot?.textContent).toContain("Local profile"));
		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-category="skill"]')?.click();
		await view.updateComplete;
		const search = view.shadowRoot?.querySelector<HTMLInputElement>("input[type=search]")!;
		search.value = "prepare";
		search.dispatchEvent(new Event("input"));
		await view.updateComplete;
		expect(view.shadowRoot?.querySelectorAll("[data-instruction-key]")).toHaveLength(1);
		expect(view.shadowRoot?.textContent).toContain("Personal edits");
		expect(view.shadowRoot?.textContent).toContain("Newer default");
		view.shadowRoot?.querySelector<HTMLButtonElement>("[data-instruction-key]")?.click();
		await vi.waitFor(() => expect(view.shadowRoot?.querySelector("agent-logbook-instruction-editor")?.shadowRoot?.querySelector("[data-instruction-source]")?.textContent).toContain("Personal prepare"));
		expect(view.shadowRoot?.textContent).toContain("0.2.0");
		expect(new URLSearchParams(window.location.hash.slice(1)).get("page")).toBe("instructions");
		expect(fetchMock).toHaveBeenCalledTimes(2);
	});

	it("opens the global search dialog from the app-shell trigger", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));

		const trigger = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]");
		expect(trigger).not.toBeNull();
		trigger?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		const dialog = overlay?.shadowRoot?.querySelector<HTMLElement>('[role="dialog"]');
		const input = dialog?.querySelector<HTMLInputElement>("input");
		expect(dialog?.getAttribute("aria-modal")).toBe("true");
		expect(overlay?.shadowRoot?.activeElement).toBe(input);
	});

	it("opens the global search dialog with Command+K", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));

		window.dispatchEvent(new KeyboardEvent("keydown", { key: "k", metaKey: true }));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).not.toBeNull();
	});

	it("opens the global search dialog with Control+K", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));

		window.dispatchEvent(new KeyboardEvent("keydown", { ctrlKey: true, key: "k" }));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).not.toBeNull();
	});

	it("closes global search with Escape and restores focus to its trigger", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		const trigger = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]");
		trigger?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		overlay?.shadowRoot?.querySelector<HTMLElement>('[role="dialog"]')?.dispatchEvent(
			new KeyboardEvent("keydown", { bubbles: true, composed: true, key: "Escape" })
		);
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).toBeNull();
		expect(app.shadowRoot?.activeElement).toBe(trigger);
	});

	it("closes global search when Escape is pressed outside the input", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		const trigger = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]");
		trigger?.click();
		await app.updateComplete;

		window.dispatchEvent(new KeyboardEvent("keydown", { cancelable: true, key: "Escape" }));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).toBeNull();
		expect(app.shadowRoot?.activeElement).toBe(trigger);
	});

	it("closes global search when the backdrop is pressed", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		const trigger = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]");
		trigger?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		overlay?.shadowRoot?.querySelector<HTMLElement>(".backdrop")?.dispatchEvent(
			new PointerEvent("pointerdown", { bubbles: true, composed: true })
		);
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).toBeNull();
		expect(app.shadowRoot?.activeElement).toBe(trigger);
	});

	it("keeps Tab focus in the global search dialog", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		const dialog = overlay?.shadowRoot?.querySelector<HTMLElement>('[role="dialog"]');
		const lastFocusable = [...(overlay?.shadowRoot?.querySelectorAll<HTMLElement>("button, input, select") ?? [])].at(-1);
		lastFocusable?.focus();
		const event = new KeyboardEvent("keydown", { bubbles: true, cancelable: true, composed: true, key: "Tab" });
		dialog?.dispatchEvent(event);

		expect(event.defaultPrevented).toBe(true);
		expect(overlay?.shadowRoot?.activeElement).toBe(overlay?.shadowRoot?.querySelector("input"));
	});

	it("renders the active global search result and opens its target with Enter", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const resultEntity = makeEntity({ id: "ISS1", kind: "issue", shortReference: "ISS_ABC123", status: "todo", title: "Apply search results" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [resultEntity] }));
		store.globalSearchResponse.set({
			results: [{
				id: "search-ISS1",
				identity: { reference: "ISS_ABC123", shortReference: "ISS_ABC123", sourceId: resultEntity.id, sourceType: "entity" },
				match: { field: "title" },
				navigationTarget: { entityId: resultEntity.id, type: "entity" },
				projectId: "PROJ1",
				projectLabel: "Demo project",
				snippet: { highlights: [{ end: 5, start: 0 }], text: "Apply search results" },
				statusOrRole: "todo",
				title: resultEntity.title,
				updatedAt: resultEntity.updatedAt
			}],
			state: "available"
		});
		const openSearchTarget = vi.spyOn(store, "openSearchTarget");
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Apply search results");
		expect(overlay?.shadowRoot?.textContent).toContain("ISS_ABC123");

		overlay?.shadowRoot?.querySelector<HTMLElement>('[role="dialog"]')?.dispatchEvent(
			new KeyboardEvent("keydown", { bubbles: true, composed: true, key: "Enter" })
		);
		await app.updateComplete;

		expect(openSearchTarget).toHaveBeenCalledWith({ entityId: resultEntity.id, type: "entity" }, "PROJ1");
		expect(store.selectedId.get()).toBe(resultEntity.id);
		await vi.waitFor(() => expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).toBeNull());
	});

	it("changes the active global search result with Arrow keys and opens it by mouse", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const firstEntity = makeEntity({ id: "ISS1", kind: "issue", shortReference: "ISS_ABC123", title: "First result" });
		const secondEntity = makeEntity({ id: "ISS2", kind: "issue", shortReference: "ISS_DEF456", title: "Second result" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [firstEntity, secondEntity] }));
		store.globalSearchResponse.set({
			results: [firstEntity, secondEntity].map((entity) => ({
				id: `search-${entity.id}`,
				identity: { reference: entity.shortReference!, shortReference: entity.shortReference!, sourceId: entity.id, sourceType: "entity" as const },
				match: { field: "title" as const },
				navigationTarget: { entityId: entity.id, type: "entity" as const },
				projectId: "PROJ1",
				projectLabel: "Demo project",
				title: entity.title,
				updatedAt: entity.updatedAt
			})),
			state: "available"
		});
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		const dialog = overlay?.shadowRoot?.querySelector<HTMLElement>('[role="dialog"]');
		dialog?.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, composed: true, key: "ArrowDown" }));
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.querySelectorAll(".result")[1]?.getAttribute("aria-selected")).toBe("true");

		(overlay?.shadowRoot?.querySelectorAll<HTMLButtonElement>(".result")[1])?.click();
		await app.updateComplete;

		expect(store.selectedId.get()).toBe(secondEntity.id);
		await vi.waitFor(() => expect(app.shadowRoot?.querySelector("agent-logbook-global-search-overlay")).toBeNull());
	});

	it("updates global search scope and record-kind filters", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.querySelector("[data-global-search-scope='current-group']")).toBeNull();
		const scope = overlay?.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-scope='all-projects']");
		const sourceType = overlay?.shadowRoot?.querySelector<HTMLButtonElement>("[data-source-type='plan-entry']");
		scope?.click();
		sourceType?.click();
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;

		expect(app.store.globalSearchScope.get()).toBe("all-projects");
		expect(scope?.getAttribute("aria-pressed")).toBe("true");
		expect(app.store.globalSearchSourceTypes.get()).not.toContain("plan-entry");
		expect(sourceType?.getAttribute("aria-pressed")).toBe("false");
	});

	it("offers current-group search scope when the active project belongs to a group and hides it when ungrouped", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const project = makeEntity({ id: store.selectedProjectId.get() ?? "PROJ1", kind: "project", title: "Demo project" });
		store.projectDiscovery.set({
			groups: [{
				color: "teal",
				createdAt: "2026-04-01T00:00:00.000Z",
				description: null,
				icon: "layers",
				id: "grp-shipyard",
				name: "Shipyard",
				projectIds: [project.id],
				sortOrder: 0,
				tenantId: "demo",
				updatedAt: "2026-04-01T00:00:00.000Z"
			}],
			kind: "available",
			projects: [
				{ completedInitiativeCount: 0, epicCount: 0, groupId: "grp-shipyard", initiativeCount: 1, project }
			]
		});
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		const groupScope = overlay?.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-scope='current-group']");
		expect(groupScope).not.toBeNull();

		groupScope?.click();
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(app.store.globalSearchScope.get()).toBe("current-group");
		expect(groupScope?.getAttribute("aria-pressed")).toBe("true");

		store.projectDiscovery.set({
			groups: [],
			kind: "available",
			projects: [
				{ completedInitiativeCount: 0, epicCount: 0, groupId: null, initiativeCount: 1, project }
			]
		});
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.querySelector("[data-global-search-scope='current-group']")).toBeNull();
		expect(overlay?.shadowRoot?.querySelector("[data-global-search-scope='current-project']")?.getAttribute("aria-pressed")).toBe("true");
	});

	it("shows empty and retry states before later search results", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const resultEntity = makeEntity({ id: "ISS1", kind: "issue", shortReference: "ISS_ABC123", title: "Recovered result" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [resultEntity] }));
		store.globalSearchResponse.set({ state: "operational-error" });
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Unable to search records");

		store.globalSearchResponse.set({ results: [], state: "available" });
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("No matching records");

		store.globalSearchResponse.set({
			results: [{
				id: "search-ISS1",
				identity: { reference: "ISS_ABC123", shortReference: "ISS_ABC123", sourceId: resultEntity.id, sourceType: "entity" },
				match: { field: "title" },
				navigationTarget: { entityId: resultEntity.id, type: "entity" },
				projectId: "PROJ1",
				projectLabel: "Demo project",
				title: resultEntity.title,
				updatedAt: resultEntity.updatedAt
			}],
			state: "available"
		});
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Recovered result");
	});

	it("shows a parse error while keeping the last valid global search result", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const resultEntity = makeEntity({ id: "ISS1", kind: "issue", shortReference: "ISS_ABC123", title: "Valid result" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [resultEntity] }));
		store.globalSearchResults.set([{
			id: "search-ISS1",
			identity: { reference: "ISS_ABC123", shortReference: "ISS_ABC123", sourceId: resultEntity.id, sourceType: "entity" },
			match: { field: "title" },
			navigationTarget: { entityId: resultEntity.id, type: "entity" },
			projectId: "PROJ1",
			projectLabel: "Demo project",
			title: resultEntity.title,
			updatedAt: resultEntity.updatedAt
		}]);
		store.globalSearchResponse.set({
			error: { end: 11, message: "Expected a term after OR.", start: 9 },
			state: "parse-error"
		});
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Expected a term after OR.");
		expect(overlay?.shadowRoot?.textContent).toContain("Valid result");
	});

	it("limits global search to twenty results and asks the user to refine", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const results = Array.from({ length: 21 }, (_, index) => ({
				id: `search-ISS${index}`,
				identity: { reference: `ISS_${index}`, shortReference: `ISS_${index}`, sourceId: `ISS${index}`, sourceType: "entity" as const },
				match: { field: "title" as const },
				navigationTarget: { entityId: `ISS${index}`, type: "entity" as const },
				projectId: "PROJ1",
				projectLabel: "Demo project",
				title: `Result ${index}`,
				updatedAt: "2026-01-01T00:00:00.000Z"
			}));
		store.globalSearchResults.set(results);
		store.globalSearchResponse.set({ results, state: "available" });
		const app = await mountApp(store);
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.querySelectorAll(".result")).toHaveLength(20);
		expect(overlay?.shadowRoot?.textContent).toContain("Refine the query to narrow the results.");
	});

	it("shows current-project recent records and excludes missing records", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const recentEntity = makeEntity({ id: "ISS1", kind: "issue", title: "Recent issue" });
		window.localStorage.setItem("agent-logbook-global-search-recents:demo:PROJ1", JSON.stringify([
			{ entityId: "ISS1", type: "entity" },
			{ entityId: "REMOVED", type: "entity" }
		]));
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot({ entities: [recentEntity] })));
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Recently opened");
		expect(overlay?.shadowRoot?.textContent).toContain("Recent issue");
		expect(overlay?.shadowRoot?.textContent).not.toContain("REMOVED");
	});

	it("shows compact syntax help and an empty-search hint", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-trigger]")?.click();
		await app.updateComplete;

		const overlay = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-global-search-overlay");
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("Use quotes for phrases or * for a prefix.");
		overlay?.shadowRoot?.querySelector<HTMLButtonElement>("[data-global-search-help]")?.click();
		await (overlay as HTMLElement & { updateComplete: Promise<boolean> }).updateComplete;
		expect(overlay?.shadowRoot?.textContent).toContain("AND, OR, NOT, parentheses, and NEAR");
	});

	it("uses an icon trigger on narrow screens", async () => {
		vi.stubGlobal("innerWidth", 390);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));

		expect(app.shadowRoot?.querySelector(".global-search-trigger")).toBeNull();
		expect(app.shadowRoot?.querySelector(".global-search-icon-trigger")).not.toBeNull();
	});

	it("uses a header rail with side-by-side master and detail panes at medium widths", async () => {
		vi.stubGlobal("innerWidth", 1080);
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const store = makeStore(makeConfig(), makeSnapshot({
			entities: [initiative],
			initiatives: [makeBundle(initiative)]
		}));
		store.selectInitiative(initiative.id);
		const app = await mountApp(store);

		const console = app.shadowRoot?.querySelector(".console");
		expect(console?.classList.contains("medium")).toBe(true);
		expect(console?.classList.contains("narrow")).toBe(false);
		expect(app.shadowRoot?.querySelector('[data-theme-toggle="header"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-theme-toggle="rail"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="master"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="detail"] agent-logbook-initiative-detail-view')).not.toBeNull();
	});

	it("hides the medium master pane for top-level Context and Graph sections", async () => {
		vi.stubGlobal("innerWidth", 1080);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		for (const section of ["context", "graph"] as const) {
			store.selectSection(section);
			await app.updateComplete;
			expect(app.shadowRoot?.querySelector(".console")?.classList.contains("wide")).toBe(true);
			expect(app.shadowRoot?.querySelector('[data-pane="master"]')).toBeNull();
			expect(app.shadowRoot?.querySelector('[data-pane="detail"]')).not.toBeNull();
		}
	});

	it("uses a detail-first narrow workspace with an on-demand record list", async () => {
		vi.stubGlobal("innerWidth", 390);
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const store = makeStore(makeConfig(), makeSnapshot({
			entities: [initiative],
			initiatives: [makeBundle(initiative)]
		}));
		store.selectInitiative(initiative.id);
		const app = await mountApp(store);

		const console = app.shadowRoot?.querySelector(".console");
		expect(console?.classList.contains("narrow")).toBe(true);
		expect(console?.classList.contains("has-detail")).toBe(true);
		expect(app.shadowRoot?.querySelector('[data-pane="detail"] agent-logbook-initiative-detail-view')).not.toBeNull();
		expect(app.shadowRoot?.querySelector<HTMLButtonElement>(".mobile-master-toggle")?.getAttribute("aria-pressed")).toBe("false");

		app.shadowRoot?.querySelector<HTMLButtonElement>(".mobile-master-toggle")?.click();
		await app.updateComplete;
		expect(console?.classList.contains("mobile-master-open")).toBe(true);
		expect(app.shadowRoot?.querySelector<HTMLButtonElement>(".mobile-master-toggle")?.getAttribute("aria-pressed")).toBe("true");
		expect(app.shadowRoot?.activeElement).toBe(app.shadowRoot?.querySelector(".master-search"));

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-section="adrs"]')?.click();
		await app.updateComplete;
		expect(console?.classList.contains("mobile-master-open")).toBe(false);
	});

	it("switches themes from the rail footer and compact header", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		const railToggle = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-theme-toggle="rail"]');
		expect(railToggle).not.toBeNull();
		railToggle?.click();
		await app.updateComplete;
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(window.localStorage.getItem(THEME_MODE_STORAGE_KEY)).toBe("dark");

		document.body.replaceChildren();
		const remountedApp = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="rail"]')?.getAttribute("aria-pressed")).toBe("true");

		vi.stubGlobal("innerWidth", 1080);
		window.dispatchEvent(new Event("resize"));
		await remountedApp.updateComplete;
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="rail"]')).toBeNull();
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="header"]')?.getAttribute("aria-pressed")).toBe("true");

		vi.stubGlobal("innerWidth", 1280);
		window.dispatchEvent(new Event("resize"));
		await remountedApp.updateComplete;
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="rail"]')).not.toBeNull();
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="header"]')).toBeNull();

		vi.stubGlobal("innerWidth", 390);
		window.dispatchEvent(new Event("resize"));
		await remountedApp.updateComplete;
		expect(remountedApp.shadowRoot?.querySelector('[data-theme-toggle="rail"]')).toBeNull();

		const headerToggle = remountedApp.shadowRoot?.querySelector<HTMLButtonElement>('[data-theme-toggle="header"]');
		expect(headerToggle).not.toBeNull();
		headerToggle?.click();
		await remountedApp.updateComplete;
		expect(document.documentElement.dataset.theme).toBe("light");
	});

	it("renders the selected tenant's project chooser when no project is selected", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const app = await mountApp(store);

		expect(app.shadowRoot?.querySelector('[data-view="project-chooser"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector(".console")?.getAttribute("data-page")).toBe("chooser");
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-open-instructions]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-open-themes]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-global-search-trigger]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] .switcher-button')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] .switcher-tenant-button')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-tenant-switcher]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-section]')).toBeNull();
	});

	it("shows each discovered project with its epic, initiative, and completion rollups", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		store.projectDiscovery.set(
			makeProjectDiscovery([
				{
					completedInitiativeCount: 3,
					epicCount: 2,
					initiativeCount: 4,
					project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Console Viewer" })
				}
			])
		);
		const app = await mountApp(store);

		const card = app.shadowRoot?.querySelector<HTMLElement>('[data-project="PROJ1"]');
		expect(card?.textContent).toContain("2 epics");
		expect(card?.textContent).toContain("4 initiatives");
		expect(card?.textContent).toContain("3/4 completed");
		expect(card?.querySelector('[role="progressbar"]')?.getAttribute("aria-valuenow")).toBe("75");
	});

	it("filters projects on the project chooser page with the search input", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		store.projectDiscovery.set(
			makeProjectDiscovery([
				{
					completedInitiativeCount: 1,
					epicCount: 1,
					initiativeCount: 2,
					project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Console Viewer" })
				},
				{
					completedInitiativeCount: 0,
					epicCount: 1,
					initiativeCount: 1,
					project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Billing Engine" })
				}
			])
		);
		const app = await mountApp(store);

		const input = app.shadowRoot?.querySelector<HTMLInputElement>("[data-project-chooser-search]");
		expect(input).not.toBeNull();
		input!.value = "billing";
		input!.dispatchEvent(new Event("input", { bubbles: true }));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project="PROJ2"]')).not.toBeNull();

		input!.value = "nonexistent";
		input!.dispatchEvent(new Event("input", { bubbles: true }));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelectorAll("[data-project]").length).toBe(0);
		expect(app.shadowRoot?.textContent).toContain('No projects match "nonexistent"');
	});

	it("filters projects inside the project switcher popout", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.projectDiscovery.set(
			makeProjectDiscovery([
				{
					completedInitiativeCount: 1,
					epicCount: 1,
					initiativeCount: 2,
					project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Console Viewer" })
				},
				{
					completedInitiativeCount: 0,
					epicCount: 1,
					initiativeCount: 1,
					project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Billing Engine" })
				}
			])
		);
		const app = await mountApp(store);
		await settle(app);

		const input = app.shadowRoot?.querySelector<HTMLInputElement>("[data-project-switcher-search]");
		expect(input).not.toBeNull();
		input!.value = "billing";
		input!.dispatchEvent(new Event("input", { bubbles: true }));
		await settle(app);

		expect(app.shadowRoot?.querySelector('[data-project-switch="PROJ1"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project-switch="PROJ2"]')).not.toBeNull();

		input!.value = "missing";
		input!.dispatchEvent(new Event("input", { bubbles: true }));
		await settle(app);

		expect(app.shadowRoot?.querySelectorAll("[data-project-switch]").length).toBe(0);
		expect(app.shadowRoot?.querySelector("[data-project-switcher-menu]")?.textContent).toContain("No matching projects.");
	});

	it("keeps empty and unavailable tenants distinct without offering a project to open", async () => {
		const emptyStore = makeStore(makeConfig(), makeSnapshot());
		emptyStore.selectedProjectId.set(null);
		emptyStore.projectDiscovery.set(makeProjectDiscovery([]));
		const emptyApp = await mountApp(emptyStore);

		expect(emptyApp.shadowRoot?.textContent).toContain("has no available projects");
		expect(emptyApp.shadowRoot?.querySelector("[data-project]")).toBeNull();

		const unavailableStore = makeStore(makeConfig(), makeSnapshot());
		unavailableStore.selectedProjectId.set(null);
		unavailableStore.projectDiscovery.set({ kind: "unavailable" });
		const unavailableApp = await mountApp(unavailableStore);

		expect(unavailableApp.shadowRoot?.textContent).toContain("tenant is unavailable");
		expect(unavailableApp.shadowRoot?.querySelector("[data-project]")).toBeNull();
	});

	it("renders ungrouped projects alongside collapsed project group cards and expands groups in-place into tinted panels", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const shipyardGroup: ProjectGroupRecord = {
			id: "grp-shipyard",
			name: "Shipyard",
			description: "Core agent tooling",
			color: "teal",
			icon: "ship",
			sortOrder: 0,
			projectIds: ["PROJ1", "PROJ2"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 2,
						epicCount: 1,
						initiativeCount: 3,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Logbook" }),
						groupId: "grp-shipyard"
					},
					{
						completedInitiativeCount: 1,
						epicCount: 2,
						initiativeCount: 2,
						project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Wayfinder" }),
						groupId: "grp-shipyard"
					},
					{
						completedInitiativeCount: 0,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ3", kind: "project", status: "active", title: "Standalone Tool" }),
						groupId: null
					}
				],
				[shipyardGroup]
			)
		);
		const app = await mountApp(store);

		// Ungrouped project renders as a standard card in the chooser grid.
		expect(app.shadowRoot?.querySelector('[data-project="PROJ3"]')).not.toBeNull();
		// Grouped projects are hidden inside the collapsed group card.
		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project="PROJ2"]')).toBeNull();

		const collapsedGroup = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-shipyard"]');
		expect(collapsedGroup).not.toBeNull();
		expect(collapsedGroup?.getAttribute("data-expanded")).toBe("false");
		expect(collapsedGroup?.getAttribute("data-group-color")).toBe("teal");
		expect(collapsedGroup?.querySelector('[data-group-icon="ship"]')).not.toBeNull();
		expect(collapsedGroup?.textContent).toContain("Shipyard");
		expect(collapsedGroup?.textContent).toContain("2 projects");

		// Clicking the collapsed group expands it in-place into a tinted panel with its member project cards.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-shipyard"]')?.click();
		await app.updateComplete;

		const expandedGroup = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-shipyard"]');
		expect(expandedGroup?.getAttribute("data-expanded")).toBe("true");
		expect(expandedGroup?.getAttribute("data-group-color")).toBe("teal");
		expect(expandedGroup?.querySelector('[data-group-icon="ship"]')).not.toBeNull();
		expect(expandedGroup?.querySelector('[data-project="PROJ1"]')).not.toBeNull();
		expect(expandedGroup?.querySelector('[data-project="PROJ2"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project="PROJ3"]')).not.toBeNull();

		// Clicking the collapse control returns it to one collapsed grid card.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-shipyard"]')?.click();
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector('[data-project-group="grp-shipyard"]')?.getAttribute("data-expanded")).toBe("false");
		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).toBeNull();
	});

	it("renders empty project groups and lets users assign projects or delete the group", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const emptyGroup: ProjectGroupRecord = {
			id: "grp-empty",
			name: "Experiments",
			description: null,
			color: "violet",
			icon: "flask-conical",
			sortOrder: 0,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 0,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Lab Runner" }),
						groupId: null
					}
				],
				[emptyGroup]
			)
		);
		const assignSpy = vi.spyOn(store, "assignProjectToGroup").mockResolvedValue({ ...emptyGroup, projectIds: ["PROJ1"] });
		const deleteSpy = vi.spyOn(store, "deleteProjectGroup").mockResolvedValue();

		const app = await mountApp(store);
		const groupCard = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-empty"]');
		expect(groupCard).not.toBeNull();
		expect(groupCard?.textContent).toContain("Experiments");
		expect(groupCard?.textContent).toContain("0 projects");

		// Expand empty group and assign PROJ1 via <agent-logbook-project-assign-slot> (no native <select>).
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-empty"]')?.click();
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector("select")).toBeNull();
		const slot = app.shadowRoot?.querySelector<HTMLElement & { updateComplete: Promise<boolean> }>('[data-assign-project-select="grp-empty"]');
		expect(slot).not.toBeNull();
		expect(slot?.tagName.toLowerCase()).toBe("agent-logbook-project-assign-slot");
		await slot!.updateComplete;
		slot!.shadowRoot?.querySelector<HTMLButtonElement>(".assign-slot-trigger")?.click();
		await slot!.updateComplete;
		const searchInput = slot!.shadowRoot?.querySelector<HTMLInputElement>(".assign-search-input");
		expect(searchInput).not.toBeNull();
		searchInput!.value = "lab";
		searchInput!.dispatchEvent(new Event("input", { bubbles: true }));
		await slot!.updateComplete;
		slot!.shadowRoot?.querySelector<HTMLButtonElement>('[data-value="PROJ1"]')?.click();
		await settle(app);
		expect(assignSpy).toHaveBeenCalledWith("grp-empty", "PROJ1");

		// Delete the group via delete + confirm.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-delete-project-group="grp-empty"]')?.click();
		await app.updateComplete;
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-confirm-delete-project-group="grp-empty"]')?.click();
		await settle(app);
		expect(deleteSpy).toHaveBeenCalledWith("grp-empty");
	});

	it("supports creating, editing, reordering groups and unassigning member projects from the chooser", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const groupA: ProjectGroupRecord = {
			id: "grp-a",
			name: "Shipyard",
			description: "Tools",
			color: "blue",
			icon: "ship",
			sortOrder: 0,
			projectIds: ["PROJ1"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const groupB: ProjectGroupRecord = {
			id: "grp-b",
			name: "Infra",
			description: null,
			color: "amber",
			icon: "server",
			sortOrder: 10,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 1,
						epicCount: 1,
						initiativeCount: 2,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Logbook" }),
						groupId: "grp-a"
					}
				],
				[groupA, groupB]
			)
		);
		const createSpy = vi.spyOn(store, "createProjectGroup").mockResolvedValue({
			id: "grp-c",
			name: "Mobile",
			description: "Apps",
			color: "emerald",
			icon: "rocket",
			sortOrder: 20,
			projectIds: [],
			createdAt: "2026-12-20T09:10:00.000Z",
			updatedAt: "2026-12-20T09:10:00.000Z"
		});
		const editSpy = vi.spyOn(store, "editProjectGroup").mockResolvedValue({ ...groupA, name: "Shipyard Core" });
		const reorderSpy = vi.spyOn(store, "reorderProjectGroupTo").mockResolvedValue();
		const unassignSpy = vi.spyOn(store, "unassignProjectFromGroup").mockResolvedValue();

		const app = await mountApp(store);

		// Create a new group via the dialog.
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-create-project-group]")?.click();
		await app.updateComplete;
		const dialogEl = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-project-group-dialog");
		expect(dialogEl).not.toBeNull();
		await (dialogEl as unknown as { updateComplete: Promise<boolean> }).updateComplete;

		const nameInput = dialogEl!.shadowRoot!.querySelector<HTMLInputElement>("[data-group-name]")!;
		nameInput.value = "Mobile";
		nameInput.dispatchEvent(new Event("input", { bubbles: true }));
		const descInput = dialogEl!.shadowRoot!.querySelector<HTMLInputElement>("[data-group-description]")!;
		descInput.value = "Apps";
		descInput.dispatchEvent(new Event("input", { bubbles: true }));
		const sortInput = dialogEl!.shadowRoot!.querySelector<HTMLInputElement>("[data-group-sort-order]")!;
		sortInput.value = "20";
		sortInput.dispatchEvent(new Event("input", { bubbles: true }));
		dialogEl!.shadowRoot!.querySelector<HTMLButtonElement>('[data-group-color-option="emerald"]')?.click();
		const iconSearch = dialogEl!.shadowRoot!.querySelector<HTMLInputElement>("[data-group-icon-search]")!;
		iconSearch.value = "rocket";
		iconSearch.dispatchEvent(new Event("input", { bubbles: true }));
		await (dialogEl as unknown as { updateComplete: Promise<boolean> }).updateComplete;
		dialogEl!.shadowRoot!.querySelector<HTMLButtonElement>('[data-group-icon-option="rocket"]')?.click();
		dialogEl!.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
		await settle(app);

		expect(createSpy).toHaveBeenCalledWith({
			name: "Mobile",
			description: "Apps",
			color: "emerald",
			icon: "rocket",
			sortOrder: 20
		});

		// Edit an existing group.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-a"]')?.click();
		await app.updateComplete;
		const editDialogEl = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
		await (editDialogEl as unknown as { updateComplete: Promise<boolean> }).updateComplete;
		const editNameInput = editDialogEl.shadowRoot!.querySelector<HTMLInputElement>("[data-group-name]")!;
		editNameInput.value = "Shipyard Core";
		editNameInput.dispatchEvent(new Event("input", { bubbles: true }));
		editDialogEl.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
		await settle(app);

		expect(editSpy).toHaveBeenCalledWith(expect.objectContaining({
			groupId: "grp-a",
			name: "Shipyard Core"
		}));

		// Groups are not draggable until reorder mode is toggled on.
		const groupACard = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-a"]');
		const groupBCard = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-b"]');
		expect(groupBCard?.getAttribute("draggable")).toBe("false");
		expect(groupBCard?.querySelector(".project-group-drag-handle")).toBeNull();
		const reorderModeBtn = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-toggle-reorder-groups]");
		expect(reorderModeBtn?.getAttribute("aria-pressed")).toBe("false");
		reorderModeBtn?.click();
		await app.updateComplete;
		expect(reorderModeBtn?.getAttribute("aria-pressed")).toBe("true");
		expect(groupBCard?.getAttribute("draggable")).toBe("true");
		expect(groupBCard?.querySelector(".project-group-drag-handle")).not.toBeNull();

		// Drag group B onto group A, then exit reorder mode.
		groupBCard?.dispatchEvent(new Event("dragstart", { bubbles: true, cancelable: true }));
		await app.updateComplete;
		groupACard?.dispatchEvent(new Event("dragover", { bubbles: true, cancelable: true }));
		await app.updateComplete;
		groupACard?.dispatchEvent(new Event("drop", { bubbles: true, cancelable: true }));
		await settle(app);
		expect(reorderSpy).toHaveBeenCalledWith("grp-b", "grp-a", "before");

		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-toggle-reorder-groups]")?.click();
		await app.updateComplete;
		expect(groupBCard?.getAttribute("draggable")).toBe("false");
		expect(groupBCard?.querySelector(".project-group-drag-handle")).toBeNull();

		// Expand group A; remove buttons stay hidden until remove mode is toggled on.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-a"]')?.click();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('[data-unassign-project="PROJ1"]')).toBeNull();

		// Toggle remove mode on by clicking the inner label span and verify the group stays expanded.
		app.shadowRoot?.querySelector<HTMLElement>('[data-toggle-remove-members="grp-a"] span')?.click();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('section.project-group-panel[data-project-group="grp-a"]')).not.toBeNull();
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-unassign-project="PROJ1"]')?.click();
		await Promise.resolve();
		await app.updateComplete;
		expect(unassignSpy).toHaveBeenCalledWith("PROJ1");

		// Toggle remove mode back off by clicking the inner label span; group still stays expanded.
		app.shadowRoot?.querySelector<HTMLElement>('[data-toggle-remove-members="grp-a"] span')?.click();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('section.project-group-panel[data-project-group="grp-a"]')).not.toBeNull();

		// Clicking anywhere on the expanded header strip background collapses the group.
		app.shadowRoot?.querySelector<HTMLElement>('[data-toggle-project-group-header="grp-a"]')?.click();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('section.project-group-panel[data-project-group="grp-a"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('article.project-group-card[data-project-group="grp-a"]')).not.toBeNull();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('[data-unassign-project="PROJ1"]')).toBeNull();
	});

	it("renders custom icon images on collapsed cards and expanded panels with Lucide fallback", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const customIconGroup: ProjectGroupRecord = {
			id: "grp-custom",
			name: "Custom Brand",
			description: "Has custom icon",
			color: "blue",
			icon: "ship",
			customIconHash: "hash123",
			sortOrder: 0,
			projectIds: ["PROJ1"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const fallbackGroup: ProjectGroupRecord = {
			id: "grp-fallback",
			name: "Default Icon",
			description: null,
			color: "emerald",
			icon: "rocket",
			customIconHash: null,
			sortOrder: 10,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 0,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Logbook" }),
						groupId: "grp-custom"
					}
				],
				[customIconGroup, fallbackGroup]
			)
		);

		const app = await mountApp(store);

		// Collapsed card with custom icon renders <img>; fallback group renders Lucide <svg> without <img>.
		const collapsedImg = app.shadowRoot?.querySelector<HTMLImageElement>(
			'[data-project-group="grp-custom"] .project-group-icon-badge img.project-group-custom-icon'
		);
		expect(collapsedImg).not.toBeNull();
		expect(collapsedImg?.getAttribute("src")).toContain("/api/project-groups/grp-custom/icon?v=hash123");

		const fallbackCard = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-fallback"]');
		expect(fallbackCard?.querySelector("img.project-group-custom-icon")).toBeNull();
		expect(fallbackCard?.querySelector(".project-group-icon-badge svg")).not.toBeNull();

		// Expanded panel with custom icon also renders <img>.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-custom"]')?.click();
		await app.updateComplete;
		const expandedImg = app.shadowRoot?.querySelector<HTMLImageElement>(
			'section.project-group-panel[data-project-group="grp-custom"] .project-group-icon-badge img.project-group-custom-icon'
		);
		expect(expandedImg).not.toBeNull();
		expect(expandedImg?.getAttribute("src")).toContain("/api/project-groups/grp-custom/icon?v=hash123");
	});

	it("uploads, previews, validates, and removes custom group icons in create and edit dialogs", async () => {
		const createObjectUrlSpy = vi.spyOn(URL, "createObjectURL").mockReturnValue("blob:preview-icon");
		const revokeObjectUrlSpy = vi.spyOn(URL, "revokeObjectURL").mockImplementation(() => {});

		try {
			const store = makeStore(makeConfig(), makeSnapshot());
			store.selectedProjectId.set(null);
			const existingGroup: ProjectGroupRecord = {
				id: "grp-a",
				name: "Shipyard",
				description: "Tools",
				color: "blue",
				icon: "ship",
				customIconHash: "oldhash",
				sortOrder: 0,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			};
			store.projectDiscovery.set(makeProjectDiscovery([], [existingGroup]));

			const createSpy = vi.spyOn(store, "createProjectGroup").mockResolvedValue({
				...existingGroup,
				id: "grp-new",
				name: "Brand New",
				customIconHash: null
			});
			const editSpy = vi.spyOn(store, "editProjectGroup").mockResolvedValue(existingGroup);
			const uploadIconSpy = vi.spyOn(store, "uploadProjectGroupIcon").mockResolvedValue({
				...existingGroup,
				id: "grp-new",
				customIconHash: "newhash"
			});
			const deleteIconSpy = vi.spyOn(store, "deleteProjectGroupIcon").mockResolvedValue({
				...existingGroup,
				customIconHash: null
			});

			const app = await mountApp(store);

			// Create dialog: reject oversized file, then accept valid file and upload after create.
			app.shadowRoot?.querySelector<HTMLButtonElement>("[data-create-project-group]")?.click();
			await app.updateComplete;
			const createDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
			await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			const fileInput = createDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-custom-icon-input]")!;
			const oversizedFile = new File([new Uint8Array(1024 * 1024 + 1)], "huge.png", { type: "image/png" });
			Object.defineProperty(fileInput, "files", { configurable: true, value: [oversizedFile] });
			fileInput.dispatchEvent(new Event("change", { bubbles: true }));
			await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
			expect(createDialog.shadowRoot!.querySelector(".dialog-error")?.textContent).toContain("1 MB");

			const validFile = new File([new Uint8Array([137, 80, 78, 71])], "logo.png", { type: "image/png" });
			Object.defineProperty(fileInput, "files", { configurable: true, value: [validFile] });
			fileInput.dispatchEvent(new Event("change", { bubbles: true }));
			await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
			expect(createObjectUrlSpy).toHaveBeenCalledWith(validFile);
			expect(
				createDialog.shadowRoot!.querySelector<HTMLImageElement>("[data-group-preview-custom-icon]")?.getAttribute("src")
			).toBe("blob:preview-icon");

			const nameInput = createDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-name]")!;
			nameInput.value = "Brand New";
			nameInput.dispatchEvent(new Event("input", { bubbles: true }));
			createDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
			await settle(app);

			expect(createSpy).toHaveBeenCalledTimes(1);
			expect(uploadIconSpy).toHaveBeenCalledWith("grp-new", validFile, "demo");
			expect(revokeObjectUrlSpy).toHaveBeenCalledWith("blob:preview-icon");

			// Edit dialog: shows existing custom icon, removing it falls back to Lucide icon and deletes on save.
			app.shadowRoot?.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-a"]')?.click();
			await app.updateComplete;
			const editDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
			await (editDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			const existingPreview = editDialog.shadowRoot!.querySelector<HTMLImageElement>("[data-group-preview-custom-icon]");
			expect(existingPreview?.getAttribute("src")).toContain("/api/project-groups/grp-a/icon?v=oldhash");

			editDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-remove-group-custom-icon]")?.click();
			await (editDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
			expect(editDialog.shadowRoot!.querySelector("[data-group-preview-custom-icon]")).toBeNull();

			editDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
			await settle(app);

			expect(editSpy).toHaveBeenCalledWith(expect.objectContaining({ groupId: "grp-a" }));
			expect(deleteIconSpy).toHaveBeenCalledWith("grp-a", "demo");
		} finally {
			createObjectUrlSpy.mockRestore();
			revokeObjectUrlSpy.mockRestore();
		}
	});

	it("uploads a replacement custom icon when editing an existing project group", async () => {
		const createObjectUrlSpy = vi.spyOn(URL, "createObjectURL").mockReturnValue("blob:replacement-icon");
		const revokeObjectUrlSpy = vi.spyOn(URL, "revokeObjectURL").mockImplementation(() => {});

		try {
			const store = makeStore(makeConfig(), makeSnapshot());
			store.selectedProjectId.set(null);
			const existingGroup: ProjectGroupRecord = {
				id: "grp-a",
				name: "Shipyard",
				description: "Tools",
				color: "blue",
				icon: "ship",
				customIconHash: "oldhash",
				sortOrder: 0,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			};
			store.projectDiscovery.set(makeProjectDiscovery([], [existingGroup]));

			const editSpy = vi.spyOn(store, "editProjectGroup").mockResolvedValue(existingGroup);
			const uploadIconSpy = vi.spyOn(store, "uploadProjectGroupIcon").mockResolvedValue({
				...existingGroup,
				customIconHash: "replacedhash"
			});
			const deleteIconSpy = vi.spyOn(store, "deleteProjectGroupIcon").mockResolvedValue({
				...existingGroup,
				customIconHash: null
			});

			const app = await mountApp(store);

			app.shadowRoot?.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-a"]')?.click();
			await app.updateComplete;
			const editDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
			await (editDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			expect(
				editDialog.shadowRoot!.querySelector<HTMLImageElement>("[data-group-preview-custom-icon]")?.getAttribute("src")
			).toContain("/api/project-groups/grp-a/icon?v=oldhash");

			const fileInput = editDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-custom-icon-input]")!;
			const replacementFile = new File([new Uint8Array([82, 73, 70, 70])], "replacement.webp", { type: "image/webp" });
			Object.defineProperty(fileInput, "files", { configurable: true, value: [replacementFile] });
			fileInput.dispatchEvent(new Event("change", { bubbles: true }));
			await (editDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			expect(createObjectUrlSpy).toHaveBeenCalledWith(replacementFile);
			expect(
				editDialog.shadowRoot!.querySelector<HTMLImageElement>("[data-group-preview-custom-icon]")?.getAttribute("src")
			).toBe("blob:replacement-icon");
			expect(editDialog.shadowRoot!.querySelector(".dialog-error")).toBeNull();

			editDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
			await settle(app);

			expect(editSpy).toHaveBeenCalledWith(expect.objectContaining({ groupId: "grp-a" }));
			expect(uploadIconSpy).toHaveBeenCalledWith("grp-a", replacementFile, "demo");
			expect(deleteIconSpy).not.toHaveBeenCalled();
			expect(revokeObjectUrlSpy).toHaveBeenCalledWith("blob:replacement-icon");
		} finally {
			createObjectUrlSpy.mockRestore();
			revokeObjectUrlSpy.mockRestore();
		}
	});

	it("rejects unsupported custom icon MIME types in the project group dialog", async () => {
		const createObjectUrlSpy = vi.spyOn(URL, "createObjectURL").mockReturnValue("blob:unexpected-icon");

		try {
			const store = makeStore(makeConfig(), makeSnapshot());
			store.selectedProjectId.set(null);
			store.projectDiscovery.set(makeProjectDiscovery([], []));

			const createSpy = vi.spyOn(store, "createProjectGroup").mockResolvedValue({
				id: "grp-new",
				name: "Vector Group",
				description: null,
				color: "blue",
				icon: "folder",
				customIconHash: null,
				sortOrder: 0,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			});
			const uploadIconSpy = vi.spyOn(store, "uploadProjectGroupIcon").mockResolvedValue({
				id: "grp-new",
				name: "Vector Group",
				description: null,
				color: "blue",
				icon: "folder",
				customIconHash: "unexpected",
				sortOrder: 0,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			});

			const app = await mountApp(store);

			app.shadowRoot?.querySelector<HTMLButtonElement>("[data-create-project-group]")?.click();
			await app.updateComplete;
			const createDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
			await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			const fileInput = createDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-custom-icon-input]")!;
			const svgFile = new File(["<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>"], "logo.svg", {
				type: "image/svg+xml"
			});
			Object.defineProperty(fileInput, "files", { configurable: true, value: [svgFile] });
			fileInput.dispatchEvent(new Event("change", { bubbles: true }));
			await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

			expect(createDialog.shadowRoot!.querySelector(".dialog-error")?.textContent).toContain(
				"Custom icon must be a PNG, JPEG, WebP, GIF, or AVIF image."
			);
			expect(createObjectUrlSpy).not.toHaveBeenCalled();
			expect(createDialog.shadowRoot!.querySelector("[data-group-preview-custom-icon]")).toBeNull();

			const nameInput = createDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-name]")!;
			nameInput.value = "Vector Group";
			nameInput.dispatchEvent(new Event("input", { bubbles: true }));
			createDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
			await settle(app);

			expect(createSpy).toHaveBeenCalledTimes(1);
			expect(uploadIconSpy).not.toHaveBeenCalled();
		} finally {
			createObjectUrlSpy.mockRestore();
		}
	});

	it("renders nested project groups with Variant D in-place stacked sub-rows across multiple depths", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const rootGroup: ProjectGroupRecord = {
			id: "grp-root",
			name: "Shipyard",
			description: "Top-level suite",
			color: "blue",
			icon: "ship",
			sortOrder: 0,
			parentGroupId: null,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const childA: ProjectGroupRecord = {
			id: "grp-child-a",
			name: "Core Services",
			description: "Backend services",
			color: "teal",
			icon: "server",
			customIconHash: "iconhash1",
			sortOrder: 0,
			parentGroupId: "grp-root",
			projectIds: ["PROJ1"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const childB: ProjectGroupRecord = {
			id: "grp-child-b",
			name: "Apps",
			description: null,
			color: "amber",
			icon: "layers",
			sortOrder: 10,
			parentGroupId: "grp-root",
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const grandChild: ProjectGroupRecord = {
			id: "grp-grandchild",
			name: "Auth Engine",
			description: "Identity services",
			color: "violet",
			icon: "shield",
			sortOrder: 0,
			parentGroupId: "grp-child-a",
			projectIds: ["PROJ2"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 1,
						epicCount: 2,
						initiativeCount: 3,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Logbook API" }),
						groupId: "grp-child-a"
					},
					{
						completedInitiativeCount: 1,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Token Service" }),
						groupId: "grp-grandchild"
					}
				],
				[rootGroup, childA, childB, grandChild]
			)
		);
		const reorderSpy = vi.spyOn(store, "reorderProjectGroupTo").mockResolvedValue();

		const app = await mountApp(store);

		// Only the top-level group renders in .project-grid while collapsed, showing subtree counts.
		const topCards = app.shadowRoot?.querySelectorAll(".project-grid > [data-project-group]");
		expect(topCards?.length).toBe(1);
		const rootCard = app.shadowRoot?.querySelector<HTMLElement>('[data-project-group="grp-root"]');
		expect(rootCard?.classList.contains("project-group-card")).toBe(true);
		expect(rootCard?.textContent).toContain("3 sub-groups · 2 projects");
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-child-a"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-grandchild"]')).toBeNull();

		// Expand root group in-place -> child groups render as stacked .project-group-subrow entries.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-root"]')?.click();
		await app.updateComplete;

		const rootPanel = app.shadowRoot?.querySelector<HTMLElement>('section.project-group-panel[data-project-group="grp-root"]');
		expect(rootPanel).not.toBeNull();
		const subrowA = rootPanel?.querySelector<HTMLElement>('.project-group-subrow[data-project-group="grp-child-a"]');
		const subrowB = rootPanel?.querySelector<HTMLElement>('.project-group-subrow[data-project-group="grp-child-b"]');
		expect(subrowA).not.toBeNull();
		expect(subrowB).not.toBeNull();
		expect(subrowA?.getAttribute("data-depth")).toBe("1");
		expect(subrowA?.getAttribute("data-expanded")).toBe("false");
		expect(subrowA?.textContent).toContain("1 sub-group · 2 projects");
		expect(subrowA?.querySelector("img.project-group-custom-icon")?.getAttribute("src")).toContain("/api/project-groups/grp-child-a/icon?v=iconhash1");
		expect(subrowB?.querySelector("img.project-group-custom-icon")).toBeNull();
		expect(subrowB?.querySelector(".project-group-subrow-icon svg")).not.toBeNull();

		// Sibling sub-rows are not draggable until reorder mode is toggled on.
		expect(subrowA?.getAttribute("draggable")).toBe("false");
		expect(subrowB?.getAttribute("draggable")).toBe("false");
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-toggle-reorder-groups]")?.click();
		await app.updateComplete;

		// Drag sibling childB onto childA to reorder within the same parent.
		expect(subrowA?.getAttribute("draggable")).toBe("true");
		expect(subrowB?.getAttribute("draggable")).toBe("true");
		expect(subrowB?.querySelector(".project-group-drag-handle")).not.toBeNull();
		subrowB?.dispatchEvent(new Event("dragstart", { bubbles: true, cancelable: true }));
		await app.updateComplete;
		subrowA?.dispatchEvent(new Event("dragover", { bubbles: true, cancelable: true }));
		await app.updateComplete;
		subrowA?.dispatchEvent(new Event("drop", { bubbles: true, cancelable: true }));
		await settle(app);
		expect(reorderSpy).toHaveBeenCalledWith("grp-child-b", "grp-child-a", "before");

		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-toggle-reorder-groups]")?.click();
		await app.updateComplete;
		expect(subrowB?.getAttribute("draggable")).toBe("false");
		expect(subrowB?.querySelector(".project-group-drag-handle")).toBeNull();

		// Expand depth-1 subrowA -> reveals divider body, PROJ1, and depth-2 alternating subrow for grandChild.
		subrowA?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-child-a"]')?.click();
		await app.updateComplete;

		const expandedSubrowA = app.shadowRoot?.querySelector<HTMLElement>('.project-group-subrow[data-project-group="grp-child-a"]');
		expect(expandedSubrowA?.getAttribute("data-expanded")).toBe("true");
		expect(expandedSubrowA?.querySelector(".project-group-subrow-body")).not.toBeNull();
		expect(expandedSubrowA?.querySelector('[data-project="PROJ1"]')).not.toBeNull();
		expect(expandedSubrowA?.querySelector('[data-assign-project-select="grp-child-a"]')).not.toBeNull();

		const grandSubrow = expandedSubrowA?.querySelector<HTMLElement>('.project-group-subrow[data-project-group="grp-grandchild"]');
		expect(grandSubrow).not.toBeNull();
		expect(grandSubrow?.getAttribute("data-depth")).toBe("2");
		expect(grandSubrow?.classList.contains("project-group-subrow-alt")).toBe(true);
		expect(app.shadowRoot?.querySelector('[data-project="PROJ2"]')).toBeNull();

		// Expand depth-2 grandChild -> reveals PROJ2 in-place without drill-down or native <select>.
		grandSubrow?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-grandchild"]')?.click();
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector('[data-project="PROJ2"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector("select")).toBeNull();
	});

	it("lets users pick, exclude cyclic ancestors, and clear a parent group via logbook-search-select", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const rootGroup: ProjectGroupRecord = {
			id: "grp-root",
			name: "Shipyard",
			description: null,
			color: "blue",
			icon: "ship",
			sortOrder: 0,
			parentGroupId: null,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const childGroup: ProjectGroupRecord = {
			id: "grp-child",
			name: "Core",
			description: null,
			color: "teal",
			icon: "layers",
			sortOrder: 0,
			parentGroupId: "grp-root",
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const grandChildGroup: ProjectGroupRecord = {
			id: "grp-grand",
			name: "Auth",
			description: null,
			color: "violet",
			icon: "shield",
			sortOrder: 0,
			parentGroupId: "grp-child",
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const siblingRoot: ProjectGroupRecord = {
			id: "grp-other",
			name: "Infra",
			description: null,
			color: "amber",
			icon: "server",
			sortOrder: 10,
			parentGroupId: null,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(makeProjectDiscovery([], [rootGroup, childGroup, grandChildGroup, siblingRoot]));
		const createSpy = vi.spyOn(store, "createProjectGroup").mockResolvedValue({
			...childGroup,
			id: "grp-new",
			name: "CLI Tools",
			parentGroupId: "grp-root"
		});
		const editSpy = vi.spyOn(store, "editProjectGroup").mockResolvedValue({
			...childGroup,
			parentGroupId: null
		});

		const app = await mountApp(store);

		// 1. Create dialog allows choosing a parent group via <logbook-search-select> (no native <select>).
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-create-project-group]")?.click();
		await app.updateComplete;
		const createDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
		await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
		expect(createDialog.shadowRoot!.querySelector("select")).toBeNull();

		const createParentSelect = createDialog.shadowRoot!.querySelector<LogbookSearchSelect>("[data-group-parent-select]")!;
		expect(createParentSelect).not.toBeNull();
		await createParentSelect.updateComplete;
		createParentSelect.shadowRoot?.querySelector<HTMLButtonElement>(".trigger")?.click();
		await createParentSelect.updateComplete;
		createParentSelect.shadowRoot?.querySelector<HTMLButtonElement>('[data-value="grp-root"]')?.click();
		await (createDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

		const nameInput = createDialog.shadowRoot!.querySelector<HTMLInputElement>("[data-group-name]")!;
		nameInput.value = "CLI Tools";
		nameInput.dispatchEvent(new Event("input", { bubbles: true }));
		createDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
		await settle(app);

		expect(createSpy).toHaveBeenCalledWith(expect.objectContaining({
			name: "CLI Tools",
			parentGroupId: "grp-root"
		}));

		// 2. Editing grp-root excludes grp-root and all descendants (grp-child, grp-grand), keeping None and grp-other.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-root"]')?.click();
		await app.updateComplete;
		const editRootDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
		await (editRootDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
		const rootParentSelect = editRootDialog.shadowRoot!.querySelector<LogbookSearchSelect>("[data-group-parent-select]")!;
		const rootOptionValues = rootParentSelect.options.map((option) => option.value);
		expect(rootOptionValues).toEqual(["", "grp-other"]);
		editRootDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-cancel-project-group]")?.click();
		await app.updateComplete;

		// 3. Editing grp-child and selecting "None (top-level)" sends clearParentGroup: true.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-root"]')?.click();
		await app.updateComplete;
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-child"]')?.click();
		await app.updateComplete;
		const editChildDialog = app.shadowRoot!.querySelector<HTMLElement>("agent-logbook-project-group-dialog")!;
		await (editChildDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;
		const childParentSelect = editChildDialog.shadowRoot!.querySelector<LogbookSearchSelect>("[data-group-parent-select]")!;
		expect(childParentSelect.value).toBe("grp-root");
		expect(childParentSelect.options.map((option) => option.value)).toEqual(["", "grp-root", "grp-other"]);
		await childParentSelect.updateComplete;
		childParentSelect.shadowRoot?.querySelector<HTMLButtonElement>(".trigger")?.click();
		await childParentSelect.updateComplete;
		childParentSelect.shadowRoot?.querySelector<HTMLButtonElement>('[data-value=""]')?.click();
		await (editChildDialog as unknown as { updateComplete: Promise<boolean> }).updateComplete;

		editChildDialog.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-project-group]")?.click();
		await settle(app);

		expect(editSpy).toHaveBeenCalledWith(expect.objectContaining({
			groupId: "grp-child",
			clearParentGroup: true
		}));
	});

	it("surfaces matching nested groups and projects together with auto-expanded ancestors during search", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		const rootGroup: ProjectGroupRecord = {
			id: "grp-root",
			name: "Shipyard",
			description: null,
			color: "blue",
			icon: "ship",
			sortOrder: 0,
			parentGroupId: null,
			projectIds: [],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const childMatch: ProjectGroupRecord = {
			id: "grp-child-match",
			name: "Identity",
			description: null,
			color: "teal",
			icon: "shield",
			sortOrder: 0,
			parentGroupId: "grp-root",
			projectIds: ["PROJ1"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		const childOther: ProjectGroupRecord = {
			id: "grp-child-other",
			name: "Billing",
			description: null,
			color: "amber",
			icon: "layers",
			sortOrder: 10,
			parentGroupId: "grp-root",
			projectIds: ["PROJ2"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};
		store.projectDiscovery.set(
			makeProjectDiscovery(
				[
					{
						completedInitiativeCount: 0,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "OAuth Broker" }),
						groupId: "grp-child-match"
					},
					{
						completedInitiativeCount: 0,
						epicCount: 1,
						initiativeCount: 1,
						project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Invoice Ledger" }),
						groupId: "grp-child-other"
					}
				],
				[rootGroup, childMatch, childOther]
			)
		);

		const app = await mountApp(store);
		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).toBeNull();

		const searchInput = app.shadowRoot!.querySelector<HTMLInputElement>("[data-project-chooser-search]")!;
		searchInput.value = "OAuth";
		searchInput.dispatchEvent(new Event("input", { bubbles: true }));
		await app.updateComplete;

		// Ancestor root and matching child sub-row auto-expand to reveal OAuth Broker; non-matching sibling is hidden.
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-root"]')?.getAttribute("data-expanded")).toBe("true");
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-child-match"]')?.getAttribute("data-expanded")).toBe("true");
		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-child-other"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-project="PROJ2"]')).toBeNull();

		// Clicking an auto-expanded group collapses it during search without mutating persisted expanded state.
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-toggle-project-group="grp-root"]')?.click();
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-root"]')?.getAttribute("data-expanded")).toBe("false");
		expect(store.isProjectGroupExpanded("grp-root")).toBe(false);

		// Clearing search returns to the normal collapsed state.
		searchInput.value = "";
		searchInput.dispatchEvent(new Event("input", { bubbles: true }));
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector('[data-project-group="grp-root"]')?.getAttribute("data-expanded")).toBe("false");
		expect(app.shadowRoot?.querySelector('[data-project="PROJ1"]')).toBeNull();
	});

	it("opens a chosen project and returns to the same tenant's chooser from the project switcher", async () => {
		vi.stubGlobal(
			"EventSource",
			class {
				public close() {}
			}
		);
		const store = makeStore(makeConfig(), makeSnapshot());
		store.selectedProjectId.set(null);
		store.projectDiscovery.set(
			makeProjectDiscovery([
				{
					completedInitiativeCount: 0,
					epicCount: 1,
					initiativeCount: 1,
					project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Payments" })
				}
			])
		);
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot() }), { status: 200 }))
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify(
						makeProjectDiscovery([
							{
								completedInitiativeCount: 0,
								epicCount: 1,
								initiativeCount: 1,
								project: makeEntity({ id: "PROJ2", kind: "project", status: "active", title: "Payments" })
							}
						])
					),
					{ status: 200 }
				)
			);
		const app = await mountApp(store);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-project="PROJ2"]')?.click();
		await vi.waitFor(() => expect(store.selectedProjectId.get()).toBe("PROJ2"));
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector('[data-pane="rail"]')).not.toBeNull();
		expect(app.shadowRoot?.querySelector<HTMLButtonElement>(".projects-button")).toBeNull();
		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-open-project-chooser]")?.click();
		await app.updateComplete;

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-view="project-chooser"]')).not.toBeNull();
		await vi.waitFor(() => expect(fetchMock.mock.calls[1]?.[0]).toContain("/api/projects?tenant=demo"));
		fetchMock.mockRestore();
	});

	it("renders a project rail, an initiative master list, and a detail pane simultaneously", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		const root = app.shadowRoot;
		expect(root?.querySelector('[data-pane="rail"]')).not.toBeNull();
		expect(root?.querySelector('[data-pane="master"]')).not.toBeNull();
		expect(root?.querySelector('[data-pane="detail"]')).not.toBeNull();
	});

	it("shows progress inside the initiative list while Project Summary loads", async () => {
		const store = new AgentLogbookStore();
		store.connected = true;
		store.config.set(makeConfig());
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.syncLabel.set("connecting");

		const app = await mountApp(store);
		const loadingState = app.shadowRoot?.querySelector<HTMLElement>('[data-pane="master"] [role="status"]');

		expect(loadingState?.textContent).toContain("Loading initiatives");
		expect(loadingState?.querySelector(".master-loading-spinner")).not.toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="master"] .master-list')).not.toBeNull();
	});

	it("renders Initiative Rollups in the master list without a project snapshot", async () => {
		const store = new AgentLogbookStore();
		store.config.set(makeConfig());
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			kind: "available",
			project: { createdAt: "2026-01-01T00:00:00.000Z", id: "PROJ1", kind: "project", status: "active", title: "Console Viewer", updatedAt: "2026-01-01T00:00:00.000Z" },
			epics: [{
				epic: { createdAt: "2026-01-01T00:00:00.000Z", id: "EPIC1", kind: "epic", status: "active", title: "Platform work", updatedAt: "2026-01-01T00:00:00.000Z" },
				initiatives: [{
					initiative: { createdAt: "2026-01-01T00:00:00.000Z", id: "INIT1", kind: "initiative", status: "active", title: "Progressive loading", updatedAt: "2026-01-01T00:00:00.000Z" },
					issueCount: 2,
					completedIssueCount: 1,
					userStoryCount: 3
				}]
			}],
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 }
		});
		const app = await mountApp(store);

		const card = app.shadowRoot?.querySelector<HTMLElement>('[data-initiative="INIT1"]');
		expect(card?.textContent).toContain("Progressive loading");
		expect(card?.textContent).toContain("1/2 issues");
		const storyTotal = [...(app.shadowRoot?.querySelectorAll<HTMLElement>(".nav-item.static") ?? [])]
			.find((item) => item.textContent?.includes("User stories"));
		expect(storyTotal?.querySelector(".nav-count")?.textContent).toBe("3");
	});

	it("lists every available project in the rail", async () => {
		const config = makeConfig({
			availableTenants: [
				{ displayName: "Demo", id: "demo" },
				{ displayName: "Content Hub", id: "content-hub" }
			],
			currentTenant: "demo"
		});
		const store = makeStore(config, makeSnapshot());
		const app = await mountApp(store);

		const railTenants = app.shadowRoot?.querySelectorAll('[data-pane="rail"] [data-tenant]');
		const tenantIds = [...(railTenants ?? [])].map((element) => element.getAttribute("data-tenant"));
		expect(tenantIds).toEqual(["content-hub", "demo"]);
	});

	it("renders one master-list entry per initiative in the snapshot", async () => {
		const snapshot = makeSnapshot({
			initiatives: [
				makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" })),
				makeBundle(makeEntity({ id: "INIT2", title: "Search" }))
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		const masterItems = app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-initiative]');
		const initiativeIds = [...(masterItems ?? [])].map((element) => element.getAttribute("data-initiative"));
		expect(initiativeIds).toEqual(["INIT1", "INIT2"]);
	});

	it("sorts initiatives by last changed by default and shows created and changed dates", async () => {
		const snapshot = makeSnapshot({
			initiatives: [
				makeBundle(makeEntity({ createdAt: "2026-01-03T00:00:00.000Z", id: "INIT1", title: "Earlier change", updatedAt: "2026-02-01T00:00:00.000Z" })),
				makeBundle(makeEntity({ createdAt: "2026-01-01T00:00:00.000Z", id: "INIT2", title: "Later change", updatedAt: "2026-03-01T00:00:00.000Z" }))
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		const cards = [...app.shadowRoot?.querySelectorAll<HTMLElement>('[data-pane="master"] [data-initiative]') ?? []];
		expect(cards.map((card) => card.dataset.initiative)).toEqual(["INIT2", "INIT1"]);
		const dates = cards[0]?.querySelector(".m-dates");
		expect([...dates?.querySelectorAll("i") ?? []].map((label) => label.textContent)).toEqual(["created", "changed"]);
		expect([...dates?.querySelectorAll("b") ?? []].map((date) => date.textContent)).toEqual([
			store.formatTimestamp("2026-01-01T00:00:00.000Z"),
			store.formatTimestamp("2026-03-01T00:00:00.000Z")
		]);
		expect(cards[0]?.lastElementChild).toBe(dates);
		expect(app.shadowRoot?.querySelector<HTMLSelectElement>("[data-initiative-sort]")?.value).toBe("changed");
	});

	it("changes the initiative sort criterion", async () => {
		const snapshot = makeSnapshot({
			initiatives: [
				makeBundle(makeEntity({ createdAt: "2026-02-01T00:00:00.000Z", id: "INIT1", title: "Zulu", updatedAt: "2026-03-01T00:00:00.000Z" })),
				makeBundle(makeEntity({ createdAt: "2026-01-01T00:00:00.000Z", id: "INIT2", title: "Alpha", updatedAt: "2026-02-01T00:00:00.000Z" }))
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);
		const sort = app.shadowRoot?.querySelector<HTMLSelectElement>("[data-initiative-sort]");

		if (!sort) {
			throw new Error("Expected initiative sort control");
		}
		sort.value = "created";
		sort.dispatchEvent(new Event("change", { bubbles: true }));
		await app.updateComplete;
		expect([...app.shadowRoot?.querySelectorAll<HTMLElement>('[data-pane="master"] [data-initiative]') ?? []].map((card) => card.dataset.initiative)).toEqual(["INIT1", "INIT2"]);

		sort.value = "title";
		sort.dispatchEvent(new Event("change", { bubbles: true }));
		await app.updateComplete;
		expect([...app.shadowRoot?.querySelectorAll<HTMLElement>('[data-pane="master"] [data-initiative]') ?? []].map((card) => card.dataset.initiative)).toEqual(["INIT2", "INIT1"]);
	});

	it("groups initiatives beneath their owning epic", async () => {
		const discovery = makeProjectDiscovery([
			{
				completedInitiativeCount: 0,
				epicCount: 2,
				initiativeCount: 2,
				project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Console Viewer" })
			}
		]);
		const platformEpic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Platform" });
		const deliveryEpic = makeEntity({ id: "EPIC2", kind: "epic", status: "active", title: "Delivery" });
		const platformInitiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const deliveryInitiative = makeEntity({ id: "INIT2", title: "Search" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				entities: [platformEpic, deliveryEpic, platformInitiative, deliveryInitiative],
				initiatives: [makeBundle(platformInitiative), makeBundle(deliveryInitiative)],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT1", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC2", toId: "INIT2", type: "contains" }
				]
			})
		);
		store.projectDiscovery.set(discovery);
		const app = await mountApp(store);

		const platformSection = app.shadowRoot?.querySelector<HTMLElement>('[data-epic="EPIC1"]');
		const deliverySection = app.shadowRoot?.querySelector<HTMLElement>('[data-epic="EPIC2"]');
		expect(platformSection?.querySelector('[data-initiative="INIT1"]')).not.toBeNull();
		expect(platformSection?.querySelector('[data-initiative="INIT2"]')).toBeNull();
		expect(deliverySection?.querySelector('[data-initiative="INIT2"]')).not.toBeNull();
		expect(deliverySection?.querySelector('[data-initiative="INIT1"]')).toBeNull();
	});

	it("shows epic rollups, names the default epic, and collapses its initiative list", async () => {
		const completedInitiative = makeEntity({ id: "INIT1", status: "done", title: "Closed work" });
		const openInitiative = makeEntity({ id: "INIT2", title: "Open work" });
		const defaultEpic = makeEntity({ id: "EPIC0", kind: "epic", status: "active", title: "Default Epic" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				entities: [defaultEpic, completedInitiative, openInitiative],
				initiatives: [makeBundle(completedInitiative), makeBundle(openInitiative)],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC0", toId: "INIT1", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC0", toId: "INIT2", type: "contains" }
				]
			})
		);
		const app = await mountApp(store);

		const epicSection = app.shadowRoot?.querySelector<HTMLElement>('[data-epic="EPIC0"]');
		const toggle = epicSection?.querySelector<HTMLButtonElement>('[data-epic-toggle="EPIC0"]');
		expect(epicSection?.textContent).toContain("Uncategorized work");
		expect(epicSection?.textContent).toContain("2 initiatives");
		expect(epicSection?.textContent).toContain("1/2 completed");
		expect(epicSection?.querySelector('[role="progressbar"]')?.getAttribute("aria-valuenow")).toBe("50");
		expect(toggle?.getAttribute("aria-expanded")).toBe("true");

		toggle?.click();
		await app.updateComplete;

		expect(epicSection?.querySelector('[data-initiative]')).toBeNull();
		expect(toggle?.getAttribute("aria-expanded")).toBe("false");
	});

	it("opens the selected initiative in the detail pane while keeping the rail and master list", async () => {
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const snapshot = makeSnapshot({
			entities: [initiative],
			initiatives: [makeBundle(initiative)]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		const masterItem = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="master"] [data-initiative="INIT1"]');
		masterItem?.click();
		await app.updateComplete;

		const root = app.shadowRoot;
		expect(store.selectedInitiativeId.get()).toBe("INIT1");
		await settleNavigation(store);
		await app.updateComplete;
		expect(root?.querySelector('[data-pane="detail"] agent-logbook-initiative-detail-view')).not.toBeNull();
		expect(root?.querySelector('[data-pane="rail"] .switcher-button')).not.toBeNull();
		expect(root?.querySelector('[data-pane="master"] [data-initiative]')).not.toBeNull();
	});

	it("keeps the detail pane fixed when an initiative is selected", async () => {
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const snapshot = makeSnapshot({
			entities: [initiative],
			initiatives: [makeBundle(initiative)]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		const masterItem = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="master"] [data-initiative="INIT1"]');
		masterItem?.click();
		await app.updateComplete;

		expect(app.shadowRoot?.querySelectorAll('[data-pane="detail"]').length).toBe(1);
	});

	it("replaces the right panel when a linked record is selected", async () => {
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", status: "ready", title: "Drill the lineage" });
		const snapshot = makeSnapshot({
			entities: [initiative, story],
			initiatives: [makeBundle(initiative, { userStories: [story] })]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="master"] [data-initiative="INIT1"]')?.click();
		await app.updateComplete;

		store.selectEntity(story.id);
		await app.updateComplete;

		expect(store.selectedId.get()).toBe("US1");
		expect(app.shadowRoot?.querySelector('[data-pane="detail"] agent-logbook-detail-view')).not.toBeNull();
	});

	it("switches the active project when a rail item is clicked", async () => {
		const config = makeConfig({
			availableTenants: [
				{ displayName: "Demo", id: "demo" },
				{ displayName: "Content Hub", id: "content-hub" }
			],
			currentTenant: "demo"
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 })
		);
		const store = makeStore(config, makeSnapshot());
		const app = await mountApp(store);

		const railItem = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="rail"] [data-tenant="content-hub"]');
		railItem?.click();
		await app.updateComplete;

		expect(store.selectedTenant.get()).toBe("content-hub");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-view="project-chooser"]')).not.toBeNull();
		fetchMock.mockRestore();
	});

	it("offers Initiatives, Orchestration, ADRs, Debt records, Context, Graph, and Settings navigation in the rail", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		const sections = [...(app.shadowRoot?.querySelectorAll('[data-pane="rail"] [data-section]') ?? [])].map(
			(element) => element.getAttribute("data-section")
		);
		expect(sections).toEqual(["initiatives", "orchestration", "adrs", "debt", "context", "graph", "settings"]);
	});

	it("opens the Project settings sub-page when Settings is selected in the project sidebar", async () => {
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = String(input);
			if (url.includes("/api/project-settings")) {
				return new Response(JSON.stringify({
					projectId: "PROJ1",
					revision: 1,
					settings: { externalTrackers: { asana: null } },
					updatedAt: null
				}), { headers: { "content-type": "application/json" }, status: 200 });
			}
			if (url.includes("/api/external-tracker/credential-status")) {
				return new Response(JSON.stringify({
					configured: false,
					environmentConfigured: false,
					localFileConfigured: false,
					localFilePath: "/home/user/.config/agent-logbook/asana.json",
					provider: "asana",
					source: "none"
				}), { headers: { "content-type": "application/json" }, status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { headers: { "content-type": "application/json" }, status: 200 });
		});

		try {
			const store = makeStore(makeConfig(), makeSnapshot());
			const app = await mountApp(store);

			app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="rail"] [data-section="settings"]')?.click();
			await settle(app);

			expect(store.activeSection.get()).toBe("settings");
			expect(app.shadowRoot?.querySelector('[data-pane="master"]')).toBeNull();
			expect(app.shadowRoot?.querySelector("agent-logbook-project-settings-view")).not.toBeNull();
		} finally {
			fetchMock.mockRestore();
		}
	});

	it("names debt records in the empty Debt detail pane", async () => {
		const debt = makeEntity({ category: "technical", id: "DEBT1", kind: "debt", priority: "high", status: "open", title: "Replace legacy storage" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [debt] }));
		const app = await mountApp(store);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-section="debt"]')?.click();
		await app.updateComplete;

		const emptyText = app.shadowRoot?.querySelector(".detail .empty")?.textContent ?? "";
		expect(emptyText).toContain("Select a debt record from the list");
		expect(emptyText).not.toContain("initiative");
	});

	it("lists open debt by default and combines its metadata filters", async () => {
		const matchingDebt = makeEntity({ category: "technical", id: "DEBT1", kind: "debt", priority: "high", status: "open", title: "Replace legacy storage" });
		const categoryMismatch = makeEntity({ category: "process", id: "DEBT2", kind: "debt", priority: "high", status: "open", title: "Automate the release checklist" });
		const resolvedDebt = makeEntity({ category: "technical", id: "DEBT3", kind: "debt", priority: "high", status: "resolved", title: "Remove temporary endpoint" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [matchingDebt, categoryMismatch, resolvedDebt] }));
		const app = await mountApp(store);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-section="debt"]')?.click();
		await app.updateComplete;

		expect([...app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-id]') ?? []].map((element) => element.getAttribute("data-id"))).toEqual(["DEBT1", "DEBT2"]);
		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-debt-filter="category"][data-debt-value="technical"]')?.click();
		await app.updateComplete;

		expect([...app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-id]') ?? []].map((element) => element.getAttribute("data-id"))).toEqual(["DEBT1"]);
	});

	it("lists architecture decisions in the master list when the ADRs section is active", async () => {
		const snapshot = makeSnapshot({
			projectAdrs: [
				makeEntity({ id: "ADR1", kind: "adr", status: "current", title: "Use cytoscape" }),
				makeEntity({ id: "ADR2", kind: "adr", status: "archived", title: "Adopt signals" })
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		const adrNav = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="rail"] [data-section="adrs"]');
		adrNav?.click();
		await app.updateComplete;

		const adrCards = [...(app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-id]') ?? [])].map(
			(element) => element.getAttribute("data-id")
		);
		expect(adrCards).toEqual(["ADR1", "ADR2"]);
		expect([...app.shadowRoot?.querySelectorAll<HTMLButtonElement>('[data-master-section="adrs"]') ?? []].map((button) => button.textContent?.trim())).toEqual([
			"All",
			"Archived",
			"Current"
		]);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-master-section="adrs"][data-master-status="archived"]')?.click();
		await app.updateComplete;

		expect([...app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-id]') ?? []].map((element) => element.getAttribute("data-id"))).toEqual(["ADR2"]);
	});

	it("filters initiatives in the master list by status", async () => {
		const doneInitiative = makeEntity({ id: "INIT_DONE", kind: "initiative", status: "done", title: "Completed work" });
		const activeInitiative = makeEntity({ id: "INIT_ACTIVE", kind: "initiative", status: "active", title: "Current work" });
		const snapshot = makeSnapshot({
			initiatives: [makeBundle(doneInitiative), makeBundle(activeInitiative)]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		expect([...app.shadowRoot?.querySelectorAll<HTMLButtonElement>('[data-master-section="initiatives"]') ?? []].map((button) => button.textContent?.trim())).toEqual([
			"All",
			"Active",
			"Done"
		]);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-master-section="initiatives"][data-master-status="done"]')?.click();
		await app.updateComplete;

		expect([...app.shadowRoot?.querySelectorAll('[data-pane="master"] [data-initiative]') ?? []].map((element) => element.getAttribute("data-initiative"))).toEqual(["INIT_DONE"]);
	});

	it("labels a project-scoped ADR as a project-level decision in the ADRs section", async () => {
		const snapshot = makeSnapshot({
			projectAdrs: [makeEntity({ id: "ADR1", kind: "adr", status: "current", title: "Use deterministic SVG" })]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectSection("adrs");
		await app.updateComplete;

		const card = app.shadowRoot?.querySelector('[data-pane="master"] [data-id="ADR1"]');
		expect(card?.getAttribute("data-scope")).toBe("project");
		expect(card?.querySelector(".m-meta")?.textContent).toContain("project decision");
	});

	it("labels an initiative-scoped ADR with its initiative in the ADRs section", async () => {
		const snapshot = makeSnapshot({
			initiatives: [
				makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" }), {
					adrs: [makeEntity({ id: "ADR2", kind: "adr", status: "current", title: "Render graphs by hand" })]
				})
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectSection("adrs");
		await app.updateComplete;

		const card = app.shadowRoot?.querySelector('[data-pane="master"] [data-id="ADR2"]');
		expect(card?.getAttribute("data-scope")).toBe("initiative");
		expect(card?.querySelector(".m-meta")?.textContent).toContain("initiative Console Viewer");
	});

	it("renders scoped initiative ADR and Context data without a snapshot", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Payments" });
		const initiativeAdr = makeEntity({ id: "ADR2", kind: "adr", status: "current", title: "Use payment intents" });
		const shared = makeSharedContext();
		shared.context.exists = true;
		shared.terms = [{ avoid: [], createdAt: "", definition: "Canonical order.", term: "Order", updatedAt: "" }];
		const initiativeContext = {
			context: {
				createdAt: null,
				exists: true,
				key: initiative.id,
				scopeEntityId: initiative.id,
				scopeKind: "initiative" as const,
				scopeLabel: initiative.title,
				summary: "Payments terms.",
				title: "Payments Context",
				updatedAt: null
			},
			terms: [{ avoid: [], createdAt: "", definition: "Payment-specific order.", term: "Order", updatedAt: "" }]
		};
		const store = makeStore(makeConfig(), makeSnapshot({ initiatives: [makeBundle(initiative)] }));
		store.snapshot.set(null);
		store.projectAdrsCache.set({
			data: { initiativeAdrs: [{ adrs: [initiativeAdr], initiative }], projectAdrs: [] },
			error: null,
			loading: false
		});
		store.projectContextCache.set({
			data: {
				duplicateTerms: ["Order"],
				initiatives: [initiativeContext],
				shared,
				terms: [{
					hasConflictingDefinitions: true,
					hasDuplicates: true,
					hasSharedSource: true,
					sources: [
						{ ...shared.terms[0], contextKey: "shared", contextTitle: shared.context.title, scopeEntityId: null, scopeKind: "default", scopeLabel: "Shared" },
						{ ...initiativeContext.terms[0], contextKey: initiative.id, contextTitle: initiativeContext.context.title, scopeEntityId: initiative.id, scopeKind: "initiative", scopeLabel: initiative.title }
					],
					term: "Order"
				}]
			},
			error: null,
			loading: false
		});
		store.selectSection("adrs");
		const app = await mountApp(store);

		const adrCard = app.shadowRoot?.querySelector('[data-pane="master"] [data-id="ADR2"]');
		expect(adrCard?.getAttribute("data-scope")).toBe("initiative");
		expect(adrCard?.querySelector(".m-meta")?.textContent).toContain("initiative Payments");

		store.selectSection("context");
		await app.updateComplete;
		const contextText = app.shadowRoot?.textContent ?? "";
		expect(contextText).toContain("Payments");
		expect(contextText).toContain("conflicting definitions across 2 scopes");
	});

	it("renders KPI cards and overview/graph subtabs in the initiative detail", async () => {
		const initiative = makeEntity({ id: "INIT1", title: "Console Viewer" });
		const snapshot = makeSnapshot({
			entities: [initiative],
			initiatives: [
				makeBundle(initiative, {
					issues: [
						makeEntity({ id: "ISS1", kind: "issue", status: "done" }),
						makeEntity({ id: "ISS2", kind: "issue", status: "todo" })
					],
					userStories: [makeEntity({ id: "US1", kind: "story" })]
				})
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectInitiative("INIT1");
		await app.updateComplete;

		const initiativeView = app.shadowRoot?.querySelector('[data-pane="detail"] agent-logbook-initiative-detail-view') as HTMLElement & { updateComplete: Promise<unknown> };
		await initiativeView?.updateComplete;
		const detail = initiativeView?.shadowRoot;

		const kpis = detail?.querySelectorAll(".kpi");
		const subtabs = [...(detail?.querySelectorAll(".subtab-label-text") ?? [])].map((element) => element.textContent?.trim());
		expect(kpis?.length).toBe(4);
		expect(subtabs).toEqual(["Overview", "Issues", "Graph", "User stories"]);
	});

	it("keeps the owning initiative highlighted in the master rail while one of its records is open", async () => {
		const story = makeEntity({ id: "US7", kind: "story", title: "Open any record" });
		const snapshot = makeSnapshot({
			entities: [makeEntity({ id: "INIT1", title: "Console Viewer" }), story],
			initiatives: [makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" }), { userStories: [story] })]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectEntity("US7");
		await app.updateComplete;

		const masterItem = app.shadowRoot?.querySelector('[data-pane="master"] [data-initiative="INIT1"]');
		expect(masterItem?.classList.contains("active")).toBe(true);
		expect(app.shadowRoot?.querySelector('[data-pane="detail"] agent-logbook-detail-view')).not.toBeNull();
	});

	it("re-anchors the master rail to the target initiative when a cross-reference crosses initiatives", async () => {
		const storyA = makeEntity({ id: "US7", kind: "story", title: "Open any record" });
		const issueB = makeEntity({ id: "ISS9", kind: "issue", status: "done", title: "Wire the detail pane" });
		const snapshot = makeSnapshot({
			entities: [
				makeEntity({ id: "INIT1", title: "Console Viewer" }),
				makeEntity({ id: "INIT2", title: "Search" }),
				storyA,
				issueB
			],
			initiatives: [
				makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" }), { userStories: [storyA] }),
				makeBundle(makeEntity({ id: "INIT2", title: "Search" }), { issues: [issueB] })
			]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectEntity("US7");
		await app.updateComplete;
		store.selectEntity("ISS9");
		await app.updateComplete;

		const anchoredInit1 = app.shadowRoot?.querySelector('[data-pane="master"] [data-initiative="INIT1"]');
		const anchoredInit2 = app.shadowRoot?.querySelector('[data-pane="master"] [data-initiative="INIT2"]');
		expect(anchoredInit1?.classList.contains("active")).toBe(false);
		expect(anchoredInit2?.classList.contains("active")).toBe(true);
	});
});

describe("collapse toggles", () => {
	it("collapses the rail when its collapse toggle is clicked", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		const toggle = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-collapse="rail"]');
		toggle?.click();
		await app.updateComplete;

		expect(store.railCollapsed.get()).toBe(true);
		expect(app.shadowRoot?.querySelector(".console")?.classList.contains("rail-collapsed")).toBe(true);
	});

	it("collapses the master list via drag-past-minimum and re-opens it from the rail footer", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);
		await settle(app);

		expect(app.shadowRoot?.querySelector('[data-pane="master"] [data-collapse="master"]')).toBeNull();
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] [data-collapse="master"]')).toBeNull();

		const resizer = app.shadowRoot?.querySelector("agent-logbook-pane-resizer");
		expect(resizer).not.toBeNull();
		resizer?.dispatchEvent(new CustomEvent("pane-collapse", { detail: { previousWidth: 420 }, bubbles: true, composed: true }));
		await settle(app);

		expect(store.masterCollapsed.get()).toBe(true);
		expect(store.masterWidth.get()).toBe(420);
		const shell = app.shadowRoot?.querySelector<HTMLElement>(".console");
		expect(shell?.classList.contains("master-collapsed")).toBe(true);
		expect(shell?.style.getPropertyValue("--master-column")).toBe("0px");

		const expandButton = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-pane="rail"] [data-collapse="master"]');
		expect(expandButton).not.toBeNull();
		expandButton?.click();
		await settle(app);

		expect(store.masterCollapsed.get()).toBe(false);
		expect(store.masterWidth.get()).toBe(420);
		expect(shell?.classList.contains("master-collapsed")).toBe(false);
	});

	it("keeps project controls visible on Themes and Instructions, places Personal near the rail bottom, and returns to the project", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		store.projectDiscovery.set(
			makeProjectDiscovery([
				{
					completedInitiativeCount: 1,
					epicCount: 1,
					initiativeCount: 1,
					project: makeEntity({ id: "PROJ1", kind: "project", status: "active", title: "Console Viewer" })
				}
			])
		);
		const app = await mountApp(store);
		await settle(app);

		const rail = app.shadowRoot!.querySelector<HTMLElement>('[data-pane="rail"]')!;
		const nav = rail.querySelector(".rail-nav")!;
		const personal = rail.querySelector(".rail-personal")!;
		const foot = rail.querySelector(".rail-foot")!;
		expect(Boolean(nav.compareDocumentPosition(personal) & Node.DOCUMENT_POSITION_FOLLOWING)).toBe(true);
		expect(Boolean(personal.compareDocumentPosition(foot) & Node.DOCUMENT_POSITION_FOLLOWING)).toBe(true);

		rail.querySelector<HTMLButtonElement>("[data-open-themes]")?.click();
		await settle(app);

		expect(store.activePage.get()).toBe("themes");
		expect(rail.querySelectorAll("[data-section]").length).toBe(7);
		expect(rail.querySelector(".switcher-button .sw-name")?.textContent).toBe("Console Viewer");

		// Re-selecting the active project in the switcher returns to the project console.
		rail.querySelector<HTMLButtonElement>('[data-project-switch="PROJ1"]')?.click();
		await settle(app);
		expect(store.activePage.get()).toBe("list");

		// Opening Themes again and clicking a project section returns directly to that section.
		rail.querySelector<HTMLButtonElement>("[data-open-themes]")?.click();
		await settle(app);
		expect(store.activePage.get()).toBe("themes");

		rail.querySelector<HTMLButtonElement>('[data-section="initiatives"]')?.click();
		await settle(app);
		expect(store.activePage.get()).toBe("list");
		expect(store.activeSection.get()).toBe("initiatives");
	});

});

describe("project relationship graph section", () => {
	it("renders project decisions and project-scoped epic hierarchy nodes only", async () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", title: "Viewer experience" });
		const projectAdr = makeEntity({ id: "ADR2", kind: "adr", title: "Use project snapshots" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Render graph nodes" });
		const snapshot = makeSnapshot({
			entities: [epic],
			initiatives: [
				makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" }), {
					adrs: [makeEntity({ id: "ADR1", kind: "adr", title: "Use SVG" })],
					fixLinks: [{ issue, userStory: story }],
					issues: [issue],
					prds: [makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" })],
					userStories: [story]
				})
			],
			projectAdrs: [projectAdr],
			relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: "INIT1", type: "contains" }]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectSection("graph");
		await app.updateComplete;

		const graph = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		expect(graph).not.toBeNull();
		const nodes = graphNodeButtons(graph);
		expect(nodes.map((node) => node.getAttribute("data-id")).sort()).toEqual(["", "ADR1", "ADR2", "EPIC1", "INIT1", "ISS1", "PRD1", "US1"]);
		const filters = app.shadowRoot?.querySelector("agent-logbook-relationship-graph-filters");
		expect([...filters?.shadowRoot?.querySelectorAll<HTMLButtonElement>(".graph-kind-chip") ?? []].map((chip) => chip.textContent?.trim())).toEqual([
			"Project",
			"Epic",
			"Initiative",
				"Plan",
			"PRD",
			"ADR",
			"User story",
			"Issue",
			"Debt"
		]);

		filters?.shadowRoot?.querySelector<HTMLButtonElement>('[data-graph-kind="issue"]')?.click();
		await app.updateComplete;

		const graphWithoutIssues = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		expect(graphNodeById(graphWithoutIssues, "ISS1")).toBeNull();
	});

	it("opens graph nodes while preserving the selected tenant and project route", async () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", title: "Viewer experience" });
		const projectAdr = makeEntity({ id: "ADR2", kind: "adr", title: "Use project snapshots" });
		const snapshot = makeSnapshot({
			entities: [epic, makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" })],
			initiatives: [
				makeBundle(makeEntity({ id: "INIT1", title: "Console Viewer" }), {
					prds: [makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" })]
				})
			],
			projectAdrs: [projectAdr],
			relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: "INIT1", type: "contains" }]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		store.selectSection("graph");
		await app.updateComplete;

		const graph = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		const initiativeNode = graphNodeById(graph, "INIT1");
		initiativeNode?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));
		await settleNavigation(store);
		expect(store.selectedInitiativeId.get()).toBe("INIT1");
		expect(window.location.hash).toContain("tenant=demo");
		expect(window.location.hash).toContain("project=PROJ1");
		expect(window.location.hash).toContain("initiative=INIT1");

		store.selectSection("graph");
		await app.updateComplete;
		const graphAgain = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		const prdNode = graphNodeById(graphAgain, "PRD1");
		prdNode?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));
		await app.updateComplete;
		expect(store.selectedId.get()).toBe("PRD1");
		expect(window.location.hash).toContain("tenant=demo");
		expect(window.location.hash).toContain("project=PROJ1");
		expect(window.location.hash).toContain("entity=PRD1");
		expect(app.shadowRoot?.querySelector("agent-logbook-detail-view")).not.toBeNull();

		store.selectSection("graph");
		await app.updateComplete;
		const graphWithProjectAdr = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		const projectAdrNode = graphNodeById(graphWithProjectAdr, "ADR2");
		projectAdrNode?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));
		await app.updateComplete;
		expect(store.selectedId.get()).toBe("ADR2");
		expect(window.location.hash).toContain("tenant=demo");
		expect(window.location.hash).toContain("project=PROJ1");
		expect(window.location.hash).toContain("entity=ADR2");
		expect(app.shadowRoot?.querySelector("agent-logbook-detail-view")).not.toBeNull();

		store.selectSection("graph");
		await app.updateComplete;
		const graphWithEpic = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		const epicNode = graphNodeById(graphWithEpic, "EPIC1");
		epicNode?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));
		expect(store.selectedId.get()).toBe("EPIC1");
		expect(window.location.hash).toContain("tenant=demo");
		expect(window.location.hash).toContain("project=PROJ1");
		expect(window.location.hash).toContain("entity=EPIC1");
	});

	it("opens bundle-only project graph records", async () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", title: "Viewer experience" });
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Console Viewer" });
		const prd = makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" });
		const adr = makeEntity({ id: "ADR1", kind: "adr", title: "Use SVG" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Render nodes" });
		const snapshot = makeSnapshot({
			entities: [epic],
			initiatives: [makeBundle(initiative, { adrs: [adr], issues: [issue], prds: [prd], userStories: [story] })],
			relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: initiative.id, type: "contains" }]
		});
		const store = makeStore(makeConfig(), snapshot);
		const app = await mountApp(store);

		for (const entityId of [prd.id, adr.id, story.id, issue.id]) {
			store.selectSection("graph");
			await app.updateComplete;
			const graph = app.shadowRoot?.querySelector("agent-logbook-relationship-graph");
			const node = graphNodeById(graph, entityId);
			node?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));
			await app.updateComplete;

			expect(store.selectedEntity.get()?.id).toBe(entityId);
			expect(window.location.hash).toContain(`entity=${entityId}`);
			expect(app.shadowRoot?.querySelector("agent-logbook-detail-view")).not.toBeNull();
		}
	});
});

describe("project context section", () => {
	it("does not show a provisional context title while direct-route context loads", async () => {
		const store = makeStore(makeConfig(), makeSnapshot());
		store.snapshot.set(null);
		store.projectContextCache.set({ data: null, error: null, loading: true });
		store.activeSection.set("context");
		const app = await mountApp(store);

		expect(app.shadowRoot?.querySelector(".d-title")?.textContent).toBe("Loading context");
		expect(app.shadowRoot?.textContent).not.toContain("Project context");

		const shared = makeSharedContext();
		shared.context.title = "Content Hub";
		store.projectContextCache.set({
			data: { duplicateTerms: [], initiatives: [], shared, terms: [] },
			error: null,
			loading: false
		});
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector(".d-title")?.textContent).toBe("Content Hub");
	});

	it("shows the shared term count on the Context nav item", async () => {
		const shared = makeSharedContext();
		shared.context.summary = "Project glossary.";
		shared.terms = [{ avoid: [], createdAt: "", definition: "An issue.", term: "Issue", updatedAt: "" }];
		const store = makeStore(makeConfig(), makeSnapshot({ contexts: { initiatives: [], shared } }));
		const app = await mountApp(store);

		const contextNav = app.shadowRoot?.querySelector<HTMLElement>('[data-section="context"]');
		expect(contextNav).not.toBeNull();
		expect(contextNav?.querySelector(".nav-count")?.textContent).toBe("1");
	});

	it("renders the shared context summary and glossary in the detail pane", async () => {
		const shared = makeSharedContext();
		shared.context.title = "Content Hub";
		shared.context.summary = "Shared language for the whole project.";
		shared.terms = [{ avoid: ["settings"], createdAt: "", definition: "Privileged product area.", term: "Administration", updatedAt: "" }];
		const store = makeStore(makeConfig(), makeSnapshot({ contexts: { initiatives: [], shared } }));
		const app = await mountApp(store);

		store.selectSection("context");
		await app.updateComplete;

		const contextView = app.shadowRoot?.querySelector("agent-logbook-context-view");
		expect(contextView).not.toBeNull();
		await settleNested(contextView?.shadowRoot);
		const text = deepText(contextView?.shadowRoot);
		expect(text).toContain("Shared language for the whole project.");
		expect(text).toContain("Administration");
		expect(text).toContain("Privileged product area.");
		expect(text).toContain("settings");
	});

	it("focuses and highlights a deep-linked shared context summary", async () => {
		const shared = makeSharedContext();
		shared.context.exists = true;
		shared.context.summary = "Shared search language.";
		const store = makeStore(makeConfig(), makeSnapshot({ contexts: { initiatives: [], shared } }));
		store.openSearchTarget({ type: "context" });

		const app = await mountApp(store);

		const target = app.shadowRoot?.querySelector<HTMLElement>('[data-context-scope="shared"]');
		expect(target?.classList.contains("is-context-target")).toBe(true);
		expect(app.shadowRoot?.activeElement).toBe(target);
	});

	it("focuses and highlights a deep-linked shared context term", async () => {
		const shared = makeSharedContext();
		shared.context.exists = true;
		shared.terms = [{ avoid: [], createdAt: "", definition: "Searchable content.", term: "Search document", updatedAt: "" }];
		const store = makeStore(makeConfig(), makeSnapshot({ contexts: { initiatives: [], shared } }));
		store.openSearchTarget({ type: "context-term", term: "Search document" });

		const app = await mountApp(store);

		const target = app.shadowRoot?.querySelector<HTMLElement>("agent-logbook-context-view")?.shadowRoot?.querySelector<HTMLElement>('[data-term="Search document"]');
		expect(target?.classList.contains("is-context-term-target")).toBe(true);
		expect(app.shadowRoot?.querySelector("agent-logbook-context-view")?.shadowRoot?.activeElement).toBe(target);
	});

	it("renders initiative-scoped discovery and duplicate warnings in the detail pane", async () => {
		const shared = makeSharedContext();
		shared.context.title = "Content Hub";
		shared.context.summary = "Shared language for the whole project.";
		shared.terms = [{ avoid: [], createdAt: "", definition: "Canonical order.", term: "Order", updatedAt: "" }];
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT2",
								scopeEntityId: "INIT2",
								scopeKind: "initiative",
								scopeLabel: "Payments",
								summary: "Payments terms.",
								title: "Payments Context",
								updatedAt: null
							},
							terms: [
								{ avoid: [], createdAt: "", definition: "Payment-specific order.", term: "Order", updatedAt: "" },
								{ avoid: ["queued run"], createdAt: "", definition: "A captured payment.", term: "Settlement", updatedAt: "" }
							]
						}
					]
				}
			})
		);
		const app = await mountApp(store);

		store.selectSection("context");
		await app.updateComplete;

		const text = app.shadowRoot?.textContent ?? "";
		expect(text).toContain("Initiative term index");
		expect(text).toContain("Payments");
		expect(text).toContain("Settlement");
		expect(text).toContain("conflicting definitions across 2 scopes");
		expect(text).toContain("queued run");
	});

	it("uses one search bar across context tabs and scopes the results to the active tab", async () => {
		const shared = makeSharedContext();
		shared.context.title = "Content Hub";
		shared.context.summary = "Shared language for the whole project.";
		shared.terms = [{ avoid: [], createdAt: "", definition: "Privileged product area.", term: "Administration", updatedAt: "" }];
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT2",
								scopeEntityId: "INIT2",
								scopeKind: "initiative",
								scopeLabel: "Payments",
								summary: "Payments terms.",
								title: "Payments Context",
								updatedAt: null
							},
							terms: [{ avoid: [], createdAt: "", definition: "Captured funds.", term: "Settlement", updatedAt: "" }]
						}
					]
				}
			})
		);
		const app = await mountApp(store);

		store.selectSection("context");
		await app.updateComplete;

		const initiativesTab = app.shadowRoot?.querySelector<HTMLElement>('[data-context-tab="initiatives"]');
		initiativesTab?.click();
		await app.updateComplete;

		const search = app.shadowRoot?.querySelector<HTMLInputElement>('.ctx-controls .master-search');
		expect(search?.placeholder).toBe("Search initiative terminology…");
		if (search) {
			search.value = "Settlement";
			search.dispatchEvent(new Event("input", { bubbles: true, composed: true }));
		}
		await app.updateComplete;

		const initiativeText = app.shadowRoot?.textContent ?? "";
		expect(initiativeText).toContain("Settlement");
		expect(app.shadowRoot?.querySelector("agent-logbook-context-view")).toBeNull();

		const globalTab = app.shadowRoot?.querySelector<HTMLElement>('[data-context-tab="global"]');
		globalTab?.click();
		await app.updateComplete;

		const globalSearch = app.shadowRoot?.querySelector<HTMLInputElement>('.ctx-controls .master-search');
		expect(globalSearch?.placeholder).toBe("Search shared context…");
		const contextView = app.shadowRoot?.querySelector("agent-logbook-context-view");
		expect(contextView).not.toBeNull();
		const globalText = contextView?.shadowRoot?.textContent ?? "";
		expect(globalText).toContain("No shared context matches the current search.");
	});

	it("filters the Initiatives context tab to a selected initiative", async () => {
		const shared = makeSharedContext();
		const analytics = makeEntity({ id: "INIT_ANALYTICS", kind: "initiative", status: "draft", title: "Analytics" });
		const payments = makeEntity({ id: "INIT_PAYMENTS", kind: "initiative", status: "active", title: "Payments" });
		const shipping = makeEntity({ id: "INIT_SHIPPING", kind: "initiative", status: "active", title: "Shipping" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT_PAYMENTS",
								scopeEntityId: "INIT_PAYMENTS",
								scopeKind: "initiative",
								scopeLabel: "Payments",
								summary: "Payments terms.",
								title: "Payments Context",
								updatedAt: null
							},
							terms: [{ avoid: [], createdAt: "", definition: "Captured funds.", term: "Settlement", updatedAt: "" }]
						},
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT_SHIPPING",
								scopeEntityId: "INIT_SHIPPING",
								scopeKind: "initiative",
								scopeLabel: "Shipping",
								summary: "Shipping terms.",
								title: "Shipping Context",
								updatedAt: null
							},
							terms: [{ avoid: [], createdAt: "", definition: "A grouped dispatch.", term: "Shipment batch", updatedAt: "" }]
						}
					]
				},
				initiatives: [makeBundle(analytics), makeBundle(payments), makeBundle(shipping)]
			})
		);
		const app = await mountApp(store);

		store.selectSection("context");
		await app.updateComplete;
		app.shadowRoot?.querySelector<HTMLElement>('[data-context-tab="initiatives"]')?.click();
		await app.updateComplete;

		const initiativeTabs = [...(app.shadowRoot?.querySelectorAll<HTMLButtonElement>(".ctx-initiative-tab") ?? [])];
		expect(initiativeTabs.map((tab) => tab.textContent?.trim())).toEqual([
			"All initiatives",
			"Analytics",
			"Payments",
			"Shipping"
		]);

		app.shadowRoot?.querySelector<HTMLButtonElement>('[data-context-initiative="INIT_SHIPPING"]')?.click();
		await app.updateComplete;

		const filteredText = app.shadowRoot?.querySelector(".ctx-block")?.textContent ?? "";
		expect(filteredText).toContain("Shipment batch");
		expect(filteredText).not.toContain("Settlement");
	});

	it("moves initiative context filter tabs with arrow keys and roving tabindex", async () => {
		const shared = makeSharedContext();
		const analytics = makeEntity({ id: "INIT_ANALYTICS", kind: "initiative", status: "draft", title: "Analytics" });
		const payments = makeEntity({ id: "INIT_PAYMENTS", kind: "initiative", status: "active", title: "Payments" });
		const shipping = makeEntity({ id: "INIT_SHIPPING", kind: "initiative", status: "active", title: "Shipping" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT_PAYMENTS",
								scopeEntityId: "INIT_PAYMENTS",
								scopeKind: "initiative",
								scopeLabel: "Payments",
								summary: "Payments terms.",
								title: "Payments Context",
								updatedAt: null
							},
							terms: [{ avoid: [], createdAt: "", definition: "Captured funds.", term: "Settlement", updatedAt: "" }]
						},
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT_SHIPPING",
								scopeEntityId: "INIT_SHIPPING",
								scopeKind: "initiative",
								scopeLabel: "Shipping",
								summary: "Shipping terms.",
								title: "Shipping Context",
								updatedAt: null
							},
							terms: [{ avoid: [], createdAt: "", definition: "A grouped dispatch.", term: "Shipment batch", updatedAt: "" }]
						}
					]
				},
				initiatives: [makeBundle(analytics), makeBundle(payments), makeBundle(shipping)]
			})
		);
		const app = await mountApp(store);

		store.selectSection("context");
		await app.updateComplete;
		app.shadowRoot?.querySelector<HTMLElement>('[data-context-tab="initiatives"]')?.click();
		await app.updateComplete;

		const initiativeTabs = [...(app.shadowRoot?.querySelectorAll<HTMLButtonElement>(".ctx-initiative-tab") ?? [])];
		expect(initiativeTabs.map((tab) => tab.textContent?.trim())).toEqual([
			"All initiatives",
			"Analytics",
			"Payments",
			"Shipping"
		]);

		expect(initiativeTabs.map((tab) => tab.tabIndex)).toEqual([0, -1, -1, -1]);
		initiativeTabs[0]!.focus();
		initiativeTabs[0]!.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, key: "ArrowRight" }));
		await app.updateComplete;

		const updatedTabs = [...(app.shadowRoot?.querySelectorAll<HTMLButtonElement>(".ctx-initiative-tab") ?? [])];
		expect(updatedTabs.map((tab) => tab.tabIndex)).toEqual([-1, 0, -1, -1]);
		expect(updatedTabs[1]!.getAttribute("aria-selected")).toBe("true");
		expect(app.shadowRoot?.activeElement).toBe(updatedTabs[1]);
	});

	it("focuses and highlights a deep-linked scoped context term", async () => {
		const shared = makeSharedContext();
		const initiative = makeEntity({ id: "INIT_PAYMENTS", kind: "initiative", status: "active", title: "Payments" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [{
						context: {
							createdAt: null,
							exists: true,
							key: initiative.id,
							scopeEntityId: initiative.id,
							scopeKind: "initiative",
							scopeLabel: initiative.title,
							summary: "Payments terms.",
							title: "Payments Context",
							updatedAt: null
						},
						terms: [{ avoid: [], createdAt: "", definition: "Captured funds.", term: "Settlement", updatedAt: "" }]
					}]
				},
				initiatives: [makeBundle(initiative)]
			})
		);
		store.openSearchTarget({ type: "context-term", scopeRef: initiative.id, term: "Settlement" });

		const app = await mountApp(store);

		const target = app.shadowRoot?.querySelector<HTMLElement>('[data-term="Settlement"]');
		expect(target?.classList.contains("is-context-term-target")).toBe(true);
		expect(app.shadowRoot?.activeElement).toBe(target);

		store.selectSection("context");
		await app.updateComplete;

		const clearedTarget = app.shadowRoot?.querySelector<HTMLElement>('[data-term="Settlement"]');
		expect(clearedTarget?.classList.contains("is-context-term-target")).toBe(false);
	});

	it("focuses and highlights a deep-linked initiative context summary", async () => {
		const shared = makeSharedContext();
		const initiative = makeEntity({ id: "INIT_PAYMENTS", kind: "initiative", status: "active", title: "Payments" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [{
						context: {
							createdAt: null,
							exists: true,
							key: initiative.id,
							scopeEntityId: initiative.id,
							scopeKind: "initiative",
							scopeLabel: initiative.title,
							summary: "Payments search language.",
							title: "Payments Context",
							updatedAt: null
						},
						terms: []
					}]
				},
				initiatives: [makeBundle(initiative)]
			})
		);
		store.openSearchTarget({ type: "context", scopeRef: initiative.id });

		const app = await mountApp(store);

		const target = app.shadowRoot?.querySelector<HTMLElement>(`[data-context-scope="${initiative.id}"]`);
		expect(target?.classList.contains("is-context-target")).toBe(true);
		expect(app.shadowRoot?.activeElement).toBe(target);
	});

	it("renders the initiative context summary as formatted Markdown", async () => {
		const shared = makeSharedContext();
		const initiative = makeEntity({ id: "INIT_PAYMENTS", kind: "initiative", status: "active", title: "Payments" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				contexts: {
					shared,
					initiatives: [{
						context: {
							createdAt: null,
							exists: true,
							key: initiative.id,
							scopeEntityId: initiative.id,
							scopeKind: "initiative",
							scopeLabel: initiative.title,
							summary: "Payments **search** language.",
							title: "Payments Context",
							updatedAt: null
						},
						terms: []
					}]
				},
				initiatives: [makeBundle(initiative)]
			})
		);
		store.openSearchTarget({ type: "context", scopeRef: initiative.id });

		const app = await mountApp(store);

		const target = app.shadowRoot?.querySelector<HTMLElement>(`[data-context-scope="${initiative.id}"] agent-logbook-markdown`);
		await settleNested(target?.shadowRoot ? app.shadowRoot : app.shadowRoot);
		expect(target?.shadowRoot?.querySelector("strong")?.textContent).toBe("search");
	});

	it("mounts backdrop, navigates to Themes Studio, and forwards canvas preview events", async () => {
		const sampleTheme: ThemeItem = {
			id: "theme-dark",
			name: "Quartermaster Dark",
			slug: "dark",
			baseMode: "dark",
			isSystem: true,
			isActive: true,
			tokens: {},
			backgroundMode: "none",
			backgroundImageId: null,
			backgroundImageUrl: null,
			canvasScriptId: null,
			canvasScriptName: null,
			canvasScriptSource: null,
			canvasScriptParams: {},
			backgroundOpacity: 0.85,
			backgroundBlurPx: 0,
			surfaceOpacity: 0.86,
			surfaceBlurPx: 14
		};
		const themeApiClient: ThemeApiClient = {
			getActiveTheme: vi.fn(async () => sampleTheme),
			getThemes: vi.fn(async () => [sampleTheme]),
			createTheme: vi.fn(async () => sampleTheme),
			updateTheme: vi.fn(async () => sampleTheme),
			activateTheme: vi.fn(async () => sampleTheme),
			deleteTheme: vi.fn(async () => {}),
			getBackgrounds: vi.fn(async () => []),
			uploadBackground: vi.fn(async () => { throw new Error("unused"); }),
			deleteBackground: vi.fn(async () => {}),
			getCanvasScripts: vi.fn(async () => []),
			getCanvasScript: vi.fn(async () => { throw new Error("unused"); }),
			createCanvasScript: vi.fn(async () => { throw new Error("unused"); }),
			uploadCanvasScriptFile: vi.fn(async () => { throw new Error("unused"); }),
			updateCanvasScript: vi.fn(async () => { throw new Error("unused"); }),
			deleteCanvasScript: vi.fn(async () => {})
		};

		const store = makeStore(makeConfig(), makeSnapshot());
		const app = document.createElement("agent-logbook-app") as HTMLElement & { store: AgentLogbookStore; themeApiClient?: ThemeApiClient; updateComplete: Promise<boolean> };
		app.store = store;
		app.themeApiClient = themeApiClient;
		document.body.appendChild(app);
		await app.updateComplete;

		const backdrop = app.shadowRoot?.querySelector("theme-canvas-backdrop") as (HTMLElement & { previewScriptSource: string | null }) | null;
		expect(backdrop).not.toBeNull();

		app.shadowRoot?.querySelector<HTMLButtonElement>("[data-open-themes]")?.click();
		await app.updateComplete;

		expect(store.activePage.get()).toBe("themes");
		expect(window.location.hash).toContain("page=themes");
		const studio = app.shadowRoot?.querySelector("theme-studio");
		expect(studio).not.toBeNull();

		studio?.dispatchEvent(
			new CustomEvent("preview-canvas-script", {
				detail: { source: "export function render() {}", params: { speed: 2 } },
				bubbles: true,
				composed: true
			})
		);
		await app.updateComplete;
		expect(backdrop?.previewScriptSource).toBe("export function render() {}");
	});

	it("hides the UI shell with Screen Hide and restores via Escape or the restore button", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);

		const hideButton = app.shadowRoot?.querySelector<HTMLButtonElement>('[data-screen-hide="rail"]');
		expect(hideButton).not.toBeNull();
		hideButton?.click();
		await app.updateComplete;

		expect(app.shadowRoot?.querySelector(".app-shell")?.classList.contains("screen-hidden")).toBe(true);
		expect(document.body.classList.contains("screen-hidden")).toBe(true);
		const restoreEl = app.shadowRoot?.querySelector("theme-screen-hide-restore");
		expect(restoreEl).not.toBeNull();

		document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector(".app-shell")?.classList.contains("screen-hidden")).toBe(false);
		expect(app.shadowRoot?.querySelector("theme-screen-hide-restore")).toBeNull();

		hideButton?.click();
		await app.updateComplete;
		app.shadowRoot?.querySelector("theme-screen-hide-restore")?.dispatchEvent(
			new CustomEvent("restore-screen", { detail: { keyboard: false }, bubbles: true, composed: true })
		);
		await app.updateComplete;
		expect(app.shadowRoot?.querySelector(".app-shell")?.classList.contains("screen-hidden")).toBe(false);
	});

	it("does not auto-hide the UI shell after inactivity", async () => {
		vi.useFakeTimers();
		try {
			vi.stubGlobal("innerWidth", 1280);
			const store = makeStore(makeConfig(), makeSnapshot());
			const app = await mountApp(store);

			vi.advanceTimersByTime(IDLE_HIDE_TIMEOUT_MS + 60_000);
			await app.updateComplete;

			expect(app.shadowRoot?.querySelector(".app-shell")?.classList.contains("screen-hidden")).toBe(false);
			expect(document.body.classList.contains("screen-hidden")).toBe(false);
			expect(app.shadowRoot?.querySelector("theme-screen-hide-restore")).toBeNull();
		} finally {
			vi.useRealTimers();
		}
	});
});


async function settle(app: HTMLElement & { updateComplete: Promise<boolean> }) {
	await app.updateComplete;
	const rail = app.shadowRoot?.querySelector("agent-logbook-nav-rail") as (HTMLElement & { updateComplete: Promise<boolean> }) | null;
	await rail?.updateComplete;
}

describe("Unified console shell", () => {
	it("shows the live sync state in the rail footer", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);
		store.liveSyncStatus.set("connected");
		await settle(app);
		const indicator = () => app.shadowRoot?.querySelector(".rail-foot [data-live-sync]");
		expect(indicator()?.getAttribute("data-live-sync")).toBe("connected");
		store.liveSyncStatus.set("reconnecting");
		await settle(app);
		expect(indicator()?.getAttribute("data-live-sync")).toBe("reconnecting");
		expect(indicator()?.getAttribute("aria-label")).toBe("Live sync reconnecting");
	});

	it.each(["chooser", "console", "themes", "instructions"] as const)("renders the %s page inside one shell with the shared controls", async (page) => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		if (page === "chooser") {
			store.selectedProjectId.set(null);
		} else if (page === "themes") {
			store.openThemes();
		} else if (page === "instructions") {
			store.activePage.set("instructions");
		}
		const app = await mountApp(store);
		await settle(app);

		const shell = app.shadowRoot?.querySelectorAll(".console");
		expect(shell?.length).toBe(1);
		expect(shell?.[0]?.getAttribute("data-page")).toBe(page);
		expect(app.shadowRoot?.querySelectorAll('agent-logbook-nav-rail').length).toBe(1);
		for (const selector of [
			'[data-pane="rail"] [data-theme-toggle="rail"]',
			'[data-pane="rail"] [data-screen-hide="rail"]',
			'[data-pane="rail"] .switcher-button',
			'[data-pane="rail"] [data-global-search-trigger]',
			'[data-pane="rail"] [data-open-instructions]',
			'[data-pane="rail"] [data-open-themes]'
		]) {
			expect(app.shadowRoot?.querySelector(selector), selector).not.toBeNull();
		}
		expect(app.shadowRoot?.querySelector('[data-pane="rail"] .switcher-tenant-button')).toBeNull();
	});

	it("renders Sign out only for a hosted session and signs out on click", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const plain = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		await settle(plain);
		expect(plain.shadowRoot!.querySelector("[data-sign-out]")).toBeNull();
		document.body.replaceChildren();

		const signOut = vi.fn(async () => {});
		vi.mocked(getHostedSession).mockReturnValue({ account: { username: "ada@example.com" }, signOut });
		try {
			const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
			await settle(app);
			const button = app.shadowRoot!.querySelector<HTMLButtonElement>("[data-sign-out]");
			expect(button).not.toBeNull();
			expect(button!.querySelector("svg")).not.toBeNull();
			expect(button!.title).toContain("ada@example.com");
			sessionStorage.setItem("agent-logbook-asana-token:ada@example.com", "pat-ada");
			button!.click();
			expect(signOut).toHaveBeenCalledTimes(1);
			expect(sessionStorage.getItem("agent-logbook-asana-token:ada@example.com")).toBeNull();
		} finally {
			vi.mocked(getHostedSession).mockReturnValue(undefined);
		}
	});

	it("renders the tenant switcher as a header row in the project switcher menu when more than one tenant exists and uses no glyph characters in the rail", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const config = makeConfig({
			availableTenants: [
				{ displayName: "Demo", id: "demo" },
				{ displayName: "Content Hub", id: "content-hub" }
			],
			currentTenant: "demo"
		});
		const app = await mountApp(makeStore(config, makeSnapshot()));
		await settle(app);

		const menu = app.shadowRoot!.querySelector('[data-pane="rail"] [data-project-switcher-menu]')!;
		expect(menu).not.toBeNull();
		const header = menu.firstElementChild;
		expect(header?.hasAttribute("data-tenant-switcher")).toBe(true);
		const demoButton = header?.querySelector<HTMLButtonElement>('[data-tenant="demo"]');
		const otherButton = header?.querySelector<HTMLButtonElement>('[data-tenant="content-hub"]');
		expect(demoButton?.getAttribute("aria-pressed")).toBe("true");
		expect(demoButton?.title).toContain("current tenant");
		expect(otherButton?.getAttribute("aria-pressed")).toBe("false");
		expect(app.shadowRoot!.querySelector('[data-pane="rail"] .switcher-tenant-button')).toBeNull();

		const rail = app.shadowRoot!.querySelector('[data-pane="rail"]')!;
		expect(rail.textContent).not.toMatch(/[←-⏿■-➿\u{1F300}-\u{1FAFF}]/u);
		expect(rail.querySelectorAll("svg.logbook-icon").length).toBeGreaterThan(8);
	});

	it("hides the tenant switcher when only one tenant exists", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const app = await mountApp(makeStore(makeConfig(), makeSnapshot()));
		await settle(app);

		const rail = app.shadowRoot!.querySelector('[data-pane="rail"]')!;
		expect(rail.querySelector(".switcher-tenant-button")).toBeNull();
		expect(rail.querySelector("[data-tenant-switcher]")).toBeNull();
		expect(rail.querySelector("[data-tenant]")).toBeNull();
		expect(rail.querySelector("[data-project-switcher-menu]")).not.toBeNull();
	});

	it("shows a compact icon rail with every control when collapsed", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);
		await settle(app);

		app.shadowRoot!.querySelector<HTMLButtonElement>('[data-collapse="rail"]')!.click();
		await settle(app);

		const rail = app.shadowRoot!.querySelector('[data-pane="rail"]')!;
		const shell = app.shadowRoot!.querySelector<HTMLElement>(".console")!;
		expect(rail.classList.contains("rail-compact")).toBe(true);
		expect(shell.style.getPropertyValue("--rail-width")).toBe("56px");
		expect(rail.querySelector(".global-search-trigger")).toBeNull();
		expect(rail.querySelector(".switcher-button .avatar")).not.toBeNull();
		expect(rail.querySelector("[data-global-search-trigger] svg")).not.toBeNull();
		expect(rail.querySelectorAll("[data-section] svg").length).toBe(7);
		expect(rail.querySelector('[data-theme-toggle="rail"] svg')).not.toBeNull();
		const expand = rail.querySelector<HTMLButtonElement>('[data-collapse="rail"]')!;
		expect(expand.getAttribute("aria-label")).toBe("Expand rail");
		expect(JSON.parse(window.localStorage.getItem(SHELL_LAYOUT_STORAGE_KEY)!).railCollapsed).toBe(true);

		expand.click();
		await settle(app);
		expect(rail.classList.contains("rail-compact")).toBe(false);
		expect(shell.style.getPropertyValue("--rail-width")).toBe("256px");
	});

	it("resizes the master pane within bounds, resets on double-click, and persists the layout", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const store = makeStore(makeConfig(), makeSnapshot());
		const app = await mountApp(store);
		const shell = () => app.shadowRoot!.querySelector<HTMLElement>(".console")!;
		const resizer = () => app.shadowRoot!.querySelector('[data-pane="master"] agent-logbook-pane-resizer')!;
		const resize = async (width: number) => {
			resizer().dispatchEvent(new CustomEvent("pane-resize", { bubbles: true, composed: true, detail: { width } }));
			await app.updateComplete;
		};

		expect(shell().style.getPropertyValue("--master-width")).toBe(`${MASTER_WIDTH_DEFAULT}px`);
		await resize(450);
		expect(store.masterWidth.get()).toBe(450);
		expect(shell().style.getPropertyValue("--master-column")).toBe("450px");
		await resize(10);
		expect(store.masterWidth.get()).toBe(MASTER_WIDTH_MIN);
		await resize(10_000);
		expect(store.masterWidth.get()).toBe(MASTER_WIDTH_MAX);

		await resize(500);
		store.toggleMaster();
		await app.updateComplete;
		resizer();
		expect(app.shadowRoot!.querySelector('[data-pane="master"] agent-logbook-pane-resizer')).toBeNull();
		store.toggleMaster();
		await app.updateComplete;

		resizer().dispatchEvent(new CustomEvent("pane-reset", { bubbles: true, composed: true }));
		await app.updateComplete;
		expect(store.masterWidth.get()).toBe(MASTER_WIDTH_DEFAULT);

		await resize(520);
		store.toggleRail();
		store.toggleMaster();
		const restored = new AgentLogbookStore();
		expect(restored.masterWidth.get()).toBe(520);
		expect(restored.railCollapsed.get()).toBe(true);
		expect(restored.masterCollapsed.get()).toBe(true);
	});

	it.each([["medium", 1000], ["narrow", 700]] as const)("keeps tenant switching, search, theme and navigation reachable in the %s layout", async (layout, width) => {
		vi.stubGlobal("innerWidth", width);
		const config = makeConfig({
			availableTenants: [
				{ displayName: "Demo", id: "demo" },
				{ displayName: "Work", id: "work" }
			],
			currentTenant: "demo"
		});
		const store = makeStore(config, makeSnapshot());
		const app = await mountApp(store);
		await settle(app);

		const rail = app.shadowRoot!.querySelector('[data-pane="rail"]')!;
		expect(rail.getAttribute("data-layout")).toBe(layout);
		expect(rail.querySelector(".switcher-button")).not.toBeNull();
		expect(rail.querySelector(".switcher-tenant-button")).toBeNull();
		expect(rail.querySelectorAll("[data-project-switcher-menu] [data-tenant-switcher] [data-tenant]").length).toBe(2);
		expect(rail.querySelector("[data-global-search-trigger]")).not.toBeNull();
		expect(rail.querySelector('[data-theme-toggle="header"]')).not.toBeNull();
		expect(rail.querySelector('[data-screen-hide="header"]')).not.toBeNull();
		expect(rail.querySelectorAll("[data-section]").length).toBe(7);
		expect(rail.querySelector("[data-open-instructions]")).not.toBeNull();
		expect(rail.querySelector("[data-open-themes]")).not.toBeNull();
		expect(rail.querySelector('[data-collapse="rail"]')).toBeNull();
		expect(Boolean(rail.querySelector(".mobile-master-toggle"))).toBe(layout === "narrow");
		expect(app.shadowRoot!.querySelector(".console > agent-logbook-nav-rail > .rail")).toBe(rail);
	});

	it("keeps the shell sources free of hardcoded colors and non-standard stretch sizing", () => {
		for (const file of ["agent-logbook-app.ts", "components/console-shell.ts", "components/nav-rail.ts", "components/orchestration-ui.ts", "components/orchestration-view.ts", "components/project-settings-view.ts", "components/initiative-asana-sync.ts", "components/initiative-detail-view.ts", "components/pane-resizer.ts", "components/issue-detail-view.ts", "styles/issue-browser-shared-styles.ts"]) {
			const source = readFileSync(`${process.cwd()}/src/${file}`, "utf8");
			expect(source, file).not.toMatch(/(?:width|height):\s*stretch/);
			if (file !== "components/issue-detail-view.ts") {
				expect(source.match(/#[0-9a-fA-F]{3,8}\b(?![\w-])|rgba?\(|hsla?\(/g), file).toBeNull();
			}
		}
	});
});

describe("Live orchestration shell indicator, Orchestration section, and initiative card badges", () => {
	function makeRun(overrides: Partial<import("./models.js").OrchestrationRunRecord> = {}): import("./models.js").OrchestrationRunRecord {
		return {
			currentWave: 1,
			endedAt: null,
			endedBy: null,
			hostLabel: "workstation",
			id: "run-1",
			initiativeId: "INIT1",
			initiativeReference: "INIT_1",
			lastActivityAt: "2026-12-16T15:10:00.000Z",
			phase: "executing",
			reference: "ORUN_01",
			stale: false,
			startedAt: "2026-12-16T15:00:00.000Z",
			startedBy: "orchestrator",
			status: "running",
			stopReason: null,
			stoppedBy: null,
			subRuns: [],
			summary: "Wave 1 running",
			workspaceLabel: "agent-issues",
			...overrides
		};
	}

	it("shows a live active-run indicator in the shell when running and opens the Orchestration section with active runs, live sub-runs, stale indicators, and latest 50 recent runs", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const epic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Platform" });
		const init1 = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Live tracking" });
		const init2 = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Stale initiative" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				entities: [epic, init1, init2],
				initiatives: [makeBundle(init1), makeBundle(init2)],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT1", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT2", type: "contains" }
				]
			})
		);
		const app = await mountApp(store);
		await settle(app);

		// Hidden when no active runs exist.
		expect(app.shadowRoot?.querySelector("[data-live-orchestration-indicator]")).toBeNull();

		const activeRun = makeRun({
			currentWave: 2,
			id: "run-live",
			initiativeId: "INIT1",
			initiativeReference: "INIT_1",
			reference: "ORUN_LIVE",
			stale: false,
			status: "running",
			subRuns: [
				{
					endedAt: null,
					id: "sub-2",
					issueId: "ISS2",
					issueReference: "ISS_LIVE2",
					reference: "OSUB_LIVE2",
					role: "gap-checker",
					runId: "run-live",
					startedAt: "2026-12-16T15:03:00.000Z",
					status: "running",
					summary: "Reviewing wave 2",
					wave: 2
				},
				{
					endedAt: null,
					id: "sub-unassigned",
					issueId: null,
					issueReference: null,
					reference: "OSUB_UNASSIGNED",
					role: "planner",
					runId: "run-live",
					startedAt: "2026-12-16T15:00:30.000Z",
					status: "completed",
					summary: "Planned waves",
					wave: null
				},
				{
					endedAt: "2026-12-16T15:02:00.000Z",
					id: "sub-1",
					issueId: "ISS1",
					issueReference: "ISS_LIVE1",
					reference: "OSUB_LIVE1",
					role: "builder",
					runId: "run-live",
					startedAt: "2026-12-16T15:01:00.000Z",
					status: "completed",
					summary: "Implementing store",
					wave: 1
				}
			]
		});
		const staleRun = makeRun({
			id: "run-stale",
			initiativeId: "INIT2",
			initiativeReference: "INIT_2",
			reference: "ORUN_STALE",
			stale: true,
			status: "running",
			summary: "No heartbeat"
		});
		const historicalRuns = Array.from({ length: 53 }, (_, index) =>
			makeRun({
				endedAt: "2026-12-15T12:00:00.000Z",
				endedBy: "orchestrator",
				id: `run-hist-${index}`,
				initiativeId: "INIT1",
				initiativeReference: "INIT_1",
				reference: `ORUN_HIST_${index}`,
				startedAt: `2026-12-15T11:${String(index % 60).padStart(2, "0")}:00.000Z`,
				status: "completed"
			})
		);

		store.projectOrchestrationRunsCache.set({
			data: [activeRun, staleRun, ...historicalRuns],
			error: null,
			loading: false
		});
		await settle(app);

		const indicator = app.shadowRoot?.querySelector<HTMLButtonElement>("[data-live-orchestration-indicator]");
		expect(indicator).not.toBeNull();
		expect(indicator?.getAttribute("data-stale")).toBe("true");
		expect(indicator?.textContent).toContain("2 running");

		// Clicking the shell indicator navigates to the top-level Orchestration section.
		indicator?.click();
		await settle(app);
		const view = app.shadowRoot?.querySelector("agent-logbook-orchestration-view") as (HTMLElement & { updateComplete: Promise<boolean> }) | null;
		await view?.updateComplete;

		expect(store.activeSection.get()).toBe("orchestration");
		expect(view).not.toBeNull();
		expect(view?.shadowRoot?.querySelectorAll("[data-active-run]").length).toBe(2);
		const waveGroups = [...view?.shadowRoot?.querySelectorAll<HTMLElement>('[data-active-run="ORUN_LIVE"] [data-wave-group]') ?? []];
		expect(waveGroups.map((group) => group.dataset.waveGroup)).toEqual(["1", "2", "unassigned"]);
		expect(waveGroups[0]?.textContent).toContain("Wave 1");
		expect(waveGroups[0]?.querySelector('[data-subrun-ref="OSUB_LIVE1"]')?.textContent).toContain("builder");
		expect(waveGroups[0]?.querySelector('[data-subrun-ref="OSUB_LIVE1"]')?.textContent).toContain("ISS_LIVE1");
		expect(waveGroups[1]?.classList.contains("is-current")).toBe(true);
		expect(waveGroups[1]?.textContent).toContain("Wave 2");
		expect(waveGroups[1]?.textContent).toContain("Current");
		expect(waveGroups[1]?.querySelector('[data-subrun-ref="OSUB_LIVE2"]')).not.toBeNull();
		expect(waveGroups[2]?.textContent).toContain("Unassigned wave");
		expect(waveGroups[2]?.querySelector('[data-subrun-ref="OSUB_UNASSIGNED"]')).not.toBeNull();
		expect(view?.shadowRoot?.querySelector('[data-active-run="ORUN_STALE"] [data-stale-indicator="true"]')).not.toBeNull();
		// Recent project runs list is capped at latest 50.
		expect(view?.shadowRoot?.querySelectorAll("[data-recent-run]").length).toBe(50);
	});

	it("displays live Orchestrating, Stale, and Blocked badges with active sub-run counts on initiative cards", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const epic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Platform" });
		const initRunning = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Running init" });
		const initStale = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Stale init" });
		const initBlocked = makeEntity({ id: "INIT3", kind: "initiative", status: "active", title: "Blocked init" });
		const initIdle = makeEntity({ id: "INIT4", kind: "initiative", status: "active", title: "Idle init" });
		const store = makeStore(
			makeConfig(),
			makeSnapshot({
				entities: [epic, initRunning, initStale, initBlocked, initIdle],
				initiatives: [makeBundle(initRunning), makeBundle(initStale), makeBundle(initBlocked), makeBundle(initIdle)],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT1", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT2", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT3", type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "EPIC1", toId: "INIT4", type: "contains" }
				]
			})
		);
		store.projectOrchestrationRunsCache.set({
			data: [
				makeRun({
					id: "run-1",
					initiativeId: "INIT1",
					initiativeReference: "INIT_1",
					stale: false,
					status: "running",
					subRuns: [
						{ endedAt: null, id: "sub-a", issueId: "ISS1", issueReference: "ISS_1", reference: "OSUB_A", role: "builder", runId: "run-1", startedAt: "2026-12-16T15:01:00.000Z", status: "running", summary: "", wave: 1 },
						{ endedAt: null, id: "sub-b", issueId: "ISS2", issueReference: "ISS_2", reference: "OSUB_B", role: "gap-checker", runId: "run-1", startedAt: "2026-12-16T15:02:00.000Z", status: "running", summary: "", wave: 1 }
					]
				}),
				makeRun({
					id: "run-2",
					initiativeId: "INIT2",
					initiativeReference: "INIT_2",
					stale: true,
					status: "running",
					subRuns: []
				}),
				makeRun({
					endedAt: "2026-12-16T14:55:00.000Z",
					endedBy: "orchestrator",
					id: "run-3",
					initiativeId: "INIT3",
					initiativeReference: "INIT_3",
					status: "blocked",
					subRuns: []
				}),
				makeRun({
					endedAt: "2026-12-16T14:00:00.000Z",
					endedBy: "orchestrator",
					id: "run-4",
					initiativeId: "INIT4",
					initiativeReference: "INIT_4",
					status: "completed",
					subRuns: []
				})
			],
			error: null,
			loading: false
		});

		const app = await mountApp(store);
		await settle(app);

		const cardRunning = app.shadowRoot?.querySelector('[data-initiative="INIT1"]');
		expect(cardRunning?.querySelector('[data-orchestration-badge="orchestrating"]')?.textContent?.trim()).toBe("Orchestrating");
		expect(cardRunning?.querySelector("[data-orchestration-subruns]")?.textContent).toContain("2 active sub-runs");

		const cardStale = app.shadowRoot?.querySelector('[data-initiative="INIT2"]');
		expect(cardStale?.querySelector('[data-orchestration-badge="stale"]')?.textContent?.trim()).toBe("Stale");
		expect(cardStale?.querySelector("[data-orchestration-subruns]")).toBeNull();

		const cardBlocked = app.shadowRoot?.querySelector('[data-initiative="INIT3"]');
		expect(cardBlocked?.querySelector('[data-orchestration-badge="blocked"]')?.textContent?.trim()).toBe("Blocked");

		const cardIdle = app.shadowRoot?.querySelector('[data-initiative="INIT4"]');
		expect(cardIdle?.querySelector("[data-orchestration-badge]")).toBeNull();
	});

	it("exposes a tracker-only Stop run button with clear notice in the Orchestration section and refreshes live state right away", async () => {
		vi.stubGlobal("innerWidth", 1280);
		const init = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Orchestrated work" });
		const store = makeStore(makeConfig(), makeSnapshot({ entities: [init], initiatives: [makeBundle(init)] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		const activeRun = makeRun({
			id: "run-live",
			initiativeId: "INIT1",
			reference: "ORUN_STOP_SECTION",
			stale: false,
			status: "running"
		});
		const stoppedRun = makeRun({
			...activeRun,
			endedAt: "2026-12-16T15:30:00.000Z",
			endedBy: "user",
			status: "stopped",
			stoppedBy: "user-1"
		});

		store.projectOrchestrationRunsCache.set({ data: [activeRun], error: null, loading: false });
		store.activeSection.set("orchestration");

		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			if (url.includes("/api/orchestration/stop")) {
				expect(init?.method).toBe("POST");
				expect(JSON.parse(String(init?.body))).toMatchObject({ runId: "ORUN_STOP_SECTION", status: "stopped" });
				return new Response(JSON.stringify({
					event: { category: "orchestration", type: "snapshot-changed" },
					result: stoppedRun
				}), { status: 200 });
			}
			if (url.includes("/api/orchestration/runs") || url.includes("/api/orchestration/initiative-runs")) {
				return new Response(JSON.stringify({ runs: [stoppedRun] }), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		const app = await mountApp(store);
		await settle(app);
		const view = app.shadowRoot?.querySelector("agent-logbook-orchestration-view") as (HTMLElement & { updateComplete: Promise<boolean> }) | null;
		await view?.updateComplete;

		const notice = view?.shadowRoot?.querySelector("[data-tracker-only-stop-notice]");
		expect(notice?.textContent).toContain("tracker state only");
		expect(notice?.textContent).toContain("does not kill");

		const stopButton = view?.shadowRoot?.querySelector<HTMLButtonElement>('[data-stop-run="ORUN_STOP_SECTION"]');
		expect(stopButton).not.toBeNull();
		stopButton?.click();

		await vi.waitFor(() => {
			expect(store.activeOrchestrationRunCount.get()).toBe(0);
		});
		await view?.updateComplete;
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/orchestration/stop"))).toBe(true);
		expect(view?.shadowRoot?.querySelectorAll("[data-active-run]").length).toBe(0);
		expect(view?.shadowRoot?.querySelector('[data-recent-run="ORUN_STOP_SECTION"]')?.getAttribute("data-run-status")).toBe("stopped");
	});
});

