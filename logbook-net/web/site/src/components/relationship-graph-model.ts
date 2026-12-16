import type { GraphEdge, GraphNode, RelationshipGraph } from "../models.js";

/** Depth limit of the graph view. `all` shows every node that is linked to the focus node. */
export type GraphDepth = 1 | 2 | 3 | "all";

export const GRAPH_DEPTHS: readonly GraphDepth[] = [1, 2, 3, "all"];

/** The link styles of the graph. Each relation type maps to one style. */
export type GraphLinkStyle = "blocks" | "fixes" | "constrains" | "contains" | "informs";

export type ForceNode = {
	id: string;
	key: string;
	recordId: string;
	label: string;
	fullLabel: string;
	kind: string;
	status?: string;
	degree: number;
	focus: boolean;
};

export type ForceLink = {
	source: string;
	target: string;
	label: string;
	style: GraphLinkStyle;
};

export type ForceGraphData = {
	nodes: ForceNode[];
	links: ForceLink[];
};

export type GraphConnection = {
	key: string;
	label: string;
	kind: string;
	relation: string;
	direction: "in" | "out";
	status?: string;
};

const RELATION_STYLES: Record<string, GraphLinkStyle> = {
	blocks: "blocks",
	constrains: "constrains",
	contains: "contains",
	fixes: "fixes",
	informs: "informs",
	records: "contains",
	relatesTo: "informs",
	resolves: "fixes"
};

/** Maps a relation type to a link style. An edge without a label is a containment edge. */
export function linkStyleFor(relation: string | undefined): GraphLinkStyle {
	return relation ? RELATION_STYLES[relation] ?? "informs" : "contains";
}

/** The nodes that are linked to `key`, in any direction. */
export function neighborKeys(links: readonly { source: string; target: string }[], key: string): Set<string> {
	const neighbors = new Set<string>([key]);
	for (const link of links) {
		if (link.source === key) {
			neighbors.add(link.target);
		} else if (link.target === key) {
			neighbors.add(link.source);
		}
	}
	return neighbors;
}

/** Keeps the nodes within `depth` steps of the focus key (edges in any direction). A focus key that is not in the graph keeps all nodes. */
export function filterByDepth(graph: RelationshipGraph, focusKey: string | undefined, depth: GraphDepth): RelationshipGraph {
	if (depth === "all" || !focusKey || !graph.nodes.some((node) => node.key === focusKey)) {
		return graph;
	}

	const reached = new Set<string>([focusKey]);
	let frontier = [focusKey];
	for (let step = 0; step < depth && frontier.length > 0; step += 1) {
		const current = new Set(frontier);
		const next: string[] = [];
		for (const edge of graph.edges) {
			const other = current.has(edge.from) ? edge.to : current.has(edge.to) ? edge.from : undefined;
			if (other !== undefined && !reached.has(other)) {
				reached.add(other);
				next.push(other);
			}
		}
		frontier = next;
	}

	return {
		columns: graph.columns,
		edges: graph.edges.filter((edge) => reached.has(edge.from) && reached.has(edge.to)),
		nodes: graph.nodes.filter((node) => reached.has(node.key))
	};
}

/** Converts a Logbook relationship graph to force-graph data. Edges to missing nodes and duplicate edges are dropped. */
export function toForceGraphData(graph: RelationshipGraph, focusKey: string | undefined): ForceGraphData {
	const keys = new Set(graph.nodes.map((node) => node.key));
	const seen = new Set<string>();
	const links: ForceLink[] = [];
	for (const edge of graph.edges) {
		if (!keys.has(edge.from) || !keys.has(edge.to) || edge.from === edge.to) {
			continue;
		}
		const label = edge.label ?? "contains";
		const id = `${edge.from}\u0000${label}\u0000${edge.to}`;
		if (seen.has(id)) {
			continue;
		}
		seen.add(id);
		links.push({ label, source: edge.from, style: linkStyleFor(edge.label), target: edge.to });
	}

	const degree = new Map<string, number>();
	for (const link of links) {
		degree.set(link.source, (degree.get(link.source) ?? 0) + 1);
		degree.set(link.target, (degree.get(link.target) ?? 0) + 1);
	}

	const nodes: ForceNode[] = graph.nodes.map((node: GraphNode) => ({
		degree: degree.get(node.key) ?? 0,
		focus: node.key === focusKey,
		fullLabel: node.fullLabel || node.label,
		id: node.key,
		key: node.key,
		kind: node.kind,
		label: node.label,
		recordId: node.id,
		status: node.status
	}));

	return { links, nodes };
}

