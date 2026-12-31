import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { resetThemeEngineForTest } from "@arcmantle/theme-studio";

import type { Entity, InitiativeBundle, Relation, Snapshot } from "../models.js";
import { AgentLogbookStore } from "./agent-logbook-store.js";
import { SELECTED_TENANT_STORAGE_KEY, TENANT_HEADER_NAME, setActiveTenant } from "./tenant-storage.js";
import { initializeLogbookTheme } from "./theme-bootstrap.js";
import { createLogbookThemeApiClient } from "./theme-client.js";

function makeEntity(overrides: Partial<Entity> & Pick<Entity, "id">): Entity {
	return {
		body: "",
		createdAt: "2026-01-01T00:00:00.000Z",
		kind: "issue",
		status: "todo",
		title: `Title for ${overrides.id}`,
		updatedAt: "2026-01-02T00:00:00.000Z",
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

function makeSnapshot(overrides: Partial<Snapshot> = {}): Snapshot {
	return {
		contexts: {
			initiatives: [],
			shared: {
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
			}
		},
		entities: [],
		generatedAt: "2026-01-01T00:00:00.000Z",
		initiatives: [],
		issueComments: overrides.issueComments ?? {},
		orphans: [],
		projectAdrs: [],
		relations: [],
		users: overrides.users ?? [],
		...overrides
	};
}

function stubEventSource(): void {
	vi.stubGlobal(
		"EventSource",
		class {
			public onerror: (() => void) | null = null;
			public onopen: (() => void) | null = null;
			public readyState = 0;
			public onmessage: ((event: MessageEvent<string>) => void) | null = null;
			public closed = false;
			public static created = 0;

			public constructor() {
				(this.constructor as { created: number }).created += 1;
			}

			public close() {
				this.closed = true;
			}
		}
	);
}

beforeEach(() => {
	stubEventSource();
});

afterEach(() => {
	setActiveTenant(null);
	resetThemeEngineForTest();
	vi.useRealTimers();
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});

describe("live sync status and draft protection", () => {
	function connect(store: AgentLogbookStore) {
		(store as unknown as { connectEvents(): void }).connectEvents();
		return store.events as unknown as { onopen: () => void; onerror: () => void; onmessage: (event: MessageEvent<string>) => void; readyState: number };
	}

	it("reports connected, reconnecting and offline states of the events stream", () => {
		vi.useFakeTimers();
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({})));
		const store = new AgentLogbookStore();
		expect(store.liveSyncStatus.get()).toBe("offline");
		const source = connect(store);
		source.onopen();
		expect(store.liveSyncStatus.get()).toBe("connected");
		source.onerror();
		expect(store.liveSyncStatus.get()).toBe("reconnecting");
		source.onopen();
		expect(store.liveSyncStatus.get()).toBe("connected");
		expect(store.pollTimer).toBeNull();
		source.readyState = 2;
		source.onerror();
		expect(store.liveSyncStatus.get()).toBe("offline");
		store.disconnect();
	});

	it("ignores canvas script events", () => {
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({})));
		const store = new AgentLogbookStore();
		store.selectedProjectId.set("PROJ1");
		const source = connect(store);
		source.onmessage(new MessageEvent("message", { data: JSON.stringify({ type: "canvas-script-changed", scriptId: "s1" }) }));
		expect(fetchMock).not.toHaveBeenCalled();
	});

	it("closes the stream when Instructions opens and leaves instruction state alone on later tracker events", async () => {
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({ items: [] })));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const source = connect(store) as unknown as { closed: boolean; onmessage: (event: MessageEvent<string>) => void; onopen: () => void };
		source.onopen();
		expect(store.liveSyncStatus.get()).toBe("connected");
		await store.openInstructions();
		expect(source.closed).toBe(true);
		expect(store.events).toBeNull();
		expect(store.liveSyncStatus.get()).toBe("offline");
		store.selectedInstructionKey.set("skill/prepare");
		const before = fetchMock.mock.calls.length;
		source.onmessage(new MessageEvent("message", { data: JSON.stringify({ type: "snapshot-changed", category: "entity", projectId: "PROJ1", affectedEntityIds: ["E1"], affectedInitiativeIds: [] }) }));
		expect(store.selectedInstructionKey.get()).toBe("skill/prepare");
		expect(store.activePage.get()).toBe("instructions");
		expect(fetchMock.mock.calls.slice(before).every(([url]) => !String(url).includes("/api/instructions"))).toBe(true);
	});

	it("restarts one stream when a console page shows again after Instructions", async () => {
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({ items: [] })));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.connected = true;
		connect(store);
		await store.openInstructions();
		expect(store.events).toBeNull();
		const created = (globalThis.EventSource as unknown as { created: number }).created;
		store.selectSection("adrs");
		expect(store.events).not.toBeNull();
		store.selectSection("debt");
		expect((globalThis.EventSource as unknown as { created: number }).created).toBe(created + 1);
		store.connected = false;
	});

	it("starts no stream when Instructions opens during a slow project load", async () => {
		let resolveSummary!: (response: Response) => void;
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			if (String(input).startsWith("/api/project-summary")) return new Promise<Response>((resolve) => { resolveSummary = resolve; });
			return new Response(JSON.stringify({ items: [] }));
		});
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const created = () => (globalThis.EventSource as unknown as { created: number }).created;
		const before = created();
		const selecting = store.selectProject("PROJ2");
		await vi.waitFor(() => expect(resolveSummary).toBeDefined());
		await store.openInstructions();
		resolveSummary(new Response(JSON.stringify({})));
		await selecting;
		expect(created()).toBe(before);
		expect(store.events).toBeNull();
		expect(store.liveSyncStatus.get()).toBe("offline");
	});

	it("restarts the stream once when browser navigation returns from Instructions", async () => {
		vi.spyOn(globalThis, "fetch").mockImplementation(async () => new Response(JSON.stringify({})));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.connected = true;
		connect(store);
		await store.openInstructions();
		expect(store.events).toBeNull();
		const created = () => (globalThis.EventSource as unknown as { created: number }).created;
		const before = created();
		vi.spyOn(store as unknown as { readRoute(): unknown }, "readRoute").mockReturnValue({
			tenantId: "demo", projectId: "PROJ1", page: "list", section: "initiatives", entityId: null, initiativeId: null, initiativeTab: "overview", target: null
		});
		await store.onPopState();
		expect(created()).toBe(before + 1);
		const first = store.events as unknown as { closed: boolean };
		await store.onBrowserNavigation();
		// A real browser fires both events. The second one replaces the first stream, so one stream stays open.
		expect(created()).toBe(before + 2);
		expect(first.closed).toBe(true);
		expect((store.events as unknown as { closed: boolean }).closed).toBe(false);
		store.connected = false;
		store.disconnect();
	});

	it("restarts one stream when a context search target opens after Instructions", async () => {
		vi.spyOn(globalThis, "fetch").mockImplementation(async () => new Response(JSON.stringify({ items: [] })));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.connected = true;
		connect(store);
		await store.openInstructions();
		const created = () => (globalThis.EventSource as unknown as { created: number }).created;
		const before = created();
		await store.openSearchTarget({ type: "context", scopeRef: null } as never);
		expect(created()).toBe(before + 1);
		expect(store.events).not.toBeNull();
		store.connected = false;
		store.disconnect();
	});

	it("keeps the selected entity and page when a live event refreshes it", async () => {
		const entity = makeEntity({ id: "ADR1", kind: "adr", title: "Decision" });
		vi.spyOn(globalThis, "fetch").mockImplementation(async () => new Response(JSON.stringify({ entity, incoming: [], outgoing: [], planEntries: [] })));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ADR1");
		store.activePage.set("entity");
		store.activeSection.set("adrs");
		const source = connect(store);
		source.onmessage(new MessageEvent("message", { data: JSON.stringify({ type: "snapshot-changed", category: "entity", projectId: "PROJ1", affectedEntityIds: ["ADR1"], affectedInitiativeIds: [] }) }));
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.loading).toBe(false));
		expect(store.selectedId.get()).toBe("ADR1");
		expect(store.activePage.get()).toBe("entity");
		expect(store.activeSection.get()).toBe("adrs");
	});

	it("reports offline and polls when EventSource does not exist", () => {
		vi.useFakeTimers();
		vi.stubGlobal("EventSource", undefined);
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({})));
		const store = new AgentLogbookStore();
		(store as unknown as { connectEvents(): void }).connectEvents();
		expect(store.liveSyncStatus.get()).toBe("offline");
		expect(store.events).toBeNull();
		expect(store.pollTimer).not.toBeNull();
		store.disconnect();
	});

	it("keeps one poll timer and no timer after the stream opens again", () => {
		vi.useFakeTimers();
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({})));
		const store = new AgentLogbookStore();
		const source = connect(store);
		for (let index = 0; index < 3; index += 1) {
			source.onerror();
			const timer = store.pollTimer;
			source.onerror();
			expect(store.pollTimer).toBe(timer);
			source.onopen();
			expect(store.pollTimer).toBeNull();
		}
		expect(vi.getTimerCount()).toBe(0);
		store.disconnect();
	});
});

describe("personal instruction routing", () => {
	it("discards an instruction source response after the owner scope changes", async () => {
		let resolveSource!: (response: Response) => void;
		const pendingSource = new Promise<Response>((resolve) => { resolveSource = resolve; });
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			if (String(input).startsWith("/api/instructions/source")) return pendingSource;
			return new Response(JSON.stringify({ kind: "available", projects: [] }));
		});
		const store = new AgentLogbookStore();
		store.selectedTenant.set("owner-a");
		store.activePage.set("instructions");
		const read = store.selectInstruction("skill/prepare");
		await store.selectTenant("owner-b");
		resolveSource(new Response(JSON.stringify({ key: "skill/prepare", body: "Owner A content", version: "0.2.0" })));
		await read;
		expect(store.instructionSource.get()).toBeNull();
		expect(store.instructionCatalog.get()).toBeNull();
		expect(store.selectedInstructionKey.get()).toBeNull();
		expect(store.instructionSourceLoading.get()).toBe(false);
	});

	it("restores a direct personal instruction route without loading project data", async () => {
		window.history.replaceState({}, "", "/#tenant=demo&page=instructions&category=skill&instruction=skill%2Fprepare");
		const historyLength = window.history.length;
		const item = { key: "skill/prepare", kind: "skill", body: "# Prepare", source: { type: "default", revision: 1, contentHash: "hash" } };
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = new URL(String(input), window.location.origin);
			if (url.pathname === "/api/instructions/catalog") return new Response(JSON.stringify({ version: "0.2.0", items: [item], owner: { type: "local" } }));
			expect(url.pathname).toBe("/api/instructions/source");
			return new Response(JSON.stringify({ ...item, version: "0.2.0" }));
		});
		const store = new AgentLogbookStore();
		await store.onBrowserNavigation();
		expect(store.activePage.get()).toBe("instructions");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(store.instructionCategory.get()).toBe("skill");
		expect(store.instructionSource.get()?.body).toBe("# Prepare");
		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(window.history.length).toBe(historyLength);
		window.history.replaceState({}, "", "/");
	});

	it("surfaces the backend JSON error when loading the instruction catalog fails", async () => {
		vi.spyOn(globalThis, "fetch").mockResolvedValueOnce(Response.json(
			{ error: "Instruction defaults unavailable for release: 0.2.0" },
			{ status: 422 }
		));
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");

		await store.loadInstructionCatalog();

		expect(store.instructionCatalog.get()).toBeNull();
		expect(store.instructionError.get()).toBe("Instruction defaults unavailable for release: 0.2.0");
	});
});

describe("global search request lifecycle", () => {
	it("searches a one-character query after the debounce delay", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ results: [], state: "available" }), { status: 200 }));

		store.setGlobalSearchQuery("a");
		await vi.advanceTimersByTimeAsync(149);
		expect(fetchMock).not.toHaveBeenCalled();

		await vi.advanceTimersByTimeAsync(1);
		expect(fetchMock).toHaveBeenCalledWith(
			expect.stringContaining("/api/search?tenant=demo&project=PROJ1&query=a"),
			expect.objectContaining({ cache: "no-store" })
		);
		expect(store.globalSearchResponse.get()).toEqual({ results: [], state: "available" });
	});

	it("searches all tenant projects with selected record-kind filters", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ results: [], state: "available" }), { status: 200 }));

		store.setGlobalSearchScope("all-projects");
		store.setGlobalSearchSourceTypes(["plan-entry", "context"]);
		store.setGlobalSearchQuery("planning");
		await vi.advanceTimersByTimeAsync(150);

		expect(fetchMock).toHaveBeenCalledWith(
			expect.stringContaining("/api/search?tenant=demo&project=PROJ1&query=planning&scope=all-projects&sourceTypes=plan-entry%2Ccontext"),
			expect.objectContaining({ cache: "no-store" })
		);
	});

	it("searches current-group when the active project belongs to a group and falls back to current-project when ungrouped", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const project1 = {
			id: "PROJ1",
			kind: "project" as const,
			reference: "PRJ_1",
			revision: 1,
			shortReference: "PRJ_1",
			status: "active",
			title: "Logbook",
			updatedAt: "2026-04-01T00:00:00.000Z"
		};
		const project2 = {
			...project1,
			id: "PROJ2",
			reference: "PRJ_2",
			shortReference: "PRJ_2",
			title: "Wayfinder"
		};
		store.projectDiscovery.set({
			groups: [{
				color: "teal",
				createdAt: "2026-04-01T00:00:00.000Z",
				description: null,
				icon: "layers",
				id: "grp-shipyard",
				name: "Shipyard",
				projectIds: ["PROJ1"],
				sortOrder: 0,
				tenantId: "demo",
				updatedAt: "2026-04-01T00:00:00.000Z"
			}],
			kind: "available",
			projects: [
				{ completedInitiativeCount: 0, epicCount: 0, groupId: "grp-shipyard", initiativeCount: 1, project: project1 },
				{ completedInitiativeCount: 0, epicCount: 0, groupId: null, initiativeCount: 1, project: project2 }
			]
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockImplementation(async () => new Response(JSON.stringify({ results: [], state: "available" }), { status: 200 }));

		expect(store.currentProjectGroup.get()?.id).toBe("grp-shipyard");
		store.setGlobalSearchScope("current-group");
		store.setGlobalSearchQuery("planning");
		await vi.advanceTimersByTimeAsync(150);

		expect(store.globalSearchScope.get()).toBe("current-group");
		expect(fetchMock).toHaveBeenLastCalledWith(
			expect.stringContaining("/api/search?tenant=demo&project=PROJ1&query=planning&scope=current-group"),
			expect.objectContaining({ cache: "no-store" })
		);

		// When the project leaves its group, scope falls back safely to current-project.
		store.projectDiscovery.set({
			groups: [{
				color: "teal",
				createdAt: "2026-04-01T00:00:00.000Z",
				description: null,
				icon: "layers",
				id: "grp-shipyard",
				name: "Shipyard",
				projectIds: [],
				sortOrder: 0,
				tenantId: "demo",
				updatedAt: "2026-04-01T00:00:00.000Z"
			}],
			kind: "available",
			projects: [
				{ completedInitiativeCount: 0, epicCount: 0, groupId: null, initiativeCount: 1, project: project1 },
				{ completedInitiativeCount: 0, epicCount: 0, groupId: null, initiativeCount: 1, project: project2 }
			]
		});
		expect(store.currentProjectGroup.get()).toBeNull();
		expect(store.effectiveGlobalSearchScope.get()).toBe("current-project");

		store.setGlobalSearchQuery("after-leave");
		await vi.advanceTimersByTimeAsync(150);
		expect(store.globalSearchScope.get()).toBe("current-project");
		expect(fetchMock).toHaveBeenLastCalledWith(
			expect.stringContaining("/api/search?tenant=demo&project=PROJ1&query=after-leave&scope=current-project"),
			expect.objectContaining({ cache: "no-store" })
		);

		// Selecting current-group while ungrouped falls back to current-project.
		store.setGlobalSearchScope("current-group");
		expect(store.globalSearchScope.get()).toBe("current-project");
	});

	it("keeps the last valid results when a later query has a parse error", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({
				results: [{ id: "search-ISS1" }],
				state: "available"
			}), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({
				error: { end: 9, message: "Expected a term after OR.", start: 7 },
				state: "parse-error"
			}), { status: 200 }));

		store.setGlobalSearchQuery("planning");
		await vi.advanceTimersByTimeAsync(150);
		store.setGlobalSearchQuery("planning OR");
		await vi.advanceTimersByTimeAsync(150);

		expect(store.globalSearchResponse.get()).toEqual({
			error: { end: 9, message: "Expected a term after OR.", start: 7 },
			state: "parse-error"
		});
		expect(store.globalSearchResults.get()).toEqual([{ id: "search-ISS1" }]);
	});

	it("keeps results from a newer query when an older request resolves later", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		let resolveFirstResponse: (response: Response) => void;
		const firstResponse = new Promise<Response>((resolve) => {
			resolveFirstResponse = resolve;
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockReturnValueOnce(firstResponse)
			.mockResolvedValueOnce(new Response(JSON.stringify({ results: [], state: "available" }), { status: 200 }));

		store.setGlobalSearchQuery("a");
		await vi.advanceTimersByTimeAsync(150);
		store.setGlobalSearchQuery("b");
		await vi.advanceTimersByTimeAsync(150);
		resolveFirstResponse!(new Response(JSON.stringify({ state: "rebuilding" }), { status: 200 }));
		await vi.runAllTimersAsync();

		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(store.globalSearchResponse.get()).toEqual({ results: [], state: "available" });
	});

	it("loads the typed provider capability for the selected tenant", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ state: "unsupported" }), { status: 200 }));

		await store.reloadGlobalSearchCapability();

		expect(fetchMock).toHaveBeenCalledWith(
			expect.stringContaining("/api/search/capability?tenant=demo"),
			expect.objectContaining({ cache: "no-store" })
		);
		expect(store.globalSearchCapability.get()).toEqual({ state: "unsupported" });
	});

	it("delays progress feedback while a search request is pending", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		vi.spyOn(globalThis, "fetch").mockReturnValue(new Promise<Response>(() => {}));

		store.setGlobalSearchQuery("a");
		await vi.advanceTimersByTimeAsync(150);
		expect(store.globalSearchProgress.get()).toBe(false);

		await vi.advanceTimersByTimeAsync(150);
		expect(store.globalSearchProgress.get()).toBe(true);
	});

	it("retries the latest valid request after an operational error", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ results: [], state: "available" }), { status: 200 }));

		store.setGlobalSearchQuery("a");
		await vi.advanceTimersByTimeAsync(150);
		expect(store.globalSearchResponse.get()).toEqual({ state: "operational-error" });

		await store.retryGlobalSearch();
		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(store.globalSearchResponse.get()).toEqual({ results: [], state: "available" });
	});

	it("cancels pending global search work when the store disconnects", async () => {
		vi.useFakeTimers();
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(new Promise<Response>(() => {}));

		store.setGlobalSearchQuery("a");
		await vi.advanceTimersByTimeAsync(150);
		const signal = fetchMock.mock.calls[0]?.[1]?.signal as AbortSignal;

		store.disconnect();

		expect(signal.aborted).toBe(true);
	});

	it("stores recently opened global search record identities for the current project", () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.globalSearchQuery.set("private query text");

		store.openSearchTarget({ entityId: "ISS1", type: "entity" });

		expect(JSON.parse(window.localStorage.getItem("agent-logbook-global-search-recents:demo:PROJ1") ?? "[]")).toEqual([
			{ entityId: "ISS1", type: "entity" }
		]);
	});
});

