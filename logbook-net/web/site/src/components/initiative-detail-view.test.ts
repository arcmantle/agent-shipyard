import { afterEach, describe, expect, it } from "vitest";

import "./initiative-detail-view.js";
import { graphNodeButtons, graphNodeById } from "./relationship-graph.test-support.js";
import type { Entity, InitiativeBundle, Snapshot } from "../models.js";
import { deepText, settleNested } from "./deep-text.test-support.js";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { settleNavigation } from "../services/navigation.test-support.js";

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

function makeStore(bundle: InitiativeBundle): AgentLogbookStore {
	const store = new AgentLogbookStore();
	store.connected = true;
	store.snapshot.set(makeSnapshot({ initiatives: [bundle] }));
	store.selectInitiative(bundle.initiative.id);
	return store;
}

async function mountView(store: AgentLogbookStore) {
	const view = document.createElement("agent-logbook-initiative-detail-view");
	view.store = store;
	document.body.appendChild(view);
	await view.updateComplete;
	return view;
}

function recordItems(view: HTMLElement): HTMLElement[] {
	return [...(view.shadowRoot?.querySelectorAll<HTMLElement>(".record-tab-list agent-logbook-record-list-item") ?? [])];
}

function tabLabels(view: HTMLElement) {
	return [...(view.shadowRoot?.querySelectorAll<HTMLButtonElement>(".subtab") ?? [])]
		.map((button) => button.querySelector(".subtab-label")?.textContent?.trim());
}

function tabRecordCounts(view: HTMLElement) {
	return Object.fromEntries(
		[...(view.shadowRoot?.querySelectorAll<HTMLButtonElement>(".subtab") ?? [])]
			.flatMap((button) => {
				const count = button.querySelector(".subtab-count")?.textContent?.trim();
				return count ? [[button.dataset.tab, count]] : [];
			})
	);
}

function updateRecordFilter(view: HTMLElement, detail: { query?: string; status?: string }) {
	const toolbar = view.shadowRoot?.querySelector("agent-logbook-record-filter-toolbar");
	if (detail.query !== undefined) {
		toolbar?.dispatchEvent(new CustomEvent("record-query-change", { detail: { query: detail.query } }));
	}
	if (detail.status !== undefined) {
		toolbar?.dispatchEvent(new CustomEvent("record-status-change", { detail: { status: detail.status } }));
	}
}

function updateRecordView(view: HTMLElement, tab: "issues" | "userStories", viewMode: "list" | "tree") {
	view.shadowRoot?.querySelector("agent-logbook-record-filter-toolbar")?.dispatchEvent(
		new CustomEvent("record-view-change", { detail: { tab, view: viewMode } })
	);
}

afterEach(() => {
	document.body.replaceChildren();
	window.location.hash = "";
});

