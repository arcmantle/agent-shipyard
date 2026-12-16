import { forceCollide, forceX, forceY } from "d3-force";
import ForceGraph, { type LinkObject, type NodeObject } from "force-graph";
import { LitElement, css, html, nothing } from "lit";
import type { PropertyValues } from "lit";
import { repeat } from "lit/directives/repeat.js";
import type { RelationshipGraph } from "../models.js";
import { connectionsStyles, handleConnectionsKeydown, renderConnectionsList } from "./relationship-graph-connections.js";
import {
	GRAPH_DEPTHS,
	LINK_STYLE_TOKENS,
	filterByDepth,
	fitScale,
	linkDashFor,
	linkDimTarget,
	nodeDimTarget,
	kindColorToken,
	neighborKeys,
	statusRingToken,
	toForceGraphData,
	type ForceGraphData,
	type ForceLink,
	type ForceNode,
	type GraphDepth
} from "./relationship-graph-model.js";

type GraphNodeObject = ForceNode & NodeObject;
type GraphLinkObject = Omit<ForceLink, "source" | "target"> & LinkObject<GraphNodeObject>;

const FIT_PADDING = 24;
const FIT_DURATION = 400;
const WARMUP_TICKS = 200;
const COOLDOWN_TIME = 1500;
const FADE_DURATION = 250;
const LABEL_ZOOM = 2.5;
const LINK_DISTANCE = 70;
const CHARGE_STRENGTH = -180;
const CHARGE_RANGE = 4 * LINK_DISTANCE;
const CENTER_STRENGTH = 0.06;
const LABEL_SPACE = 14;

const endKey = (end: GraphLinkObject["source"]): string | number | undefined => typeof end === "object" ? end.id : end;

let colorContext: CanvasRenderingContext2D | null | undefined;
const rgbCache = new Map<string, number[]>();

/** Parses any CSS color through a canvas, which gives `#rrggbb` or `rgba(...)`. */
function toRgb(color: string): number[] {
	let rgb = rgbCache.get(color);
	if (!rgb) {
		try {
			colorContext ??= document.createElement("canvas").getContext("2d");
		} catch {
			colorContext = null;
		}
		let value = "#000000";
		if (colorContext) {
			colorContext.fillStyle = "#000000";
			colorContext.fillStyle = color;
			value = String(colorContext.fillStyle);
		}
		rgb = value.startsWith("#")
			? [1, 3, 5].map((index) => parseInt(value.slice(index, index + 2), 16))
			: (value.match(/[\d.]+/g) ?? []).slice(0, 3).map(Number);
		rgbCache.set(color, rgb);
	}
	return rgb;
}

function mixColors(from: string, to: string, amount: number): string {
	if (amount <= 0 || !to) {
		return from;
	}
	if (amount >= 1 || !from) {
		return to || from;
	}
	const start = toRgb(from);
	const end = toRgb(to);
	return `rgb(${start.map((value, index) => Math.round(value + ((end[index] ?? value) - value) * amount)).join(", ")})`;
}

/**
 * Interactive relationship graph (force-graph and d3-force) with kind-colored nodes, status rings, directional links,
 * crisp HTML labels, depth and fit controls, and a collapsible connections list.
 * Sends `node-open` with `{ id, kind }` when the user clicks a node that is not the project.
 */
class RelationshipGraphView extends LitElement {
	static properties = {
		collapsed: { state: true },
		depth: { converter: (value: string | null) => value === null || value === "all" ? "all" : Number(value), reflect: true },
		focusKey: { attribute: false },
		graph: { attribute: false },
		maxFitZoom: { attribute: "max-fit-zoom", type: Number }
	};

	/** The graph to draw. */
	public graph: RelationshipGraph | null = null;
	/** The key of the focus node. It defaults to the first node. */
	public focusKey: string | undefined = undefined;
	public depth: GraphDepth = "all";
	/** Upper zoom limit of the fit, so a small graph does not fill the area with huge nodes. */
	public maxFitZoom = 3;