describe("short entity references", () => {
	it("separates the kind prefix from the display code", () => {
		const store = new AgentLogbookStore();

		expect(store.shortRef({ id: "issue-identifier", kind: "issue" })).toMatch(/^ISS_[0-9A-HJKMNP-TV-Z]{6}$/);
	});
});

describe("debt records", () => {
		it("defaults to open debt records", () => {
			const openDebt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Replace legacy storage" });
			const resolvedDebt = makeEntity({ id: "DEBT2", kind: "debt", status: "resolved", title: "Remove temporary endpoint" });
			const store = new AgentLogbookStore();
			store.snapshot.set(makeSnapshot({ entities: [openDebt, resolvedDebt] }));

			expect(store.debtRecords.get()).toEqual([openDebt]);
		});

		it("combines lifecycle, category, and priority filters", () => {
			const matchingDebt = makeEntity({ category: "technical", id: "DEBT1", kind: "debt", priority: "high", status: "open" });
			const categoryMismatch = makeEntity({ category: "process", id: "DEBT2", kind: "debt", priority: "high", status: "open" });
			const priorityMismatch = makeEntity({ category: "technical", id: "DEBT3", kind: "debt", priority: "low", status: "open" });
			const lifecycleMismatch = makeEntity({ category: "technical", id: "DEBT4", kind: "debt", priority: "high", status: "resolved" });
			const store = new AgentLogbookStore();
			store.snapshot.set(makeSnapshot({ entities: [matchingDebt, categoryMismatch, priorityMismatch, lifecycleMismatch] }));

			store.setDebtFilter("category", "technical");
			store.setDebtFilter("priority", "high");

			expect(store.debtRecords.get()).toEqual([matchingDebt]);
		});
});

describe("initiative relationship graph model", () => {
	it("uses in-force and archived tones for ADR lifecycle states", () => {
		const store = new AgentLogbookStore();

		expect(store.statusTone("current")).toBe("success");
		expect(store.badgeTone("current")).toBe("success");
		expect(store.statusTone("archived")).toBe("neutral");
		expect(store.badgeTone("archived")).toBe("neutral");
	});

	it("lays the initiative, its PRDs/ADRs, stories, and issues into ordered columns", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const prd = makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" });
		const adr = makeEntity({ id: "ADR1", kind: "adr", title: "Use SVG" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "done", title: "Render nodes" });
		const bundle = makeBundle(initiative, {
			adrs: [adr],
			fixLinks: [{ issue, userStory: story }],
			issues: [issue],
			prds: [prd],
			userStories: [story]
		});
		const store = new AgentLogbookStore();

		const graph = store.buildInitiativeGraph(bundle);

		expect(graph.columns).toEqual(["Initiative", "Plans, PRDs & ADRs", "User stories", "Issues", "Debt records"]);
		const nodeColumns = new Map(graph.nodes.map((node) => [node.id, node.col]));
		expect(nodeColumns.get("INIT1")).toBe(0);
		expect(nodeColumns.get("PRD1")).toBe(1);
		expect(nodeColumns.get("ADR1")).toBe(1);
		expect(nodeColumns.get("US1")).toBe(2);
		expect(nodeColumns.get("ISS1")).toBe(3);
	});

	it("connects each issue to the user story it fixes", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Render nodes" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue, userStory: story }],
			issues: [issue],
			userStories: [story]
		});
		const store = new AgentLogbookStore();

		const graph = store.buildInitiativeGraph(bundle);

		expect(graph.edges).toContainEqual({ from: "US1", to: "ISS1" });
	});

	it("shows sub-issues in later columns and connects parent issues to them", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Parent issue" });
		const subIssue = makeEntity({ id: "ISS2", kind: "issue", status: "done", title: "Sub-issue" });
		const bundle = makeBundle(initiative, {
			issues: [parentIssue, subIssue],
			subIssueLinks: [{ issue: subIssue, parent: parentIssue }]
		});
		const store = new AgentLogbookStore();

		const graph = store.buildInitiativeGraph(bundle);

		expect(graph.columns).toEqual(["Initiative", "Plans, PRDs & ADRs", "User stories", "Issues", "Sub-issues", "Debt records"]);
		const nodeColumns = new Map(graph.nodes.map((node) => [node.id, node.col]));
		expect(nodeColumns.get("ISS1")).toBe(3);
		expect(nodeColumns.get("ISS2")).toBe(4);
		expect(graph.edges).toContainEqual({ from: "INIT1", to: "ISS1" });
		expect(graph.edges).toContainEqual({ from: "ISS1", to: "ISS2" });
	});

	it("renders initiative-owned debt with its ownership relation", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const debt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Replace legacy storage" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, debt],
				initiatives: [makeBundle(initiative)],
				relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: debt.id, type: "records" }]
			})
		);

		const graph = store.buildInitiativeGraph(makeBundle(initiative));

		expect(graph.columns).toEqual(["Initiative", "Plans, PRDs & ADRs", "User stories", "Issues", "Debt records"]);
		expect(graph.nodes).toContainEqual(
			expect.objectContaining({ col: 4, id: debt.id, kind: "debt", label: debt.title })
		);
		expect(graph.edges).toContainEqual({ from: initiative.id, label: "records", to: debt.id });
	});

	it("renders debt remediation and context links within the initiative graph", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Replace storage" });
		const debt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Retire legacy storage" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, issue, debt],
				initiatives: [makeBundle(initiative, { issues: [issue] })],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: debt.id, type: "records" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: issue.id, toId: debt.id, type: "resolves" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: debt.id, toId: issue.id, type: "relatesTo" }
				]
			})
		);

		const graph = store.buildInitiativeGraph(makeBundle(initiative, { issues: [issue] }));

		expect(graph.edges).toEqual(
			expect.arrayContaining([
				{ from: issue.id, label: "resolves", to: debt.id },
				{ from: debt.id, label: "relatesTo", to: issue.id }
			])
		);
	});
});

describe("project relationship graph model", () => {
	it("lays project decisions beneath the project and work beneath each epic", () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Viewer experience" });
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const plan = makeEntity({ id: "PLAN1", kind: "plan", status: "ready", title: "Viewer implementation plan" });
		const prd = makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" });
		const initiativeAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Use SVG" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Render graph nodes" });
		const projectAdr = makeEntity({ id: "ADR2", kind: "adr", title: "Use project snapshots" });
		const bundle = makeBundle(initiative, { adrs: [initiativeAdr], entities: [initiative, plan, prd, initiativeAdr, story, issue], fixLinks: [{ issue, userStory: story }], issues: [issue], prds: [prd], userStories: [story] });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("content-hub");
		store.selectedProjectId.set("PROJ1");
		store.snapshot.set(
			makeSnapshot({
				entities: [epic],
				initiatives: [bundle],
				projectAdrs: [projectAdr],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: initiative.id, type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: plan.id, toId: prd.id, type: "informs" }
				]
			})
		);

		const graph = store.buildProjectGraph();

		expect(graph.columns).toEqual(["Project", "Epics", "Initiatives", "Plans, PRDs & ADRs", "User stories", "Issues"]);
		const projectNode = graph.nodes.find((node) => node.kind === "project");
		expect(projectNode?.col).toBe(0);
		const nodeColumns = new Map(graph.nodes.map((node) => [node.id, node.col]));
		expect(nodeColumns.get("EPIC1")).toBe(1);
		expect(nodeColumns.get("INIT1")).toBe(2);
		expect(nodeColumns.get("PLAN1")).toBe(3);
		expect(nodeColumns.get("PRD1")).toBe(3);
		expect(nodeColumns.get("ADR1")).toBe(3);
		expect(nodeColumns.get("ADR2")).toBe(1);
		expect(nodeColumns.get("US1")).toBe(4);
		expect(nodeColumns.get("ISS1")).toBe(5);
		expect(graph.edges).toContainEqual({ from: projectNode?.key, to: "EPIC1" });
		expect(graph.edges).toContainEqual({ from: "EPIC1", to: "INIT1" });
		expect(graph.edges).toContainEqual({ from: "INIT1", to: "INIT1:PLAN1" });
		expect(graph.edges).toContainEqual({ from: "INIT1:PLAN1", label: "informs", to: "INIT1:PRD1" });
		expect(graph.edges).toContainEqual({ from: projectNode?.key, to: "ADR2" });
		expect(graph.edges).toContainEqual({ from: "INIT1:US1", to: "INIT1:ISS1" });

		store.toggleProjectGraphKind("issue");
		const graphWithoutIssues = store.buildProjectGraph();
		expect(graphWithoutIssues.columns).toEqual(["Project", "Epics", "Initiatives", "Plans, PRDs & ADRs", "User stories"]);
		expect(graphWithoutIssues.nodes.map((node) => node.id)).not.toContain("ISS1");
		expect(graphWithoutIssues.edges).not.toContainEqual({ from: "INIT1:US1", to: "INIT1:ISS1" });
	});

	it("connects the project to each epic, epics to initiatives, and initiatives to their records", () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Viewer experience" });
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const prd = makeEntity({ id: "PRD1", kind: "prd", title: "Console PRD" });
		const bundle = makeBundle(initiative, { prds: [prd] });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("content-hub");
		store.snapshot.set(
			makeSnapshot({
				entities: [epic],
				initiatives: [bundle],
				relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: initiative.id, type: "contains" }]
			})
		);

		const graph = store.buildProjectGraph();
		const projectNode = graph.nodes.find((node) => node.kind === "project");

		expect(graph.edges).toContainEqual({ from: projectNode?.key, to: "EPIC1" });
		expect(graph.edges).toContainEqual({ from: "EPIC1", to: "INIT1" });
		expect(graph.edges).toContainEqual({ from: "INIT1", to: "INIT1:PRD1" });
	});

	it("renders debt ownership, remediation, and context links", () => {
		const epic = makeEntity({ id: "EPIC1", kind: "epic", status: "active", title: "Viewer experience" });
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Replace storage" });
		const debt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Retire legacy storage" });
		const store = new AgentLogbookStore();
		store.selectedProjectId.set("PROJ1");
		store.snapshot.set(
			makeSnapshot({
				entities: [epic, initiative, issue, debt],
				initiatives: [makeBundle(initiative, { issues: [issue] })],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: epic.id, toId: initiative.id, type: "contains" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: debt.id, type: "records" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: issue.id, toId: debt.id, type: "resolves" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: debt.id, toId: issue.id, type: "relatesTo" }
				]
			})
		);

		const graph = store.buildProjectGraph();

		expect(graph.columns).toContain("Debt records");
		expect(graph.nodes).toContainEqual(
			expect.objectContaining({ col: graph.columns.indexOf("Debt records"), id: debt.id, kind: "debt", label: debt.title })
		);
		expect(graph.edges).toEqual(
			expect.arrayContaining([
				{ from: initiative.id, label: "records", to: debt.id },
				{ from: `${initiative.id}:${issue.id}`, label: "resolves", to: debt.id },
				{ from: debt.id, label: "relatesTo", to: `${initiative.id}:${issue.id}` }
			])
		);
	});

	it("filters debt and its edges from the project graph", () => {
		const debt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Retire legacy storage" });
		const store = new AgentLogbookStore();
		store.selectedProjectId.set("PROJ1");
		store.snapshot.set(
			makeSnapshot({
				entities: [debt],
				relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "PROJ1", toId: debt.id, type: "records" }]
			})
		);

		store.toggleProjectGraphKind("debt");
		const graph = store.buildProjectGraph();

		expect(graph.nodes.map((node) => node.kind)).not.toContain("debt");
		expect(graph.edges).not.toContainEqual(expect.objectContaining({ label: "records", to: debt.id }));
	});
});

describe("project context discovery", () => {
	it("includes child sub-issues beneath a fixing parent issue in a story tree", () => {
		const store = new AgentLogbookStore();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", status: "draft", title: "Explore the graph" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", status: "blocked", title: "Parent issue" });
		const childIssue = makeEntity({ id: "ISS2", kind: "issue", status: "todo", title: "Child issue" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue: parentIssue, userStory: story }],
			issues: [parentIssue, childIssue],
			subIssueLinks: [{ issue: childIssue, parent: parentIssue }],
			userStories: [story]
		});

		const tree = store.issueTreeForStory(bundle, story.id);

		expect(tree).toHaveLength(1);
		expect(tree[0]?.issue.id).toBe("ISS1");
		expect(tree[0]?.children.map((node) => node.issue.id)).toEqual(["ISS2"]);
	});

	it("labels decomposed issues as sub-issues and parent issues in linked sections", () => {
		const store = new AgentLogbookStore();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", title: "Parent issue" });
		const subIssue = makeEntity({ id: "ISS2", kind: "issue", title: "Sub-issue" });

		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, parentIssue, subIssue],
				initiatives: [makeBundle(initiative, { issues: [parentIssue, subIssue] })],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: parentIssue.id, type: "tracks" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: parentIssue.id, toId: subIssue.id, type: "decomposes" }
				]
			})
		);

		store.selectedId.set(parentIssue.id);
		expect(store.linkedRecordSections().map((section) => section.title)).toContain("Sub-issues");

		store.selectedId.set(subIssue.id);
		expect(store.linkedRecordSections().map((section) => section.title)).toContain("Parent issue");
	});

	it("groups shared and initiative-scoped terms and flags duplicates", () => {
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				contexts: {
					shared: {
						context: {
							createdAt: null,
							exists: true,
							key: "default",
							scopeEntityId: null,
							scopeKind: "default",
							scopeLabel: "Shared",
							summary: "Project language.",
							title: "Shared Context",
							updatedAt: null
						},
						terms: [{ avoid: [], createdAt: "", definition: "Canonical order.", term: "Order", updatedAt: "" }]
					},
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT1",
								scopeEntityId: "INIT1",
								scopeKind: "initiative",
								scopeLabel: "Payments",
								summary: "Payments terms.",
								title: "Payments Context",
								updatedAt: null
							},
							terms: [
								{ avoid: [], createdAt: "", definition: "Payment-specific order.", term: "Order", updatedAt: "" },
								{ avoid: [], createdAt: "", definition: "Captured funds.", term: "Settlement", updatedAt: "" }
							]
						}
					]
				}
			})
		);

		const entries = store.projectContextTerms.get();
		expect(entries.map((entry) => entry.term)).toEqual(["Order", "Settlement"]);

		const order = entries.find((entry) => entry.term === "Order");
		expect(order?.hasDuplicates).toBe(true);
		expect(order?.hasSharedSource).toBe(true);
		expect(order?.hasConflictingDefinitions).toBe(true);
		expect(order?.sources.map((source) => source.scopeLabel)).toEqual(["Shared", "Payments"]);
	});
});

describe("id-driven detail resolution", () => {
	it("resolves the owning bundle for an arbitrary entity id without using the selection", () => {
		const firstInitiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const secondInitiative = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Status derivation" });
		const issue = makeEntity({ id: "ISS9", kind: "issue", status: "todo", title: "Wire the detail pane" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [firstInitiative, secondInitiative, issue],
				initiatives: [
					makeBundle(firstInitiative),
					makeBundle(secondInitiative, { issues: [issue] })
				]
			})
		);

		const bundle = store.bundleForEntityId("ISS9");

		expect(bundle?.initiative.id).toBe("INIT2");
		expect(store.selectedId.get()).toBeNull();
	});
});

describe("id-driven relations resolution", () => {
	it("resolves outgoing and incoming relations for an arbitrary id without using the selection", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore" });
		const issue = makeEntity({ id: "ISS9", kind: "issue", title: "Wire detail" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, story, issue],
				initiatives: [makeBundle(initiative, { issues: [issue], userStories: [story] })],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "ISS9", toId: "US1", type: "fixes" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "INIT1", toId: "ISS9", type: "tracks" }
				]
			})
		);

		expect(store.outgoingRelationsFor("ISS9").map((relation) => relation.toId)).toEqual(["US1"]);
		expect(store.incomingRelationsFor("ISS9").map((relation) => relation.fromId)).toEqual(["INIT1"]);
		expect(store.selectedId.get()).toBeNull();
	});
});

describe("id-driven linked record sections", () => {
	it("groups linked records for an arbitrary id without using the selection", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", title: "Parent issue" });
		const subIssue = makeEntity({ id: "ISS2", kind: "issue", title: "Sub-issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, parentIssue, subIssue],
				initiatives: [makeBundle(initiative, { issues: [parentIssue, subIssue] })],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "INIT1", toId: "ISS1", type: "tracks" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: "ISS1", toId: "ISS2", type: "decomposes" }
				]
			})
		);

		const titles = store.linkedRecordSectionsFor("ISS1").map((section) => section.title);

		expect(titles).toContain("Sub-issues");
		expect(store.selectedId.get()).toBeNull();
	});
});

describe("id-driven detail meta", () => {
	it("builds meta naming the owning initiative for an arbitrary id without using the selection", () => {
		const initiative = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Status derivation" });
		const issue = makeEntity({ id: "ISS9", kind: "issue", status: "todo", title: "Wire detail" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, issue],
				initiatives: [makeBundle(initiative, { issues: [issue] })]
			})
		);

		const meta = new Map(store.detailMetaFor("ISS9"));

		expect(meta.get("Initiative")).toBe(`${store.shortRef(initiative)} Status derivation`);
		expect(meta.get("Status")).toBe("todo");
		expect(store.selectedId.get()).toBeNull();
	});
});

describe("id-driven initiative bundle", () => {
	it("resolves an initiative bundle for an arbitrary initiative id without using the selection", () => {
		const firstInitiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const secondInitiative = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Status derivation" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [firstInitiative, secondInitiative],
				initiatives: [makeBundle(firstInitiative), makeBundle(secondInitiative)]
			})
		);

		const bundle = store.bundleForInitiativeId("INIT2");

		expect(bundle?.initiative.id).toBe("INIT2");
		expect(store.selectedInitiativeId.get()).toBeNull();
	});
});