describe("initiative detail overview tab", () => {
	it("renders a Project Summary rollup with its cached detail without a snapshot", async () => {
		const initiative = makeEntity({
			body: "Loaded on selection.",
			id: "INIT1",
			kind: "initiative",
			status: "active",
			title: "Console Viewer"
		});
		const initiativeSummary = {
			createdAt: initiative.createdAt,
			id: initiative.id,
			kind: initiative.kind,
			status: initiative.status,
			title: initiative.title,
			updatedAt: initiative.updatedAt
		};
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.initiativeDetails.set(new Map([[initiative.id, { detail: { initiative }, error: null, loading: false }]]));
		store.selectedInitiativeId.set(initiative.id);

		const view = await mountView(store);

		expect(view.shadowRoot?.querySelector(".d-title")?.textContent).toContain("Console Viewer");
		await settleNested(view.shadowRoot);
		expect(deepText(view.shadowRoot?.querySelector(".initiative-body"))).toContain("Loaded on selection.");
	});

	it("shows local loading feedback while initiative detail loads", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = {
			createdAt: initiative.createdAt,
			id: initiative.id,
			kind: initiative.kind,
			status: initiative.status,
			title: initiative.title,
			updatedAt: initiative.updatedAt
		};
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.initiativeDetails.set(new Map([[initiative.id, { detail: null, error: null, loading: true }]]));
		store.selectedInitiativeId.set(initiative.id);

		const view = await mountView(store);

		const activeTab = view.shadowRoot?.querySelector<HTMLElement>('.subtab.active');
		expect(activeTab?.querySelector(".subtab-spinner")).not.toBeNull();
		expect(activeTab?.getAttribute("aria-label")).toContain("loading");
		expect(view.shadowRoot?.querySelector('[role="tabpanel"]')?.getAttribute("aria-busy")).toBe("true");
		expect(view.shadowRoot?.querySelector(".local-state:not(.local-state-error)")).toBeNull();
	});

	it("shows scoped tab loading progress in the tab control without inserting panel content", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 1, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.initiativeTabs.set(new Map([[`${initiative.id}:issues`, { data: null, error: null, loading: true }]]));
		store.selectedInitiativeId.set(initiative.id);
		store.initTab.set("issues");

		const view = await mountView(store);
		const activeTab = view.shadowRoot?.querySelector<HTMLElement>('.subtab.active');

		expect(activeTab?.textContent).toContain("Issues");
		expect(activeTab?.querySelector(".subtab-spinner")).not.toBeNull();
		expect(activeTab?.getAttribute("aria-label")).toContain("loading");
		expect(view.shadowRoot?.querySelector('[role="tabpanel"]')?.getAttribute("aria-busy")).toBe("true");
		expect(view.shadowRoot?.querySelector(".local-state:not(.local-state-error)")).toBeNull();
	});

	it("makes deferred record tabs available from a Project Summary rollup", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ adrCount: 2, completedIssueCount: 0, contextTermCount: 8, debtCount: 3, initiative: initiativeSummary, issueCount: 0, totalIssueCount: 1, planCount: 5, prdCount: 6, userStoryCount: 7 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.selectedInitiativeId.set(initiative.id);

		const view = await mountView(store);

		expect(tabLabels(view)).toContain("Issues");
		expect(tabRecordCounts(view)).toEqual({ adrs: "2", context: "8", debt: "3", issues: "1", plans: "5", prds: "6", userStories: "7" });
		expect(view.shadowRoot?.querySelector(".kpi:last-child .k-num")?.textContent).toBe("2");
	});

	it("renders records from the active scoped tab cache", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Load details" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 1, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.initiativeTabs.set(new Map([[`${initiative.id}:issues`, { data: { records: [issue], relations: [], tab: "issues" }, error: null, loading: false }]]));
		store.selectedInitiativeId.set(initiative.id);
		store.initTab.set("issues");

		const view = await mountView(store);
		updateRecordView(view, "issues", "list");
		await view.updateComplete;

		expect(view.shadowRoot?.querySelector<HTMLElement>('.record-tab-list agent-logbook-record-list-item[data-id="ISS1"]')).not.toBeNull();
	});

	it("shows an inline retry action when the active scoped tab fails", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const initiativeSummary = { createdAt: initiative.createdAt, id: initiative.id, kind: initiative.kind, status: initiative.status, title: initiative.title, updatedAt: initiative.updatedAt };
		const store = new AgentLogbookStore();
		store.projectSummary.set({
			counts: { completedInitiatives: 0, epics: 1, initiatives: 1 },
			epics: [{ epic: { ...initiativeSummary, id: "EPIC1", kind: "epic", title: "Viewer work" }, initiatives: [{ completedIssueCount: 0, initiative: initiativeSummary, issueCount: 0, userStoryCount: 0 }] }],
			kind: "available",
			project: { ...initiativeSummary, id: "PROJ1", kind: "project", title: "Project" }
		});
		store.initiativeTabs.set(new Map([[`${initiative.id}:issues`, { data: null, error: "Request failed", loading: false }]]));
		store.selectedInitiativeId.set(initiative.id);
		store.initTab.set("issues");

		const view = await mountView(store);

		expect(view.shadowRoot?.querySelector('[role="alert"]')?.textContent).toContain("Could not load issues.");
		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('[role="alert"] button')?.textContent).toContain("Retry");
	});

	it("renders an explicitly supplied initiative id without relying on the global selection", async () => {
		const initiative = makeEntity({
			body: "Overview of the work.",
			bodySource: "authored",
			id: "INIT2",
			kind: "initiative",
			status: "active",
			title: "Status derivation"
		});
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(makeSnapshot({ initiatives: [makeBundle(initiative)] }));
		const view = document.createElement("agent-logbook-initiative-detail-view") as HTMLElement & {
			store: AgentLogbookStore;
			initiativeId: string | null;
			updateComplete: Promise<unknown>;
		};
		view.store = store;
		view.initiativeId = "INIT2";
		document.body.appendChild(view);
		await view.updateComplete;

		expect(view.shadowRoot?.querySelector(".d-title")?.textContent).toContain("Status derivation");
		expect(store.selectedInitiativeId.get()).toBeNull();
	});

	it("renders the authored markdown body of the selected initiative", async () => {
		const initiative = makeEntity({
			body: "Overview of the work.\n\n## Plan\n\nShip the **initiative** detail pane.",
			bodySource: "authored",
			id: "INIT1",
			kind: "initiative",
			status: "active",
			title: "Console Viewer"
		});
		const store = makeStore(makeBundle(initiative));

		const view = await mountView(store);
		await view.updateComplete;

		await settleNested(view.shadowRoot);
		const body = view.shadowRoot?.querySelector(".initiative-body .ai-body")?.shadowRoot;
		expect(body?.querySelector("h2")?.textContent?.trim()).toBe("Plan");
		expect(body?.querySelector("strong")?.textContent?.trim()).toBe("initiative");
		expect(view.shadowRoot?.querySelector(".initiative-body .ai-body-source")).toBeNull();
	});

	it("keeps initiative Context in its tab instead of changing the header", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const bundle = makeBundle(initiative);
		const store = new AgentLogbookStore();
		store.connected = true;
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
						summary: "## Purpose\n\nBuild the **viewer**.\n\n- Show records",
						title: "Console Viewer Context",
						updatedAt: null
					},
					terms: []
				}],
				shared: makeSnapshot().contexts.shared
			},
			initiatives: [bundle]
		}));
		store.selectInitiative(initiative.id);

		const view = await mountView(store);
		expect(view.shadowRoot?.querySelector(".d-sub")).toBeNull();

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="context"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector(".context-tab-summary")?.textContent).toContain("Console Viewer Context");
		await settleNested(view.shadowRoot);
		expect(view.shadowRoot?.querySelector(".context-tab-summary agent-logbook-markdown")?.shadowRoot?.querySelector("strong")?.textContent).toBe("viewer");
	});

	it("renders the overview body flat, without a boxed collapsible section", async () => {
		const initiative = makeEntity({
			body: "Overview of the work.\n\n## Plan\n\nShip the **initiative** detail pane.",
			bodySource: "authored",
			id: "INIT1",
			kind: "initiative",
			status: "active",
			title: "Console Viewer"
		});
		const store = makeStore(makeBundle(initiative));

		const view = await mountView(store);
		await view.updateComplete;

		const overview = view.shadowRoot?.querySelector(".initiative-body");
		expect(overview?.classList.contains("sec")).toBe(false);
		expect(view.shadowRoot?.querySelector('.sec-toggle[data-section-id="overview-body"]')).toBeNull();
	});

	it("keeps the overview free of record sections that have dedicated tabs", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", status: "draft", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Render nodes" });
		const prd = makeEntity({ id: "PRD1", kind: "prd", status: "draft", title: "Graph PRD" });
		const adr = makeEntity({ id: "ADR1", kind: "adr", status: "current", title: "SVG graph layout" });
		const store = makeStore(makeBundle(initiative, { adrs: [adr], issues: [issue], prds: [prd], userStories: [story] }));

		const view = await mountView(store);
		const overviewText = view.shadowRoot?.querySelector('[role="tabpanel"]')?.textContent ?? "";

		expect(overviewText).not.toContain("User stories & issues");
		expect(overviewText).not.toContain("Unassigned issues");
		expect(overviewText).not.toContain("Graph PRD");
		expect(overviewText).not.toContain("SVG graph layout");

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="prds"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('.record-tab-list .line[data-id="PRD1"]')).not.toBeNull();
	});

	it("makes initiative tabs reachable by roving tabindex and arrow keys", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const plan = makeEntity({ id: "PLAN1", kind: "plan", status: "ready", title: "Viewer implementation" });
		const bundle = makeBundle(initiative, { entities: [initiative, plan] });
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(makeSnapshot({ entities: [initiative, plan], initiatives: [bundle] }));
		store.selectInitiative(initiative.id);
		const view = await mountView(store);

		const tabs = () => [...(view.shadowRoot?.querySelectorAll<HTMLButtonElement>(".subtab") ?? [])];
		expect(tabs().map((tab) => tab.tabIndex)).toEqual([0, -1, -1]);
		tabs()[0]!.focus();
		tabs()[0]!.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, key: "ArrowRight" }));
		await view.updateComplete;

		expect(tabs()[1]!.getAttribute("aria-selected")).toBe("true");
		expect(tabs().map((tab) => tab.tabIndex)).toEqual([-1, 0, -1]);
		expect(view.shadowRoot?.activeElement).toBe(tabs()[1]);
	});

	it("shows initiative-owned Plans and restores the initiative after closing a plan", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const plan = makeEntity({ id: "PLAN1", kind: "plan", status: "ready", title: "Viewer implementation" });
		const bundle = makeBundle(initiative, { entities: [initiative, plan] });
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(makeSnapshot({ entities: [initiative, plan], initiatives: [bundle] }));
		store.selectInitiative(initiative.id);
		const view = await mountView(store);

		expect(tabLabels(view)).toEqual(["Overview", "Plans", "Graph"]);
		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="plans"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector('.record-tab-list .line[data-id="PLAN1"]')).not.toBeNull();

		store.selectEntity(plan.id);
		store.closeEntity();
		expect(store.activePage.get()).toBe("initiative");
		expect(store.selectedInitiativeId.get()).toBe(initiative.id);
	});

	it("renders owned and resolved debt in distinct initiative sections", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const ownedDebt = makeEntity({ category: "technical", id: "DEBT1", kind: "debt", priority: "high", status: "open", title: "Replace legacy storage" });
		const resolvedDebt = makeEntity({ category: "process", id: "DEBT2", kind: "debt", priority: "medium", status: "resolved", title: "Document incident response" });
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, ownedDebt, resolvedDebt],
				initiatives: [makeBundle(initiative)],
				relations: [
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: ownedDebt.id, type: "records" },
					{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: resolvedDebt.id, type: "resolves" }
				]
			})
		);
		store.selectInitiative(initiative.id);
		const view = await mountView(store);

		const sectionTitles = [...(view.shadowRoot?.querySelectorAll(".sec-title") ?? [])].map((title) => title.textContent?.trim());
		expect(sectionTitles).toEqual(expect.arrayContaining(["Owned debt", "Resolves debt"]));
		expect(view.shadowRoot?.querySelector<HTMLElement>('.line[data-id="DEBT1"]')?.shadowRoot?.textContent).toContain("Replace legacy storage");
		expect(view.shadowRoot?.querySelector<HTMLElement>('.line[data-id="DEBT2"]')?.shadowRoot?.textContent).toContain("Document incident response");
	});

});