	protected engine?: ForceGraph<GraphNodeObject, GraphLinkObject>;
	protected resizeObserver?: ResizeObserver;
	protected themeObserver: MutationObserver | null = null;
	protected styles?: CSSStyleDeclaration;
	protected data: ForceGraphData = { links: [], nodes: [] };
	protected hoveredKey?: string;
	protected highlighted?: Set<string>;
	protected labelElements = new Map<string, HTMLElement>();
	protected fade = new Map<object, number>();
	protected fadeFrame?: number;
	protected fadeTime = 0;
	protected fitPending = false;
	protected activeKey: string | null = null;
	protected collapsed = false;

	connectedCallback(): void {
		super.connectedCallback();
		if (this.hasUpdated) {
			// The engine is destroyed on disconnect, so a moved element must build it again.
			this.requestUpdate();
		}
		this.themeObserver = new MutationObserver(() => this.repaint());
		this.themeObserver.observe(document.documentElement, { attributeFilter: ["data-theme"], attributes: true });
	}

	disconnectedCallback(): void {
		this.themeObserver?.disconnect();
		this.themeObserver = null;
		this.destroyEngine();
		super.disconnectedCallback();
	}

	protected destroyEngine() {
		this.resizeObserver?.disconnect();
		this.resizeObserver = undefined;
		if (this.fadeFrame !== undefined) {
			cancelAnimationFrame(this.fadeFrame);
		}
		this.fadeFrame = undefined;
		this.engine?._destructor();
		this.engine = undefined;
		this.clearLabels();
	}

	/** The graph after the depth filter, as force-graph data. */
	public get graphData(): ForceGraphData {
		return this.data;
	}

	protected effectiveFocusKey(): string | undefined {
		return this.focusKey ?? this.graph?.nodes[0]?.key;
	}

	protected willUpdate(changed: PropertyValues<this>): void {
		if (changed.has("graph") || changed.has("focusKey") || changed.has("depth")) {
			const focusKey = this.effectiveFocusKey();
			const filtered = this.graph ? filterByDepth(this.graph, focusKey, this.depth) : { columns: [], edges: [], nodes: [] };
			this.data = toForceGraphData(filtered, focusKey);
			if (this.activeKey && !this.data.nodes.some((node) => node.key === this.activeKey)) {
				this.activeKey = null;
			}
		}
	}

	protected updated(changed: PropertyValues<this>): void {
		if (this.data.nodes.length === 0) {
			this.destroyEngine();
			return;
		}
		const created = !this.engine;
		this.engine ??= this.createEngine();
		if (this.engine && (created || changed.has("graph") || changed.has("focusKey") || changed.has("depth"))) {
			this.fitPending = true;
			this.hoveredKey = undefined;
			this.highlighted = undefined;
			this.resetFade();
			this.clearLabels();
			this.engine.graphData({
				links: this.data.links.map((link) => ({ ...link })),
				nodes: this.data.nodes.map((node) => ({ ...node }))
			} as never);
		}
	}

	protected createEngine(): ForceGraph<GraphNodeObject, GraphLinkObject> | undefined {
		const container = this.renderRoot.querySelector<HTMLElement>(".canvas");
		if (!container) {
			return undefined;
		}
		try {
			this.styles = getComputedStyle(this);
			const engine = new ForceGraph<GraphNodeObject, GraphLinkObject>(container)
				.width(container.clientWidth)
				.height(container.clientHeight)
				.nodeId("id")
				.nodeRelSize(1.5)
				.nodeVal(this.nodeSize)
				.nodeLabel(this.nodeTooltip)
				.nodeColor(this.nodeColor)
				.nodeCanvasObjectMode(() => "after")
				.nodeCanvasObject(this.paintNodeRings)
				.linkColor(this.linkColor)
				.linkLineDash(this.linkDash)
				.linkDirectionalArrowLength(4)
				.linkDirectionalArrowRelPos(1)
				.linkDirectionalArrowColor(this.linkColor)
				.warmupTicks(WARMUP_TICKS)
				.cooldownTime(COOLDOWN_TIME)
				.onNodeClick(this.onNodeClick)
				.onNodeHover(this.onNodeHover)
				.onNodeDragEnd(this.onNodeDragEnd)
				.onRenderFramePost(this.positionLabels)
				.onEngineStop(this.onEngineStop);
			engine.d3Force("link")?.["distance"]?.(LINK_DISTANCE);
			engine.d3Force("charge")?.["strength"]?.(CHARGE_STRENGTH)?.["distanceMax"]?.(CHARGE_RANGE);
			engine
				.d3Force("x", forceX<GraphNodeObject>(0).strength(CENTER_STRENGTH))
				.d3Force("y", forceY<GraphNodeObject>(0).strength(CENTER_STRENGTH))
				.d3Force("collide", forceCollide<GraphNodeObject>((node) => this.nodeRadius(node) + LABEL_SPACE));

			if (typeof ResizeObserver !== "undefined") {
				this.resizeObserver = new ResizeObserver(([entry]) => {
					if (entry) {
						engine.width(entry.contentRect.width).height(entry.contentRect.height);
					}
				});
				this.resizeObserver.observe(container);
			}
			return engine;
		} catch {
			// The connections list still gives access to every node when the canvas cannot start.
			return undefined;
		}
	}