/** The list entries for the connections side list: every link of the node, sorted by relation and label. */
export function connectionsFor(data: ForceGraphData, key: string): GraphConnection[] {
	const nodeByKey = new Map(data.nodes.map((node) => [node.key, node]));
	const result: GraphConnection[] = [];
	for (const link of data.links) {
		const other = link.source === key ? link.target : link.target === key ? link.source : undefined;
		const node = other ? nodeByKey.get(other) : undefined;
		if (!node) {
			continue;
		}
		result.push({
			direction: link.source === key ? "out" : "in",
			key: node.key,
			kind: node.kind,
			label: node.fullLabel,
			relation: link.label,
			status: node.status
		});
	}
	return result.sort((left, right) => left.relation.localeCompare(right.relation) || left.label.localeCompare(right.label));
}

export type { GraphEdge };

const KIND_TOKENS: Record<string, string> = {
	adr: "--graph-adr",
	debt: "--graph-debt",
	epic: "--graph-epic",
	initiative: "--graph-initiative",
	issue: "--graph-issue",
	plan: "--graph-adr",
	prd: "--success",
	project: "--graph-project",
	story: "--graph-story"
};

/** The theme token that colors a record kind. An unknown kind uses `--muted`. */
export function kindColorToken(kind: string): string {
	return KIND_TOKENS[kind] ?? "--muted";
}

/** The theme token of the ring of a status, or undefined when the status has no ring. */
export function statusRingToken(status: string | undefined): string | undefined {
	if (status === "blocked") {
		return "--danger";
	}
	return status === "done" ? "--done" : undefined;
}

/** The theme token of a link style. */
export const LINK_STYLE_TOKENS: Record<GraphLinkStyle, string> = {
	blocks: "--danger",
	constrains: "--warn",
	contains: "--graph-edge",
	fixes: "--done",
	informs: "--graph-edge-muted"
};

/** The zoom that fits a graph box in a view. It never goes above `maxFitZoom`, so a small graph stays small. */
export function fitScale(box: { x: [number, number]; y: [number, number] }, width: number, height: number, padding: number, maxFitZoom: number): number {
	const [left, right] = box.x;
	const [top, bottom] = box.y;
	return Math.min((width - 2 * padding) / Math.max(right - left, 1), (height - 2 * padding) / Math.max(bottom - top, 1), maxFitZoom);
}

/** The dash pattern of a link style, in screen pixels at `scale`. `null` is a solid line. */
export function linkDashFor(style: GraphLinkStyle, scale: number): number[] | null {
	if (style === "constrains") {
		return [4 / scale, 3 / scale];
	}
	return style === "informs" ? [1 / scale, 2 / scale] : null;
}

/** The fade level (1 is dimmed) of a node while another node is hovered. Without a highlight set, no node is dimmed. */
export function nodeDimTarget(highlighted: ReadonlySet<string> | undefined, key: string): 0 | 1 {
	return highlighted && !highlighted.has(key) ? 1 : 0;
}

/** The fade level of a link while a node is hovered: a link that does not touch the hovered node is dimmed. */
export function linkDimTarget(hoveredKey: string | undefined, source: string | number | undefined, target: string | number | undefined): 0 | 1 {
	return hoveredKey && source !== hoveredKey && target !== hoveredKey ? 1 : 0;
}