describe("progressive initiative detail loading", () => {
	it("prefetches initiative tabs one at a time without duplicating a tab opened early", async () => {
		vi.useFakeTimers();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 1, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource) => {
			const path = String(resource);
			if (path.includes("/api/initiative-detail")) {
				return new Response(JSON.stringify({ initiative }), { status: 200 });
			}
			const tab = new URL(path, "http://localhost").searchParams.get("tab");
			return new Response(JSON.stringify({ records: [], relations: [], tab }), { status: 200 });
		});

		store.selectInitiative(initiative.id);
		await vi.advanceTimersByTimeAsync(0);
		store.setInitTab("adrs");
		await vi.advanceTimersByTimeAsync(0);
		expect(fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab")).length).toBe(1);

		for (let index = 0; index < 10; index += 1) {
			await vi.advanceTimersByTimeAsync(400);
		}

		const tabRequests = fetchMock.mock.calls
			.map(([resource]) => String(resource))
			.filter((path) => path.includes("/api/initiative-tab"));
		expect(new Set(tabRequests.map((path) => new URL(path, "http://localhost").searchParams.get("tab")))).toEqual(
			new Set(["issues", "plans", "prds", "adrs", "context", "userStories", "debt", "graph"])
		);
		expect(tabRequests.filter((path) => path.includes("tab=adrs"))).toHaveLength(1);
	});

	it("cancels remaining initiative tab prefetch when another initiative opens", async () => {
		vi.useFakeTimers();
		const first = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "First" });
		const second = makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Second" });
		const toSummary = (initiative: Entity) => ({ createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt });
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 2 },
			epics: [{ epic: { ...toSummary(first), id: "EPIC1", kind: "epic" }, initiatives: [first, second].map((initiative) => ({ completedIssueCount: 0, initiative: toSummary(initiative), issueCount: 0, userStoryCount: 0 })) }],
			kind: "available",
			project: { ...toSummary(first), id: "PROJ1", kind: "project" }
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource) => {
			const path = String(resource);
			const initiative = path.includes("INIT2") ? second : first;
			if (path.includes("/api/initiative-detail")) return new Response(JSON.stringify({ initiative }), { status: 200 });
			return new Response(JSON.stringify({ records: [], relations: [], tab: new URL(path, "http://localhost").searchParams.get("tab") }), { status: 200 });
		});

		store.selectInitiative(first.id);
		await vi.advanceTimersByTimeAsync(400);
		store.selectInitiative(second.id);
		await vi.advanceTimersByTimeAsync(4000);

		const firstTabRequests = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("initiative=INIT1&tab="));
		expect(firstTabRequests).toHaveLength(1);
	});

	it("does not duplicate a tab request while its background prefetch is pending", async () => {
		vi.useFakeTimers();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 1, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		let resolveIssues: (response: Response) => void;
		const issuesResponse = new Promise<Response>((resolve) => {
			resolveIssues = resolve;
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation((resource) => {
			const path = String(resource);
			if (path.includes("/api/initiative-detail")) return Promise.resolve(new Response(JSON.stringify({ initiative }), { status: 200 }));
			if (path.includes("tab=issues")) return issuesResponse;
			return Promise.resolve(new Response(JSON.stringify({ records: [], relations: [], tab: new URL(path, "http://localhost").searchParams.get("tab") }), { status: 200 }));
		});

		store.selectInitiative(initiative.id);
		await vi.advanceTimersByTimeAsync(400);
		store.setInitTab("issues");
		await vi.advanceTimersByTimeAsync(2000);

		let tabRequests = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab"));
		expect(tabRequests).toHaveLength(1);
		expect(String(tabRequests[0]?.[0])).toContain("tab=issues");

		resolveIssues!(new Response(JSON.stringify({ records: [], relations: [], tab: "issues" }), { status: 200 }));
		await vi.advanceTimersByTimeAsync(400);
		tabRequests = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab"));
		expect(tabRequests).toHaveLength(2);
		expect(String(tabRequests[1]?.[0])).toContain("tab=plans");
	});

	it("waits for initiative detail before it starts tab prefetch", async () => {
		vi.useFakeTimers();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		let resolveDetail: (response: Response) => void;
		const detailResponse = new Promise<Response>((resolve) => {
			resolveDetail = resolve;
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation((resource) => {
			const path = String(resource);
			if (path.includes("/api/initiative-detail")) return detailResponse;
			return Promise.resolve(new Response(JSON.stringify({ records: [], relations: [], tab: "issues" }), { status: 200 }));
		});

		store.selectInitiative(initiative.id);
		await vi.advanceTimersByTimeAsync(800);
		expect(fetchMock).toHaveBeenCalledTimes(1);

		resolveDetail!(new Response(JSON.stringify({ initiative }), { status: 200 }));
		await vi.advanceTimersByTimeAsync(400);
		const tabCalls = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab"));
		expect(tabCalls).toHaveLength(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/initiative-detail");
	});

	it("loads direct initiative routes in detail, active tab, then prefetch order", async () => {
		vi.useFakeTimers();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.connected = true;
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		let resolveDetail: (response: Response) => void;
		const detailResponse = new Promise<Response>((resolve) => {
			resolveDetail = resolve;
		});
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation((resource) => {
			const path = String(resource);
			if (path.includes("/api/initiative-detail")) return detailResponse;
			if (path.includes("/api/external-tracker/link")) {
				return Promise.resolve(new Response(JSON.stringify({ link: null }), { status: 200 }));
			}
			return Promise.resolve(new Response(JSON.stringify({ records: [], relations: [], tab: new URL(path, "http://localhost").searchParams.get("tab") }), { status: 200 }));
		});
		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=adrs");

		await store.onPopState();
		await vi.advanceTimersByTimeAsync(800);
		expect(fetchMock).toHaveBeenCalledTimes(1);

		resolveDetail!(new Response(JSON.stringify({ initiative }), { status: 200 }));
		await vi.advanceTimersByTimeAsync(0);
		const activeTabCalls = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab"));
		expect(activeTabCalls).toHaveLength(1);
		expect(String(activeTabCalls[0]?.[0])).toContain("tab=adrs");

		await vi.advanceTimersByTimeAsync(400);
		const allTabCalls = fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/initiative-tab"));
		expect(allTabCalls).toHaveLength(2);
		expect(String(allTabCalls[1]?.[0])).toContain("tab=issues");
	});

	it("loads only the selected initiative detail from a Project Summary rollup", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const initiativeSummary = {
			createdAt: initiative.createdAt,
			id: initiative.id,
			kind: initiative.kind,
			status: initiative.status,
			title: initiative.title,
			updatedAt: initiative.updatedAt
		};
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ initiative }), { status: 200 }));

		store.selectInitiative(initiative.id);
		await vi.waitFor(() => {
			expect(fetchMock).toHaveBeenCalledWith(
				expect.stringContaining("/api/initiative-detail?initiative=INIT1&tenant=demo"),
				expect.objectContaining({ cache: "no-store" })
			);
		});

		expect(fetchMock).not.toHaveBeenCalledWith(expect.stringContaining("/tabs/"), expect.anything());
	});

	it("loads an activated tab once and reuses its cached data", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const initiativeSummary = {
			createdAt: initiative.createdAt,
			id: initiative.id,
			kind: initiative.kind,
			status: initiative.status,
			title: initiative.title,
			updatedAt: initiative.updatedAt
		};
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ initiative }), { status: 200 }));

		store.selectInitiative(initiative.id);
		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
		fetchMock.mockResolvedValue(new Response(JSON.stringify({ records: [], relations: [], tab: "issues" }), { status: 200 }));

		store.setInitTab("issues");
		await vi.waitFor(() => {
			expect(fetchMock).toHaveBeenCalledWith(
				expect.stringContaining("/api/initiative-tab?initiative=INIT1&tab=issues&tenant=demo"),
			expect.objectContaining({ cache: "no-store" })
			);
		});
		store.setInitTab("overview");
		store.setInitTab("issues");

		expect(fetchMock).toHaveBeenCalledTimes(2);
	});

	it("retries a failed initiative detail request", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ initiative }), { status: 200 }));

		store.selectInitiative(initiative.id);
		await vi.waitFor(() => expect(store.initiativeDetails.get().get(initiative.id)?.error).toBe("Request failed for /api/initiative-detail?initiative=INIT1&tenant=demo&project=PROJ1"));

		await store.retryInitiativeDetail(initiative.id);

		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(store.initiativeDetailForId(initiative.id)).toEqual({ initiative });
	});

	it("clears the active initiative when its detail is unavailable", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 }));

		store.selectInitiative(initiative.id);

		await vi.waitFor(() => expect(store.selectedInitiativeId.get()).toBeNull());
		expect(store.activePage.get()).toBe("list");
	});
});

describe("progressive entity detail loading", () => {
	it("loads a selected entity through its scoped detail route", async () => {
		const entity = makeEntity({ id: "ISS1", title: "Scoped entity" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ entity }), { status: 200 }));

		store.selectEntity(entity.id);

		await vi.waitFor(() => {
			expect(fetchMock).toHaveBeenCalledWith(
				expect.stringContaining("/api/entity-detail?entity=ISS1&tenant=demo&project=PROJ1"),
				expect.objectContaining({ cache: "no-store" })
			);
			expect(store.entityForId(entity.id)).toEqual(entity);
		});
	});

	it("exposes local relations from a selected entity detail response", async () => {
		const entity = makeEntity({ id: "ISS1", title: "Scoped entity" });
		const parent = makeEntity({ id: "INIT1", kind: "initiative", title: "Scoped initiative" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({
			entity,
			incoming: [{ entity: parent, relationType: "tracks" }],
			outgoing: [],
			planEntries: []
		}), { status: 200 }));

		store.selectEntity(entity.id);

		await vi.waitFor(() => {
			expect(store.incomingRelationsFor(entity.id)).toEqual([
				{ createdAt: entity.createdAt, fromId: parent.id, toId: entity.id, type: "tracks" }
			]);
			expect(store.entityForId(parent.id)).toEqual({ ...parent, body: "", bodySource: "authored" });
		});
	});

	it("loads a Plan-entry page only when the Plan tab opens", async () => {
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Scoped Plan" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ entries: [], nextBefore: null, total: 0 }), { status: 200 }));

		store.requestEntityTab(plan.id, "plan");

		await vi.waitFor(() => {
			expect(fetchMock).toHaveBeenCalledWith(
				expect.stringContaining("/api/plan-entries?plan=PLAN1&tenant=demo"),
				expect.objectContaining({ cache: "no-store" })
			);
			expect(store.planEntriesFor(plan.id)).toEqual([]);
		});
	});

	it("appends the next Plan-entry page through its cursor", async () => {
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Scoped Plan" });
		const firstEntry = { body: "First", createdAt: "2026-01-01T00:00:00.000Z", id: "ENTRY1", planId: plan.id, reference: "PLAN_ENTRY_1", referencedEntityIds: [], role: "decision" as const, scopeDirection: null, supersededEntryIds: [], tombstone: false, updatedAt: "2026-01-01T00:00:00.000Z" };
		const secondEntry = { ...firstEntry, body: "Second", id: "ENTRY2", reference: "PLAN_ENTRY_2" };
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({ entries: [firstEntry], nextBefore: "cursor-1", total: 2 }), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ entries: [secondEntry], nextBefore: null, total: 2 }), { status: 200 }));

		store.requestEntityTab(plan.id, "plan");
		await vi.waitFor(() => expect(store.planEntriesFor(plan.id)).toEqual([firstEntry]));
		await store.loadMorePlanEntries(plan.id);

		expect(fetchMock).toHaveBeenCalledWith(
			expect.stringContaining("/api/plan-entries?plan=PLAN1&before=cursor-1&tenant=demo"),
			expect.objectContaining({ cache: "no-store" })
		);
		expect(store.planEntriesFor(plan.id)).toEqual([firstEntry, secondEntry]);
	});

	it("preserves comment authors when it appends an older comment page", async () => {
		const firstUser = { authenticationSubject: "ada", displayName: "Ada", id: "USER1", updatedAt: "2026-01-02T00:00:00.000Z" };
		const secondUser = { authenticationSubject: "ben", displayName: "Ben", id: "USER2", updatedAt: "2026-01-01T00:00:00.000Z" };
		const firstComment = { body: "Newer", contentHash: "hash-1", createdAt: "2026-01-02T00:00:00.000Z", createdBy: firstUser.id, id: "COMMENT1", issueId: "ISS1", reference: "COM_1", referencedIssueIds: [], revision: 1, tombstone: false, updatedAt: "2026-01-02T00:00:00.000Z", updatedBy: firstUser.id };
		const secondComment = { ...firstComment, body: "Older", createdAt: "2026-01-01T00:00:00.000Z", createdBy: secondUser.id, id: "COMMENT2", reference: "COM_2", updatedAt: "2026-01-01T00:00:00.000Z", updatedBy: secondUser.id };
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.issueCommentPages.set(new Map([[
			"ISS1",
			{ data: { comments: [firstComment], users: [firstUser], nextBefore: "cursor-1", total: 2 }, error: null, loading: false }
		]]));
		vi.spyOn(globalThis, "fetch").mockResolvedValue(new Response(JSON.stringify({ comments: [secondComment], users: [secondUser], nextBefore: null, total: 2 }), { status: 200 }));

		await store.loadMoreIssueComments("ISS1");

		expect(store.issueCommentPages.get().get("ISS1")?.data).toEqual(expect.objectContaining({
			comments: [firstComment, secondComment],
			users: [firstUser, secondUser]
		}));
	});

	it("builds the Plan projection from scoped entries without a snapshot", () => {
		const question = { body: "Which entries are current?", createdAt: "2026-01-01T00:00:00.000Z", id: "ENTRY1", planId: "PLAN1", reference: "PLAN_ENTRY_1", referencedEntityIds: [], role: "question" as const, scopeDirection: null, supersededEntryIds: [], tombstone: false, updatedAt: "2026-01-01T00:00:00.000Z" };
		const decision = { ...question, body: "Use scoped pages.", createdAt: "2026-01-02T00:00:00.000Z", id: "ENTRY2", reference: "PLAN_ENTRY_2", role: "decision" as const, supersededEntryIds: [question.id] };
		const store = new AgentLogbookStore();
		store.planEntryPages.set(new Map([[
			"PLAN1",
			{ data: { entries: [decision, question], nextBefore: null, total: 2 }, error: null, loading: false }
		]]));

		const projection = store.planProjectionFor("PLAN1");

		expect(store.snapshot.get()).toBeNull();
		expect(projection.history).toEqual([question, decision]);
		expect(projection.current.find((group) => group.key === "questions")?.entries).toEqual([]);
		expect(projection.current.find((group) => group.key === "decisions")?.entries).toEqual([decision]);
	});
});

describe("progressive project section loading", () => {
	it("projects initiative ADRs and Context terms from scoped section responses", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Payments" });
		const projectAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Project decision" });
		const initiativeAdr = makeEntity({ id: "ADR2", kind: "adr", title: "Initiative decision" });
		const sharedContext = {
			context: {
				createdAt: null,
				exists: true,
				key: "shared",
				scopeEntityId: null,
				scopeKind: "default" as const,
				scopeLabel: "Shared",
				summary: "Project language.",
				title: "Shared Context",
				updatedAt: null
			},
			terms: [{ avoid: [], createdAt: "", definition: "Canonical order.", term: "Order", updatedAt: "" }]
		};
		const initiativeContext = {
			context: {
				createdAt: null,
				exists: true,
				key: "INIT1",
				scopeEntityId: "INIT1",
				scopeKind: "initiative" as const,
				scopeLabel: "Payments",
				summary: "Payments language.",
				title: "Payments Context",
				updatedAt: null
			},
			terms: [{ avoid: [], createdAt: "", definition: "Payment-specific order.", term: "Order", updatedAt: "" }]
		};
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 0, initiatives: 0 },
			epics: [],
			kind: "available",
			project: { createdAt: initiative.createdAt, id: "PROJ1", kind: "project", status: "active", title: "Project", updatedAt: initiative.updatedAt }
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({
				initiativeAdrs: [{ adrs: [initiativeAdr], initiative }],
				projectAdrs: [projectAdr]
			}), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({
				duplicateTerms: ["Order"],
				initiatives: [initiativeContext],
				shared: sharedContext,
				terms: [{
					hasConflictingDefinitions: true,
					hasDuplicates: true,
					hasSharedSource: true,
					sources: [
						{ ...sharedContext.terms[0], contextKey: "shared", contextTitle: "Shared Context", scopeEntityId: null, scopeKind: "default", scopeLabel: "Shared" },
						{ ...initiativeContext.terms[0], contextKey: "INIT1", contextTitle: "Payments Context", scopeEntityId: "INIT1", scopeKind: "initiative", scopeLabel: "Payments" }
					],
					term: "Order"
				}]
			}), { status: 200 }));

		store.selectSection("adrs");
		await vi.waitFor(() => expect(store.adrRailEntries.get()).toEqual([
			{ adr: projectAdr, scope: "project", scopeLabel: "project decision" },
			{ adr: initiativeAdr, scope: "initiative", scopeLabel: "initiative Payments" }
		]));
		expect(store.snapshot.get()).toBeNull();

		store.selectSection("context");
		await vi.waitFor(() => expect(store.projectContextTerms.get()).toEqual([
			expect.objectContaining({
				hasConflictingDefinitions: true,
				hasDuplicates: true,
				sources: [expect.objectContaining({ scopeLabel: "Shared" }), expect.objectContaining({ scopeLabel: "Payments" })],
				term: "Order"
			})
		]));
		expect(fetchMock).toHaveBeenCalledTimes(2);
	});

	it("loads project ADRs only when the ADR section opens", async () => {
		const adr = makeEntity({ id: "ADR1", kind: "adr", title: "Scoped ADR" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 0, initiatives: 0 },
			epics: [],
			kind: "available",
			project: { createdAt: adr.createdAt, id: "PROJ1", kind: "project", status: "active", title: "Project", updatedAt: adr.updatedAt }
		});
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValue(new Response(JSON.stringify({ initiativeAdrs: [], projectAdrs: [adr] }), { status: 200 }));

		expect(fetchMock).not.toHaveBeenCalled();
		store.selectSection("adrs");

		await vi.waitFor(() => {
			expect(fetchMock).toHaveBeenCalledWith(
				expect.stringContaining("/api/project-adrs?tenant=demo"),
				expect.objectContaining({ cache: "no-store" })
			);
			expect(store.projectAdrs.get()).toEqual([adr]);
		});
	});

	it("loads debt, context, and graph data only when their sections open", async () => {
		const debt = makeEntity({ id: "DEBT1", kind: "debt", title: "Scoped debt" });
		const context = {
			context: {
				createdAt: null,
				exists: true,
				key: "shared",
				scopeEntityId: null,
				scopeKind: "default" as const,
				scopeLabel: "Shared",
				summary: "Scoped context",
				title: "Shared context",
				updatedAt: null
			},
			terms: []
		};
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({ records: [debt], relations: [] }), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ duplicateTerms: [], initiatives: [], shared: context, terms: [] }), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ records: [debt], relations: [] }), { status: 200 }));

		store.selectSection("debt");
		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining("/api/project-debt?tenant=demo"), expect.anything()));
		store.selectSection("context");
		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining("/api/project-context?tenant=demo"), expect.anything()));
		store.selectSection("graph");
		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining("/api/project-graph?tenant=demo"), expect.anything()));
	});
});