	protected token(name: string): string {
		return this.styles?.getPropertyValue(name).trim() ?? "";
	}

	protected repaint() {
		this.styles = getComputedStyle(this);
		this.engine?.nodeColor(this.nodeColor).linkColor(this.linkColor).linkDirectionalArrowColor(this.linkColor);
	}

	/** Logarithmic, so a hub stays readable next to its neighbors. */
	protected nodeSize = (node: GraphNodeObject): number => 1 + 1.5 * Math.log2(1 + node.degree);

	protected nodeRadius(node: GraphNodeObject): number {
		return Math.sqrt(this.nodeSize(node)) * (this.engine?.nodeRelSize() ?? 1.5);
	}

	protected nodeTooltip = (node: GraphNodeObject): HTMLElement => {
		const tooltip = document.createElement("div");
		const title = document.createElement("strong");
		title.textContent = node.fullLabel;
		const kind = document.createElement("span");
		kind.textContent = node.status ? `${node.kind} · ${node.status}` : node.kind;
		tooltip.append(title, kind);
		return tooltip;
	};

	protected nodeColor = (node: GraphNodeObject): string =>
		mixColors(this.token(kindColorToken(node.kind)), this.token("--border"), this.fade.get(node) ?? 0);

	/** Draws the focus ring and the status ring after force-graph paints the node circle. */
	protected paintNodeRings = (node: GraphNodeObject, context: CanvasRenderingContext2D, scale: number): void => {
		const statusToken = statusRingToken(node.status);
		const fade = this.fade.get(node) ?? 0;
		const x = node.x ?? 0;
		const y = node.y ?? 0;
		const radius = this.nodeRadius(node);
		if (statusToken) {
			context.beginPath();
			context.arc(x, y, radius + 1.5 / scale, 0, 2 * Math.PI);
			context.strokeStyle = mixColors(this.token(statusToken), this.token("--border"), fade);
			context.lineWidth = 2 / scale;
			context.stroke();
		}
		if (node.focus) {
			context.beginPath();
			context.arc(x, y, radius + (statusToken ? 5 : 3) / scale, 0, 2 * Math.PI);
			context.strokeStyle = mixColors(this.token("--accent"), this.token("--border"), fade);
			context.lineWidth = 1.5 / scale;
			context.stroke();
		}
	};

	protected linkColor = (link: GraphLinkObject): string =>
		mixColors(this.token(LINK_STYLE_TOKENS[link.style]), this.token("--border"), this.fade.get(link) ?? 0);

	/** Dashed for `constrains`, dotted for `informs`, solid otherwise. Kept in screen pixels. */
	protected linkDash = (link: GraphLinkObject): number[] | null => {
		return linkDashFor(link.style, this.engine?.zoom() || 1);
	};

	protected clearLabels() {
		this.labelElements.forEach((element) => element.remove());
		this.labelElements.clear();
	}

