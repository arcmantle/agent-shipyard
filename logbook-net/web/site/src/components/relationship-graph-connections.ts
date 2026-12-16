import { css, html, nothing } from "lit";
import type { TemplateResult } from "lit";
import { ifDefined } from "lit/directives/if-defined.js";
import { repeat } from "lit/directives/repeat.js";
import { connectionsFor, kindColorToken, type ForceGraphData, type ForceNode } from "./relationship-graph-model.js";

export type ConnectionsListOptions = {
	data: ForceGraphData;
	activeKey: string | null;
	collapsed: boolean;
	onToggle: () => void;
	onHighlight: (key: string | null) => void;
	onOpen: (key: string) => void;
};

/** Moves focus between the buttons of the connections list with the arrow, Home, and End keys. Escape clears the highlight. */
export function handleConnectionsKeydown(event: KeyboardEvent, root: ParentNode, onEscape: () => void): void {
	const buttons = [...root.querySelectorAll<HTMLButtonElement>(".connections button.item")];
	const index = buttons.indexOf(event.target as HTMLButtonElement);
	if (index < 0) {
		return;
	}
	let next: number;
	if (event.key === "ArrowDown") {
		next = Math.min(buttons.length - 1, index + 1);
	} else if (event.key === "ArrowUp") {
		next = Math.max(0, index - 1);
	} else if (event.key === "Home") {
		next = 0;
	} else if (event.key === "End") {
		next = buttons.length - 1;
	} else {
		if (event.key === "Escape") {
			onEscape();
		}
		return;
	}
	event.preventDefault();
	buttons[next]?.focus();
}

function renderNode(node: ForceNode, options: ConnectionsListOptions): TemplateResult {
	const active = node.key === options.activeKey;
	const connections = active ? connectionsFor(options.data, node.key) : [];
	const keyOf = (event: Event) => (event.currentTarget as HTMLElement).dataset.key;
	const highlight = (event: Event) => {
		const key = keyOf(event);
		if (key) {
			options.onHighlight(key);
		}
	};
	const open = (event: Event) => {
		const key = keyOf(event);
		if (key) {
			options.onOpen(key);
		}
	};
	const leave = (event: Event) => {
		const next = (event as FocusEvent | MouseEvent).relatedTarget as Node | null;
		if (!next || !(event.currentTarget as HTMLElement).contains(next)) {
			options.onHighlight(null);
		}
	};
	return html`
	<li @focusout=${leave} @mouseleave=${leave}>
		<button
			aria-current=${ifDefined(active ? "true" : undefined)}
			class="item node"
			data-id=${node.recordId}
			data-key=${node.key}
			data-kind=${node.kind}
			@click=${open}
			@focus=${highlight}
			@mouseenter=${highlight}
			type="button"
		>
			<span class="sw" style=${`background-color:var(${kindColorToken(node.kind)})`}></span>
			<span class="text">${node.fullLabel}</span>
			<span class="meta">${node.degree}</span>
		</button>
		${connections.length > 0
			? html`
			<ul aria-label=${`Connections of ${node.fullLabel}`} class="sub">
				${repeat(
					connections,
					(connection) => `${connection.relation}:${connection.direction}:${connection.key}`,
					(connection) => html`
					<li>
						<button
							class="item connection"
							data-key=${connection.key}
							data-relation=${connection.relation}
							@click=${open}
							type="button"
						>
							<span class="rel">${connection.direction === "out" ? "→" : "←"} ${connection.relation}</span>
							<span class="text">${connection.label}</span>
						</button>
					</li>
					`
				)}
			</ul>
			`
			: nothing}
	</li>
	`;
}

/** The collapsible connections list: every node, most connected first. The active node shows its connections below it. */
export function renderConnectionsList(options: ConnectionsListOptions): TemplateResult {
	const nodes = [...options.data.nodes].sort((left, right) => right.degree - left.degree || left.fullLabel.localeCompare(right.fullLabel));
	return html`
	<section class="connections" data-collapsed=${options.collapsed ? "true" : "false"}>
		<button
			aria-controls="connections-list"
			aria-expanded=${options.collapsed ? "false" : "true"}
			class="toggle"
			@click=${options.onToggle}
			type="button"
		>
			<span>Connections</span>
			<span class="meta">${nodes.length}</span>
		</button>
		<ul aria-label="Graph connections" id="connections-list" ?hidden=${options.collapsed}>
			${repeat(nodes, (node) => node.key, (node) => renderNode(node, options))}
		</ul>
	</section>
	`;
}

export const connectionsStyles = css`
	.connections {
		display: flex;
		flex-direction: column;
		height: 100%;
		border-left: 1px solid var(--border-muted);
		background: var(--surface);
		color: var(--text);
		font-size: 12px;
	}
	.connections ul {
		margin: 0;
		padding: 0;
		list-style: none;
		overflow: auto;
		flex: 1;
	}
	.connections ul[hidden] {
		display: none;
	}
	.connections .sub {
		padding-left: 14px;
		overflow: visible;
	}
	.connections .toggle,
	.connections .item {
		display: flex;
		gap: 8px;
		align-items: center;
		width: 100%;
		padding: 6px 10px;
		border: 0;
		background: transparent;
		color: inherit;
		cursor: pointer;
		font: inherit;
		text-align: left;
	}
	.connections .toggle {
		justify-content: space-between;
		border-bottom: 1px solid var(--border-muted);
		background: var(--surface-muted);
		font-weight: 600;
	}
	.connections .item:hover,
	.connections .item[aria-current="true"] {
		background: var(--accent-soft);
	}
	.connections .item:focus-visible,
	.connections .toggle:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: -2px;
	}
	.connections .sw {
		flex: none;
		width: 10px;
		height: 10px;
		border-radius: 50%;
	}
	.connections .text {
		flex: 1;
		min-width: 0;
		overflow: hidden;
		text-overflow: ellipsis;
		white-space: nowrap;
	}
	.connections .meta,
	.connections .rel {
		flex: none;
		color: var(--muted);
	}
`;