describe("browser detail routes", () => {
	afterEach(() => {
		window.location.hash = "";
	});

	it("retains a Plan-entry target during direct hash navigation", async () => {
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Search plan" });
		const store = new AgentLogbookStore();
		const planEntry = {
			body: "Define result routes.",
			createdAt: "2026-01-01T00:00:00.000Z",
			id: "ENTRY1",
			planId: plan.id,
			reference: "PLAN_ENTRY_1",
			referencedEntityIds: [],
			role: "decision" as const,
			scopeDirection: null,
			supersededEntryIds: [],
			tombstone: false,
			updatedAt: "2026-01-01T00:00:00.000Z"
		};
		store.snapshot.set(makeSnapshot({ entities: [plan], planEntries: [planEntry] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		window.location.hash = "tenant=demo&project=PROJ1&entity=PLAN1&target=plan-entry&target-id=ENTRY1";
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot({ entities: [plan], planEntries: [planEntry] }) }), { status: 200 })
		);

		await store.onBrowserNavigation();

		expect(store.selectedId.get()).toBe("PLAN1");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&entity=PLAN1&target=plan-entry&target-id=ENTRY1");
		fetchMock.mockRestore();
	});

	it("falls back to a Plan when its target entry is unavailable", () => {
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Search plan" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [plan] }));
		window.location.hash = "tenant=demo&project=PROJ1&entity=PLAN1&target=plan-entry&target-id=ENTRY1";

		store.onHashChange();

		expect(store.selectedId.get()).toBe("PLAN1");
		expect(store.selectedNestedTarget.get()).toBeNull();
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=entity&entity=PLAN1");
	});

	it("opens a Plan-entry target in its Plan", () => {
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Search plan" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [plan] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		store.openSearchTarget({ type: "plan-entry", planId: "PLAN1", entryId: "ENTRY1" });

		expect(store.selectedId.get()).toBe("PLAN1");
		expect(store.selectedNestedTarget.get()).toEqual({ id: "ENTRY1", type: "plan-entry" });
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=entity&entity=PLAN1&target=plan-entry&target-id=ENTRY1");
	});

	it("opens an entity target without nested route data", () => {
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Search result" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [issue] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		store.openSearchTarget({ type: "entity", entityId: issue.id });

		expect(store.selectedId.get()).toBe(issue.id);
		expect(store.selectedNestedTarget.get()).toBeNull();
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=entity&entity=ISS1");
	});

	it("loads the result project before opening an entity target", async () => {
		const issue = makeEntity({ id: "ISS2", kind: "issue", title: "Other project result" });
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot({ entities: [issue] }) }), { status: 200 })
		);

		await store.openSearchTarget({ type: "entity", entityId: issue.id }, "PROJ2");

		expect(store.selectedProjectId.get()).toBe("PROJ2");
		expect(store.selectedId.get()).toBe(issue.id);
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ2&page=entity&entity=ISS2");
		fetchMock.mockRestore();
	});

	it("keeps global search open when the result project is unavailable", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.activeSection.set("context");
		store.globalSearchOpen.set(true);
		store.globalSearchQuery.set("other project result");
		store.globalSearchResponse.set({ results: [], state: "available" });
		const fetchMock = vi.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({
				kind: "available",
				project: makeEntity({ id: "PROJ1", kind: "project", title: "Current project" }),
				epics: [],
				counts: { completedInitiatives: 0, epics: 0, initiatives: 0 }
			}), { status: 200 }));

		await expect(store.openSearchTarget({ type: "entity", entityId: "ISS2" }, "PROJ2")).resolves.toBe(false);

		expect(store.selectedProjectId.get()).toBe("PROJ1");
		expect(store.activeSection.get()).toBe("context");
		expect(store.globalSearchOpen.get()).toBe(true);
		expect(store.globalSearchQuery.get()).toBe("other project result");
		expect(store.globalSearchResponse.get()).toEqual({ results: [], state: "available" });
		fetchMock.mockRestore();
	});

	it("opens an issue-comment target in its issue", () => {
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Search discussion" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [issue] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		store.openSearchTarget({ type: "issue-comment", issueId: "ISS1", commentId: "COMMENT1" });

		expect(store.selectedId.get()).toBe("ISS1");
		expect(store.selectedNestedTarget.get()).toEqual({ id: "COMMENT1", type: "issue-comment" });
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=entity&entity=ISS1&target=issue-comment&target-id=COMMENT1");
	});

	it("opens a context-term target in its scoped context", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ initiatives: [makeBundle(initiative)] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		store.openSearchTarget({ type: "context-term", scopeRef: "INIT1", term: "Search document" });

		expect(store.activeSection.get()).toBe("context");
		expect(store.contextTab.get()).toBe("initiatives");
		expect(store.selectedContextInitiativeId.get()).toBe("INIT1");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=project&section=context&target=context-term&target-id=Search%20document&target-scope=INIT1");
	});

	it("loads scoped context before completing context-term search navigation", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const shared = makeSnapshot().contexts.shared;
		const scoped = {
			context: {
				createdAt: null,
				exists: true,
				key: initiative.id,
				scopeEntityId: initiative.id,
				scopeKind: "initiative" as const,
				scopeLabel: initiative.title,
				summary: "Search terminology.",
				title: "Search context",
				updatedAt: null
			},
			terms: [{ avoid: [], createdAt: "", definition: "Visible debt records.", term: "debt graph visibility", updatedAt: "" }]
		};
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ duplicateTerms: [], initiatives: [scoped], shared, terms: [] }), { status: 200 })
		);

		await store.openSearchTarget({ type: "context-term", scopeRef: initiative.id, term: "debt graph visibility" });

		expect(fetchMock).toHaveBeenCalledWith(expect.stringContaining("/api/project-context?tenant=demo"), expect.anything());
		expect(store.getContextForInitiative(initiative.id)).toEqual(scoped);
	});

	it("clears a nested target when navigating to another initiative", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Search plan" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, plan], initiatives: [makeBundle(initiative)] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.openSearchTarget({ type: "plan-entry", planId: plan.id, entryId: "ENTRY1" });

		store.selectInitiative(initiative.id);

		expect(store.selectedNestedTarget.get()).toBeNull();
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=overview");
	});

	it("clears a nested target when closing its owner detail", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const plan = makeEntity({ id: "PLAN1", kind: "plan", title: "Search plan" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, plan], initiatives: [makeBundle(initiative, { entities: [initiative, plan] })] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.openSearchTarget({ type: "plan-entry", planId: plan.id, entryId: "ENTRY1" });

		store.closeEntity();

		expect(store.selectedNestedTarget.get()).toBeNull();
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=overview");
	});

	it("writes shortrefs and tenant slugs to the URL hash and resolves both shortrefs and legacy UUIDs on read", () => {
		const project = makeEntity({ id: "11111111-1111-1111-1111-111111111111", kind: "project", shortReference: "PROJ_AAA111", title: "Alpha" });
		const initiative = makeEntity({ id: "22222222-2222-2222-2222-222222222222", kind: "initiative", shortReference: "INIT_BBB222", status: "active", title: "Search work" });
		const plan = makeEntity({ id: "33333333-3333-3333-3333-333333333333", kind: "plan", shortReference: "PLAN_CCC333", title: "Search plan" });
		const store = new AgentLogbookStore();
		store.accessibleTenants.set({
			currentTenantId: "44444444-4444-4444-4444-444444444444",
			personalTenantId: "44444444-4444-4444-4444-444444444444",
			tenants: [{ id: "44444444-4444-4444-4444-444444444444", slug: "personal-7k3m9q", displayName: "Ada", kind: "personal", role: "admin" }]
		});
		store.projectDiscovery.set({
			kind: "available",
			projects: [{ project, epicCount: 0, initiativeCount: 1, completedInitiativeCount: 0, groupId: null }],
			groups: []
		});
		store.snapshot.set(makeSnapshot({
			entities: [project, initiative, plan],
			initiatives: [makeBundle(initiative, { entities: [initiative, plan] })],
			planEntries: [{
				id: "55555555-5555-5555-5555-555555555555",
				reference: "PLAN_ENTRY_555",
				shortReference: "PLAN_ENTRY_DDD444",
				planId: plan.id,
				role: "decision",
				body: "Use shortrefs",
				scopeDirection: null,
				referencedIssueIds: [],
				tombstone: false,
				revision: 1,
				contentHash: "h",
				createdAt: "2026-01-01T00:00:00Z",
				updatedAt: "2026-01-01T00:00:00Z",
				author: "ada"
			}]
		}));
		store.selectedTenant.set("44444444-4444-4444-4444-444444444444");
		store.selectedProjectId.set(project.id);

		store.openSearchTarget({ type: "plan-entry", planId: plan.id, entryId: "55555555-5555-5555-5555-555555555555" });
		expect(window.location.hash).toBe("#tenant=personal-7k3m9q&project=PROJ_AAA111&page=entity&entity=PLAN_CCC333&target=plan-entry&target-id=PLAN_ENTRY_DDD444");

		store.selectInitiative(initiative.id);
		expect(window.location.hash).toBe("#tenant=personal-7k3m9q&project=PROJ_AAA111&page=initiative&initiative=INIT_BBB222&tab=overview");

		// Reading a shortref URL resolves back to internal UUIDs.
		window.location.hash = "tenant=personal-7k3m9q&project=PROJ_AAA111&page=entity&entity=PLAN_CCC333&target=plan-entry&target-id=PLAN_ENTRY_DDD444";
		const resolvedFromShort = (store as unknown as { normalizeRoute(route: unknown): { tenantId: string; projectId: string; entityId: string; target: { id: string } | null }; readRoute(): unknown }).normalizeRoute(
			(store as unknown as { readRoute(): unknown }).readRoute()
		);
		expect(resolvedFromShort.tenantId).toBe("44444444-4444-4444-4444-444444444444");
		expect(resolvedFromShort.projectId).toBe(project.id);
		expect(resolvedFromShort.entityId).toBe(plan.id);
		expect(resolvedFromShort.target?.id).toBe("55555555-5555-5555-5555-555555555555");

		// Reading a legacy UUID URL still resolves to internal UUIDs.
		window.location.hash = `tenant=44444444-4444-4444-4444-444444444444&project=${project.id}&page=entity&entity=${plan.id}&target=plan-entry&target-id=55555555-5555-5555-5555-555555555555`;
		const resolvedFromUuid = (store as unknown as { normalizeRoute(route: unknown): { tenantId: string; projectId: string; entityId: string; target: { id: string } | null }; readRoute(): unknown }).normalizeRoute(
			(store as unknown as { readRoute(): unknown }).readRoute()
		);
		expect(resolvedFromUuid.tenantId).toBe("44444444-4444-4444-4444-444444444444");
		expect(resolvedFromUuid.projectId).toBe(project.id);
		expect(resolvedFromUuid.entityId).toBe(plan.id);
		expect(resolvedFromUuid.target?.id).toBe("55555555-5555-5555-5555-555555555555");
	});

	it("returns through record navigation before closing to the initiative", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Source story" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", title: "Parent issue" });
		const childIssue = makeEntity({ id: "ISS2", kind: "issue", title: "Child issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({
			entities: [initiative, story, parentIssue, childIssue],
			initiatives: [makeBundle(initiative, { issues: [parentIssue, childIssue], userStories: [story] })]
		}));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectEntity(story.id);
		store.selectEntityFromRecord(parentIssue.id);
		store.selectEntityFromRecord(childIssue.id);

		expect(store.entityBackTarget.get()?.id).toBe(parentIssue.id);
		store.closeEntity();
		expect(store.selectedId.get()).toBe(parentIssue.id);
		expect(store.entityBackTarget.get()?.id).toBe(story.id);

		store.closeEntity();
		expect(store.selectedId.get()).toBe(story.id);
		expect(store.entityBackTarget.get()).toBeNull();

		store.closeEntity();
		expect(store.selectedId.get()).toBeNull();
		expect(store.selectedInitiativeId.get()).toBe(initiative.id);
	});

	it("keeps the current view until the opened record has loaded, then switches in one step", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Slow issue" });
		let resolveDetail!: (response: Response) => void;
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			if (String(input).startsWith("/api/entity-detail")) return new Promise<Response>((resolve) => { resolveDetail = resolve; });
			return new Response(JSON.stringify({ items: [] }));
		});
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, issue], initiatives: [makeBundle(initiative, { issues: [issue] })] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectInitiative(initiative.id);

		const opening = store.openEntity(issue.id);
		await vi.waitFor(() => expect(resolveDetail).toBeDefined());

		expect(store.navigationPending.get()).toBe(true);
		expect(store.activePage.get()).toBe("initiative");
		expect(store.selectedInitiativeId.get()).toBe(initiative.id);
		expect(store.selectedId.get()).toBeNull();

		resolveDetail(new Response(JSON.stringify({ entity: issue, relations: [] })));
		await opening;

		expect(store.navigationPending.get()).toBe(false);
		expect(store.activePage.get()).toBe("entity");
		expect(store.selectedId.get()).toBe(issue.id);
	});

	it("lets the newest click win when an older one still loads", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const first = makeEntity({ id: "ISS1", kind: "issue", title: "First" });
		const second = makeEntity({ id: "ISS2", kind: "issue", title: "Second" });
		const resolvers = new Map<string, (response: Response) => void>();
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = String(input);
			if (url.startsWith("/api/entity-detail")) {
				const id = new URL(url, "http://x").searchParams.get("entity")!;
				return new Promise<Response>((resolve) => resolvers.set(id, resolve));
			}
			return new Response(JSON.stringify({ items: [] }));
		});
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, first, second], initiatives: [makeBundle(initiative, { issues: [first, second] })] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectInitiative(initiative.id);

		const older = store.openEntity(first.id);
		await vi.waitFor(() => expect(resolvers.has(first.id)).toBe(true));
		const newer = store.openEntity(second.id);
		await vi.waitFor(() => expect(resolvers.has(second.id)).toBe(true));
		resolvers.get(second.id)!(new Response(JSON.stringify({ entity: second, relations: [] })));
		await newer;
		resolvers.get(first.id)!(new Response(JSON.stringify({ entity: first, relations: [] })));
		await older;

		expect(store.selectedId.get()).toBe(second.id);
	});

	it("returns to the initiative it was opened from when the record is not in a loaded bundle", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", title: "Lazy issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, issue], initiatives: [makeBundle(initiative)] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectInitiative(initiative.id);
		store.selectEntity(issue.id);

		store.closeEntity();

		expect(store.activePage.get()).toBe("initiative");
		expect(store.selectedInitiativeId.get()).toBe(initiative.id);
		expect(store.selectedId.get()).toBeNull();
	});

	it("restores a scoped context-term target from a direct hash route", () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Search work" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({
			contexts: {
				initiatives: [{
					context: {
						createdAt: null,
						exists: true,
						key: initiative.id,
						scopeEntityId: initiative.id,
						scopeKind: "initiative",
						scopeLabel: initiative.title,
						summary: "Search terms.",
						title: "Search Context",
						updatedAt: null
					},
					terms: [{ avoid: [], createdAt: "", definition: "A search projection.", term: "Search document", updatedAt: "" }]
				}],
				shared: {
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
				}
			},
			initiatives: [makeBundle(initiative)]
		}));
		window.location.hash = "tenant=demo&project=PROJ1&section=context&target=context-term&target-id=Search%20document&target-scope=INIT1";

		store.onHashChange();

		expect(store.activeSection.get()).toBe("context");
		expect(store.contextTab.get()).toBe("initiatives");
		expect(store.selectedContextInitiativeId.get()).toBe("INIT1");
	});

	it("removes legacy cascade state after direct hash navigation", async () => {
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [makeEntity({ id: "ISS18" })] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		window.location.hash = "tenant=demo&project=PROJ1&entity=ISS18&cascade=INIT4~ISS18";
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot({ entities: [makeEntity({ id: "ISS18" })] }) }), { status: 200 })
		);

		await store.onBrowserNavigation();

		expect(store.selectedId.get()).toBe("ISS18");
		expect(store.cascadePath.get()).toEqual([]);
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=entity&entity=ISS18");
		fetchMock.mockRestore();
	});

	it("restores initiative and entity panels from browser navigation without changing the route", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Open record" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, issue], initiatives: [makeBundle(initiative, { issues: [issue] })] }));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=issues");

		await store.onPopState();
		expect(store.selectedInitiativeId.get()).toBe("INIT1");
		expect(store.selectedId.get()).toBeNull();
		expect(store.initTab.get()).toBe("issues");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=issues");

		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&entity=ISS1");
		await store.onPopState();

		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.selectedId.get()).toBe("ISS1");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&entity=ISS1");

		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&page=project");
		await store.onPopState();
		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.selectedId.get()).toBeNull();
		expect(store.activePage.get()).toBe("list");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=project");
	});

	it("keeps an explicit initiative route while asynchronous startup work begins", async () => {
		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&page=initiative&initiative=INIT1&tab=adrs");
		const store = new AgentLogbookStore();
		const fetchMock = vi.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({ availableTenants: [{ displayName: "Demo", id: "demo" }], currentTenant: "demo", dbPath: "/tmp/agent-logbook.db" }), { status: 200 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 }))
			.mockReturnValue(new Promise<Response>(() => {}));

		store.connect();

		expect(store.activePage.get()).toBe("initiative");
		expect(store.selectedInitiativeId.get()).toBe("INIT1");
		expect(store.initTab.get()).toBe("adrs");
		await vi.waitFor(() => expect(fetchMock.mock.calls.some(([resource]) => String(resource).includes("/api/project-summary"))).toBe(true));
		expect(store.activePage.get()).toBe("initiative");
		expect(store.selectedInitiativeId.get()).toBe("INIT1");
		expect(store.initTab.get()).toBe("adrs");
		store.disconnect();
	});

	it("restores main menu sections from browser history", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		store.selectSection("adrs");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=project&section=adrs");

		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1&section=graph");
		await store.onPopState();
		expect(store.activeSection.get()).toBe("graph");

		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1");
		await store.onPopState();
		expect(store.activeSection.get()).toBe("initiatives");
	});
});