	protected positionLabels = (): void => {
		const engine = this.engine;
		const layer = this.renderRoot.querySelector<HTMLElement>(".labels");
		if (!engine || !layer) {
			return;
		}
		const scale = engine.zoom();
		const neighbors = this.hoveredKey ? this.highlighted : undefined;
		for (const node of engine.graphData().nodes) {
			const visible = node.focus || scale >= LABEL_ZOOM || neighbors?.has(node.key) === true;
			let element = this.labelElements.get(node.key);
			if (!visible) {
				if (element) {
					element.hidden = true;
				}
				continue;
			}
			if (!element) {
				element = document.createElement("span");
				element.textContent = node.label;
				element.dataset.key = node.key;
				layer.append(element);
				this.labelElements.set(node.key, element);
			}
			const { x, y } = engine.graph2ScreenCoords(node.x ?? 0, (node.y ?? 0) + this.nodeRadius(node) + 4 / scale);
			element.hidden = false;
			element.style.transform = `translate(${Math.round(x)}px, ${Math.round(y)}px) translateX(-50%)`;
			element.style.color = mixColors(this.token("--text"), this.token("--border"), this.fade.get(node) ?? 0);
		}
	};

	protected nodeFadeTarget(node: GraphNodeObject): number {
		return nodeDimTarget(this.highlighted, node.key);
	}

	protected linkFadeTarget(link: GraphLinkObject): number {
		return linkDimTarget(this.hoveredKey, endKey(link.source), endKey(link.target));
	}

	protected startFade() {
		if (this.fadeFrame !== undefined) {
			return;
		}
		this.fadeTime = performance.now();
		this.fadeFrame = requestAnimationFrame(this.stepFade);
	}

	protected resetFade() {
		if (this.fadeFrame !== undefined) {
			cancelAnimationFrame(this.fadeFrame);
		}
		this.fadeFrame = undefined;
		this.fade.clear();
	}

	protected stepFade = (time: number): void => {
		const engine = this.engine;
		if (!engine) {
			this.fadeFrame = undefined;
			return;
		}
		const reduceMotion = typeof matchMedia === "function" && matchMedia("(prefers-reduced-motion: reduce)").matches;
		const step = reduceMotion ? 1 : Math.max(0, time - this.fadeTime) / FADE_DURATION;
		this.fadeTime = time;

		let moving = false;
		const advance = (item: object, target: number) => {
			const level = this.fade.get(item) ?? 0;
			const next = level < target ? Math.min(target, level + step) : Math.max(target, level - step);
			this.fade.set(item, next);
			moving ||= next !== target;
		};
		const { links, nodes } = engine.graphData();
		nodes.forEach((node) => advance(node, this.nodeFadeTarget(node)));
		links.forEach((link) => advance(link, this.linkFadeTarget(link)));
		engine.nodeColor(this.nodeColor).linkColor(this.linkColor).linkDirectionalArrowColor(this.linkColor);
		this.fadeFrame = moving ? requestAnimationFrame(this.stepFade) : undefined;
	};

	/** Dims every node that is not the node `key` or its neighbor. A null key clears the dimming. */
	public highlight(key: string | null) {
		this.hoveredKey = key ?? undefined;
		this.highlighted = key ? neighborKeys(this.data.links, key) : undefined;
		if (this.activeKey !== key) {
			this.activeKey = key;
			this.requestUpdate();
		}
		this.startFade();
	}

	protected open(key: string) {
		const node = this.data.nodes.find((item) => item.key === key);
		if (!node || node.kind === "project") {
			return;
		}
		this.dispatchEvent(new CustomEvent("node-open", { bubbles: true, composed: true, detail: { id: node.recordId, kind: node.kind } }));
	}

	protected onNodeClick = (node: GraphNodeObject): void => this.open(node.key);

	protected onNodeHover = (node: GraphNodeObject | null): void => {
		this.highlight(node?.key ?? null);
		this.style.cursor = node && node.kind !== "project" ? "pointer" : "";
	};

	/** Pins the dragged node until the next layout replaces the graph data. */
	protected onNodeDragEnd = (node: GraphNodeObject): void => {
		node.fx = node.x;
		node.fy = node.y;
	};

	protected onEngineStop = (): void => {
		if (this.fitPending) {
			this.fitPending = false;
			this.fit(FIT_DURATION);
		}
	};

