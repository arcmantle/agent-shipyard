import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { map } from "lit/directives/map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import type { ConsoleSection } from "../models.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { getHostedSession } from "../services/hosted-session.js";
import { renderIcon, sectionIconName, themeIconName, type LogbookIconName } from "./icons.js";

export const TENANT_MENU_ID = "tenant-switcher-menu";

export type ShellLayoutMode = "desktop" | "medium" | "narrow";
export type RailTheme = "light" | "dark";
export type ShellPage = "console" | "chooser" | "instructions" | "themes";

export type RailScreenHideDetail = { event: Event; trigger: HTMLElement };

type RailSectionItem = { count: string; label: string; section: ConsoleSection };

/**
 * Navigation rail of the Unified console shell. It renders in light DOM so the app shell
 * styles apply and the same markup serves the expanded rail, the compact icon rail,
 * and the header bar of medium and narrow layouts.
 */
export class NavRail extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		page: { type: String },
		layout: { type: String },
		collapsed: { type: Boolean },
		theme: { type: String },
		mobileMasterOpen: { type: Boolean }
	};

	declare store: AgentLogbookStore;
	declare page: ShellPage;
	declare layout: ShellLayoutMode;
	declare collapsed: boolean;
	declare theme: RailTheme;
	declare mobileMasterOpen: boolean;

	constructor() {
		super();
		this.page = "console";
		this.layout = "desktop";
		this.collapsed = false;
		this.theme = "light";
		this.mobileMasterOpen = false;
	}

	protected override createRenderRoot() {
		return this;
	}

	protected emit<T>(name: string, detail?: T) {
		this.dispatchEvent(new CustomEvent<T>(name, { detail, bubbles: true, composed: true }));
	}

	protected onSelectTenant = (event: Event) => {
		const tenantId = (event.currentTarget as HTMLElement).dataset.tenant;
		if (tenantId) {
			void this.store.selectTenant(tenantId);
		}
	};

	protected onSelectSection = (event: Event) => {
		const section = (event.currentTarget as HTMLElement).dataset.section as ConsoleSection | undefined;
		if (section) {
			this.store.selectSection(section);
			this.emit("rail-navigate");
		}
	};

	protected onOpenProjectChooser = () => {
		void this.store.returnToProjectChooser();
		this.emit("rail-navigate");
	};

	protected onOpenInstructions = () => {
		void this.store.openInstructions();
		this.emit("rail-navigate");
	};

	protected onOpenThemes = () => {
		this.store.openThemes();
		this.emit("rail-navigate");
	};

	protected onSignOut = () => {
		void getHostedSession()?.signOut();
	};

	protected onOpenGlobalSearch = (event: Event) => {
		this.emit("rail-open-search", { trigger: event.currentTarget as HTMLElement });
	};

	protected onToggleCollapse = () => {
		this.store.toggleRail();
	};

	protected onToggleScreenHide = (event: Event) => {
		this.emit<RailScreenHideDetail>("rail-screen-hide", { event, trigger: event.currentTarget as HTMLElement });
	};

	protected onToggleTheme = () => {
		this.emit("rail-theme-toggle");
	};

	protected onToggleMobileMaster = () => {
		this.emit("rail-mobile-master-toggle");
	};

	protected sectionItems(): RailSectionItem[] {
		const store = this.store;
		return [
			{ count: String(store.projectSummaryInitiatives.get().length), label: "Initiatives", section: "initiatives" },
			{ count: String(store.adrRailEntries.get().length), label: "ADRs", section: "adrs" },
			{ count: String(store.debtRecords.get().length), label: "Debt records", section: "debt" },
			{ count: String(store.projectContextTerms.get().length), label: "Context", section: "context" },
			{ count: "map", label: "Graph", section: "graph" }
		];
	}

	protected renderNavItem(options: {
		active?: boolean;
		attrs?: Record<string, string>;
		count?: string;
		icon: LogbookIconName;
		label: string;
		onClick?: (event: Event) => void;
		title?: string;
	}) {
		const attrs = options.attrs ?? {};
		return html`
		<button
			aria-pressed=${options.active === undefined ? nothing : String(options.active)}
			aria-label=${this.collapsed || this.layout !== "desktop" ? options.label : nothing}
			class=${classMap({ "nav-item": true, active: Boolean(options.active) })}
			data-open-instructions=${attrs["data-open-instructions"] ?? nothing}
			data-open-themes=${attrs["data-open-themes"] ?? nothing}
			data-section=${attrs["data-section"] ?? nothing}
			data-sign-out=${attrs["data-sign-out"] ?? nothing}
			data-tenant-nav=${attrs["data-tenant-nav"] ?? nothing}
			title=${options.title ?? options.label}
			type="button"
			@click=${options.onClick}
		>
			<span class="nav-icon">${renderIcon(options.icon, { size: 18 })}</span>
			<span class="nav-label">${options.label}</span>
			${options.count === undefined ? nothing : html`<span class="nav-count">${options.count}</span>`}
		</button>
		`;
	}

	protected renderPersonalNavigation() {
		const session = getHostedSession();
		const page = this.store.activePage.get();

		return html`
		<div class="nav-group-label">Personal</div>
		${this.renderNavItem({
			active: page === "instructions",
			attrs: { "data-open-instructions": "" },
			icon: "instructions",
			label: "Instructions",
			onClick: this.onOpenInstructions
		})}
		${this.renderNavItem({
			active: page === "themes",
			attrs: { "data-open-themes": "" },
			icon: "themes",
			label: "Themes",
			onClick: this.onOpenThemes
		})}
		${when(session, () => this.renderNavItem({
			attrs: { "data-sign-out": "" },
			icon: "signOut",
			label: "Sign out",
			onClick: this.onSignOut,
			title: `Sign out ${session!.account.username}`
		}))}
		`;
	}

	protected renderTenantMenu() {
		const selectedTenant = this.store.selectedTenant.get();

		return html`
		<div class="menu" id=${TENANT_MENU_ID} popover="auto">
			${repeat(
				this.store.tenantOptions.get(),
				(tenant) => tenant.id,
				(tenant) => html`
				<button
					class="menu-item"
					data-tenant=${tenant.id}
					popovertarget=${TENANT_MENU_ID}
					popovertargetaction="hide"
					type="button"
					@click=${this.onSelectTenant}
				>
					<span class="check">${when(tenant.id === selectedTenant, () => renderIcon("check", { size: 14 }), () => nothing)}</span>
					<span class="avatar small">${tenant.displayName.charAt(0)}</span>
					<span class="sw-text">
						<span class="sw-name">${tenant.displayName}</span>
						<span class="sw-sub">${tenant.id === selectedTenant ? "current tenant" : "switch tenant"}</span>
					</span>
				</button>
				`
			)}
		</div>
		`;
	}

	protected renderSwitcher() {
		const store = this.store;
		const inProject = this.page === "console";
		const projectName = store.selectedProjectDisplayName.get() ?? "Project";
		const tenantName = store.selectedTenantDisplayName.get() ?? "Tenant";

		return html`
		<div class="rail-switcher">
			<div class="switcher-actions">
				<button
					aria-label=${inProject ? `Switch project, current project ${projectName}` : "Projects"}
					class="switcher-button"
					title=${inProject ? "Switch project" : "Projects"}
					type="button"
					@click=${this.onOpenProjectChooser}
				>
					<span class="avatar">${inProject ? projectName.charAt(0) : renderIcon("projects", { size: 16 })}</span>
					<span class="sw-text">
						<span class="sw-name">${inProject ? projectName : "Projects"}</span>
						<span class="sw-sub">${inProject ? "Switch project" : tenantName}</span>
					</span>
				</button>
				<button
					aria-label="Switch tenant"
					class="switcher-tenant-button"
					popovertarget=${TENANT_MENU_ID}
					title="Switch tenant"
					type="button"
				>
					${renderIcon("switchTenant", { size: 16 })}
				</button>
			</div>
			${this.renderTenantMenu()}
		</div>
		`;
	}

	protected renderSearchTrigger() {
		if (this.layout === "desktop" && !this.collapsed) {
			return html`
			<button
				aria-label="Open global search"
				class="global-search-trigger"
				data-global-search-trigger
				type="button"
				@click=${this.onOpenGlobalSearch}
			>
				${renderIcon("search", { size: 16 })}
				<span class="global-search-label">Search records</span>
				<kbd aria-label="Command K">${renderIcon("command", { size: 11 })}K</kbd>
			</button>
			`;
		}

		return html`
		<button
			aria-label="Open global search"
			class="global-search-icon-trigger"
			data-global-search-trigger
			title="Search records"
			type="button"
			@click=${this.onOpenGlobalSearch}
		>
			${renderIcon("search", { size: 18 })}
		</button>
		`;
	}

	protected renderScreenHideButton(placement: "header" | "rail") {
		return html`
		<button
			aria-label="Hide UI"
			class=${`theme-toggle screen-hide-toggle ${placement}-screen-hide-toggle`}
			data-screen-hide=${placement}
			title="Hide UI"
			type="button"
			@click=${this.onToggleScreenHide}
		>
			${renderIcon("eyeOff", { size: 16 })}
		</button>
		`;
	}

	protected renderThemeToggle(placement: "header" | "rail") {
		const nextTheme = this.theme === "light" ? "dark" : "light";

		return html`
		<button
			aria-label=${`Switch to ${nextTheme} theme`}
			aria-pressed=${this.theme === "dark" ? "true" : "false"}
			class=${`theme-toggle ${placement}-theme-toggle`}
			data-theme-toggle=${placement}
			title=${`Switch to ${nextTheme} theme`}
			type="button"
			@click=${this.onToggleTheme}
		>
			${renderIcon(themeIconName(nextTheme), { size: 16 })}
		</button>
		`;
	}

	protected renderCollapseButton() {
		const label = this.collapsed ? "Expand rail" : "Collapse rail";

		return html`
		<button
			aria-label=${label}
			class="pane-collapse rail-collapse"
			data-collapse="rail"
			title=${label}
			type="button"
			@click=${this.onToggleCollapse}
		>
			${renderIcon(this.collapsed ? "expandRail" : "collapseRail", { size: 16 })}
		</button>
		`;
	}

	protected renderProjectNavigation() {
		const store = this.store;
		const section = store.activeSection.get();
		const active = store.activePage.get() !== "instructions" && store.activePage.get() !== "themes";

		return html`
		<div class="nav-group-label">Plan</div>
		${map(this.sectionItems(), (item) => this.renderNavItem({
			active: active && section === item.section,
			attrs: { "data-section": item.section, "data-tenant-nav": item.section },
			count: item.count,
			icon: sectionIconName(item.section),
			label: item.label,
			onClick: this.onSelectSection
		}))}
		<div class="nav-group-label totals">Totals</div>
		<div aria-label="User stories" class="nav-item static" role="img" title="User stories">
			<span class="nav-icon">${renderIcon("userStories", { size: 18 })}</span>
			<span class="nav-label">User stories</span>
			<span class="nav-count">${store.projectStoryCount.get()}</span>
		</div>
		<div aria-label="Issues" class="nav-item static" role="img" title="Issues">
			<span class="nav-icon">${renderIcon("issues", { size: 18 })}</span>
			<span class="nav-label">Issues</span>
			<span class="nav-count">${store.projectIssueCount.get()}</span>
		</div>
		`;
	}

	protected renderLiveSync() {
		const status = this.store.liveSyncStatus.get();
		const label = status === "connected" ? "Live sync connected" : status === "reconnecting" ? "Live sync reconnecting" : "Live sync offline";
		return html`<span aria-label=${label} class="live-sync" data-live-sync=${status} role="status" title=${label}></span>`;
	}

	render() {
		const desktop = this.layout === "desktop";
		const placement = desktop ? "rail" : "header";
		const showProjectNav = this.page === "console";

		return html`
		<aside
			class=${classMap({
				rail: true,
				"rail-compact": desktop && this.collapsed,
				[`rail-${this.layout}`]: true
			})}
			data-layout=${this.layout}
			data-pane="rail"
		>
			${when(
				this.layout === "narrow" && showProjectNav,
				() => html`
				<button
					aria-label=${this.mobileMasterOpen ? "Close record list" : "Open record list"}
					aria-pressed=${this.mobileMasterOpen ? "true" : "false"}
					class="mobile-master-toggle"
					type="button"
					@click=${this.onToggleMobileMaster}
				>
					${renderIcon("menu", { size: 18 })}
				</button>
				`,
				() => nothing
			)}
			${this.renderSwitcher()}
			${this.renderSearchTrigger()}
			<nav aria-label="Primary" class="rail-nav">
				${this.renderPersonalNavigation()}
				${when(showProjectNav, () => this.renderProjectNavigation(), () => nothing)}
			</nav>
			<div class="rail-foot">
				${when(
					desktop && !this.collapsed,
					() => html`<span class="rail-foot-copy">${showProjectNav ? this.store.projectDescription.get() : ""}</span>`,
					() => nothing
				)}
				${this.renderLiveSync()}
				${this.renderScreenHideButton(placement)}
				${this.renderThemeToggle(placement)}
				${when(desktop, () => this.renderCollapseButton(), () => nothing)}
			</div>
		</aside>
		`;
	}
}