describe("tenant and project route scope", () => {
	afterEach(() => {
		window.history.replaceState({}, "", "/");
		window.localStorage.clear();
		setActiveTenant(null);
		resetThemeEngineForTest();
	});

	it("persists the chosen tenant in URL and localStorage, restores it on reload, and sends x-agent-logbook-tenant", async () => {
		const accessibleTenants = (requested: string | null) => ({
			isInstanceAdmin: true,
			personalTenantId: "default",
			currentTenantId: requested === "work" ? "work" : "default",
			tenants: [
				{ displayName: "default", id: "default", kind: "personal", role: "admin", slug: "default", status: "active" },
				{ displayName: "work", id: "work", kind: "shared", role: "admin", slug: "work", status: "active" }
			]
		});
		const store = new AgentLogbookStore();
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			if (url.startsWith("/api/tenants")) {
				return new Response(JSON.stringify(accessibleTenants(new Headers(init?.headers).get(TENANT_HEADER_NAME))), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 });
		});

		await (store as unknown as { bootstrap(): Promise<void> }).bootstrap();
		expect(store.selectedTenant.get()).toBe("default");
		expect(store.hasMultipleTenants.get()).toBe(true);
		// /api/tenants is fetched without x-agent-logbook-tenant when no tenant is selected yet.
		expect(new Headers(fetchMock.mock.calls[0]?.[1]?.headers).get(TENANT_HEADER_NAME)).toBeNull();
		// /api/projects sends x-agent-logbook-tenant: default.
		expect(new Headers(fetchMock.mock.calls[1]?.[1]?.headers).get(TENANT_HEADER_NAME)).toBe("default");

		fetchMock.mockClear();
		await store.selectTenant("work");
		expect(store.selectedTenant.get()).toBe("work");
		expect(window.location.hash).toBe("#tenant=work");
		expect(window.localStorage.getItem(SELECTED_TENANT_STORAGE_KEY)).toBe("work");
		expect(new Headers(fetchMock.mock.calls[0]?.[1]?.headers).get(TENANT_HEADER_NAME)).toBe("work");

		// Simulate a reload at root URL (no hash): localStorage restores "work".
		window.history.replaceState({}, "", "/");
		fetchMock.mockClear();
		const reloadedStore = new AgentLogbookStore();
		await (reloadedStore as unknown as { bootstrap(): Promise<void> }).bootstrap();
		expect(reloadedStore.selectedTenant.get()).toBe("work");
		expect(window.location.hash).toBe("#tenant=work");
		expect(new Headers(fetchMock.mock.calls[1]?.[1]?.headers).get(TENANT_HEADER_NAME)).toBe("work");

		// Theme client also sends x-agent-logbook-tenant for the active tenant.
		fetchMock.mockClear();
		fetchMock.mockResolvedValueOnce(new Response(JSON.stringify({ id: "t1", name: "Default", baseMode: "light", tokens: {} }), { status: 200 }));
		const themeClient = createLogbookThemeApiClient({ fetch: fetchMock as unknown as typeof fetch, getSession: () => undefined });
		await themeClient.getActiveTheme();
		expect(new Headers(fetchMock.mock.calls[0]?.[1]?.headers).get(TENANT_HEADER_NAME)).toBe("work");

		fetchMock.mockRestore();
	});

	it("falls back to currentTenant when localStorage holds a removed tenant", async () => {
		window.localStorage.setItem(SELECTED_TENANT_STORAGE_KEY, "removed-tenant");
		window.history.replaceState({}, "", "/");
		const store = new AgentLogbookStore();
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			if (String(input).startsWith("site-config.json")) {
				return new Response(
					JSON.stringify({ availableTenants: [{ displayName: "default", id: "default" }], currentTenant: "default", dbPath: "" }),
					{ status: 200 }
				);
			}
			return new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 });
		});

		await (store as unknown as { bootstrap(): Promise<void> }).bootstrap();
		expect(store.selectedTenant.get()).toBe("default");
		expect(window.location.hash).toBe("#tenant=default");
		expect(window.localStorage.getItem(SELECTED_TENANT_STORAGE_KEY)).toBe("default");
		fetchMock.mockRestore();
	});

	it("loads the active theme for the URL hash tenant on direct load, on fallback bootstrap, and on Back/Forward across tenants", async () => {
		const multiTenantConfig = {
			availableTenants: [
				{ displayName: "default", id: "default" },
				{ displayName: "work", id: "work" }
			],
			currentTenant: "default",
			dbPath: ""
		};
		const themeTenantHeaders: Array<string | null> = [];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			if (url.startsWith("site-config.json")) {
				return new Response(JSON.stringify(multiTenantConfig), { status: 200 });
			}
			if (url.startsWith("/api/themes/active")) {
				themeTenantHeaders.push(new Headers(init?.headers).get(TENANT_HEADER_NAME));
				return new Response(JSON.stringify({ id: "t1", name: "Default", slug: "default", baseMode: "dark", isSystem: true, isActive: true, tokens: {}, backgroundMode: "none", backgroundImageId: null, backgroundImageUrl: null, canvasScriptId: null, canvasScriptName: null, canvasScriptSource: null, canvasScriptParams: {}, backgroundOpacity: 0.85, backgroundBlurPx: 0, surfaceOpacity: 0.86, surfaceBlurPx: 14 }), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 });
		});

		// 1. Direct #tenant=work load while localStorage holds "default".
		window.localStorage.setItem(SELECTED_TENANT_STORAGE_KEY, "default");
		window.history.replaceState({}, "", "/#tenant=work");
		initializeLogbookTheme({
			apiClient: createLogbookThemeApiClient({ fetch: fetchMock as unknown as typeof fetch, getSession: () => undefined })
		});
		await vi.waitFor(() => expect(themeTenantHeaders).toEqual(["work"]));

		const store = new AgentLogbookStore();
		await (store as unknown as { bootstrap(): Promise<void> }).bootstrap();
		expect(store.selectedTenant.get()).toBe("work");
		expect(themeTenantHeaders).toEqual(["work"]);

		// 2. Browser Back/Forward across tenants (#tenant=work -> #tenant=default).
		window.history.replaceState({}, "", "/#tenant=default");
		await store.onPopState();
		await vi.waitFor(() => expect(themeTenantHeaders).toEqual(["work", "default"]));

		// 3. Fallback during bootstrap when localStorage holds a removed tenant and URL has no #tenant.
		themeTenantHeaders.length = 0;
		setActiveTenant(null);
		window.history.replaceState({}, "", "/");
		window.localStorage.setItem(SELECTED_TENANT_STORAGE_KEY, "removed-tenant");
		const fallbackStore = new AgentLogbookStore();
		await (fallbackStore as unknown as { bootstrap(): Promise<void> }).bootstrap();
		await vi.waitFor(() => expect(themeTenantHeaders).toEqual(["default"]));

		fetchMock.mockRestore();
	});

	it("hydrates the selected project name after opening a project hash link", async () => {
		const store = new AgentLogbookStore();
		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						isInstanceAdmin: true,
						personalTenantId: "demo",
						currentTenantId: "demo",
						tenants: [{ displayName: "Demo", id: "demo", kind: "personal", role: "admin", slug: "demo", status: "active" }]
					}),
					{ status: 200 }
				)
			)
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						kind: "available",
						projects: [{ completedInitiativeCount: 0, epicCount: 0, initiativeCount: 0, project: makeEntity({ id: "PROJ1", kind: "project", title: "Console Viewer" }) }]
					}),
					{ status: 200 }
				)
			)
			.mockResolvedValueOnce(new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot() }), { status: 200 }));

		await (store as unknown as { bootstrap(): Promise<void> }).bootstrap();

		expect(store.selectedProjectDisplayName.get()).toBe("Console Viewer");
		fetchMock.mockRestore();
	});

	it("opens a project from Project Summary without requesting a snapshot", async () => {
		const store = new AgentLogbookStore();
		const project = makeEntity({ id: "PROJ1", kind: "project", title: "Console Viewer" });
		const epic = makeEntity({ id: "EPIC1", kind: "epic", title: "Platform work" });
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Progressive loading" });
		window.history.replaceState({}, "", "#tenant=demo&project=PROJ1");
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						isInstanceAdmin: true,
						personalTenantId: "demo",
						currentTenantId: "demo",
						tenants: [{ displayName: "Demo", id: "demo", kind: "personal", role: "admin", slug: "demo", status: "active" }]
					}),
					{ status: 200 }
				)
			)
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						kind: "available",
						projects: [{ completedInitiativeCount: 0, epicCount: 1, initiativeCount: 1, project }]
					}),
					{ status: 200 }
				)
			)
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						kind: "available",
						project,
						epics: [{ epic, initiatives: [{ initiative, issueCount: 2, completedIssueCount: 1, userStoryCount: 1 }] }],
						counts: { epics: 1, initiatives: 1, completedInitiatives: 0 }
					}),
					{ status: 200 }
				)
			);

		await (store as unknown as { bootstrap(): Promise<void> }).bootstrap();

		expect(store.projectSummary.get()).toEqual(expect.objectContaining({ project }));
		expect(store.projectSummaryEpicGroups.get()).toEqual(expect.arrayContaining([
			expect.objectContaining({ epic: expect.objectContaining({ id: epic.id }) })
		]));
		const resourcePaths = fetchMock.mock.calls.map(([resource]) => String(resource));
		expect(resourcePaths.some((resourcePath) => resourcePath.startsWith("/api/project-summary?tenant=demo&project=PROJ1&ts="))).toBe(true);
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/snapshot"))).toBe(false);
		fetchMock.mockRestore();
	});

	it("refreshes only the active entity for a matching scoped live update", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		const cachedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Cached decision" });
		const refreshedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Refreshed decision" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ADR1");
		store.entityDetails.set(new Map([[
			"ADR1",
			{ detail: { entity: cachedAdr, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ADR1"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.entityDetails.get().get("ADR1")).toEqual(expect.objectContaining({
			detail: expect.objectContaining({ entity: cachedAdr }),
			loading: true
		}));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/entity-detail?entity=ADR1&tenant=demo");
		expect(String(fetchMock.mock.calls[0]?.[0])).not.toContain("/api/project-summary");

		resolveRefresh!(new Response(JSON.stringify({ entity: refreshedAdr, incoming: [], outgoing: [], planEntries: [] }), { status: 200 }));
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.detail?.entity.title).toBe("Refreshed decision"));
	});

	it("marks an inactive entity cache stale and reloads it when opened", async () => {
		const store = new AgentLogbookStore();
		const cachedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Cached decision" });
		const refreshedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Refreshed decision" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.entityDetails.set(new Map([[
			"ADR1",
			{ detail: { entity: cachedAdr, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ entity: refreshedAdr, incoming: [], outgoing: [], planEntries: [] }), { status: 200 })
		);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ADR1"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(fetchMock).not.toHaveBeenCalled();
		expect(store.entityDetails.get().get("ADR1")).toEqual(expect.objectContaining({ stale: true }));

		store.selectEntity("ADR1");
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.detail?.entity.title).toBe("Refreshed decision"));
		expect(fetchMock).toHaveBeenCalledTimes(1);
	});

	it("retries a stale entity refresh after a failed reopen", async () => {
		const store = new AgentLogbookStore();
		const cachedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Cached decision" });
		const refreshedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Refreshed decision" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.entityDetails.set(new Map([[
			"ADR1",
			{ detail: { entity: cachedAdr, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ entity: refreshedAdr, incoming: [], outgoing: [], planEntries: [] }), { status: 200 }));

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ADR1"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		store.selectEntity("ADR1");
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.error).not.toBeNull());
		expect(store.entityDetails.get().get("ADR1")).toEqual(expect.objectContaining({
			detail: expect.objectContaining({ entity: cachedAdr }),
			stale: true
		}));

		store.selectEntity("ADR1");
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.detail?.entity.title).toBe("Refreshed decision"));
		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(store.entityDetails.get().get("ADR1")).toEqual(expect.objectContaining({ error: null }));
		expect(store.entityDetails.get().get("ADR1")).not.toHaveProperty("stale");
	});

	it("keeps a live stale marker when an in-flight entity refresh fails", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		const cachedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Cached decision" });
		const refreshedAdr = makeEntity({ id: "ADR1", kind: "adr", title: "Refreshed decision" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.entityDetails.set(new Map([[
			"ADR1",
			{ detail: { entity: cachedAdr, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockReturnValueOnce(refreshResponse)
			.mockResolvedValueOnce(new Response(JSON.stringify({ entity: refreshedAdr, incoming: [], outgoing: [], planEntries: [] }), { status: 200 }));

		void store.retryEntityDetail("ADR1");
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.loading).toBe(true));
		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ADR1"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));
		resolveRefresh!(new Response(null, { status: 500 }));

		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.error).not.toBeNull());
		expect(store.entityDetails.get().get("ADR1")).toEqual(expect.objectContaining({ stale: true }));

		store.selectEntity("ADR1");
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.detail?.entity.title).toBe("Refreshed decision"));
		expect(fetchMock).toHaveBeenCalledTimes(2);
	});

	it("retries a stale initiative detail refresh after a failed reopen", async () => {
		const store = new AgentLogbookStore();
		const cachedInitiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Cached initiative" });
		const refreshedInitiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Refreshed initiative" });
		const initiativeSummary = { createdAt: cachedInitiative.createdAt, id: cachedInitiative.id, kind: cachedInitiative.kind, status: cachedInitiative.status, title: cachedInitiative.title, updatedAt: cachedInitiative.updatedAt };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		store.initiativeDetails.set(new Map([[
			"INIT1",
			{ detail: { initiative: cachedInitiative }, error: null, loading: false, stale: true }
		]]));
		let detailAttempt = 0;
		vi.spyOn(globalThis, "fetch").mockImplementation((resource) => {
			const path = String(resource);
			if (path.includes("/api/initiative-detail")) {
				detailAttempt += 1;
				return Promise.resolve(detailAttempt === 1
					? new Response(null, { status: 500 })
					: new Response(JSON.stringify({ initiative: refreshedInitiative }), { status: 200 }));
			}
			return Promise.resolve(new Response(JSON.stringify({ link: null }), { status: 200 }));
		});

		store.selectInitiative("INIT1");
		await vi.waitFor(() => expect(store.initiativeDetails.get().get("INIT1")?.error).not.toBeNull());
		expect(store.initiativeDetails.get().get("INIT1")).toEqual(expect.objectContaining({
			detail: { initiative: cachedInitiative },
			stale: true
		}));

		store.selectInitiative("INIT1");
		await vi.waitFor(() => expect(store.initiativeDetailForId("INIT1")?.initiative.title).toBe("Refreshed initiative"));
		expect(detailAttempt).toBe(2);
		expect(store.initiativeDetails.get().get("INIT1")).not.toHaveProperty("stale");
	});

	it("retries a stale initiative tab refresh after a failed reopen", async () => {
		const store = new AgentLogbookStore();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", title: "Initiative" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedInitiativeId.set("INIT1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project" }
		});
		store.initiativeTabs.set(new Map([[
			"INIT1:issues",
			{ data: { records: [], relations: [], tab: "issues" }, error: null, loading: false, stale: true }
		]]));
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify({ records: [makeEntity({ id: "ISS1" })], relations: [], tab: "issues" }), { status: 200 }));

		store.setInitTab("issues");
		await vi.waitFor(() => expect(store.initiativeTabs.get().get("INIT1:issues")?.error).not.toBeNull());
		expect(store.initiativeTabs.get().get("INIT1:issues")).toEqual(expect.objectContaining({ stale: true }));

		store.setInitTab("overview");
		store.setInitTab("issues");
		await vi.waitFor(() => expect(store.initiativeTabs.get().get("INIT1:issues")?.data?.records).toHaveLength(1));
		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(store.initiativeTabs.get().get("INIT1:issues")).not.toHaveProperty("stale");
	});

	it.each([
		{
			cache: (store: AgentLogbookStore) => store.projectAdrsCache.get(),
			data: { initiativeAdrs: [], projectAdrs: [makeEntity({ id: "ADR1", kind: "adr" })] },
			name: "ADR",
			open: (store: AgentLogbookStore) => store.selectSection("adrs"),
			seed: (store: AgentLogbookStore, data: unknown) => store.projectAdrsCache.set({ data: data as never, error: null, loading: false, stale: true })
		},
		{
			cache: (store: AgentLogbookStore) => store.projectContextCache.get(),
			data: { duplicateTerms: [], initiatives: [], shared: makeSnapshot().contexts.shared, terms: [] },
			name: "Context",
			open: (store: AgentLogbookStore) => store.selectSection("context"),
			seed: (store: AgentLogbookStore, data: unknown) => store.projectContextCache.set({ data: data as never, error: null, loading: false, stale: true })
		},
		{
			cache: (store: AgentLogbookStore) => store.projectDebtCache.get(),
			data: { records: [makeEntity({ id: "DEBT1", kind: "debt" })], relations: [] },
			name: "record",
			open: (store: AgentLogbookStore) => store.selectSection("debt"),
			seed: (store: AgentLogbookStore, data: unknown) => store.projectDebtCache.set({ data: data as never, error: null, loading: false, stale: true })
		}
	])("retries a stale project $name cache refresh after a failed reopen", async ({ cache, data, open, seed }) => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 0, initiatives: 0 },
			epics: [],
			kind: "available",
			project: { createdAt: "2026-01-01T00:00:00.000Z", id: "PROJ1", kind: "project", status: "active", title: "Project", updatedAt: "2026-01-02T00:00:00.000Z" }
		});
		seed(store, data);
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(null, { status: 500 }))
			.mockResolvedValueOnce(new Response(JSON.stringify(data), { status: 200 }));

		open(store);
		await vi.waitFor(() => expect(cache(store).error).not.toBeNull());
		expect(cache(store)).toEqual(expect.objectContaining({ data, stale: true }));

		open(store);
		await vi.waitFor(() => expect(cache(store)).not.toHaveProperty("stale"));
		expect(fetchMock).toHaveBeenCalledTimes(2);
		expect(cache(store).error).toBeNull();
	});

	it("retries stale Plan-entry and issue-comment page refreshes after failure", async () => {
		const store = new AgentLogbookStore();
		const issue = makeEntity({ id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.entityDetails.set(new Map([[
			"ISS1",
			{ detail: { entity: issue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		store.planEntryPages.set(new Map([[
			"PLAN1",
			{ data: { entries: [], nextBefore: null, total: 0 }, error: null, loading: false, stale: true }
		]]));
		store.issueCommentPages.set(new Map([[
			"ISS1",
			{ data: { comments: [], nextBefore: null, total: 0, users: [] }, error: null, loading: false, stale: true }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource) => {
			const path = String(resource);
			const failedBefore = fetchMock.mock.calls.slice(0, -1).some(([previousResource]) => String(previousResource).split("&ts=")[0] === path.split("&ts=")[0]);
			if (!failedBefore) {
				return new Response(null, { status: 500 });
			}
			return new Response(JSON.stringify(path.includes("plan-entries")
				? { entries: [], nextBefore: null, total: 0 }
				: { comments: [], nextBefore: null, total: 0 }), { status: 200 });
		});

		store.requestEntityTab("PLAN1", "plan");
		store.selectEntity("ISS1");
		await vi.waitFor(() => {
			expect(store.planEntryPages.get().get("PLAN1")?.error).not.toBeNull();
			expect(store.issueCommentPages.get().get("ISS1")?.error).not.toBeNull();
		});
		expect(store.planEntryPages.get().get("PLAN1")).toEqual(expect.objectContaining({ stale: true }));
		expect(store.issueCommentPages.get().get("ISS1")).toEqual(expect.objectContaining({ stale: true }));

		store.requestEntityTab("PLAN1", "plan");
		store.selectEntity("ISS1");
		await vi.waitFor(() => {
			expect(store.planEntryPages.get().get("PLAN1")).not.toHaveProperty("stale");
			expect(store.issueCommentPages.get().get("ISS1")).not.toHaveProperty("stale");
		});
		expect(fetchMock).toHaveBeenCalledTimes(4);
		expect(store.planEntryPages.get().get("PLAN1")?.error).toBeNull();
		expect(store.issueCommentPages.get().get("ISS1")?.error).toBeNull();
	});

	it("refreshes the active initiative tab and marks its inactive tabs stale", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedInitiativeId.set("INIT1");
		store.initTab.set("issues");
		store.initiativeTabs.set(new Map([
			["INIT1:issues", { data: { tab: "issues", records: [], relations: [] }, error: null, loading: false }],
			["INIT1:graph", { data: { tab: "graph", records: [], relations: [] }, error: null, loading: false }]
		]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ISS1"],
				affectedEntityKinds: ["issue"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.initiativeTabs.get().get("INIT1:issues")).toEqual(expect.objectContaining({
			data: expect.objectContaining({ tab: "issues" }),
			loading: true
		}));
		expect(store.initiativeTabs.get().get("INIT1:graph")).toEqual(expect.objectContaining({ stale: true }));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/initiative-tab?initiative=INIT1&tab=issues");

		resolveRefresh!(new Response(JSON.stringify({ tab: "issues", records: [], relations: [] }), { status: 200 }));
		await vi.waitFor(() => expect(store.initiativeTabs.get().get("INIT1:issues")?.loading).toBe(false));
	});

	it("refreshes comments for the active issue after a scoped comment update", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.issueCommentPages.set(new Map([[
			"ISS1",
			{ data: { comments: [], nextBefore: null, total: 0, users: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ISS1"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "issue-comment",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.issueCommentPages.get().get("ISS1")).toEqual(expect.objectContaining({
			data: expect.objectContaining({ total: 0 }),
			loading: true
		}));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/issue-comments?issue=ISS1");

		resolveRefresh!(new Response(JSON.stringify({ comments: [], nextBefore: null, total: 0 }), { status: 200 }));
		await vi.waitFor(() => expect(store.issueCommentPages.get().get("ISS1")?.loading).toBe(false));
	});

	it("refreshes Plan entries for the active Plan after a scoped entry update", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("PLAN1");
		store.planEntryPages.set(new Map([[
			"PLAN1",
			{ data: { entries: [], nextBefore: null, total: 0 }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["PLAN1"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "plan-entry",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.planEntryPages.get().get("PLAN1")).toEqual(expect.objectContaining({
			data: expect.objectContaining({ total: 0 }),
			loading: true
		}));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/plan-entries?plan=PLAN1");

		resolveRefresh!(new Response(JSON.stringify({ entries: [], nextBefore: null, total: 0 }), { status: 200 }));
		await vi.waitFor(() => expect(store.planEntryPages.get().get("PLAN1")?.loading).toBe(false));
	});

	it("refreshes the active project Context and keeps its cached content visible", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		const cachedContext = makeSnapshot().contexts.shared;
		const cachedContextSection = { duplicateTerms: [], initiatives: [], shared: cachedContext, terms: [] };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.activeSection.set("context");
		store.projectContextCache.set({ data: cachedContextSection, error: null, loading: false });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: [],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "context",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.projectContextCache.get()).toEqual(expect.objectContaining({ data: cachedContextSection, loading: true }));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-context?tenant=demo");

		resolveRefresh!(new Response(JSON.stringify(cachedContextSection), { status: 200 }));
		await vi.waitFor(() => expect(store.projectContextCache.get().loading).toBe(false));
	});

	it("applies a local change immediately and ignores its matching live event", async () => {
		const store = new AgentLogbookStore();
		const adr = makeEntity({ id: "ADR1", kind: "adr" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ADR1");
		store.entityDetails.set(new Map([[
			"ADR1",
			{ detail: { entity: adr, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ entity: adr, incoming: [], outgoing: [], planEntries: [] }), { status: 200 })
		);
		const event = {
			affectedEntityIds: ["ADR1"],
			affectedInitiativeIds: [],
			at: "2026-08-31T00:00:00.000Z",
			category: "entity",
			correlationId: "write-1",
			projectId: "PROJ1",
			type: "snapshot-changed"
		} as const;

		(store as unknown as { applyLocalProjectChange(event: object): void }).applyLocalProjectChange(event);
		await vi.waitFor(() => expect(store.entityDetails.get().get("ADR1")?.loading).toBe(false));
		expect(fetchMock).toHaveBeenCalledTimes(1);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", { data: JSON.stringify(event) }));
		await Promise.resolve();

		expect(fetchMock).toHaveBeenCalledTimes(1);
	});

	it("registers a site mutation before an early matching event and refreshes once", async () => {
		const store = new AgentLogbookStore();
		const originalIssue = makeEntity({ body: "Before", id: "ISS1", kind: "issue" });
		const updatedIssue = makeEntity({ body: "After", id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set(originalIssue.id);
		store.entityDetails.set(new Map([[
			originalIssue.id,
			{ detail: { entity: originalIssue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		(store as unknown as { connectEvents(): void }).connectEvents();
		let mutationEvent: object | null = null;
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource, init) => {
			const resourcePath = String(resource);
			if (resourcePath.includes("/api/project-mutation")) {
				const request = JSON.parse(String(init?.body)) as { correlationId: string };
				mutationEvent = {
					affectedEntityIds: [originalIssue.id],
					affectedEntityKinds: ["issue"],
					affectedInitiativeIds: ["INIT1"],
					at: "2026-08-31T00:00:00.000Z",
					category: "entity",
					correlationId: request.correlationId,
					projectId: "PROJ1",
					type: "snapshot-changed"
				};
				store.events?.onmessage?.(new MessageEvent("message", { data: JSON.stringify(mutationEvent) }));
				return new Response(JSON.stringify({ event: mutationEvent, result: { entity: updatedIssue } }), { status: 200 });
			}
			return new Response(JSON.stringify({ entity: updatedIssue, incoming: [], outgoing: [], planEntries: [] }), { status: 200 });
		});

		const result = await store.mutateProject<{ entity: Entity }>("updateEntity", {
			body: updatedIssue.body,
			entityId: updatedIssue.id,
			expectedContentHash: "hash",
			expectedRevision: 1
		});
		await vi.waitFor(() => expect(store.entityDetails.get().get(updatedIssue.id)?.loading).toBe(false));

		expect(result.entity).toEqual(updatedIssue);
		expect(fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/project-mutation"))).toHaveLength(1);
		expect(fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/entity-detail"))).toHaveLength(1);

		store.events?.onmessage?.(new MessageEvent("message", { data: JSON.stringify(mutationEvent) }));
		await Promise.resolve();
		expect(fetchMock.mock.calls.filter(([resource]) => String(resource).includes("/api/entity-detail"))).toHaveLength(1);
	});

	it("refreshes the active project ADR section for an ADR change", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		const cachedAdr = makeEntity({ id: "ADR1", kind: "adr" });
		const cachedAdrSection = { initiativeAdrs: [], projectAdrs: [cachedAdr] };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.activeSection.set("adrs");
		store.projectAdrsCache.set({ data: cachedAdrSection, error: null, loading: false });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ADR2"],
				affectedEntityKinds: ["adr"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.projectAdrsCache.get()).toEqual(expect.objectContaining({ data: cachedAdrSection, loading: true }));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-adrs?tenant=demo");

		resolveRefresh!(new Response(JSON.stringify(cachedAdrSection), { status: 200 }));
		await vi.waitFor(() => expect(store.projectAdrsCache.get().loading).toBe(false));
	});

	it("refreshes the active project debt section for a debt change", async () => {
		const store = new AgentLogbookStore();
		const cachedData = { records: [makeEntity({ id: "DEBT1", kind: "debt" })], relations: [] };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.activeSection.set("debt");
		store.projectDebtCache.set({ data: cachedData, error: null, loading: false });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify(cachedData), { status: 200 })
		);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["DEBT2"],
				affectedEntityKinds: ["debt"],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.projectDebtCache.get().loading).toBe(false));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-debt?tenant=demo");
	});

	it("refreshes the active project graph after a relation change", async () => {
		const store = new AgentLogbookStore();
		const cachedData = { records: [], relations: [] };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.activeSection.set("graph");
		store.projectGraphCache.set({ data: cachedData, error: null, loading: false });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify(cachedData), { status: 200 })
		);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["INIT1", "ISS1"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "relation",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.projectGraphCache.get().loading).toBe(false));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-graph?tenant=demo");
	});

	it("refreshes active initiative detail without loading its tabs", async () => {
		let resolveRefresh: (response: Response) => void;
		const refreshResponse = new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		});
		const store = new AgentLogbookStore();
		const cachedInitiative = makeEntity({ id: "INIT1", kind: "initiative", body: "Cached body" });
		const refreshedInitiative = makeEntity({ id: "INIT1", kind: "initiative", body: "Refreshed body" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedInitiativeId.set("INIT1");
		store.initTab.set("overview");
		store.initiativeDetails.set(new Map([[
			"INIT1",
			{ detail: { initiative: cachedInitiative }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(refreshResponse);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["INIT1"],
				affectedEntityKinds: ["initiative"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		expect(store.initiativeDetails.get().get("INIT1")).toEqual(expect.objectContaining({
			detail: { initiative: cachedInitiative },
			loading: true
		}));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/initiative-detail?initiative=INIT1");
		expect(String(fetchMock.mock.calls[0]?.[0])).not.toContain("/api/initiative-tab");

		resolveRefresh!(new Response(JSON.stringify({ initiative: refreshedInitiative }), { status: 200 }));
		await vi.waitFor(() => expect(store.initiativeDetails.get().get("INIT1")?.detail?.initiative.body).toBe("Refreshed body"));
	});

	it("refreshes only Project Summary for a bulk change", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const projectSummary = {
			kind: "available" as const,
			project: makeEntity({ id: "PROJ1", kind: "project" }),
			epics: [],
			counts: { completedInitiatives: 0, epics: 0, initiatives: 0 }
		};
		store.projectSummary.set(projectSummary);
		store.selectedInitiativeId.set("INIT1");
		store.initTab.set("issues");
		store.initiativeTabs.set(new Map([[
			"INIT1:issues",
			{ data: { tab: "issues", records: [], relations: [] }, error: null, loading: false }
		]]));
		const refreshedSummary = { ...projectSummary, counts: { completedInitiatives: 0, epics: 0, initiatives: 1 } };
		const fetchMock = vi.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 }))
			.mockResolvedValue(new Response(JSON.stringify(refreshedSummary), { status: 200 }));

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ISS1"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "bulk",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-summary?tenant=demo&project=PROJ1");
		await vi.waitFor(() => expect(store.syncLabel.get()).toBe("refresh failed"));
		expect(store.errorMessage.get()).toBe("Selected project is unavailable.");
		expect(store.projectSummary.get()).toBe(projectSummary);
		expect(store.initiativeTabs.get().get("INIT1:issues")?.loading).toBe(false);

		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				at: "2026-08-31T00:00:01.000Z",
				category: "bulk",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.projectSummary.get()).toEqual(refreshedSummary));
		expect(store.errorMessage.get()).toBeNull();
		expect(store.syncLabel.get()).toBe("listening");
	});

	it("ignores a background Project Summary response after project selection changes", async () => {
		const store = new AgentLogbookStore();
		const projectASummary = {
			kind: "available" as const,
			project: makeEntity({ id: "PROJ1", kind: "project" }),
			epics: [],
			counts: { completedInitiatives: 0, epics: 0, initiatives: 1 }
		};
		const projectBSummary = {
			kind: "available" as const,
			project: makeEntity({ id: "PROJ2", kind: "project" }),
			epics: [],
			counts: { completedInitiatives: 0, epics: 0, initiatives: 2 }
		};
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectSummary.set(projectASummary);
		let resolveRefresh: (response: Response) => void;
		const fetchMock = vi.spyOn(globalThis, "fetch").mockReturnValue(new Promise<Response>((resolve) => {
			resolveRefresh = resolve;
		}));

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				at: "2026-08-31T00:00:00.000Z",
				category: "bulk",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1));
		store.selectedProjectId.set("PROJ2");
		store.projectSummary.set(projectBSummary);
		const response = new Response(JSON.stringify(projectASummary), { status: 200 });
		const jsonSpy = vi.spyOn(response, "json");
		resolveRefresh!(response);

		await vi.waitFor(() => expect(jsonSpy).toHaveBeenCalledTimes(1));
		await jsonSpy.mock.results[0]!.value;
		await Promise.resolve();
		await Promise.resolve();
		expect(store.projectSummary.get()).toBe(projectBSummary);
		expect(store.errorMessage.get()).toBeNull();
	});

	it("refreshes selected entity detail after a relation change", async () => {
		const store = new AgentLogbookStore();
		const issue = makeEntity({ id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.entityDetails.set(new Map([[
			"ISS1",
			{ detail: { entity: issue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ entity: issue, incoming: [], outgoing: [], planEntries: [] }), { status: 200 })
		);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["INIT1", "ISS1"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "relation",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.entityDetails.get().get("ISS1")?.loading).toBe(false));
		const resourcePaths = fetchMock.mock.calls.map(([resource]) => String(resource));
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/entity-detail?entity=ISS1"))).toBe(true);
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/project-summary"))).toBe(false);
	});

	it("reloads stale comments when a cached issue is opened", async () => {
		const store = new AgentLogbookStore();
		const issue = makeEntity({ id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.entityDetails.set(new Map([[
			"ISS1",
			{ detail: { entity: issue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		store.issueCommentPages.set(new Map([[
			"ISS1",
			{ data: { comments: [], nextBefore: null, total: 0, users: [] }, error: null, loading: false, stale: true }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ comments: [], nextBefore: null, total: 0 }), { status: 200 })
		);

		store.selectEntity("ISS1");

		await vi.waitFor(() => expect(store.issueCommentPages.get().get("ISS1")?.loading).toBe(false));
		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/issue-comments?issue=ISS1");
	});

	it("refreshes associated Project Summary rollups for an issue change", async () => {
		const store = new AgentLogbookStore();
		const issue = makeEntity({ id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.entityDetails.set(new Map([[
			"ISS1",
			{ detail: { entity: issue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource) => {
			const path = String(resource);
			if (path.includes("/api/project-summary")) {
				return new Response(JSON.stringify({ kind: "available", project: makeEntity({ id: "PROJ1", kind: "project" }), epics: [], counts: { epics: 0, initiatives: 0, completedInitiatives: 0 } }), { status: 200 });
			}
			if (path.includes("/api/issue-comments")) {
				return new Response(JSON.stringify({ comments: [], nextBefore: null, total: 0 }), { status: 200 });
			}
			return new Response(JSON.stringify({ entity: issue, incoming: [], outgoing: [], planEntries: [] }), { status: 200 });
		});

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["ISS1"],
				affectedEntityKinds: ["issue"],
				affectedInitiativeIds: ["INIT1"],
				affectsProjectSummary: true,
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.projectSummary.get()).toEqual(expect.objectContaining({ kind: "available" })));
		const resourcePaths = fetchMock.mock.calls.map(([resource]) => String(resource));
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/entity-detail?entity=ISS1"))).toBe(true);
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/project-summary"))).toBe(true);
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/initiative-tab"))).toBe(false);
	});

	it("refreshes Project Summary but not unrelated section caches for a contains change", async () => {
		const store = new AgentLogbookStore();
		const initiative = makeEntity({ id: "INIT1", kind: "initiative" });
		const cachedAdrSection = { initiativeAdrs: [], projectAdrs: [makeEntity({ id: "ADR1", kind: "adr" })] };
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.projectAdrsCache.set({ data: cachedAdrSection, error: null, loading: false });
		store.initiativeDetails.set(new Map([[
			initiative.id,
			{ detail: { initiative }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({
				counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
				epics: [],
				kind: "available",
				project: makeEntity({ id: "PROJ1", kind: "project" })
			}), { status: 200 })
		);

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["EPIC1", initiative.id],
				affectedInitiativeIds: [initiative.id],
				affectsProjectSummary: true,
				at: "2026-08-31T00:00:00.000Z",
				category: "relation",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledOnce());
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/project-summary?tenant=demo&project=PROJ1");
		expect(store.projectAdrsCache.get()).toEqual({ data: cachedAdrSection, error: null, loading: false });
	});

	it("refreshes the selected issue detail for a Plan-entry linkage event", async () => {
		const store = new AgentLogbookStore();
		const issue = makeEntity({ id: "ISS1", kind: "issue" });
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.entityDetails.set(new Map([[
			"ISS1",
			{ detail: { entity: issue, incoming: [], outgoing: [], planEntries: [] }, error: null, loading: false }
		]]));
		store.planEntryPages.set(new Map([[
			"PLAN1",
			{ data: { entries: [], nextBefore: null, total: 0 }, error: null, loading: false }
		]]));
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (resource) => {
			if (String(resource).includes("/api/issue-comments")) {
				return new Response(JSON.stringify({ comments: [], nextBefore: null, total: 0 }), { status: 200 });
			}
			return new Response(JSON.stringify({ entity: issue, incoming: [], outgoing: [], planEntries: [] }), { status: 200 });
		});

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: ["PLAN1", "ISS1"],
				affectedEntityKinds: ["plan", "issue"],
				affectedInitiativeIds: ["INIT1"],
				at: "2026-08-31T00:00:00.000Z",
				category: "plan-entry",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => expect(store.entityDetails.get().get("ISS1")?.loading).toBe(false));
		expect(store.planEntryPages.get().get("PLAN1")).toEqual(expect.objectContaining({ stale: true }));
		const resourcePaths = fetchMock.mock.calls.map(([resource]) => String(resource));
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/entity-detail?entity=ISS1"))).toBe(true);
		expect(resourcePaths.some((resourcePath) => resourcePath.includes("/api/plan-entries?plan=ISS1"))).toBe(false);
	});

	it("does not lose pending local correlations during a burst of writes", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 })
		);

		for (let index = 0; index < 101; index += 1) {
			store.applyLocalProjectChange({
				affectedEntityIds: [],
				affectedInitiativeIds: [],
				at: "2026-08-31T00:00:00.000Z",
				category: "entity",
				correlationId: `write-${index}`,
				projectId: "OTHER_PROJECT",
				type: "snapshot-changed"
			});
		}

		(store as unknown as { connectEvents(): void }).connectEvents();
		store.events?.onmessage?.(new MessageEvent("message", {
			data: JSON.stringify({
				at: "2026-08-31T00:00:00.000Z",
				category: "unknown",
				correlationId: "write-0",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));
		await Promise.resolve();

		expect(fetchMock).not.toHaveBeenCalled();
	});

	it("records the default tenant chooser route during startup", async () => {
		window.history.replaceState({}, "", "/");
		const store = new AgentLogbookStore();
		const fetchMock = vi
			.spyOn(globalThis, "fetch")
			.mockResolvedValueOnce(
				new Response(
					JSON.stringify({
						isInstanceAdmin: true,
						personalTenantId: "demo",
						currentTenantId: "demo",
						tenants: [{ displayName: "Demo", id: "demo", kind: "personal", role: "admin", slug: "demo", status: "active" }]
					}),
					{ status: 200 }
				)
			)
			.mockResolvedValueOnce(new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 }));

		store.connect();
		await vi.waitFor(() => expect(window.location.hash).toBe("#tenant=demo"));

		store.disconnect();
		fetchMock.mockRestore();
	});

	it("opens tenant-only hash links in project chooser scope", () => {
		const store = new AgentLogbookStore();
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.entityBackStack.set(["US1"]);
		window.location.hash = "tenant=demo";

		store.onHashChange();

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(store.selectedId.get()).toBeNull();
		expect(store.entityBackStack.get()).toEqual([]);
		expect(window.location.hash).toBe("#tenant=demo");
	});

	it("preserves tenant and project while removing unavailable detail route keys", () => {
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [makeEntity({ id: "ISS1" })] }));
		window.location.hash = "tenant=demo&project=PROJ1&entity=ISS2&initiative=INIT2&cascade=INIT2~ISS2";

		store.onHashChange();

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedProjectId.get()).toBe("PROJ1");
		expect(store.selectedId.get()).toBeNull();
		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.cascadePath.get()).toEqual([]);
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ1&page=project");
	});

	it("migrates legacy tenant query links and existing detail hashes into the shared hash route", () => {
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [makeEntity({ id: "ISS1" })] }));
		window.history.replaceState({}, "", "?tenant=demo#entity=ISS1");

		store.onHashChange();

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedId.get()).toBe("ISS1");
		expect(window.location.search).toBe("");
		expect(window.location.hash).toBe("#tenant=demo&entity=ISS1");
	});

	it("clears project and all detail when the viewer chooses another tenant", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.globalSearchCapability.set({ state: "available" });
		store.globalSearchQuery.set("search");
		store.globalSearchResponse.set({ results: [], state: "available" });
		store.selectedId.set("ISS1");
		store.selectedInitiativeId.set("INIT1");
		store.cascadePath.set(["INIT1", "ISS1"]);
		store.reRootTrail.set([["INIT1", "ISS1"]]);
		store.entityBackStack.set(["US1"]);
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", projects: [] }), { status: 200 })
		);

		await store.selectTenant("content-hub");

		expect(store.selectedTenant.get()).toBe("content-hub");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(store.selectedId.get()).toBeNull();
		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.cascadePath.get()).toEqual([]);
		expect(store.reRootTrail.get()).toEqual([]);
		expect(store.entityBackStack.get()).toEqual([]);
		expect(store.globalSearchCapability.get()).toBeNull();
		expect(store.globalSearchQuery.get()).toBe("");
		expect(store.globalSearchResponse.get()).toBeNull();
		expect(store.activeSection.get()).toBe("initiatives");
		expect(window.location.hash).toBe("#tenant=content-hub");
		fetchMock.mockRestore();
	});

	it("loads an explicitly selected project after clearing previous detail", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.globalSearchCapability.set({ state: "available" });
		store.globalSearchQuery.set("search");
		store.globalSearchResponse.set({ results: [], state: "available" });
		store.selectedId.set("ISS1");
		store.selectedInitiativeId.set("INIT1");
		store.cascadePath.set(["INIT1", "ISS1"]);
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot() }), { status: 200 })
		);

		await store.selectProject("PROJ2");

		expect(store.selectedProjectId.get()).toBe("PROJ2");
		expect(store.selectedId.get()).toBeNull();
		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.cascadePath.get()).toEqual([]);
		expect(store.globalSearchCapability.get()).toBeNull();
		expect(store.globalSearchQuery.get()).toBe("");
		expect(store.globalSearchResponse.get()).toBeNull();
		expect(store.activeSection.get()).toBe("initiatives");
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ2&page=project");
		fetchMock.mockRestore();
	});

	it("retains the tenant chooser when an explicitly selected project is unavailable", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 })
		);

		await store.selectProject("PROJ404");

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedProjectId.get()).toBeNull();
		expect(store.syncLabel.get()).toBe("project unavailable");
		expect(window.location.hash).toBe("#tenant=demo");
		fetchMock.mockRestore();
	});

	it("reloads a project hash navigation and restores its selected entity", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		store.selectedInitiativeId.set("INIT1");
		store.cascadePath.set(["INIT1", "ISS1"]);
		window.location.hash = "tenant=demo&project=PROJ2&entity=ISS2";
		const issue = makeEntity({ id: "ISS2", kind: "issue", status: "todo", title: "Restored issue" });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot({ entities: [issue] }) }), { status: 200 })
		);

		await store.onBrowserNavigation();

		expect(store.selectedTenant.get()).toBe("demo");
		expect(store.selectedProjectId.get()).toBe("PROJ2");
		expect(store.selectedId.get()).toBe("ISS2");
		expect(store.selectedInitiativeId.get()).toBeNull();
		expect(store.cascadePath.get()).toEqual([]);
		expect(window.location.hash).toBe("#tenant=demo&project=PROJ2&entity=ISS2");
		fetchMock.mockRestore();
	});

	it("reloads tenant and project scope when browser history changes", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedId.set("ISS1");
		window.location.hash = "tenant=content-hub&project=PROJ2";
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ kind: "available", snapshot: makeSnapshot() }), { status: 200 })
		);

		await store.onPopState();

		expect(store.selectedTenant.get()).toBe("content-hub");
		expect(store.selectedProjectId.get()).toBe("PROJ2");
		expect(store.selectedId.get()).toBeNull();
		expect(window.location.hash).toBe("#tenant=content-hub&project=PROJ2");
		fetchMock.mockRestore();
	});

	it("keeps an unavailable tenant in route state until the viewer chooses a replacement", () => {
		const store = new AgentLogbookStore();
		store.config.set({
			availableTenants: [{ displayName: "Demo", id: "demo" }],
			currentTenant: "demo",
			dbPath: "/tmp/agent-logbook.db"
		});
		window.location.hash = "tenant=missing";

		store.onHashChange();

		expect(store.selectedTenant.get()).toBe("missing");
		expect(store.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["demo", "missing"]);
		expect(window.location.hash).toBe("#tenant=missing");
	});
});