describe("initiative detail record tabs", () => {
	it("hides deferred issues by default and permits Deferred and All statuses filters", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active" });
		const current = makeEntity({ id: "ISS1", kind: "issue", status: "todo" });
		const deferred = makeEntity({ id: "ISS2", kind: "issue", status: "deferred" });
		const nested = makeEntity({ id: "ISS3", kind: "issue", status: "todo" });
		const bundle = makeBundle(initiative, { issues: [current, deferred, nested], subIssueLinks: [{ parent: deferred, issue: nested }] });
		const store = makeStore(bundle);
		const view = await mountView(store);
		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector('.record-tree [data-id="ISS2"]')).toBeNull();
		expect(view.shadowRoot?.querySelector('.record-tree [data-id="ISS3"]')).not.toBeNull();
		updateRecordView(view, "issues", "list");
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id).sort()).toEqual(["ISS1", "ISS3"]);
		updateRecordFilter(view, { status: "deferred" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2"]);
		updateRecordFilter(view, { status: "all" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id).sort()).toEqual(["ISS1", "ISS2", "ISS3"]);
		expect(store.initiativeStats(bundle)).toMatchObject({ issues: 2, done: 0, pct: 0 });
		expect(store.initiativeStats(makeBundle(initiative, { issues: [deferred] }))).toMatchObject({ issues: 0, done: 0, pct: 0 });
	});

	it("orders issues by expected completion through their blockers", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const completedBlocker = makeEntity({ id: "ISS1", kind: "issue", status: "done", title: "Completed blocker" });
		const completedIssue = makeEntity({ id: "ISS2", kind: "issue", status: "done", title: "Completed issue" });
		const availableIssue = makeEntity({ id: "ISS3", kind: "issue", status: "todo", title: "Available issue" });
		const blockedIssue = makeEntity({ id: "ISS4", kind: "issue", status: "blocked", title: "Blocked issue" });
		const laterIssue = makeEntity({ id: "ISS5", kind: "issue", status: "blocked", title: "Later issue" });
		const unfinishedBlocker = makeEntity({ id: "ISS6", kind: "issue", status: "todo", title: "Unfinished stale blocker" });
		const bundle = makeBundle(initiative, {
			blockerLinks: [
				{ source: completedBlocker, target: completedIssue },
				{ source: unfinishedBlocker, target: completedIssue },
				{ source: availableIssue, target: blockedIssue },
				{ source: blockedIssue, target: laterIssue }
			],
			issues: [laterIssue, blockedIssue, availableIssue, completedIssue, unfinishedBlocker, completedBlocker]
		});
		const view = await mountView(makeStore(bundle));

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		updateRecordView(view, "issues", "list");
		await view.updateComplete;

		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS1", "ISS2", "ISS3", "ISS4", "ISS5", "ISS6"]);
	});

	it("ranks direct non-body field matches ahead of body matches", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const bodyMatch = makeEntity({ body: "This issue includes the priority phrase in its body.", id: "ISS1", kind: "issue", status: "todo", title: "Body match" });
		const fieldMatch = makeEntity({ category: "priority phrase", id: "ISS2", kind: "issue", status: "todo", title: "Field match" });
		const store = makeStore(makeBundle(initiative, { issues: [bodyMatch, fieldMatch] }));
		const view = await mountView(store);

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		updateRecordView(view, "issues", "list");
		await view.updateComplete;
		updateRecordFilter(view, { query: "priority phrase" });
		await view.updateComplete;

		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2", "ISS1"]);
	});

	it("filters every entity field and directly linked record fields", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ body: "A companion phrase exists only on this related story.", id: "US1", kind: "userStory", status: "draft", title: "Filter related records" });
		const parentIssue = makeEntity({ body: "Parent metadata", id: "ISS_FULL_REFERENCE_123", kind: "issue", status: "todo", title: "Parent issue" });
		const childIssue = makeEntity({ body: "Child issue body field", id: "ISS2", kind: "issue", status: "todo", title: "Child issue" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue: childIssue, userStory: story }],
			issues: [parentIssue, childIssue],
			subIssueLinks: [{ issue: childIssue, parent: parentIssue }],
			userStories: [story]
		});
		const store = makeStore(bundle);
		const view = await mountView(store);

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		updateRecordView(view, "issues", "list");
		await view.updateComplete;
		updateRecordFilter(view, { query: "iss_full_reference_123" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS_FULL_REFERENCE_123", "ISS2"]);

		updateRecordFilter(view, { query: "companion phrase" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2"]);

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="userStories"]')?.click();
		await view.updateComplete;
		updateRecordFilter(view, { query: "child issue body field" });
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector('.record-tab-list agent-logbook-record-list-item[data-id="US1"]')).not.toBeNull();
	});

	it("switches issues and user stories between list and tree views", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", status: "draft", title: "Show issue hierarchy" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Parent issue" });
		const childIssue = makeEntity({ id: "ISS2", kind: "issue", status: "todo", title: "Child issue" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue: childIssue, userStory: story }],
			issues: [parentIssue, childIssue],
			subIssueLinks: [{ issue: childIssue, parent: parentIssue }],
			userStories: [story]
		});
		const store = makeStore(bundle);
		const view = await mountView(store);

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector<HTMLElement & { treeView: string }>("agent-logbook-record-filter-toolbar")?.treeView).toBe("tree");
		expect(view.shadowRoot?.querySelector('.record-tree.issue-tree .issue-branch-children .child[data-id="ISS2"]')).not.toBeNull();
		updateRecordView(view, "issues", "list");
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector(".record-tree")).toBeNull();

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="userStories"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector<HTMLElement & { treeView: string }>("agent-logbook-record-filter-toolbar")?.treeView).toBe("tree");
		expect(view.shadowRoot?.querySelector('.story-tree-block agent-logbook-record-list-item[data-id="US1"]')).not.toBeNull();
		expect(view.shadowRoot?.querySelector('.story-tree-block .issue-branch-children .child[data-id="ISS2"]')).not.toBeNull();
	});

	it("shows each related record type in a filterable tab", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const todoIssue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Build filtered list" });
		const doneIssue = makeEntity({ id: "ISS2", kind: "issue", status: "done", title: "Ship the component" });
		const adr = makeEntity({ id: "ADR1", kind: "adr", status: "accepted", title: "Use entity tabs" });
		const story = makeEntity({ id: "US1", kind: "userStory", status: "draft", title: "Filter initiative records" });
		const debt = makeEntity({ id: "DEBT1", kind: "debt", status: "open", title: "Unify record filters" });
		const bundle = makeBundle(initiative, {
			adrs: [adr],
			issues: [todoIssue, doneIssue],
			userStories: [story]
		});
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(
			makeSnapshot({
				entities: [initiative, todoIssue, doneIssue, adr, story, debt],
				initiatives: [bundle],
				relations: [{ createdAt: "2026-01-01T00:00:00.000Z", fromId: initiative.id, toId: debt.id, type: "records" }]
			})
		);
		store.selectInitiative(initiative.id);
		const view = await mountView(store);

		expect(tabLabels(view)).toEqual(["Overview", "Issues", "ADRs", "Graph", "User stories", "Debt"]);
		expect(tabRecordCounts(view)).toEqual({ adrs: "1", debt: "1", graph: "6", issues: "2", userStories: "1" });
		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.getAttribute("aria-label")).toBe("Issues: 2 records");
		expect(view.shadowRoot?.querySelector('[data-tab="issues"] .subtab-count')?.getAttribute("aria-hidden")).toBe("true");

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		updateRecordView(view, "issues", "list");
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2", "ISS1"]);

		updateRecordFilter(view, { query: "ship" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2"]);

		updateRecordFilter(view, { status: "done" });
		await view.updateComplete;
		expect(recordItems(view).map((item) => item.dataset.id)).toEqual(["ISS2"]);

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="debt"]')?.click();
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector('.record-tab-list agent-logbook-record-list-item[data-id="DEBT1"]')).not.toBeNull();
		expect(view.shadowRoot?.querySelector("agent-logbook-record-filter-toolbar")?.query).toBe("");
		expect(view.shadowRoot?.querySelector("agent-logbook-record-filter-toolbar")?.status).toBe("all");
		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="debt"]')?.getAttribute("aria-selected")).toBe("true");
		expect(view.shadowRoot?.querySelector('[role="tabpanel"]')?.getAttribute("aria-labelledby")).toBe("initiative-tab-debt");

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.click();
		await view.updateComplete;
		updateRecordFilter(view, { query: "missing" });
		await view.updateComplete;
		expect(view.shadowRoot?.textContent).toContain("No issues match this filter.");
	});
});

	it("hides initiative tabs that have no useful data", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Standalone initiative" });
		const store = makeStore(makeBundle(initiative));
		const view = await mountView(store);

		expect(tabLabels(view)).toEqual(["Overview"]);
		expect(view.shadowRoot?.querySelector('[role="tabpanel"]')?.getAttribute("aria-labelledby")).toBe("initiative-tab-overview");
	});

	it("falls back to Overview when the selected tab loses its data", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Changing initiative" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Temporary issue" });
		const store = makeStore(makeBundle(initiative, { issues: [issue] }));
		store.setInitTab("issues");
		const view = await mountView(store);

		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="issues"]')?.getAttribute("aria-selected")).toBe("true");
		store.snapshot.set(makeSnapshot({ initiatives: [makeBundle(initiative)] }));
		await view.updateComplete;

		expect([...view.shadowRoot?.querySelectorAll<HTMLButtonElement>('[role="tab"]') ?? []].map((tab) => tab.textContent?.trim())).toEqual(["Overview"]);
		expect(view.shadowRoot?.querySelector('[role="tabpanel"]')?.getAttribute("aria-labelledby")).toBe("initiative-tab-overview");
	});

