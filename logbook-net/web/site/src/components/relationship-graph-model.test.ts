import { describe, expect, it } from "vitest";
import type { RelationshipGraph } from "../models.js";
import { connectionsFor, filterByDepth, fitScale, linkDashFor, linkDimTarget, nodeDimTarget, kindColorToken, linkStyleFor, neighborKeys, statusRingToken, toForceGraphData } from "./relationship-graph-model.js";

function makeGraph(): RelationshipGraph {
	const node = (key: string, kind: string, status?: string) => ({ col: 0, fullLabel: `Full ${key}`, id: `id-${key}`, key, kind, label: key, status });
	return {
		columns: [],
		edges: [
			{ from: "P", to: "I1" },
			{ from: "I1", label: "informs", to: "S1" },
			{ from: "S1", label: "resolves", to: "T1" },
			{ from: "T1", label: "blocks", to: "T2" },
			{ from: "T1", label: "blocks", to: "T2" },
			{ from: "T2", label: "blocks", to: "MISSING" }
		],
		nodes: [node("P", "project"), node("I1", "initiative"), node("S1", "story"), node("T1", "issue", "blocked"), node("T2", "issue", "done")]
	};
}

describe("relationship graph model", () => {
	it("maps relation types to link styles", () => {
		expect(linkStyleFor("blocks")).toBe("blocks");
		expect(linkStyleFor("resolves")).toBe("fixes");
		expect(linkStyleFor("fixes")).toBe("fixes");
		expect(linkStyleFor("constrains")).toBe("constrains");
		expect(linkStyleFor(undefined)).toBe("contains");
		expect(linkStyleFor("records")).toBe("contains");
	});

	it("converts a graph, drops missing and duplicate edges, and counts degree", () => {
		const data = toForceGraphData(makeGraph(), "P");
		expect(data.links).toHaveLength(4);
		expect(data.nodes.find((item) => item.key === "T1")?.degree).toBe(2);
		expect(data.nodes.find((item) => item.key === "P")?.focus).toBe(true);
		expect(data.nodes.find((item) => item.key === "T2")?.recordId).toBe("id-T2");
	});

	it("filters by depth from the focus node", () => {
		const keys = (depth: 1 | 2 | 3 | "all") => filterByDepth(makeGraph(), "P", depth).nodes.map((item) => item.key);
		expect(keys(1)).toEqual(["P", "I1"]);
		expect(keys(2)).toEqual(["P", "I1", "S1"]);
		expect(keys(3)).toEqual(["P", "I1", "S1", "T1"]);
		expect(keys("all")).toHaveLength(5);
		expect(filterByDepth(makeGraph(), "unknown", 1).nodes).toHaveLength(5);
	});

	it("lists connections with direction and relation", () => {
		const connections = connectionsFor(toForceGraphData(makeGraph(), "P"), "T1");
		expect(connections.map((item) => [item.key, item.direction, item.relation])).toEqual([
			["T2", "out", "blocks"],
			["S1", "in", "resolves"]
		]);
		expect([...neighborKeys(toForceGraphData(makeGraph(), "P").links, "S1")].sort()).toEqual(["I1", "S1", "T1"]);
	});

	it("maps kinds and statuses to theme tokens", () => {
		expect(kindColorToken("issue")).toBe("--graph-issue");
		expect(kindColorToken("other")).toBe("--muted");
		expect(statusRingToken("blocked")).toBe("--danger");
		expect(statusRingToken("done")).toBe("--done");
		expect(statusRingToken("open")).toBeUndefined();
	});

	it("limits the fit zoom to maxFitZoom and keeps padding", () => {
		const small = { x: [0, 10] as [number, number], y: [0, 10] as [number, number] };
		expect(fitScale(small, 800, 600, 24, 3)).toBe(3);
		const wide = { x: [0, 1000] as [number, number], y: [0, 100] as [number, number] };
		expect(fitScale(wide, 824, 600, 24, 3)).toBeCloseTo(0.776, 3);
	});

	it("gives dash patterns in screen pixels", () => {
		expect(linkDashFor("blocks", 2)).toBeNull();
		expect(linkDashFor("constrains", 2)).toEqual([2, 1.5]);
		expect(linkDashFor("informs", 2)).toEqual([0.5, 1]);
	});

	it("dims nodes and links that are not near the hovered node", () => {
		const links = toForceGraphData(makeGraph(), "P").links;
		const near = neighborKeys(links, "S1");
		expect(nodeDimTarget(near, "I1")).toBe(0);
		expect(nodeDimTarget(near, "P")).toBe(1);
		expect(nodeDimTarget(undefined, "P")).toBe(0);
		expect(linkDimTarget("S1", "I1", "S1")).toBe(0);
		expect(linkDimTarget("S1", "T1", "T2")).toBe(1);
		expect(linkDimTarget(undefined, "T1", "T2")).toBe(0);
	});
});