describe("epic section state", () => {
	it("keeps collapse state per selected project while a newly selected project starts expanded", () => {
		const store = new AgentLogbookStore();
		store.selectedProjectId.set("PROJ1");

		expect(store.isEpicExpanded("EPIC1")).toBe(true);
		store.toggleEpicExpanded("EPIC1");
		expect(store.isEpicExpanded("EPIC1")).toBe(false);

		store.selectedProjectId.set("PROJ2");
		expect(store.isEpicExpanded("EPIC1")).toBe(true);
		store.toggleEpicExpanded("EPIC2");
		expect(store.isEpicExpanded("EPIC2")).toBe(false);

		store.selectedProjectId.set("PROJ1");
		expect(store.isEpicExpanded("EPIC1")).toBe(false);
		expect(store.isEpicExpanded("EPIC2")).toBe(true);
	});
});

describe("deep-leaf ancestry derivation", () => {
	function makeRelation(fromId: string, type: string, toId: string): Relation {
		return { createdAt: "2026-01-01T00:00:00.000Z", fromId, toId, type };
	}

	it("derives initiative -> PRD -> story -> issue for an issue that fixes one story", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const prd = makeEntity({ id: "PRD4", kind: "prd" });
		const story = makeEntity({ id: "US18", kind: "userStory" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, prd, story, issue],
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("INIT4", "tracks", "ISS18"),
					makeRelation("ISS18", "fixes", "US18")
				]
			})
		);

		expect(store.cascadePathForLeaf("ISS18")).toEqual(["INIT4", "PRD4", "US18", "ISS18"]);
	});

	it("derives initiative -> issue for an issue that fixes no story", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, issue],
				relations: [makeRelation("INIT4", "tracks", "ISS18")]
			})
		);

		expect(store.cascadePathForLeaf("ISS18")).toEqual(["INIT4", "ISS18"]);
	});

	it("derives a deterministic default branch when an issue fixes multiple stories", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const firstPrd = makeEntity({ id: "PRD4", kind: "prd" });
		const secondPrd = makeEntity({ id: "PRD5", kind: "prd" });
		const defaultStory = makeEntity({ id: "US18", kind: "userStory" });
		const otherStory = makeEntity({ id: "US20", kind: "userStory" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, firstPrd, secondPrd, defaultStory, otherStory, issue],
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("INIT4", "owns", "PRD5"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("PRD5", "creates", "US20"),
					makeRelation("INIT4", "tracks", "ISS18"),
					makeRelation("ISS18", "fixes", "US20"),
					makeRelation("ISS18", "fixes", "US18")
				]
			})
		);

		expect(store.cascadePathForLeaf("ISS18")).toEqual(["INIT4", "PRD4", "US18", "ISS18"]);
	});

	it("walks decomposes up to the root issue before taking the fixes hop for a sub-issue", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const prd = makeEntity({ id: "PRD4", kind: "prd" });
		const story = makeEntity({ id: "US18", kind: "userStory" });
		const rootIssue = makeEntity({ id: "ISS18", kind: "issue" });
		const midIssue = makeEntity({ id: "ISS30", kind: "issue" });
		const leafIssue = makeEntity({ id: "ISS31", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, prd, story, rootIssue, midIssue, leafIssue],
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("INIT4", "tracks", "ISS18"),
					makeRelation("ISS18", "fixes", "US18"),
					makeRelation("ISS18", "decomposes", "ISS30"),
					makeRelation("ISS30", "decomposes", "ISS31")
				]
			})
		);

		expect(store.cascadePathForLeaf("ISS31")).toEqual(["INIT4", "PRD4", "US18", "ISS18", "ISS30", "ISS31"]);
	});
});