customElements.define("agent-logbook-nav-rail", NavRail);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-nav-rail": NavRail;
	}
}

export const navRailStyles = css`
agent-logbook-nav-rail {
	display: contents;
}
.rail {
	display: flex;
	flex-direction: column;
	min-width: 0;
	overflow: hidden;
	background: var(--rail-bg);
	backdrop-filter: var(--surface-backdrop);
	border-right: 1px solid var(--border);
}
.rail-switcher {
	position: relative;
	padding: 12px;
	border-bottom: 1px solid var(--border-muted);
}
.switcher-actions {
	display: flex;
	gap: 6px;
	anchor-name: --switcher-anchor;
}
.switcher-button {
	display: flex;
	flex: 1;
	gap: 10px;
	align-items: center;
	min-width: 0;
	padding: 8px 10px;
	border: 1px solid var(--border);
	border-radius: 8px;
	background: var(--surface);
	cursor: pointer;
	text-align: left;
}
.switcher-button:hover {
	background: var(--surface-muted);
}
.switcher-tenant-button {
	display: inline-flex;
	flex: 0 0 36px;
	align-items: center;
	justify-content: center;
	width: 36px;
	padding: 0;
	border: 1px solid var(--border);
	border-radius: 8px;
	background: var(--surface);
	color: var(--muted);
	cursor: pointer;
}
.switcher-tenant-button:hover {
	background: var(--surface-muted);
	color: var(--text);
}
.avatar {
	display: grid;
	flex-shrink: 0;
	place-items: center;
	width: 28px;
	height: 28px;
	border-radius: 6px;
	background: linear-gradient(135deg, var(--avatar-start), var(--avatar-end));
	color: var(--avatar-text);
	font-size: 13px;
	font-weight: 700;
}
.avatar.small {
	width: 24px;
	height: 24px;
	font-size: 11px;
}
.sw-text {
	display: grid;
	min-width: 0;
}
.sw-name {
	overflow: hidden;
	font-weight: 600;
	text-overflow: ellipsis;
	white-space: nowrap;
}
.sw-sub {
	overflow: hidden;
	color: var(--muted);
	font-size: 12px;
	text-overflow: ellipsis;
	white-space: nowrap;
}
.menu {
	position: fixed;
	position-anchor: --switcher-anchor;
	top: anchor(bottom);
	left: anchor(left);
	min-width: 240px;
	margin: 4px 0 0;
	z-index: 40;
	overflow: hidden;
	border: 1px solid var(--border);
	border-radius: 10px;
	background: var(--surface);
	box-shadow: 0 12px 28px var(--shadow);
}
.menu-item {
	display: flex;
	gap: 10px;
	align-items: center;
	width: 100%;
	padding: 10px 12px;
	border: 0;
	background: transparent;
	cursor: pointer;
	text-align: left;
}
.menu-item:hover {
	background: var(--surface-muted);
}
.menu-item .check {
	display: inline-flex;
	width: 14px;
	color: var(--accent);
}
.global-search-trigger {
	display: flex;
	gap: 8px;
	align-items: center;
	margin: 12px 12px 0;
	padding: 8px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--muted);
	cursor: pointer;
	font: inherit;
	font-size: 13px;
}
.global-search-trigger:hover,
.global-search-icon-trigger:hover {
	border-color: var(--accent);
	color: var(--text);
}
.global-search-label {
	flex: 1;
	text-align: left;
}
.global-search-trigger kbd {
	display: inline-flex;
	gap: 1px;
	align-items: center;
	padding: 1px 4px;
	border: 1px solid var(--border-muted);
	border-radius: 3px;
	font: inherit;
	font-size: 11px;
}
.global-search-icon-trigger {
	display: inline-flex;
	flex: 0 0 40px;
	align-items: center;
	justify-content: center;
	width: 40px;
	height: 40px;
	padding: 0;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--muted);
	cursor: pointer;
}
.rail-nav {
	flex: 1;
	min-height: 0;
	overflow-y: auto;
	padding: 12px 8px;
}
.nav-group-label {
	padding: 8px 12px 4px;
	color: var(--muted);
	font-size: 11px;
	font-weight: 700;
	letter-spacing: 0.04em;
	text-transform: uppercase;
}
.nav-group-label.totals {
	margin-top: 8px;
}
.nav-item {
	display: flex;
	gap: 10px;
	align-items: center;
	box-sizing: border-box;
	width: 100%;
	padding: 7px 12px;
	border: 0;
	border-radius: 6px;
	background: transparent;
	color: var(--text);
	cursor: pointer;
	font: inherit;
	text-align: left;
}
.nav-icon {
	display: inline-flex;
	flex: 0 0 18px;
}
.nav-item:hover {
	background: var(--surface-muted);
}
.nav-item.active {
	background: var(--accent-soft);
	color: var(--accent);
	font-weight: 600;
}
.nav-item.static {
	color: var(--muted);
	cursor: default;
}
.nav-item.static:hover {
	background: transparent;
}
.nav-label {
	flex: 1;
	min-width: 0;
}
.nav-count {
	margin-left: auto;
	color: var(--muted);
	font-size: 12px;
}
.nav-item.active .nav-count {
	color: var(--accent);
}
.rail-foot {
	display: flex;
	gap: 8px;
	align-items: center;
	padding: 12px;
	border-top: 1px solid var(--border-muted);
	color: var(--muted);
	font-size: 12px;
}
.live-sync {
	flex: 0 0 8px;
	width: 8px;
	height: 8px;
	border-radius: 50%;
	background: var(--muted);
	opacity: 0.8;
}
.live-sync[data-live-sync="connected"] {
	background: var(--success);
}
.live-sync[data-live-sync="reconnecting"] {
	background: var(--accent);
	animation: live-sync-pulse 1.2s ease-in-out infinite;
}
.live-sync[data-live-sync="offline"] {
	background: var(--danger);
}
@keyframes live-sync-pulse {
	50% {
		opacity: 0.3;
	}
}
.rail-foot-copy {
	flex: 1;
	min-width: 0;
	overflow: hidden;
	text-overflow: ellipsis;
}
.theme-toggle,
.pane-collapse {
	display: inline-flex;
	flex: 0 0 32px;
	align-items: center;
	justify-content: center;
	width: 32px;
	height: 32px;
	padding: 0;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--text);
	cursor: pointer;
}
.pane-collapse {
	color: var(--muted);
}
.rail button:focus-visible {
	outline: 2px solid var(--focus-ring);
	outline-offset: -2px;
}
.theme-toggle:hover,
.theme-toggle[aria-pressed="true"],
.pane-collapse:hover {
	border-color: var(--accent);
	background: var(--accent-soft);
	color: var(--accent);
}
.mobile-master-toggle {
	display: inline-flex;
	flex: 0 0 40px;
	align-items: center;
	justify-content: center;
	align-self: stretch;
	padding: 0;
	border: 0;
	border-right: 1px solid var(--border);
	background: var(--surface);
	color: var(--text);
	cursor: pointer;
}
.mobile-master-toggle[aria-pressed="true"] {
	background: var(--accent-soft);
	color: var(--accent);
}

/* Compact icon rail: project avatar, search, section icons, theme toggle and expand button. */
.rail.rail-compact .rail-switcher {
	padding: 8px 7px;
}
.rail.rail-compact .switcher-actions {
	flex-direction: column;
	align-items: center;
}
.rail.rail-compact .switcher-button {
	flex: 0 0 40px;
	justify-content: center;
	width: 40px;
	height: 40px;
	padding: 0;
	box-sizing: border-box;
}
.rail.rail-compact .switcher-tenant-button {
	flex: 0 0 32px;
	height: 32px;
}
.rail.rail-compact .global-search-icon-trigger {
	margin: 8px auto 0;
}
.rail.rail-compact .sw-text,
.rail.rail-compact .nav-label,
.rail.rail-compact .nav-count {
	display: none;
}
.rail.rail-compact .rail-nav {
	padding: 8px 6px;
}
.rail.rail-compact .nav-group-label {
	height: 1px;
	margin: 8px 8px;
	padding: 0;
	background: var(--border-muted);
	font-size: 0;
}
.rail.rail-compact .nav-item {
	justify-content: center;
	width: 40px;
	height: 36px;
	margin: 0 auto;
	padding: 0;
}
.rail.rail-compact .rail-foot {
	flex-direction: column;
	padding: 8px 0;
}

/* Header bar for medium and narrow layouts. */
.rail.rail-medium,
.rail.rail-narrow {
	flex-direction: row;
	align-items: center;
	border-right: 0;
	border-bottom: 1px solid var(--border);
}
.rail.rail-medium .rail-switcher,
.rail.rail-narrow .rail-switcher {
	flex: 0 0 auto;
	padding: 4px 8px;
	border: 0;
}
.rail.rail-medium .switcher-actions,
.rail.rail-narrow .switcher-actions {
	gap: 4px;
}
.rail.rail-medium .switcher-button,
.rail.rail-narrow .switcher-button {
	flex: 0 0 40px;
	justify-content: center;
	width: 40px;
	height: 40px;
	padding: 0;
	box-sizing: border-box;
	border: 0;
	background: transparent;
}
.rail.rail-medium .switcher-tenant-button,
.rail.rail-narrow .switcher-tenant-button {
	flex: 0 0 36px;
	height: 36px;
	align-self: center;
}
.rail.rail-medium .sw-text,
.rail.rail-narrow .sw-text,
.rail.rail-medium .nav-label,
.rail.rail-narrow .nav-label,
.rail.rail-medium .nav-count,
.rail.rail-narrow .nav-count,
.rail.rail-medium .nav-group-label,
.rail.rail-narrow .nav-group-label,
.rail.rail-medium .nav-item.static,
.rail.rail-narrow .nav-item.static {
	display: none;
}
.rail.rail-medium .global-search-icon-trigger,
.rail.rail-narrow .global-search-icon-trigger {
	flex: 0 0 40px;
	margin: 0 4px;
	border: 0;
	background: transparent;
}
.rail.rail-medium .rail-nav,
.rail.rail-narrow .rail-nav {
	display: flex;
	flex: 1;
	gap: 2px;
	align-items: center;
	align-self: stretch;
	padding: 4px;
	overflow-x: auto;
	overflow-y: hidden;
}
.rail.rail-medium .nav-item,
.rail.rail-narrow .nav-item {
	flex: 0 0 40px;
	justify-content: center;
	width: 40px;
	height: 40px;
	padding: 0;
}
.rail.rail-medium .rail-foot,
.rail.rail-narrow .rail-foot {
	flex: 0 0 auto;
	gap: 4px;
	padding: 0 8px;
	border: 0;
}
`;