describe("initiative detail graph tab", () => {
	it("renders the relationship graph with a node per record on the graph subtab", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "done", title: "Render nodes" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue, userStory: story }],
			issues: [issue],
			userStories: [story]
		});
		const store = makeStore(bundle);
		store.setInitTab("graph");

		const view = await mountView(store);
		await view.updateComplete;

		const nodes = view.shadowRoot?.querySelectorAll("agent-logbook-relationship-graph") ?? [];
		expect(nodes.length).toBe(1);
		const svgNodes = graphNodeButtons(nodes[0]);
		expect(svgNodes.length).toBe(3);
	});

	it("uses the shared graph filter controls to hide the nodes of a kind", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const story = makeEntity({ id: "US1", kind: "userStory", title: "Explore the graph" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "done", title: "Render nodes" });
		const bundle = makeBundle(initiative, {
			fixLinks: [{ issue, userStory: story }],
			issues: [issue],
			userStories: [story]
		});
		const store = makeStore(bundle);
		store.setInitTab("graph");

		const view = await mountView(store);
		await view.updateComplete;

		const filters = view.shadowRoot?.querySelector("agent-logbook-relationship-graph-filters");
		expect([...filters?.shadowRoot?.querySelectorAll<HTMLButtonElement>(".graph-kind-chip") ?? []].map((chip) => chip.textContent?.trim())).toEqual([
			"Initiative",
			"Plan",
			"PRD",
			"ADR",
			"User story",
			"Issue",
			"Debt"
		]);

		filters?.shadowRoot?.querySelector<HTMLButtonElement>('[data-graph-kind="issue"]')?.click();
		await view.updateComplete;

		const graph = view.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		expect(graphNodeById(graph, "ISS1")).toBeNull();

		for (const chip of filters?.shadowRoot?.querySelectorAll<HTMLButtonElement>('.graph-kind-chip[aria-pressed="true"]') ?? []) {
			chip.click();
		}
		await view.updateComplete;
		expect(view.shadowRoot?.querySelector<HTMLButtonElement>('[data-tab="graph"]')?.getAttribute("aria-selected")).toBe("true");
		expect(view.shadowRoot?.textContent).toContain("No graph records match the selected filters.");
	});

	it("links a sub-issue to its parent issue in the graph data", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const parentIssue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Parent issue" });
		const subIssue = makeEntity({ id: "ISS2", kind: "issue", status: "done", title: "Sub-issue" });
		const bundle = makeBundle(initiative, {
			issues: [parentIssue, subIssue],
			subIssueLinks: [{ issue: subIssue, parent: parentIssue }]
		});
		const store = makeStore(bundle);
		store.setInitTab("graph");

		const view = await mountView(store);
		await view.updateComplete;

		const graph = view.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		expect(graphNodeButtons(graph).map((node) => node.dataset.id).sort()).toEqual(["INIT1", "ISS1", "ISS2"]);
		const links = graph?.graphData.links.map((link) => [link.source, link.target, link.label, link.style]);
		expect(links).toContainEqual(["ISS1", "ISS2", "contains", "contains"]);
		expect(links).toContainEqual(["INIT1", "ISS1", "contains", "contains"]);
		expect(links).not.toContainEqual(["INIT1", "ISS2", "contains", "contains"]);
	});

	it("opens a record when its graph node is clicked", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", status: "todo", title: "Render nodes" });
		const bundle = makeBundle(initiative, { issues: [issue] });
		const store = makeStore(bundle);
		store.setInitTab("graph");

		const view = await mountView(store);
		await view.updateComplete;

		const graph = view.shadowRoot?.querySelector("agent-logbook-relationship-graph");
		const issueNode = graphNodeById(graph, "ISS1");
		issueNode?.dispatchEvent(new MouseEvent("click", { bubbles: true, composed: true }));

		await settleNavigation(store);
		expect(store.selectedId.get()).toBe("ISS1");
	});
});