describe("cascade column window capacity", () => {
	it("computes how many fixed-width columns fit in the available width", () => {
		const store = new AgentLogbookStore();

		expect(store.cascadeCapacityForWidth(1000)).toBe(2);
		expect(store.cascadeCapacityForWidth(1500)).toBe(3);
		expect(store.cascadeCapacityForWidth(496)).toBe(1);
		expect(store.cascadeCapacityForWidth(50)).toBe(1);
	});

	it("splits the lineage into a left breadcrumb and a window that always ends at the leaf", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const prd = makeEntity({ id: "PRD4", kind: "prd" });
		const story = makeEntity({ id: "US18", kind: "userStory" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, prd, story, issue] }));
		store.cascadePath.set(["INIT4", "PRD4", "US18", "ISS18"]);
		store.cascadeAvailableWidth.set(1000);

		const window = store.cascadeColumnWindow.get();

		expect(window.breadcrumb.map((entity) => entity.id)).toEqual(["INIT4", "PRD4"]);
		expect(window.columns.map((entity) => entity.id)).toEqual(["US18", "ISS18"]);
	});

	it("restores a breadcrumb ancestor into the window while keeping the leaf visible", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const prd = makeEntity({ id: "PRD4", kind: "prd" });
		const story = makeEntity({ id: "US18", kind: "userStory" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, prd, story, issue] }));
		store.cascadePath.set(["INIT4", "PRD4", "US18", "ISS18"]);
		store.cascadeAvailableWidth.set(1000);

		store.restoreAncestor("PRD4");

		const window = store.cascadeColumnWindow.get();
		expect(window.breadcrumb.map((entity) => entity.id)).toEqual(["INIT4"]);
		expect(window.columns.map((entity) => entity.id)).toEqual(["PRD4", "US18", "ISS18"]);
	});

	it("truncates the path to a clicked ancestor so that crumb becomes the leaf and deeper columns drop", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const prd = makeEntity({ id: "PRD4", kind: "prd" });
		const story = makeEntity({ id: "US18", kind: "userStory" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, prd, story, issue] }));
		store.cascadePath.set(["INIT4", "PRD4", "US18", "ISS18"]);
		store.cascadeAvailableWidth.set(1000);

		store.truncateCascadeTo("PRD4");

		expect(store.cascadePath.get()).toEqual(["INIT4", "PRD4"]);
		const window = store.cascadeColumnWindow.get();
		expect(window.breadcrumb).toEqual([]);
		expect(window.columns.map((entity) => entity.id)).toEqual(["INIT4", "PRD4"]);
	});

	it("ignores truncation to the leaf or an unknown id", () => {
		const initiative = makeEntity({ id: "INIT4", kind: "initiative", status: "active" });
		const issue = makeEntity({ id: "ISS18", kind: "issue" });
		const store = new AgentLogbookStore();
		store.snapshot.set(makeSnapshot({ entities: [initiative, issue] }));
		store.cascadePath.set(["INIT4", "ISS18"]);

		store.truncateCascadeTo("ISS18");
		expect(store.cascadePath.get()).toEqual(["INIT4", "ISS18"]);

		store.truncateCascadeTo("NOPE");
		expect(store.cascadePath.get()).toEqual(["INIT4", "ISS18"]);
	});
});

describe("cascade hop connectors", () => {
	function makeRelation(fromId: string, type: string, toId: string): Relation {
		return { createdAt: "2026-01-01T00:00:00.000Z", fromId, toId, type };
	}

	it("names the relation joining each adjacent pair in the lineage", () => {
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("ISS18", "fixes", "US18"),
					makeRelation("INIT4", "tracks", "ISS18"),
					makeRelation("ISS18", "decomposes", "ISS30")
				]
			})
		);

		expect(store.cascadeHopRelation("INIT4", "PRD4")).toBe("owns");
		expect(store.cascadeHopRelation("PRD4", "US18")).toBe("creates");
		expect(store.cascadeHopRelation("US18", "ISS18")).toBe("fixes");
		expect(store.cascadeHopRelation("INIT4", "ISS18")).toBe("tracks");
		expect(store.cascadeHopRelation("ISS18", "ISS30")).toBe("decomposes");
	});
});

describe("cascade branch selector", () => {
	afterEach(() => {
		window.location.hash = "";
	});

	function makeRelation(fromId: string, type: string, toId: string): Relation {
		return { createdAt: "2026-01-01T00:00:00.000Z", fromId, toId, type };
	}

	function makeBranchingStore(): AgentLogbookStore {
		const entities = [
			makeEntity({ id: "INIT4", kind: "initiative", status: "active", title: "Lineage column navigation" }),
			makeEntity({ id: "INIT2", kind: "initiative", status: "active", title: "Other initiative" }),
			makeEntity({ id: "PRD4", kind: "prd", title: "Console PRD" }),
			makeEntity({ id: "PRD2", kind: "prd", title: "Other PRD" }),
			makeEntity({ id: "US18", kind: "userStory", title: "Drill the lineage" }),
			makeEntity({ id: "US40", kind: "userStory", title: "Other story" }),
			makeEntity({ id: "ISS18", kind: "issue", title: "Cascade skeleton" })
		];
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities,
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("INIT2", "owns", "PRD2"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("PRD2", "creates", "US40"),
					makeRelation("ISS18", "fixes", "US18"),
					makeRelation("ISS18", "fixes", "US40")
				]
			})
		);
		return store;
	}

	it("describes a branch selector at a fixes hop with multiple candidate stories", () => {
		const store = makeBranchingStore();

		const seam = store.cascadeSeamFor("US18", "ISS18");

		expect(seam.relation).toBe("fixes");
		expect(seam.branch?.options.map((entity) => entity.id)).toEqual(["US18", "US40"]);
		expect(seam.branch?.selectedIndex).toBe(0);
	});

	it("reports no branch selector at a single-candidate fixes hop or a structural hop", () => {
		const store = makeBranchingStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [
					makeEntity({ id: "US18", kind: "userStory", title: "Drill the lineage" }),
					makeEntity({ id: "ISS18", kind: "issue", title: "Cascade skeleton" }),
					makeEntity({ id: "PRD4", kind: "prd", title: "Console PRD" })
				],
				relations: [makeRelation("ISS18", "fixes", "US18"), makeRelation("PRD4", "creates", "US18")]
			})
		);

		expect(store.cascadeSeamFor("US18", "ISS18").branch).toBeNull();
		expect(store.cascadeSeamFor("PRD4", "US18").branch).toBeNull();
	});

});

describe("re-root trail", () => {
	afterEach(() => {
		window.location.hash = "";
	});

	function makeRelation(fromId: string, type: string, toId: string): Relation {
		return { createdAt: "2026-01-01T00:00:00.000Z", fromId, toId, type };
	}

	function makeTrailStore(): AgentLogbookStore {
		const store = new AgentLogbookStore();
		store.snapshot.set(
			makeSnapshot({
				entities: [
					makeEntity({ id: "INIT4", kind: "initiative", status: "active", title: "Lineage column navigation" }),
					makeEntity({ id: "PRD4", kind: "prd", title: "Console PRD" }),
					makeEntity({ id: "US18", kind: "userStory", title: "Drill the lineage" }),
					makeEntity({ id: "ISS18", kind: "issue", title: "Cascade skeleton" }),
					makeEntity({ id: "ISS40", kind: "issue", title: "Cross-linked issue" })
				],
				relations: [
					makeRelation("INIT4", "owns", "PRD4"),
					makeRelation("PRD4", "creates", "US18"),
					makeRelation("ISS18", "fixes", "US18"),
					makeRelation("ISS40", "blocks", "ISS18")
				]
			})
		);
		return store;
	}

	it("replaces the cascade with the target's lineage and pushes a chip for the stack left behind", () => {
		const store = makeTrailStore();
		store.cascadePath.set(["INIT4", "PRD4", "US18", "ISS18"]);

		store.reRootCascade("ISS40");

		expect(store.reRootTrail.get()).toEqual([["INIT4", "PRD4", "US18", "ISS18"]]);
		expect(store.cascadePath.get()).toEqual(["ISS40"]);
	});

	it("restores the full stack when a chip is clicked and pops the trail back to it", () => {
		const store = makeTrailStore();
		store.reRootTrail.set([["INIT4"], ["INIT4", "PRD4", "US18", "ISS18"]]);
		store.cascadePath.set(["ISS40"]);

		store.restoreReRoot(1);

		expect(store.cascadePath.get()).toEqual(["INIT4", "PRD4", "US18", "ISS18"]);
		expect(store.reRootTrail.get()).toEqual([["INIT4"]]);
	});

	it("updates the current stack in place when drilling or branch-switching, without pushing a chip", () => {
		const store = makeTrailStore();
		store.reRootTrail.set([["INIT4"]]);
		store.cascadePath.set(["INIT4", "PRD4", "US18", "ISS18"]);

		store.drillCascade("ISS18", "ISS41");

		expect(store.reRootTrail.get()).toEqual([["INIT4"]]);
		expect(store.cascadePath.get()).toEqual(["INIT4", "PRD4", "US18", "ISS18", "ISS41"]);
	});

	it("pops the most recent chip on browser back", () => {
		const store = makeTrailStore();
		store.reRootTrail.set([["INIT4"], ["INIT4", "PRD4", "US18", "ISS18"]]);
		store.cascadePath.set(["ISS40"]);

		store.popReRoot();

		expect(store.cascadePath.get()).toEqual(["INIT4", "PRD4", "US18", "ISS18"]);
		expect(store.reRootTrail.get()).toEqual([["INIT4"]]);
	});
});

describe("collapse toggles and auto-collapse", () => {
	afterEach(() => {
		window.location.hash = "";
	});

	it("keeps the master list expanded while the cascade is shallow", () => {
		const store = new AgentLogbookStore();
		store.openCascade("INIT4");

		expect(store.masterCollapsed.get()).toBe(false);
	});

	it("toggles the rail collapse state independently of the master list", () => {
		const store = new AgentLogbookStore();

		expect(store.railCollapsed.get()).toBe(false);
		store.toggleRail();

		expect(store.railCollapsed.get()).toBe(true);
		expect(store.masterCollapsed.get()).toBe(false);
	});

	it("lets a manual collapse while shallow persist", () => {
		const store = new AgentLogbookStore();
		store.openCascade("INIT4");

		store.toggleMaster();

		expect(store.masterCollapsed.get()).toBe(true);
	});
});

