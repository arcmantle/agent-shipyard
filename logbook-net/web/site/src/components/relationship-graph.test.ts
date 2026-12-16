import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

const engine = vi.hoisted(() => ({ instances: [] as Array<Record<string, unknown>> }));

vi.mock("force-graph", () => {
	class FakeForceGraph {
		public graphDataValue: { nodes: unknown[]; links: unknown[] } = { links: [], nodes: [] };
		public handlers: Record<string, (...args: never[]) => unknown> = {};
		public destroyed = false;
		constructor() {
			engine.instances.push(this as never);
			const proxy: unknown = new Proxy(this, {
				get: (target, prop: string) => {
					if (prop in target) {
						return (target as never)[prop];
					}
					if (prop === "graphData") {
						return (value?: { nodes: unknown[]; links: unknown[] }) => {
							if (value) {
								target.graphDataValue = value;
								return proxy;
							}
							return target.graphDataValue;
						};
					}
					if (prop === "_destructor") {
						return () => {
							target.destroyed = true;
						};
					}
					if (prop === "zoom") {
						return () => 1;
					}
					if (prop === "d3Force") {
						return () => proxy;
					}
					if (prop.startsWith("on")) {
						return (handler: (...args: never[]) => unknown) => {
							target.handlers[prop] = handler;
							return proxy;
						};
					}
					return () => proxy;
				}
			});
			return proxy as never;
		}
	}
	return { default: FakeForceGraph };
});

import "./relationship-graph.js";
import type { RelationshipGraph } from "../models.js";

function makeGraph(): RelationshipGraph {
	return {
		columns: ["Initiative", "PRDs & ADRs", "User stories", "Issues"],
		edges: [
			{ from: "INIT1", to: "US1" },
			{ from: "US1", label: "resolves", to: "ISS1" },
			{ from: "ISS1", label: "blocks", to: "ISS2" }
		],
		nodes: [
			{ col: 0, fullLabel: "Console Viewer", id: "INIT1", key: "INIT1", kind: "initiative", label: "Console Viewer" },
			{ col: 2, fullLabel: "Explore the graph", id: "US1", key: "US1", kind: "story", label: "Explore the graph" },
			{ col: 3, fullLabel: "Render nodes", id: "ISS1", key: "ISS1", kind: "issue", label: "Render nodes", status: "done" },
			{ col: 3, fullLabel: "Later work", id: "ISS2", key: "ISS2", kind: "issue", label: "Later work", status: "blocked" }
		]
	};
}

async function mountGraph(graph: RelationshipGraph | null) {
	const view = document.createElement("agent-logbook-relationship-graph");
	view.graph = graph;
	document.body.appendChild(view);
	await view.updateComplete;
	return view;
}

function items(view: HTMLElement) {
	return [...view.shadowRoot!.querySelectorAll<HTMLButtonElement>("button.item.node")];
}

beforeEach(() => {
	engine.instances.length = 0;
});

afterEach(() => {
	document.body.replaceChildren();
});

describe("relationship graph", () => {
	it("renders nothing for an empty graph", async () => {
		const view = await mountGraph(null);
		expect(view.shadowRoot?.querySelector(".canvas") ?? null).toBeNull();
	});

	it("starts one force-graph engine and gives it every node and link", async () => {
		const view = await mountGraph(makeGraph());
		expect(engine.instances).toHaveLength(1);
		const data = (engine.instances[0] as { graphDataValue: { nodes: unknown[]; links: unknown[] } }).graphDataValue;
		expect(data.nodes).toHaveLength(4);
		expect(data.links).toHaveLength(3);
		expect(view.graphData.nodes[0]?.focus).toBe(true);
	});

	it("lists every node in the connections list, most connected first", async () => {
		const view = await mountGraph(makeGraph());
		expect(items(view).map((item) => item.dataset.key)).toEqual(["US1", "ISS1", "INIT1", "ISS2"]);
	});

	it("limits the graph by depth", async () => {
		const view = await mountGraph(makeGraph());
		view.shadowRoot!.querySelector<HTMLButtonElement>('[data-depth="1"]')!.click();
		await view.updateComplete;
		expect(items(view).map((item) => item.dataset.key).sort()).toEqual(["INIT1", "US1"]);
		expect(view.shadowRoot!.querySelector('[data-depth="1"]')!.getAttribute("aria-pressed")).toBe("true");
	});

	it("collapses and expands the connections list", async () => {
		const view = await mountGraph(makeGraph());
		const toggle = view.shadowRoot!.querySelector<HTMLButtonElement>("button.toggle")!;
		const list = view.shadowRoot!.querySelector<HTMLElement>("#connections-list")!;
		expect(toggle.getAttribute("aria-expanded")).toBe("true");
		toggle.click();
		await view.updateComplete;
		expect(toggle.getAttribute("aria-expanded")).toBe("false");
		expect(list.hidden).toBe(true);
	});

	it("moves focus in the connections list with the arrow keys", async () => {
		const view = await mountGraph(makeGraph());
		const [first, second] = items(view);
		first!.focus();
		first!.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, composed: true, key: "ArrowDown" }));
		expect(view.shadowRoot!.activeElement).toBe(second);
		second!.dispatchEvent(new KeyboardEvent("keydown", { bubbles: true, composed: true, key: "End" }));
		expect(view.shadowRoot!.activeElement).toBe(items(view).at(-1));
	});

	it("shows the connections of the highlighted node", async () => {
		const view = await mountGraph(makeGraph());
		items(view)[0]!.focus();
		await view.updateComplete;
		const sub = [...view.shadowRoot!.querySelectorAll<HTMLButtonElement>("button.connection")];
		expect(sub.map((item) => item.dataset.relation)).toEqual(["resolves", "contains"].sort());
	});

	it("emits node-open when a list item is activated", async () => {
		const view = await mountGraph(makeGraph());
		const opened: Array<{ id: string; kind: string }> = [];
		view.addEventListener("node-open", (event) => opened.push((event as CustomEvent<{ id: string; kind: string }>).detail));
		items(view).find((item) => item.dataset.key === "ISS1")!.click();
		expect(opened).toEqual([{ id: "ISS1", kind: "issue" }]);
	});

	it("emits node-open when the engine reports a node click, but not for the project", async () => {
		const graph = makeGraph();
		graph.nodes.unshift({ col: 0, fullLabel: "Project", id: "PRJ", key: "PRJ", kind: "project", label: "Project" });
		const view = await mountGraph(graph);
		const opened: string[] = [];
		view.addEventListener("node-open", (event) => opened.push((event as CustomEvent<{ id: string }>).detail.id));
		const click = (engine.instances[0] as { handlers: Record<string, (node: { key: string }) => void> }).handlers["onNodeClick"]!;
		click({ key: "PRJ" });
		click({ key: "US1" });
		expect(opened).toEqual(["US1"]);
	});

	it("destroys the engine when the element is removed", async () => {
		const view = await mountGraph(makeGraph());
		view.remove();
		expect((engine.instances[0] as { destroyed: boolean }).destroyed).toBe(true);
	});
});