describe("initiative detail context tab", () => {
	it("renders the initiative glossary on the context subtab", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", status: "active", title: "Console Viewer" });
		const bundle = makeBundle(initiative);
		const store = new AgentLogbookStore();
		store.connected = true;
		store.snapshot.set(
			makeSnapshot({
				contexts: {
					initiatives: [
						{
							context: {
								createdAt: null,
								exists: true,
								key: "INIT1",
								scopeEntityId: "INIT1",
								scopeKind: "initiative",
								scopeLabel: "Console Viewer",
								summary: "How the console viewer is structured.",
								title: "Console Viewer Context",
								updatedAt: null
							},
							terms: [{ avoid: ["dashboard"], createdAt: "", definition: "The three-pane browser.", term: "Console", updatedAt: "" }]
						}
					],
					shared: makeSnapshot().contexts.shared
				},
				initiatives: [bundle]
			})
		);
		store.selectInitiative(initiative.id);
		store.setInitTab("context");

		const view = await mountView(store);
		await view.updateComplete;

		await settleNested(view.shadowRoot);
		const text = deepText(view.shadowRoot?.querySelector(".record-tab"));
		expect(text).toContain("How the console viewer is structured.");
		expect(text).toContain("Console");
		expect(text).toContain("The three-pane browser.");
		expect(text).toContain("dashboard");
	});
});

describe("initiative detail orchestration banner, Runs tab, and tracker-only stop", () => {
	function makeRun(overrides: Partial<import("../models.js").OrchestrationRunRecord> = {}): import("../models.js").OrchestrationRunRecord {
		return {
			currentWave: 2,
			endedAt: null,
			endedBy: null,
			hostLabel: "dev-box",
			id: "run-1",
			initiativeId: "INIT1",
			initiativeReference: "INIT_1",
			lastActivityAt: "2026-12-16T15:05:00.000Z",
			phase: "executing",
			reference: "ORUN_0001",
			stale: false,
			startedAt: "2026-12-16T15:00:00.000Z",
			startedBy: "orchestrator",
			status: "running",
			stopReason: null,
			stoppedBy: null,
			subRuns: [],
			summary: "Running wave 2 builders",
			workspaceLabel: "agent-issues",
			...overrides
		};
	}

	it("shows an active-run banner on Overview for running and stale runs, hides it when inactive, and opens the Runs tab from the banner", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Live orchestration" });
		const store = makeStore(makeBundle(initiative));

		// No active run: no banner.
		store.projectOrchestrationRunsCache.set({
			data: [makeRun({ endedAt: "2026-12-16T14:50:00.000Z", endedBy: "orchestrator", status: "completed" })],
			error: null,
			loading: false
		});
		const view = await mountView(store);
		expect(view.shadowRoot?.querySelector("[data-orchestration-banner]")).toBeNull();

		// Running run: banner appears with phase, wave, and active sub-run count.
		store.projectOrchestrationRunsCache.set({
			data: [
				makeRun({
					currentWave: 2,
					phase: "executing",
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
							runId: "run-1",
							startedAt: "2026-12-16T15:01:00.000Z",
							status: "running",
							summary: "Building site UI",
							wave: 2
						}
					]
				})
			],
			error: null,
			loading: false
		});
		await view.updateComplete;

		const activeBanner = view.shadowRoot?.querySelector<HTMLElement>("[data-orchestration-banner]");
		expect(activeBanner).not.toBeNull();
		expect(activeBanner?.dataset.stale).toBe("false");
		expect(activeBanner?.textContent).toContain("Orchestrating");
		expect(activeBanner?.textContent).toContain("ORUN_ACTIVE");
		expect(activeBanner?.textContent).toContain("executing");
		expect(activeBanner?.textContent).toContain("Wave 2");
		expect(activeBanner?.textContent).toContain("1 active sub-run");

		// Stale run: banner reflects Stale state.
		store.projectOrchestrationRunsCache.set({
			data: [makeRun({ reference: "ORUN_STALE", stale: true, status: "running" })],
			error: null,
			loading: false
		});
		await view.updateComplete;

		const staleBanner = view.shadowRoot?.querySelector<HTMLElement>("[data-orchestration-banner]");
		expect(staleBanner).not.toBeNull();
		expect(staleBanner?.dataset.stale).toBe("true");
		expect(staleBanner?.textContent).toContain("Stale");

		// Clicking "View Runs" switches to the Runs tab.
		staleBanner?.querySelector<HTMLButtonElement>('[data-tab="runs"]')?.click();
		await view.updateComplete;
		expect(store.initTab.get()).toBe("runs");
	});

	it("renders the Runs tab with current phase, wave, sub-runs (role, linked issue, status, elapsed time, short note), and recent run history capped at latest 20", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Live orchestration" });
		const issue = makeEntity({ id: "ISS1", kind: "issue", reference: "ISS_1", status: "in-progress", title: "Site UI" });
		const store = makeStore(makeBundle(initiative, { entities: [initiative, issue], issues: [issue] }));

		const activeRun = makeRun({
			currentWave: 3,
			id: "run-active",
			phase: "gap-check",
			reference: "ORUN_WAVE3",
			stale: false,
			status: "running",
			subRuns: [
				{
					endedAt: "2026-12-16T15:04:30.000Z",
					id: "sub-1",
					issueId: "ISS1",
					issueReference: "ISS_1",
					reference: "OSUB_1",
					role: "builder",
					runId: "run-active",
					startedAt: "2026-12-16T15:01:00.000Z",
					status: "completed",
					summary: "Implemented Runs tab",
					wave: 3
				},
				{
					endedAt: null,
					id: "sub-2",
					issueId: null,
					issueReference: "ISS_2",
					reference: "OSUB_2",
					role: "gap-checker",
					runId: "run-active",
					startedAt: "2026-12-16T15:04:35.000Z",
					status: "running",
					summary: "Checking acceptance criteria",
					wave: 3
				},
				{
					endedAt: "2026-12-16T15:00:45.000Z",
					id: "sub-0",
					issueId: null,
					issueReference: "ISS_0",
					reference: "OSUB_0",
					role: "builder",
					runId: "run-active",
					startedAt: "2026-12-16T15:00:10.000Z",
					status: "completed",
					summary: "Completed earlier wave",
					wave: 1
				}
			]
		});
		const historyRuns = Array.from({ length: 24 }, (_, index) =>
			makeRun({
				endedAt: "2026-12-16T14:00:00.000Z",
				endedBy: "orchestrator",
				id: `run-hist-${index}`,
				reference: `ORUN_HIST_${index}`,
				status: index % 2 === 0 ? "completed" : "stopped",
				stopReason: index % 2 === 0 ? null : "Tracker-only manual stop"
			})
		);

		store.initiativeOrchestrationRunsCache.set(new Map([
			["INIT1", { data: [activeRun, ...historyRuns], error: null, loading: false }]
		]));
		store.setInitTab("runs");

		const view = await mountView(store);
		await view.updateComplete;

		expect(tabLabels(view)).toContain("Runs");
		const activeSection = view.shadowRoot?.querySelector("[data-initiative-active-run]");
		expect(activeSection?.textContent).toContain("gap-check");
		expect(activeSection?.textContent).toContain("Wave 3");
		const waveGroups = [...activeSection?.querySelectorAll<HTMLElement>("[data-wave-group]") ?? []];
		expect(waveGroups.map((group) => group.dataset.waveGroup)).toEqual(["1", "3"]);
		expect(waveGroups[0]?.querySelector('[data-subrun-ref="OSUB_0"]')).not.toBeNull();
		expect(waveGroups[1]?.classList.contains("is-current")).toBe(true);
		expect(waveGroups[1]?.querySelectorAll("[data-subrun-ref]").length).toBe(2);

		const subRun1 = view.shadowRoot?.querySelector('[data-subrun-ref="OSUB_1"]');
		expect(subRun1?.textContent).toContain("builder");
		expect(subRun1?.textContent).toContain("ISS_1");
		expect(subRun1?.textContent).toContain("completed");
		expect(subRun1?.textContent).toContain("3m 30s");
		expect(subRun1?.textContent).toContain("Implemented Runs tab");

		const subRun2 = view.shadowRoot?.querySelector('[data-subrun-ref="OSUB_2"]');
		expect(subRun2?.textContent).toContain("gap-checker");
		expect(subRun2?.textContent).toContain("ISS_2");
		expect(subRun2?.textContent).toContain("running");
		expect(subRun2?.textContent).toContain("Checking acceptance criteria");

		// History is capped at latest 20.
		expect(view.shadowRoot?.querySelectorAll("[data-initiative-recent-run]").length).toBe(20);

		// Clicking linked issue button navigates to that issue.
		subRun1?.querySelector<HTMLButtonElement>('[data-open-issue="ISS1"]')?.click();
		await settleNavigation(store);
		expect(store.selectedId.get()).toBe("ISS1");
	});

	it("exposes a tracker-only Stop run button with clear notice on active and stale runs in the Runs tab and refreshes live state right away", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Live orchestration" });
		const store = makeStore(makeBundle(initiative));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		const staleRun = makeRun({
			id: "run-stale",
			reference: "ORUN_STALE_STOP",
			stale: true,
			status: "running"
		});
		const stoppedRun = makeRun({
			...staleRun,
			endedAt: "2026-12-16T15:30:00.000Z",
			endedBy: "user",
			stale: false,
			status: "stopped",
			stoppedBy: "user-1"
		});

		store.projectOrchestrationRunsCache.set({ data: [staleRun], error: null, loading: false });
		store.initiativeOrchestrationRunsCache.set(new Map([
			["INIT1", { data: [staleRun], error: null, loading: false }]
		]));
		store.setInitTab("runs");

		const fetchCalls: Array<{ method: string; url: string }> = [];
		const originalFetch = globalThis.fetch;
		globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			fetchCalls.push({ method: init?.method ?? "GET", url });
			if (url.includes("/api/orchestration/stop")) {
				return new Response(JSON.stringify({
					event: { category: "orchestration", type: "snapshot-changed" },
					result: stoppedRun
				}), { status: 200 });
			}
			if (url.includes("/api/orchestration/initiative-runs") || url.includes("/api/orchestration/runs")) {
				return new Response(JSON.stringify({ runs: [stoppedRun] }), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		}) as typeof fetch;

		try {
			const view = await mountView(store);
			await view.updateComplete;

			const notice = view.shadowRoot?.querySelector("[data-tracker-only-stop-notice]");
			expect(notice?.textContent).toContain("tracker state only");
			expect(notice?.textContent).toContain("does not kill");

			const stopButton = view.shadowRoot?.querySelector<HTMLButtonElement>('[data-stop-run="ORUN_STALE_STOP"]');
			expect(stopButton).not.toBeNull();
			expect(stopButton?.textContent?.trim()).toBe("Stop run");

			stopButton?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			expect(fetchCalls.some((call) => call.method === "POST" && call.url.includes("/api/orchestration/stop"))).toBe(true);
			expect(store.activeOrchestrationRunForInitiative("INIT1")).toBeNull();
			expect(view.shadowRoot?.querySelector("[data-initiative-active-run]")).toBeNull();
			expect(view.shadowRoot?.querySelector('[data-initiative-recent-run="ORUN_STALE_STOP"]')?.getAttribute("data-run-status")).toBe("stopped");
		} finally {
			globalThis.fetch = originalFetch;
		}
	});
});