describe("live orchestration state and SSE refresh", () => {
	function makeOrchestrationRun(overrides: Partial<import("../models.js").OrchestrationRunRecord> = {}): import("../models.js").OrchestrationRunRecord {
		return {
			currentWave: 1,
			endedAt: null,
			endedBy: null,
			hostLabel: "macbook",
			id: "run-1",
			initiativeId: "INIT1",
			initiativeReference: "INIT_1",
			lastActivityAt: "2026-12-16T15:05:00.000Z",
			phase: "executing",
			reference: "ORUN_01",
			stale: false,
			startedAt: "2026-12-16T15:00:00.000Z",
			startedBy: "orchestrator",
			status: "running",
			stopReason: null,
			stoppedBy: null,
			subRuns: [],
			summary: "Running wave 1",
			workspaceLabel: "agent-issues",
			...overrides
		};
	}

	it("loads project orchestration runs and derives active counts and initiative badges", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		const runs = [
			makeOrchestrationRun({
				id: "run-active",
				initiativeId: "INIT1",
				initiativeReference: "INIT_1",
				reference: "ORUN_ACTIVE",
				stale: false,
				status: "running",
				subRuns: [
					{
						endedAt: null,
						id: "sub-1",
						issueId: "ISS1",
						issueReference: "ISS_1",
						reference: "OSUB_1",
						role: "builder",
						runId: "run-active",
						startedAt: "2026-12-16T15:01:00.000Z",
						status: "running",
						summary: "Building store",
						wave: 1
					},
					{
						endedAt: "2026-12-16T15:02:00.000Z",
						id: "sub-2",
						issueId: "ISS2",
						issueReference: "ISS_2",
						reference: "OSUB_2",
						role: "gap-checker",
						runId: "run-active",
						startedAt: "2026-12-16T15:01:30.000Z",
						status: "completed",
						summary: "Checked",
						wave: 1
					}
				]
			}),
			makeOrchestrationRun({
				id: "run-stale",
				initiativeId: "INIT2",
				initiativeReference: "INIT_2",
				reference: "ORUN_STALE",
				stale: true,
				status: "running"
			}),
			makeOrchestrationRun({
				endedAt: "2026-12-16T14:50:00.000Z",
				endedBy: "orchestrator",
				id: "run-blocked",
				initiativeId: "INIT3",
				initiativeReference: "INIT_3",
				reference: "ORUN_BLOCKED",
				startedAt: "2026-12-16T14:40:00.000Z",
				status: "blocked",
				stopReason: "Waiting for user decision"
			}),
			makeOrchestrationRun({
				endedAt: "2026-12-16T13:50:00.000Z",
				endedBy: "orchestrator",
				id: "run-done",
				initiativeId: "INIT4",
				initiativeReference: "INIT_4",
				reference: "ORUN_DONE",
				startedAt: "2026-12-16T13:00:00.000Z",
				status: "completed"
			})
		];

		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ runs }), { status: 200 })
		);

		await store.loadProjectOrchestrationRuns();

		expect(fetchMock).toHaveBeenCalledTimes(1);
		expect(String(fetchMock.mock.calls[0]?.[0])).toContain("/api/orchestration/runs?limit=50");
		expect(store.projectOrchestrationRuns.get()).toHaveLength(4);
		expect(store.activeOrchestrationRunCount.get()).toBe(2);
		expect(store.activeOrchestrationSubRunCount.get()).toBe(1);
		expect(store.hasStaleOrchestrationRun.get()).toBe(true);
		expect(store.orchestrationBadgeForInitiative("INIT1")).toMatchObject({ activeSubRunCount: 1, kind: "orchestrating", label: "Orchestrating" });
		expect(store.orchestrationBadgeForInitiative("INIT2")).toMatchObject({ activeSubRunCount: 0, kind: "stale", label: "Stale" });
		expect(store.orchestrationBadgeForInitiative("INIT3")).toMatchObject({ activeSubRunCount: 0, kind: "blocked", label: "Blocked" });
		expect(store.orchestrationBadgeForInitiative("INIT4")).toBeNull();
	});

	it("refreshes orchestration runs on /events snapshot-changed SSE messages without starting a polling loop while connected", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedInitiativeId.set("INIT1");

		const initialRun = makeOrchestrationRun({ id: "run-1", initiativeId: "INIT1", phase: "planning", status: "running" });
		const updatedRun = makeOrchestrationRun({ id: "run-1", initiativeId: "INIT1", phase: "executing", status: "running" });

		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = String(input);
			if (url.includes("/api/orchestration/initiative-runs")) {
				return new Response(JSON.stringify({ runs: [updatedRun] }), { status: 200 });
			}
			if (url.includes("/api/orchestration/runs")) {
				return new Response(JSON.stringify({ runs: [updatedRun] }), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		store.projectOrchestrationRunsCache.set({ data: [initialRun], error: null, loading: false });
		(store as unknown as { connectEvents(): void }).connectEvents();
		const source = store.events as unknown as { onopen: () => void; onmessage: (event: MessageEvent<string>) => void };
		source.onopen();

		expect(store.liveSyncStatus.get()).toBe("connected");
		expect(store.pollTimer).toBeNull();

		source.onmessage(new MessageEvent("message", {
			data: JSON.stringify({
				affectedEntityIds: [],
				affectedInitiativeIds: ["INIT1"],
				affectsProjectSummary: false,
				at: "2026-12-16T15:06:00.000Z",
				category: "orchestration",
				projectId: "PROJ1",
				type: "snapshot-changed"
			})
		}));

		await vi.waitFor(() => {
			expect(store.projectOrchestrationRuns.get()[0]?.phase).toBe("executing");
			expect(store.initiativeOrchestrationRunsCache.get().get("INIT1")?.data?.[0]?.phase).toBe("executing");
		});
		expect(store.pollTimer).toBeNull();
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/project-summary"))).toBe(false);
		store.disconnect();
	});

	it("loads initiative orchestration runs when switching to the Runs tab without calling /api/initiative-tab", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		const initSummary = { createdAt: "2026-01-01T00:00:00.000Z", id: "INIT1", kind: "initiative", status: "active", title: "Live orchestration", updatedAt: "2026-01-02T00:00:00.000Z" };
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initSummary, id: "EPIC1", kind: "epic", title: "Platform" }, initiatives: [{ completedIssueCount: 0, initiative: initSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.selectedInitiativeId.set("INIT1");

		const run = makeOrchestrationRun({ id: "run-init", initiativeId: "INIT1", reference: "ORUN_INIT1", status: "running" });
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValue(
			new Response(JSON.stringify({ runs: [run] }), { status: 200 })
		);

		store.setInitTab("runs");

		await vi.waitFor(() => {
			expect(store.orchestrationRunsForInitiative("INIT1")).toHaveLength(1);
		});
		expect(store.activeOrchestrationRunForInitiative("INIT1")?.reference).toBe("ORUN_INIT1");
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/orchestration/initiative-runs?initiative=INIT1&limit=20"))).toBe(true);
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/initiative-tab"))).toBe(false);
	});

	it("performs a tracker-only stop via POST /api/orchestration/stop and refreshes project and initiative live state right away", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.selectedInitiativeId.set("INIT1");

		const activeRun = makeOrchestrationRun({
			id: "run-stop-1",
			initiativeId: "INIT1",
			reference: "ORUN_STOP1",
			stale: true,
			status: "running",
			subRuns: [
				{
					endedAt: null,
					id: "sub-1",
					issueId: "ISS1",
					issueReference: "ISS_1",
					reference: "OSUB_1",
					role: "builder",
					runId: "run-stop-1",
					startedAt: "2026-12-16T15:01:00.000Z",
					status: "running",
					summary: "Working",
					wave: 1
				}
			]
		});
		const stoppedRun = makeOrchestrationRun({
			...activeRun,
			endedAt: "2026-12-16T15:20:00.000Z",
			endedBy: "user",
			stale: false,
			status: "stopped",
			stopReason: "Stopped from site",
			stoppedBy: "user-1",
			subRuns: [
				{
					...activeRun.subRuns[0]!,
					endedAt: "2026-12-16T15:20:00.000Z",
					status: "cancelled"
				}
			]
		});

		store.projectOrchestrationRunsCache.set({ data: [activeRun], error: null, loading: false });
		store.initiativeOrchestrationRunsCache.set(new Map([["INIT1", { data: [activeRun], error: null, loading: false }]]));

		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			if (url.includes("/api/orchestration/stop")) {
				expect(init?.method).toBe("POST");
				expect(JSON.parse(String(init?.body))).toMatchObject({ runId: "ORUN_STOP1", status: "stopped" });
				return new Response(JSON.stringify({
					event: { category: "orchestration", type: "snapshot-changed" },
					result: stoppedRun
				}), { status: 200 });
			}
			if (url.includes("/api/orchestration/initiative-runs")) {
				return new Response(JSON.stringify({ runs: [stoppedRun] }), { status: 200 });
			}
			if (url.includes("/api/orchestration/runs")) {
				return new Response(JSON.stringify({ runs: [stoppedRun] }), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		const result = await store.stopOrchestrationRun(activeRun);

		expect(result.status).toBe("stopped");
		expect(store.activeOrchestrationRunCount.get()).toBe(0);
		expect(store.activeOrchestrationRunForInitiative("INIT1")).toBeNull();
		expect(store.orchestrationRunsForInitiative("INIT1")[0]?.status).toBe("stopped");
		expect(store.isStoppingOrchestrationRun(activeRun.id)).toBe(false);
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/orchestration/stop"))).toBe(true);
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/orchestration/runs"))).toBe(true);
		expect(fetchMock.mock.calls.some(([url]) => String(url).includes("/api/orchestration/initiative-runs"))).toBe(true);
	});

	it("formats elapsed durations for sub-runs cleanly", () => {
		const store = new AgentLogbookStore();
		expect(store.formatElapsedDuration("2026-12-16T15:00:00.000Z", "2026-12-16T15:00:45.000Z")).toBe("45s");
		expect(store.formatElapsedDuration("2026-12-16T15:00:00.000Z", "2026-12-16T15:04:12.000Z")).toBe("4m 12s");
		expect(store.formatElapsedDuration("2026-12-16T15:00:00.000Z", "2026-12-16T16:15:00.000Z")).toBe("1h 15m");
	});

	it("tracks project groups and expanded group IDs from discovery", () => {
		const store = new AgentLogbookStore();
		store.projectDiscovery.set({
			kind: "available",
			projects: [],
			groups: [
				{
					id: "grp-b",
					name: "Beta",
					description: null,
					color: "blue",
					icon: "ship",
					sortOrder: 20,
					projectIds: [],
					createdAt: "2026-12-20T09:00:00.000Z",
					updatedAt: "2026-12-20T09:00:00.000Z"
				},
				{
					id: "grp-a",
					name: "Alpha",
					description: "Core tools",
					color: "teal",
					icon: "layers",
					sortOrder: 10,
					projectIds: ["PROJ1"],
					createdAt: "2026-12-20T09:00:00.000Z",
					updatedAt: "2026-12-20T09:00:00.000Z"
				}
			]
		});

		expect(store.projectGroups.get().map((group) => group.id)).toEqual(["grp-a", "grp-b"]);
		expect(store.isProjectGroupExpanded("grp-a")).toBe(false);

		store.toggleProjectGroupExpanded("grp-a");
		expect(store.isProjectGroupExpanded("grp-a")).toBe(true);

		store.toggleProjectGroupExpanded("grp-a");
		expect(store.isProjectGroupExpanded("grp-a")).toBe(false);
	});

	it("calls project group create, edit, assign, unassign, reorder, and delete APIs and refreshes discovery", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const project = makeEntity({ id: "PROJ1", kind: "project", title: "Logbook" });
		let groups = [
			{
				id: "grp-1",
				name: "Shipyard",
				description: "Umbrella",
				color: "blue",
				icon: "ship",
				sortOrder: 0,
				projectIds: [] as string[],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			}
		];
		const calls: Array<{ url: string; body: unknown }> = [];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			const body = init?.body ? JSON.parse(String(init.body)) : undefined;
			calls.push({ url, body });

			if (url.startsWith("/api/project-groups/create")) {
				const created = {
					id: "grp-2",
					name: body.name,
					description: body.description ?? null,
					color: body.color ?? "slate",
					icon: body.icon ?? "layers",
					sortOrder: body.sortOrder ?? 0,
					projectIds: [],
					createdAt: "2026-12-20T09:05:00.000Z",
					updatedAt: "2026-12-20T09:05:00.000Z"
				};
				groups = [...groups, created];
				return new Response(JSON.stringify({ result: created }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/edit")) {
				groups = groups.map((g) => g.id === body.groupId ? {
					...g,
					name: body.name ?? g.name,
					description: body.clearDescription ? null : (body.description ?? g.description),
					color: body.color ?? g.color,
					icon: body.icon ?? g.icon,
					sortOrder: body.sortOrder ?? g.sortOrder
				} : g);
				const updated = groups.find((g) => g.id === body.groupId)!;
				return new Response(JSON.stringify({ result: updated }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/assign")) {
				groups = groups.map((g) => ({
					...g,
					projectIds: g.id === body.groupId
						? [...new Set([...g.projectIds, body.projectId])]
						: g.projectIds.filter((id) => id !== body.projectId)
				}));
				const updated = groups.find((g) => g.id === body.groupId)!;
				return new Response(JSON.stringify({ result: updated }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/unassign")) {
				groups = groups.map((g) => ({
					...g,
					projectIds: g.projectIds.filter((id) => id !== body.projectId)
				}));
				return new Response(JSON.stringify({ result: { projectId: body.projectId, removed: true } }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/delete")) {
				groups = groups.filter((g) => g.id !== body.groupId);
				return new Response(JSON.stringify({ result: { groupId: body.groupId, removed: true } }), { status: 200 });
			}
			if (url.startsWith("/api/projects")) {
				const assignedGroup = groups.find((g) => g.projectIds.includes(project.id));
				return new Response(JSON.stringify({
					kind: "available",
					groups,
					projects: [{ completedInitiativeCount: 0, epicCount: 1, initiativeCount: 1, project, groupId: assignedGroup?.id ?? null }]
				}), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		const created = await store.createProjectGroup({ name: "Platform", color: "teal", icon: "anchor", sortOrder: 0 });
		expect(created.id).toBe("grp-2");
		expect(store.projectGroups.get().map((g) => g.id)).toEqual(["grp-2", "grp-1"]);

		await store.editProjectGroup({ groupId: "grp-2", name: "Platform Core", clearDescription: true, color: "indigo", icon: "rocket", sortOrder: 5 });
		expect(store.projectGroups.get().find((g) => g.id === "grp-2")?.name).toBe("Platform Core");

		await store.assignProjectToGroup("grp-2", "PROJ1");
		expect(store.projectGroups.get().find((g) => g.id === "grp-2")?.projectIds).toEqual(["PROJ1"]);

		await store.unassignProjectFromGroup("PROJ1");
		expect(store.projectGroups.get().find((g) => g.id === "grp-2")?.projectIds).toEqual([]);

		// Reorder grp-2 up (currently second after grp-1 with sortOrder 0 vs 5)
		await store.reorderProjectGroup("grp-2", "up");
		expect(store.projectGroups.get().map((g) => g.id)).toEqual(["grp-2", "grp-1"]);

		store.toggleProjectGroupExpanded("grp-2");
		expect(store.isProjectGroupExpanded("grp-2")).toBe(true);

		await store.deleteProjectGroup("grp-2");
		expect(store.projectGroups.get().map((g) => g.id)).toEqual(["grp-1"]);
		expect(store.isProjectGroupExpanded("grp-2")).toBe(false);

		expect(calls.some((c) => c.url.startsWith("/api/project-groups/create"))).toBe(true);
		expect(calls.some((c) => c.url.startsWith("/api/project-groups/edit"))).toBe(true);
		expect(calls.some((c) => c.url.startsWith("/api/project-groups/assign"))).toBe(true);
		expect(calls.some((c) => c.url.startsWith("/api/project-groups/unassign"))).toBe(true);
		expect(calls.some((c) => c.url.startsWith("/api/project-groups/delete"))).toBe(true);
		fetchMock.mockRestore();
	});

	it("supports parentGroupId and clearParentGroup on create/edit and reorders only within sibling groups", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		let groups: ProjectGroupRecord[] = [
			{
				id: "grp-root-1",
				name: "Root A",
				description: null,
				color: "blue",
				icon: "ship",
				sortOrder: 0,
				parentGroupId: null,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			},
			{
				id: "grp-root-2",
				name: "Root B",
				description: null,
				color: "teal",
				icon: "layers",
				sortOrder: 10,
				parentGroupId: null,
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			},
			{
				id: "grp-child-1",
				name: "Child 1",
				description: null,
				color: "amber",
				icon: "server",
				sortOrder: 0,
				parentGroupId: "grp-root-1",
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			},
			{
				id: "grp-child-2",
				name: "Child 2",
				description: null,
				color: "emerald",
				icon: "rocket",
				sortOrder: 10,
				parentGroupId: "grp-root-1",
				projectIds: [],
				createdAt: "2026-12-20T09:00:00.000Z",
				updatedAt: "2026-12-20T09:00:00.000Z"
			}
		];
		const editPayloads: Array<Record<string, unknown>> = [];
		const createPayloads: Array<Record<string, unknown>> = [];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : undefined;
			if (url.startsWith("/api/project-groups/create") && body) {
				createPayloads.push(body);
				const created: ProjectGroupRecord = {
					id: "grp-child-3",
					name: String(body.name),
					description: null,
					color: "slate",
					icon: "layers",
					sortOrder: Number(body.sortOrder ?? 20),
					parentGroupId: (body.parentGroupId as string | null | undefined) ?? null,
					projectIds: [],
					createdAt: "2026-12-20T09:05:00.000Z",
					updatedAt: "2026-12-20T09:05:00.000Z"
				};
				groups = [...groups, created];
				return new Response(JSON.stringify({ result: created }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/edit") && body) {
				editPayloads.push(body);
				groups = groups.map((g) => g.id === body.groupId ? {
					...g,
					sortOrder: typeof body.sortOrder === "number" ? body.sortOrder : g.sortOrder,
					parentGroupId: body.clearParentGroup
						? null
						: (body.parentGroupId !== undefined ? (body.parentGroupId as string | null) : g.parentGroupId)
				} : g);
				const updated = groups.find((g) => g.id === body.groupId)!;
				return new Response(JSON.stringify({ result: updated }), { status: 200 });
			}
			if (url.startsWith("/api/projects")) {
				return new Response(JSON.stringify({ kind: "available", groups, projects: [] }), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		await store.createProjectGroup({ name: "Child 3", parentGroupId: "grp-root-1", sortOrder: 20 });
		expect(createPayloads[0]).toEqual({ name: "Child 3", parentGroupId: "grp-root-1", sortOrder: 20 });

		// Reorder Child 2 up within grp-root-1 siblings: must not touch Root A or Root B.
		await store.reorderProjectGroup("grp-child-2", "up");
		expect(editPayloads.map((p) => p.groupId)).toEqual(["grp-child-2", "grp-child-1"]);
		expect(editPayloads.some((p) => p.groupId === "grp-root-1" || p.groupId === "grp-root-2")).toBe(false);

		// Clear parentGroupId on Child 3 to promote it to top-level.
		editPayloads.length = 0;
		await store.editProjectGroup({ groupId: "grp-child-3", clearParentGroup: true });
		expect(editPayloads[0]).toEqual({ groupId: "grp-child-3", clearParentGroup: true });
		expect(store.projectGroups.get().find((g) => g.id === "grp-child-3")?.parentGroupId).toBeNull();

		fetchMock.mockRestore();
	});

	it("surfaces server error messages when a project group mutation fails", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const fetchMock = vi.spyOn(globalThis, "fetch").mockResolvedValueOnce(
			new Response(JSON.stringify({ error: 'A project group named "Shipyard" already exists.' }), { status: 400 })
		);

		await expect(store.createProjectGroup({ name: "Shipyard" })).rejects.toThrow('A project group named "Shipyard" already exists.');
		fetchMock.mockRestore();
	});

	it("builds custom icon URLs and uploads or deletes project group custom icons with discovery refresh", async () => {
		const store = new AgentLogbookStore();
		store.selectedTenant.set("demo");
		const project = makeEntity({ id: "PROJ1", kind: "project", title: "Logbook" });
		let group: ProjectGroupRecord = {
			id: "grp-1",
			name: "Shipyard",
			description: "Umbrella",
			color: "blue",
			icon: "ship",
			customIconHash: null,
			sortOrder: 0,
			projectIds: ["PROJ1"],
			createdAt: "2026-12-20T09:00:00.000Z",
			updatedAt: "2026-12-20T09:00:00.000Z"
		};

		expect(store.getProjectGroupIconUrl(group)).toBeNull();
		expect(store.getProjectGroupIconUrl({ id: "grp-1", customIconHash: "abc123" })).toBe(
			"/api/project-groups/grp-1/icon?v=abc123&tenant=demo"
		);

		const iconRequests: Array<{ url: string; method: string; hasFile: boolean }> = [];
		const fetchMock = vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			if (url.startsWith("/api/project-groups/grp-1/icon") && method === "POST") {
				const form = init?.body as FormData;
				iconRequests.push({ url, method, hasFile: form instanceof FormData && form.get("file") instanceof File });
				group = { ...group, customIconHash: "hash-v1" };
				return new Response(JSON.stringify({ result: group }), { status: 200 });
			}
			if (url.startsWith("/api/project-groups/grp-1/icon") && method === "DELETE") {
				iconRequests.push({ url, method, hasFile: false });
				group = { ...group, customIconHash: null };
				return new Response(JSON.stringify({ result: group }), { status: 200 });
			}
			if (url.startsWith("/api/projects")) {
				return new Response(JSON.stringify({
					kind: "available",
					groups: [group],
					projects: [{ completedInitiativeCount: 0, epicCount: 1, initiativeCount: 1, project, groupId: "grp-1" }]
				}), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		});

		const file = new File([new Uint8Array([137, 80, 78, 71])], "ship.png", { type: "image/png" });
		const uploaded = await store.uploadProjectGroupIcon("grp-1", file);
		expect(uploaded.customIconHash).toBe("hash-v1");
		expect(store.projectGroups.get()[0]?.customIconHash).toBe("hash-v1");
		expect(store.getProjectGroupIconUrl(store.projectGroups.get()[0]!)).toBe(
			"/api/project-groups/grp-1/icon?v=hash-v1&tenant=demo"
		);

		const cleared = await store.deleteProjectGroupIcon("grp-1");
		expect(cleared.customIconHash).toBeNull();
		expect(store.projectGroups.get()[0]?.customIconHash).toBeNull();

		expect(iconRequests).toEqual([
			{ url: "/api/project-groups/grp-1/icon?tenant=demo", method: "POST", hasFile: true },
			{ url: "/api/project-groups/grp-1/icon?tenant=demo", method: "DELETE", hasFile: false }
		]);

		fetchMock.mockResolvedValueOnce(
			new Response(JSON.stringify({ error: "Custom icon exceeds 1 MB." }), { status: 413 })
		);
		await expect(store.uploadProjectGroupIcon("grp-1", file)).rejects.toThrow("Custom icon exceeds 1 MB.");

		fetchMock.mockRestore();
	});
});



