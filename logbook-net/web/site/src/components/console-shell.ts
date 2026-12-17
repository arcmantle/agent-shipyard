import { css, html, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import type { ShellLayoutMode, ShellPage } from "./nav-rail.js";

export const RAIL_WIDTH = 256;
export const RAIL_COMPACT_WIDTH = 56;
export const MASTER_COLLAPSED_WIDTH = 44;

export type ConsoleShellOptions = {
	/** Marks the page in `data-page`, and optionally in `data-view`. */
	page: ShellPage;
	dataView?: string;
	layout: ShellLayoutMode;
	rail: TemplateResult;
	master: TemplateResult | null;
	detail: TemplateResult;
	overlay?: TemplateResult | null;
	railCollapsed: boolean;
	masterCollapsed: boolean;
	masterWidth: number;
	hasDetail: boolean;
	mobileMasterOpen: boolean;
};

/**
 * Lays out the Unified console shell: rail, optional master pane and detail pane.
 * Every page (Project Chooser, Console, Instructions, Themes) renders through this layout.
 */
export function renderConsoleShell(options: ConsoleShellOptions) {
	const hasMaster = options.master !== null;
	const compactRail = options.layout === "desktop" && options.railCollapsed;
	const masterCollapsed = hasMaster && options.layout === "desktop" && options.masterCollapsed;
	const masterColumn = !hasMaster ? "0px" : masterCollapsed ? `${MASTER_COLLAPSED_WIDTH}px` : `${options.masterWidth}px`;
	const railColumn = `${compactRail ? RAIL_COMPACT_WIDTH : RAIL_WIDTH}px`;

	return html`
	<div
		class=${classMap({
			console: true,
			"has-detail": options.hasDetail,
			"has-master": hasMaster,
			"master-collapsed": masterCollapsed,
			medium: options.layout === "medium",
			"mobile-master-open": options.mobileMasterOpen,
			narrow: options.layout === "narrow",
			"rail-collapsed": compactRail,
			wide: !hasMaster
		})}
		data-page=${options.page}
		data-view=${options.dataView ?? ""}
		style=${`--rail-width:${railColumn};--master-column:${masterColumn};--master-width:${options.masterWidth}px`}
	>
		${options.rail}
		${options.master ?? ""}
		${options.detail}
		${options.overlay ?? ""}
	</div>
	`;
}

export const consoleShellStyles = css`
.console {
	display: grid;
	grid-template-columns: var(--rail-width) var(--master-column) minmax(0, 1fr);
	grid-template-rows: minmax(0, 1fr);
	height: 100%;
	overflow: hidden;
}
.console .rail {
	grid-column: 1;
	grid-row: 1;
}
.console > .master {
	grid-column: 2;
	grid-row: 1;
}
.console > .detail {
	grid-column: 3;
	grid-row: 1;
	min-width: 0;
	min-height: 0;
}
.console.wide > .detail {
	grid-column: 2 / -1;
}
.console.master-collapsed .master-head,
.console.master-collapsed .master-list,
.console.master-collapsed .master-feedback {
	display: none;
}
.console.master-collapsed .master .pane-collapse {
	align-self: center;
}
.master {
	position: relative;
	display: flex;
	flex-direction: column;
	min-width: 0;
	overflow: hidden;
	background: var(--surface);
	backdrop-filter: var(--surface-backdrop);
	border-right: 1px solid var(--border);
}
.master .pane-collapse {
	flex-shrink: 0;
	align-self: flex-end;
	margin: 8px;
}
.detail {
	overflow-x: hidden;
	overflow-y: auto;
	scrollbar-gutter: stable;
}

/* Medium: header bar on top, master and detail below. */
.console.medium {
	grid-template-columns: minmax(0, min(var(--master-column), 45%)) minmax(0, 1fr);
	grid-template-rows: 52px minmax(0, 1fr);
}
.console.medium .rail {
	grid-column: 1 / -1;
	grid-row: 1;
}
.console.medium > .master {
	grid-column: 1;
	grid-row: 2;
	min-height: 0;
}
.console.medium > .detail {
	grid-column: 2;
	grid-row: 2;
}
.console.medium.wide > .detail {
	grid-column: 1 / -1;
}
.console.medium .master .pane-collapse {
	display: none;
}

/* Narrow: header bar on top, one pane below. The record list opens over the detail pane. */
.console.narrow {
	height: 100dvh;
}
.console.narrow,
.console.narrow.wide {
	position: relative;
	grid-template-columns: minmax(0, 1fr);
	grid-template-rows: 52px minmax(0, 1fr);
}
.console.narrow .rail {
	grid-column: 1;
	grid-row: 1;
	z-index: 10;
}
.console.narrow > .master,
.console.narrow > .detail {
	grid-column: 1;
	grid-row: 2;
	min-height: 0;
}
.console.narrow > .master {
	z-index: 5;
	border-right: 0;
	box-shadow: 0 12px 28px var(--shadow);
}
.console.narrow.has-detail:not(.mobile-master-open) > .master {
	display: none;
}
.console.narrow .master .pane-collapse {
	display: none;
}
@media (display-mode: window-controls-overlay) {
	.console {
		grid-template-rows: env(titlebar-area-height, 0px) minmax(0, 1fr);
	}
	.console::before {
		content: "";
		grid-column: 1 / -1;
		grid-row: 1;
		background: var(--surface-chrome, var(--surface));
		backdrop-filter: var(--surface-backdrop);
		border-bottom: 1px solid var(--border);
		-webkit-app-region: drag;
		app-region: drag;
	}
	.console .rail,
	.console > .master,
	.console > .detail {
		grid-row: 2;
	}
	.console.medium,
	.console.narrow,
	.console.narrow.wide {
		grid-template-rows: max(52px, env(titlebar-area-height, 52px)) minmax(0, 1fr);
	}
	.console.medium::before,
	.console.narrow::before {
		display: none;
	}
	.console.medium .rail,
	.console.narrow .rail {
		grid-row: 1;
	}
}
`;