	/** Fits every node in the view. The zoom never goes above `maxFitZoom`. */
	public fit(duration = FIT_DURATION) {
		const engine = this.engine;
		const box = engine?.getGraphBbox();
		if (!engine || !box) {
			return;
		}
		const scale = fitScale(box, engine.width(), engine.height(), FIT_PADDING, this.maxFitZoom);
		engine.centerAt((box.x[0] + box.x[1]) / 2, (box.y[0] + box.y[1]) / 2, duration).zoom(scale, duration);
	}

	protected onDepth = (event: Event) => {
		const value = (event.currentTarget as HTMLElement).dataset.depth;
		this.depth = value === "all" ? "all" : (Number(value) as GraphDepth);
	};

	protected onConnectionsKeydown = (event: KeyboardEvent) => handleConnectionsKeydown(event, this.renderRoot, () => this.highlight(null));

	protected onToggleConnections = () => {
		this.collapsed = !this.collapsed;
	};

	render() {
		if (!this.graph || this.graph.nodes.length === 0) {
			return nothing;
		}
		return html`
		<div class="toolbar">
			<div aria-label="Graph depth" class="depths" role="group">
				<span class="caption">Depth</span>
				${repeat(
					GRAPH_DEPTHS,
					(depth) => String(depth),
					(depth) => html`
					<button
						aria-pressed=${this.depth === depth ? "true" : "false"}
						class="chip"
						data-depth=${String(depth)}
						@click=${this.onDepth}
						type="button"
					>${depth === "all" ? "All" : depth}</button>
					`
				)}
			</div>
			<button class="chip" data-action="fit" @click=${() => this.fit()} type="button">Fit to view</button>
		</div>
		<div class="body">
			<div class="stage">
				<div aria-hidden="true" class="canvas"></div>
				<div aria-hidden="true" class="labels"></div>
			</div>
			<div class="side" @keydown=${this.onConnectionsKeydown}>
				${renderConnectionsList({
					activeKey: this.activeKey,
					collapsed: this.collapsed,
					data: this.data,
					onHighlight: (key) => this.highlight(key),
					onOpen: (key) => this.open(key),
					onToggle: this.onToggleConnections
				})}
			</div>
		</div>
		`;
	}

	static styles = [connectionsStyles, css`
	:host {
		display: block;
		border: 1px solid var(--border);
		border-radius: 6px;
		background:
			radial-gradient(circle at 1px 1px, var(--graph-canvas-grid) 1px, transparent 0),
			radial-gradient(circle at top, var(--graph-canvas-glow), transparent 58%),
			var(--surface);
		background-size: 28px 28px, auto, auto;
		overflow: hidden;
	}
	.toolbar {
		display: flex;
		gap: 12px;
		align-items: center;
		justify-content: space-between;
		padding: 8px 12px;
		border-bottom: 1px solid var(--border-muted);
		background: var(--surface-muted);
	}
	.depths {
		display: flex;
		gap: 6px;
		align-items: center;
	}
	.caption {
		color: var(--muted);
		font-size: 12px;
	}
	.chip {
		padding: 4px 8px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface);
		color: var(--muted);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
	}
	.chip[aria-pressed="true"] {
		border-color: var(--accent);
		background: var(--accent-soft);
		color: var(--text);
		font-weight: 600;
	}
	.chip:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: 1px;
	}
	.body {
		display: flex;
		height: 560px;
	}
	.stage {
		position: relative;
		flex: 1;
		min-width: 0;
		overflow: hidden;
	}
	.canvas {
		position: absolute;
		inset: 0;
	}
	.labels {
		position: absolute;
		inset: 0;
		overflow: hidden;
		pointer-events: none;
	}
	.labels span {
		position: absolute;
		top: 0;
		left: 0;
		font-size: 11px;
		line-height: 1.2;
		white-space: nowrap;
	}
	.labels span[hidden] {
		display: none;
	}
	.side {
		flex: none;
		width: 260px;
		min-height: 0;
	}
	.side:has([data-collapsed="true"]) {
		width: auto;
	}
	`];
}

customElements.define("agent-logbook-relationship-graph", RelationshipGraphView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-relationship-graph": RelationshipGraphView;
	}
}