describe("initiative detail Asana sync panel", () => {
	it("displays External-tracker link status, linked Asana task, Managed tracker subtask, and last push timestamp without any token inputs", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Asana sync" });
		const store = makeStore(makeBundle(initiative));
		store.externalTrackerLinksCache.set(new Map([
			["INIT1", {
				data: {
					link: {
						createdAt: "2026-12-19T00:00:00.000Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: "2026-12-19T01:30:00.000Z",
						lastPushHash: "abc123",
						managedSubtaskId: "999888777",
						parentExternalId: "1209876543210987",
						provider: "asana",
						updatedAt: "2026-12-19T01:30:00.000Z"
					},
					linked: true
				},
				error: null,
				loading: false
			}]
		]));

		const view = await mountView(store);

		// Overview stays quiet and shows a compact status chip that opens Integrations.
		expect(view.shadowRoot?.querySelector("[data-asana-sync-panel]")).toBeNull();
		const statusChip = view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-status-chip="linked"]');
		expect(statusChip).not.toBeNull();
		expect(statusChip?.textContent?.trim()).toBe("Asana · Linked");

		statusChip?.click();
		await view.updateComplete;

		const panel = view.shadowRoot?.querySelector("[data-asana-sync-panel]");
		expect(panel).not.toBeNull();
		expect(panel?.querySelector('[data-asana-link-status="linked"]')?.textContent?.trim()).toBe("Linked");
		expect(panel?.querySelector('[data-asana-parent-id="1209876543210987"]')?.textContent?.trim()).toBe("1209876543210987");
		expect(panel?.querySelector('[data-asana-subtask-id="999888777"]')?.textContent?.trim()).toBe("999888777");
		expect(panel?.querySelector("[data-asana-last-push]")?.textContent?.trim()).not.toBe("Never pushed");
		expect(panel?.querySelector('input[type="password"]')).toBeNull();
	});

	it("links by Asana URL, relinks by GID, and unlinks from the initiative detail view", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Asana sync" });
		const store = makeStore(makeBundle(initiative));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		const fetchCalls: Array<{ body: unknown; method: string; url: string }> = [];
		const originalFetch = globalThis.fetch;
		globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			const body = init?.body ? JSON.parse(String(init.body)) : null;
			fetchCalls.push({ body, method, url });

			if (url.includes("/api/external-tracker/link")) {
				return new Response(JSON.stringify({
					link: {
						createdAt: "2026-12-19T00:00:00.000Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: null,
						lastPushHash: null,
						managedSubtaskId: null,
						parentExternalId: "1209876543210987",
						provider: "asana",
						updatedAt: "2026-12-19T00:00:00.000Z"
					},
					verifiedTask: {
						completed: false,
						gid: "1209876543210987",
						name: "Roadmap Task",
						permalinkUrl: "https://app.asana.com/0/1/1209876543210987"
					}
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/relink")) {
				return new Response(JSON.stringify({
					link: {
						createdAt: "2026-12-19T00:00:00.000Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: null,
						lastPushHash: null,
						managedSubtaskId: null,
						parentExternalId: "1209876543210999",
						provider: "asana",
						updatedAt: "2026-12-19T00:05:00.000Z"
					},
					verifiedTask: {
						completed: false,
						gid: "1209876543210999",
						name: "Updated Roadmap Task",
						permalinkUrl: "https://app.asana.com/0/1/1209876543210999"
					}
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/unlink")) {
				return new Response(JSON.stringify({
					initiativeId: "INIT1",
					provider: "asana",
					unlinked: true
				}), { status: 200 });
			}
			return new Response(JSON.stringify({}), { status: 200 });
		}) as typeof fetch;

		try {
			store.initTab.set("integrations");
			const view = await mountView(store);

			const targetInput = view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-target-input]");
			expect(targetInput).not.toBeNull();
			targetInput!.value = "https://app.asana.com/0/1/1209876543210987";
			targetInput!.dispatchEvent(new Event("input", { bubbles: true }));
			await view.updateComplete;

			view.shadowRoot?.querySelector<HTMLFormElement>('[data-asana-link-form="link"]')?.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			expect(view.shadowRoot?.querySelector('[data-asana-link-status="linked"]')).not.toBeNull();
			expect(view.shadowRoot?.querySelector('[data-asana-parent-id="1209876543210987"]')).not.toBeNull();

			// Open relink form and submit a new GID.
			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="open-relink"]')?.click();
			await view.updateComplete;
			const relinkInput = view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-target-input]");
			relinkInput!.value = "1209876543210999";
			relinkInput!.dispatchEvent(new Event("input", { bubbles: true }));
			await view.updateComplete;

			view.shadowRoot?.querySelector<HTMLFormElement>('[data-asana-link-form="relink"]')?.dispatchEvent(new Event("submit", { bubbles: true, cancelable: true }));
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			expect(view.shadowRoot?.querySelector('[data-asana-parent-id="1209876543210999"]')).not.toBeNull();

			// Unlink the initiative.
			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="unlink"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			expect(view.shadowRoot?.querySelector('[data-asana-link-status="unlinked"]')).not.toBeNull();
			expect(fetchCalls.map((call) => `${call.method} ${new URL(call.url, "http://localhost").pathname}`)).toEqual([
				"POST /api/external-tracker/link",
				"POST /api/external-tracker/relink",
				"POST /api/external-tracker/unlink"
			]);
		} finally {
			globalThis.fetch = originalFetch;
		}
	});

	it("opens a dry-run Progress summary preview without triggering any Asana push write", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Asana sync" });
		const store = makeStore(makeBundle(initiative));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");

		const fetchCalls: Array<{ method: string; url: string }> = [];
		const originalFetch = globalThis.fetch;
		globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			fetchCalls.push({ method: init?.method ?? "GET", url });
			return new Response(JSON.stringify({
				contentHash: "hash123",
				dryRun: true,
				htmlNotes: "<body><h1>Asana sync (INIT_1)</h1></body>",
				lastUpdatedAt: "2026-12-19T02:00:00Z",
				link: null,
				linked: false,
				provider: "asana",
				summary: {
					counts: { activeTotal: 2, blocked: 0, deferred: 1, done: 1, inProgress: 0, inProgressAndBlocked: 0, remaining: 1 },
					done: [{ id: "ISS1", reference: "ISS_1", shortReference: "ISS_S1", status: "done", title: "Done issue" }],
					inProgressAndBlocked: [],
					initiativeId: "INIT1",
					initiativeReference: "INIT_1",
					initiativeShortReference: "INIT_S1",
					initiativeStatus: "active",
					initiativeTitle: "Asana sync",
					remaining: [{ id: "ISS2", reference: "ISS_2", shortReference: "ISS_S2", status: "todo", title: "Remaining issue" }],
					shouldCompleteSubtask: false
				}
			}), { status: 200 });
		}) as typeof fetch;

		try {
			store.initTab.set("integrations");
			const view = await mountView(store);

			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="preview"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			const previewPanel = view.shadowRoot?.querySelector("[data-asana-preview-panel]");
			expect(previewPanel).not.toBeNull();
			expect(previewPanel?.textContent).toContain("Dry run — no Asana write");
			expect(previewPanel?.textContent).toContain("1/2 active issues done");
			expect(previewPanel?.textContent).toContain("1 deferred");
			expect(previewPanel?.textContent).toContain("Done issue");
			expect(previewPanel?.textContent).toContain("Remaining issue");
			expect(fetchCalls.every((call) => call.method === "GET" && call.url.includes("/api/external-tracker/preview"))).toBe(true);

			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="close-preview"]')?.click();
			await view.updateComplete;
			expect(view.shadowRoot?.querySelector("[data-asana-preview-panel]")).toBeNull();
		} finally {
			globalThis.fetch = originalFetch;
		}
	});

	it("shows clear success, subtask-recreated, and missing-token error feedback on manual push", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Asana sync" });
		const store = makeStore(makeBundle(initiative));
		store.selectedTenant.set("demo");
		store.selectedProjectId.set("PROJ1");
		store.externalTrackerLinksCache.set(new Map([
			["INIT1", {
				data: {
					link: {
						createdAt: "2026-12-19T00:00:00.000Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: null,
						lastPushHash: null,
						managedSubtaskId: "444333222",
						parentExternalId: "1209876543210987",
						provider: "asana",
						updatedAt: "2026-12-19T00:00:00.000Z"
					},
					linked: true
				},
				error: null,
				loading: false
			}]
		]));

		let attempt = 0;
		const originalFetch = globalThis.fetch;
		globalThis.fetch = (async () => {
			attempt += 1;
			if (attempt === 1) {
				return new Response(JSON.stringify({
					completed: false,
					contentHash: "hash1",
					created: false,
					htmlNotes: "<body></body>",
					lastUpdatedAt: "2026-12-19T02:10:00Z",
					link: {
						createdAt: "2026-12-19T00:00:00.000Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: "2026-12-19T02:10:00Z",
						lastPushHash: "hash1",
						managedSubtaskId: "555666777",
						parentExternalId: "1209876543210987",
						provider: "asana",
						updatedAt: "2026-12-19T02:10:00Z"
					},
					provider: "asana",
					recreated: true,
					subtask: { completed: false, gid: "555666777", name: "Logbook Progress", permalinkUrl: null },
					summary: {
						counts: { activeTotal: 1, blocked: 0, deferred: 0, done: 0, inProgress: 0, inProgressAndBlocked: 0, remaining: 1 },
						done: [],
						inProgressAndBlocked: [],
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						initiativeShortReference: "INIT_S1",
						initiativeStatus: "active",
						initiativeTitle: "Asana sync",
						remaining: [],
						shouldCompleteSubtask: false
					}
				}), { status: 200 });
			}
			return new Response(JSON.stringify({
				error: "No Asana Personal Access Token is configured. Set ASANA_ACCESS_TOKEN or run `alog asana token set`."
			}), { status: 422 });
		}) as typeof fetch;

		try {
			store.initTab.set("integrations");
			const view = await mountView(store);

			// First push: subtask recreated.
			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="push"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			const recreatedFeedback = view.shadowRoot?.querySelector('[data-asana-feedback-kind="recreated"]');
			expect(recreatedFeedback).not.toBeNull();
			expect(recreatedFeedback?.textContent).toContain("Recreated Managed tracker subtask 555666777");
			expect(view.shadowRoot?.querySelector('[data-asana-subtask-id="555666777"]')).not.toBeNull();

			// Second push: missing token error.
			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="push"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			const errorFeedback = view.shadowRoot?.querySelector('[data-asana-feedback-kind="error"]');
			expect(errorFeedback).not.toBeNull();
			expect(errorFeedback?.getAttribute("role")).toBe("alert");
			expect(errorFeedback?.textContent).toContain("No Asana Personal Access Token is configured");
		} finally {
			globalThis.fetch = originalFetch;
		}
	});

	it("places Push to board next to Link existing Asana task when unlinked and links to Project settings when unconfigured", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Board push" });
		const store = makeStore(makeBundle(initiative));
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 0,
				settings: { externalTrackers: { asana: null } },
				updatedAt: null
			},
			error: null,
			loading: false
		});
		store.externalTrackerLinksCache.set(new Map([
			["INIT1", { data: { link: null, linked: false }, error: null, loading: false }]
		]));
		store.initTab.set("integrations");

		const view = await mountView(store);

		expect(view.shadowRoot?.querySelector("[data-asana-push-to-board-panel]")).not.toBeNull();
		expect(view.shadowRoot?.querySelector("[data-asana-link-existing-panel]")).not.toBeNull();
		const openSettingsButton = view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="open-project-settings"]');
		expect(openSettingsButton).not.toBeNull();

		openSettingsButton?.click();
		expect(store.activeSection.get()).toBe("settings");
	});

	it("pushes an unlinked initiative to the configured Asana board with an optional column override", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Board push" });
		const store = makeStore(makeBundle(initiative));
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 1,
				settings: {
					externalTrackers: {
						asana: {
							boardGid: "1200001",
							boardName: "Engineering Roadmap",
							defaultColumnGid: "2200001",
							defaultColumnName: "Backlog",
							workspaceGid: "1100001",
							workspaceName: "Acme"
						}
					}
				},
				updatedAt: "2026-12-19T12:00:00Z"
			},
			error: null,
			loading: false
		});
		store.externalTrackerLinksCache.set(new Map([
			["INIT1", { data: { link: null, linked: false }, error: null, loading: false }]
		]));

		const originalFetch = globalThis.fetch;
		const requests: Array<{ body?: Record<string, unknown>; url: string }> = [];
		globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const body = init?.body ? JSON.parse(String(init.body)) as Record<string, unknown> : undefined;
			requests.push({ body, url });
			if (url.includes("/api/external-tracker/sections")) {
				return new Response(JSON.stringify({
					board: {
						archived: false,
						gid: "1200001",
						name: "Engineering Roadmap",
						permalinkUrl: "https://app.asana.com/0/1200001/board",
						workspaceGid: "1100001",
						workspaceName: "Acme"
					},
					provider: "asana",
					sections: [
						{ gid: "2200001", name: "Backlog" },
						{ gid: "2200002", name: "In Progress" }
					]
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/push-to-board")) {
				return new Response(JSON.stringify({
					boardGid: "1200001",
					boardName: "Engineering Roadmap",
					columnGid: "2200002",
					columnName: "In Progress",
					completed: false,
					contentHash: "hash-1",
					htmlNotes: "<body><h1>Board push (INIT_1)</h1></body>",
					lastUpdatedAt: "2026-12-19T12:05:00Z",
					link: {
						createdAt: "2026-12-19T12:05:00Z",
						id: "link-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: "2026-12-19T12:05:00Z",
						lastPushHash: "hash-1",
						managedSubtaskId: "9900002",
						parentExternalId: "9900001",
						provider: "asana",
						updatedAt: "2026-12-19T12:05:00Z"
					},
					parentTask: {
						completed: false,
						gid: "9900001",
						name: "Board push",
						permalinkUrl: "https://app.asana.com/0/1200001/9900001"
					},
					provider: "asana",
					subtask: {
						completed: false,
						gid: "9900002",
						name: "Progress summary",
						permalinkUrl: "https://app.asana.com/0/1200001/9900002"
					},
					summary: {
						counts: { blocked: 0, deferred: 0, done: 0, inProgress: 1, todo: 1, total: 2 },
						done: [],
						inProgressAndBlocked: [],
						initiativeReference: "INIT_1",
						initiativeTitle: "Board push",
						remaining: []
					}
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		}) as typeof fetch;

		try {
			store.initTab.set("integrations");
			const view = await mountView(store);

			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="load-board-columns"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			const columnSelect = view.shadowRoot?.querySelector<HTMLElement & { value: string }>("[data-asana-push-column-select]");
			expect(columnSelect?.tagName.toLowerCase()).toBe("logbook-select");
			columnSelect!.value = "2200002";
			columnSelect!.dispatchEvent(new Event("change", { bubbles: true }));
			await view.updateComplete;

			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="push-to-board"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			const pushCall = requests.find((entry) => entry.url.includes("/api/external-tracker/push-to-board"));
			expect(pushCall?.body).toEqual({
				column: "2200002",
				initiativeId: "INIT1",
				provider: "asana"
			});
			expect(view.shadowRoot?.querySelector('[data-asana-link-status="linked"]')).not.toBeNull();
			expect(view.shadowRoot?.querySelector('[data-asana-parent-id="9900001"]')).not.toBeNull();
			const feedback = view.shadowRoot?.querySelector('[data-asana-feedback-kind="success"]');
			expect(feedback?.textContent).toContain("Created parent Asana task 9900001");
			expect(feedback?.textContent).toContain("In Progress");
		} finally {
			globalThis.fetch = originalFetch;
		}
	});

	it("shows parent task GID/URL guidance and keeps the linked Push action on partial failure", async () => {
		const initiative = makeEntity({ id: "INIT1", kind: "initiative", reference: "INIT_1", status: "active", title: "Board push" });
		const store = makeStore(makeBundle(initiative));
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 1,
				settings: {
					externalTrackers: {
						asana: {
							boardGid: "1200001",
							boardName: "Engineering Roadmap"
						}
					}
				},
				updatedAt: "2026-12-19T12:00:00Z"
			},
			error: null,
			loading: false
		});
		store.externalTrackerLinksCache.set(new Map([
			["INIT1", { data: { link: null, linked: false }, error: null, loading: false }]
		]));

		const originalFetch = globalThis.fetch;
		globalThis.fetch = (async (input: RequestInfo | URL) => {
			const url = String(input);
			if (url.includes("/api/external-tracker/push-to-board")) {
				return new Response(JSON.stringify({
					data: {
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						linkId: "link-partial-1",
						parentTaskGid: "9900777",
						parentTaskName: "Board push",
						parentTaskUrl: "https://app.asana.com/0/1200001/9900777",
						partialFailure: true,
						provider: "asana"
					},
					error: "Created Asana parent task 9900777, but pushing the Managed tracker subtask failed."
				}), { status: 422 });
			}
			if (url.includes("/api/external-tracker/link")) {
				return new Response(JSON.stringify({
					link: {
						createdAt: "2026-12-19T12:05:00Z",
						id: "link-partial-1",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: null,
						lastPushHash: null,
						managedSubtaskId: null,
						parentExternalId: "9900777",
						provider: "asana",
						updatedAt: "2026-12-19T12:05:00Z"
					},
					linked: true
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		}) as typeof fetch;

		try {
			store.initTab.set("integrations");
			const view = await mountView(store);

			view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="push-to-board"]')?.click();
			await new Promise((resolve) => setTimeout(resolve, 20));
			await view.updateComplete;

			// Link was retained so the panel is now linked and offers normal Push to Asana.
			expect(view.shadowRoot?.querySelector('[data-asana-link-status="linked"]')).not.toBeNull();
			expect(view.shadowRoot?.querySelector('[data-asana-action="push"]')).not.toBeNull();
			const partialBanner = view.shadowRoot?.querySelector('[data-asana-partial-failure="true"]');
			expect(partialBanner).not.toBeNull();
			expect(partialBanner?.getAttribute("data-asana-feedback-kind")).toBe("error");
			const parentAnchor = partialBanner?.querySelector<HTMLAnchorElement>('[data-asana-partial-parent-gid="9900777"]');
			expect(parentAnchor?.getAttribute("href")).toBe("https://app.asana.com/0/1200001/9900777");
			expect(partialBanner?.textContent).toContain("Push to Asana");
		} finally {
			globalThis.fetch = originalFetch;
		}
	});
});
