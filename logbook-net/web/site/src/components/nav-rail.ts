import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { map } from "lit/directives/map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "./theme-studio/popover.js";
import type { LogbookPopover, PopoverToggleDetail } from "./theme-studio/popover.js";
import { isStandalonePage, type ConsoleSection } from "../models.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { writeAsanaToken } from "../services/asana-token.js";
import { getHostedSession, getLocalSession, validateLocalDevUserName, type LocalSession } from "../services/hosted-session.js";
import { renderIcon, sectionIconName, themeIconName, type LogbookIconName } from "./icons.js";

export const PROJECT_SWITCHER_MENU_ID = "project-switcher-menu";

export type ShellLayoutMode = "desktop" | "medium" | "narrow";
export type RailTheme = "light" | "dark";
export type ShellPage = "console" | "chooser" | "instructions" | "themes" | "tenants";

export type RailScreenHideDetail = { event: Event; trigger: HTMLElement };

type RailSectionItem = { count?: string; label: string; section: ConsoleSection };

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
		hasMaster: { type: Boolean },
		theme: { type: String },
		mobileMasterOpen: { type: Boolean },
		projectSearch: { state: true },
		customDevUser: { state: true },
		customDevUserError: { state: true }
	};

	constructor() {
		super();
		this.page = "console";
		this.layout = "desktop";
		this.collapsed = false;
		this.hasMaster = false;
		this.theme = "light";
		this.mobileMasterOpen = false;
		this.projectSearch = "";
		this.customDevUser = "";
		this.customDevUserError = "";
	}

	declare store: AgentLogbookStore;
	declare page: ShellPage;
	declare layout: ShellLayoutMode;
	declare collapsed: boolean;
	declare hasMaster: boolean;
	declare theme: RailTheme;
	declare mobileMasterOpen: boolean;
	declare projectSearch: string;
	declare customDevUser: string;
	declare customDevUserError: string;

	protected override createRenderRoot() {
		return this;
	}

	protected emit<T>(name: string, detail?: T) {
		this.dispatchEvent(new CustomEvent<T>(name, { detail, bubbles: true, composed: true }));
	}

	protected onSelectTenant = (event: Event) => {
		const tenantId = (event.currentTarget as HTMLElement).dataset.tenant;
		if (tenantId) {
			this.projectSearch = "";
			void this.store.selectTenant(tenantId);
			this.emit("rail-navigate");
		}
	};

	protected onSelectProject = (event: Event) => {
		const projectId = (event.currentTarget as HTMLElement).dataset.projectSwitch;
		if (projectId) {
			this.projectSearch = "";
			void this.store.selectProject(projectId);
			this.emit("rail-navigate");
		}
	};

	protected onProjectSearchInput = (event: Event) => {
		this.projectSearch = (event.target as HTMLInputElement).value;
	};

	protected onProjectMenuToggle = (event: Event) => {
		const open = (event as CustomEvent<PopoverToggleDetail>).detail?.open ?? false;
		if (!open) {
			this.projectSearch = "";
		} else {
			this.querySelector<HTMLInputElement>("[data-project-switcher-search]")?.focus();
		}
	};

	protected onSelectSection = (event: Event) => {
		const section = (event.currentTarget as HTMLElement).dataset.section as ConsoleSection | undefined;
		if (section) {
			this.store.selectSection(section);
			this.emit("rail-navigate");
		}
	};

	protected onOpenOrchestration = () => {
		this.store.selectSection("orchestration");
		this.emit("rail-navigate");
	};

	protected onOpenProjectChooser = () => {
		this.projectSearch = "";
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

	protected onOpenTenants = () => {
		this.store.openTenants();
		this.emit("rail-navigate");
	};

	protected onSignOut = () => {
		writeAsanaToken(null);
		void getHostedSession()?.signOut();
	};

	protected onSelectDevUserOption = (event: Event) => {
		const raw = (event.currentTarget as HTMLElement).dataset.devUserOption ?? "";
		this.customDevUser = "";
		this.customDevUserError = "";
		void this.store.selectDevUser(raw || null);
		this.emit("rail-navigate");
	};

	protected onCustomDevUserInput = (event: Event) => {
		this.customDevUser = (event.target as HTMLInputElement).value;
		if (this.customDevUserError) {
			this.customDevUserError = "";
		}
	};

	protected onDevUserMenuToggle = (event: Event) => {
		const open = (event as CustomEvent<PopoverToggleDetail>).detail?.open ?? false;
		if (!open) {
			this.customDevUser = "";
			this.customDevUserError = "";
		}
	};

	protected onSubmitCustomDevUser = (event: Event) => {
		event.preventDefault();
		const validation = validateLocalDevUserName(this.customDevUser);
		if (!validation.ok) {
			this.customDevUserError = validation.error;
			return;
		}
		this.customDevUser = "";
		this.customDevUserError = "";
		this.querySelector<LogbookPopover>("[data-dev-user-popover]")?.hide();
		void this.store.selectDevUser(validation.value);
		this.emit("rail-navigate");
	};

	protected onOpenGlobalSearch = (event: Event) => {
		this.emit("rail-open-search", { trigger: event.currentTarget as HTMLElement });
	};

	protected onToggleCollapse = () => {
		this.store.toggleRail();
	};

	protected onExpandMaster = () => {
		this.store.setMasterCollapsed(false);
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
		const activeRuns = store.activeOrchestrationRunCount.get();
		const totalRuns = store.projectOrchestrationRuns.get().length;
		const orchestrationCount = activeRuns > 0 ? `${activeRuns} live` : String(totalRuns);
		return [
			{ count: String(store.projectSummaryInitiatives.get().length), label: "Initiatives", section: "initiatives" },
			{ count: orchestrationCount, label: "Orchestration", section: "orchestration" },
			{ count: String(store.adrRailEntries.get().length), label: "ADRs", section: "adrs" },
			{ count: String(store.debtRecords.get().length), label: "Debt records", section: "debt" },
			{ count: String(store.projectContextTerms.get().length), label: "Context", section: "context" },
			{ count: "map", label: "Graph", section: "graph" },
			{ label: "Settings", section: "settings" }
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
			data-open-tenants=${attrs["data-open-tenants"] ?? nothing}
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

	protected renderDevUserPicker(localSession: LocalSession) {
		const activeDevUser = this.store.activeDevUser.get();
		const currentLabel = activeDevUser ?? localSession.osUser;
		const isCustomActive = activeDevUser !== null && !localSession.builtInDevUsers.includes(activeDevUser);
		const title = activeDevUser
			? `Dev user: ${activeDevUser} (local persona)`
			: `Dev user: ${localSession.osUser} (default OS user)`;

		return html`
		<logbook-popover
			class="dev-user-popover"
			data-dev-user-popover
			placement="top-start"
			@popover-toggle=${this.onDevUserMenuToggle}
		>
			<button
				aria-label=${this.collapsed || this.layout !== "desktop" ? title : nothing}
				class=${classMap({ "nav-item": true, "dev-user-active": activeDevUser !== null })}
				data-dev-user-picker
				slot="trigger"
				title=${title}
				type="button"
			>
				<span class="nav-icon">${renderIcon("devUser", { size: 18 })}</span>
				<span class="nav-label">Dev user</span>
				<span
					class="nav-count dev-user-badge"
					data-dev-user-active
				>
					${currentLabel}
				</span>
			</button>
			<div
				class="menu dev-user-menu"
				data-dev-user-menu
			>
				<div class="menu-section-label">Local Dev user</div>
				<button
					aria-pressed=${activeDevUser === null ? "true" : "false"}
					class="menu-item"
					data-dev-user-option=""
					data-popover-close
					type="button"
					@click=${this.onSelectDevUserOption}
				>
					<span class="check">
						${when(activeDevUser === null, () => renderIcon("check", { size: 14 }), () => nothing)}
					</span>
					<span class="sw-text">
						<span class="sw-name">${localSession.osUser}</span>
						<span class="sw-sub">Default OS user · Logbook.Admin</span>
					</span>
				</button>
				${repeat(
					localSession.builtInDevUsers,
					(persona) => persona,
					(persona) => html`
					<button
						aria-pressed=${activeDevUser === persona ? "true" : "false"}
						class="menu-item"
						data-dev-user-option=${persona}
						data-popover-close
						type="button"
						@click=${this.onSelectDevUserOption}
					>
						<span class="check">
							${when(activeDevUser === persona, () => renderIcon("check", { size: 14 }), () => nothing)}
						</span>
						<span class="sw-text">
							<span class="sw-name">${persona}</span>
							<span class="sw-sub">Built-in persona</span>
						</span>
					</button>
					`
				)}
				${when(
					isCustomActive,
					() => html`
					<button
						aria-pressed="true"
						class="menu-item"
						data-dev-user-option=${activeDevUser!}
						data-popover-close
						type="button"
						@click=${this.onSelectDevUserOption}
					>
						<span class="check">${renderIcon("check", { size: 14 })}</span>
						<span class="sw-text">
							<span class="sw-name">${activeDevUser}</span>
							<span class="sw-sub">Custom Dev user</span>
						</span>
					</button>
					`,
					() => nothing
				)}
				<form
					class="dev-user-custom-form"
					data-dev-user-custom-form
					novalidate
					@submit=${this.onSubmitCustomDevUser}
				>
					<div class="dev-user-custom-row">
						<input
							aria-describedby=${this.customDevUserError ? "dev-user-custom-error" : nothing}
							aria-invalid=${this.customDevUserError ? "true" : nothing}
							aria-label="Custom dev user"
							class="menu-project-search dev-user-custom-input"
							data-dev-user-custom-input
							maxlength="128"
							placeholder="Custom user…"
							type="text"
							.value=${this.customDevUser}
							@input=${this.onCustomDevUserInput}
						/>
						<button
							class="dev-user-custom-submit"
							data-dev-user-custom-submit
							type="submit"
						>
							Use
						</button>
					</div>
					${when(
						this.customDevUserError,
						() => html`
						<div
							class="dev-user-custom-error"
							data-dev-user-custom-error
							id="dev-user-custom-error"
							role="alert"
						>
							${this.customDevUserError}
						</div>
						`,
						() => nothing
					)}
				</form>
			</div>
		</logbook-popover>
		`;
	}

	protected renderPersonalNavigation() {
		const session = getHostedSession();
		const localSession = session ? undefined : getLocalSession();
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
		${when(this.store.canManageTenants.get(), () => this.renderNavItem({
			active: page === "tenants",
			attrs: { "data-open-tenants": "" },
			icon: "tenants",
			label: "Tenants / Access",
			onClick: this.onOpenTenants
		}))}
		${when(localSession, () => this.renderDevUserPicker(localSession!), () => nothing)}
		${when(session, () => this.renderNavItem({
			attrs: { "data-sign-out": "" },
			icon: "signOut",
			label: "Sign out",
			onClick: this.onSignOut,
			title: `Sign out ${session!.account.username}`
		}))}
		`;
	}

	protected renderTenantHeaderRow() {
		const selectedTenant = this.store.selectedTenant.get();

		return html`
		<div
			aria-label="Switch tenant"
			class="menu-tenant-header"
			data-tenant-switcher
			role="group"
		>
			<span class="menu-tenant-label">
				${renderIcon("switchTenant", { size: 13 })}
				<span>Tenant</span>
			</span>
			<div class="menu-tenant-options">
				${repeat(
					this.store.tenantOptions.get(),
					(tenant) => tenant.id,
					(tenant) => html`
					<button
						aria-pressed=${tenant.id === selectedTenant ? "true" : "false"}
						class=${classMap({ "menu-tenant-pill": true, active: tenant.id === selectedTenant })}
						data-popover-close
						data-tenant=${tenant.id}
						title=${tenant.id === selectedTenant ? `${tenant.displayName} (current tenant)` : `Switch to ${tenant.displayName}`}
						type="button"
						@click=${this.onSelectTenant}
					>
						${when(tenant.id === selectedTenant, () => html`<span class="pill-check">${renderIcon("check", { size: 12 })}</span>`, () => nothing)}
						<span>${tenant.displayName}</span>
					</button>
					`
				)}
			</div>
		</div>
		`;
	}

	protected renderProjectSwitcherMenu() {
		const store = this.store;
		const selectedProjectId = store.selectedProjectId.get();
		const discovery = store.projectDiscovery.get();
		const projects = store.availableProjects.get();
		const query = this.projectSearch.trim().toLowerCase();
		const filteredProjects = query
			? projects.filter((entry) =>
				`${entry.project.title} ${entry.project.id} ${store.shortRef(entry.project)}`.toLowerCase().includes(query)
			)
			: projects;

		return html`
		<div
			class="menu"
			data-project-switcher-menu
			id=${PROJECT_SWITCHER_MENU_ID}
		>
			${when(store.hasMultipleTenants.get(), () => this.renderTenantHeaderRow(), () => nothing)}
			<div class="menu-section-label">Projects</div>
			${when(
				projects.length > 0,
				() => html`
				<div class="menu-search-wrap">
					<input
						aria-label="Search projects"
						class="menu-project-search"
						data-project-switcher-search
						placeholder="Search projects…"
						type="search"
						.value=${this.projectSearch}
						@input=${this.onProjectSearchInput}
					/>
				</div>
				${when(
					filteredProjects.length > 0,
					() => html`
					<div class="menu-project-list">
						${repeat(
							filteredProjects,
							(entry) => entry.project.id,
							(entry) => html`
							<button
								class="menu-item"
								data-popover-close
								data-project-switch=${entry.project.id}
								type="button"
								@click=${this.onSelectProject}
							>
								<span class="check">${when(entry.project.id === selectedProjectId, () => renderIcon("check", { size: 14 }), () => nothing)}</span>
								<span class="avatar small">${entry.project.title.charAt(0)}</span>
								<span class="sw-text">
									<span class="sw-name">${entry.project.title}</span>
									<span class="sw-sub">${entry.project.id === selectedProjectId ? "current project" : store.shortRef(entry.project)}</span>
								</span>
							</button>
							`
						)}
					</div>
					`,
					() => html`<div class="menu-empty">No matching projects.</div>`
				)}
				`,
				() => when(
					discovery?.kind === "unavailable",
					() => html`<div class="menu-empty">This tenant is unavailable.</div>`,
					() => html`<div class="menu-empty">No projects in this tenant.</div>`
				)
			)}
			<div class="menu-footer">
				<button
					class="menu-item menu-footer-item"
					data-open-project-chooser
					data-popover-close
					type="button"
					@click=${this.onOpenProjectChooser}
				>
					<span class="check">${renderIcon("projects", { size: 14 })}</span>
					<span class="sw-text">
						<span class="sw-name">All projects</span>
					</span>
				</button>
			</div>
		</div>
		`;
	}

	protected renderSwitcher() {
		const store = this.store;
		const hasProject = this.page === "console" || (store.selectedProjectId.get() !== null && this.page !== "chooser");
		const projectName = store.selectedProjectDisplayName.get() ?? "Project";
		const tenantName = store.selectedTenantDisplayName.get() ?? "Tenant";

		return html`
		<div class="rail-switcher">
			<logbook-popover
				class="switcher-popover"
				placement="bottom-start"
				@popover-toggle=${this.onProjectMenuToggle}
			>
				<button
					aria-label=${hasProject ? `Switch project, current project ${projectName}` : "Projects"}
					class="switcher-button"
					slot="trigger"
					title=${hasProject ? "Switch project" : "Projects"}
					type="button"
				>
					<span class="avatar">${when(hasProject, () => html`${projectName.charAt(0)}`, () => renderIcon("projects", { size: 16 }))}</span>
					<span class="sw-text">
						<span class="sw-name">${hasProject ? projectName : "Projects"}</span>
						<span class="sw-sub">${hasProject ? "Switch project" : tenantName}</span>
					</span>
				</button>
				${this.renderProjectSwitcherMenu()}
			</logbook-popover>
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

	protected renderMasterExpandButton() {
		return html`
		<button
			aria-label="Expand list"
			class="pane-collapse master-expand"
			data-collapse="master"
			title="Expand list"
			type="button"
			@click=${this.onExpandMaster}
		>
			${renderIcon("expandPane", { size: 16 })}
		</button>
		`;
	}

	protected renderProjectNavigation() {
		const store = this.store;
		const section = store.activeSection.get();
		const active = !isStandalonePage(store.activePage.get());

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

	protected renderLiveOrchestrationIndicator() {
		const store = this.store;
		const activeCount = store.activeOrchestrationRunCount.get();
		if (activeCount <= 0 || !store.selectedProjectId.get()) {
			return nothing;
		}
		const hasStale = store.hasStaleOrchestrationRun.get();
		const runWord = activeCount === 1 ? "run" : "runs";
		const label = hasStale
			? `${activeCount} active orchestration ${runWord} (stale)`
			: `${activeCount} active orchestration ${runWord}`;

		return html`
		<button
			aria-label=${label}
			class=${classMap({ "live-orchestration-indicator": true, stale: hasStale })}
			data-live-orchestration-indicator
			data-stale=${String(hasStale)}
			title=${label}
			type="button"
			@click=${this.onOpenOrchestration}
		>
			<span class="live-orchestration-dot"></span>
			<span class="live-orchestration-label">${activeCount} running</span>
		</button>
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
		const hasProject = this.page === "console" || (this.store.selectedProjectId.get() !== null && this.page !== "chooser");
		const showMobileMasterToggle = this.layout === "narrow" && this.page === "console";
		const showMasterExpand = desktop && this.hasMaster && this.store.masterCollapsed.get();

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
				showMobileMasterToggle,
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
				${when(hasProject, () => this.renderProjectNavigation(), () => nothing)}
			</nav>
			<div class="rail-personal">
				${this.renderPersonalNavigation()}
			</div>
			<div class="rail-foot">
				${this.renderLiveOrchestrationIndicator()}
				<span class="rail-foot-spacer"></span>
				${this.renderLiveSync()}
				${this.renderScreenHideButton(placement)}
				${this.renderThemeToggle(placement)}
				${when(desktop, () => this.renderCollapseButton(), () => nothing)}
				${when(showMasterExpand, () => this.renderMasterExpandButton(), () => nothing)}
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
.switcher-popover {
	display: block;
	width: 100%;
	--popover-max-height: none;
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
	min-width: 260px;
	max-width: 320px;
	overflow: hidden;
	color: var(--text);
}
.menu-tenant-header {
	display: flex;
	flex-direction: column;
	gap: 6px;
	padding: 10px 12px;
	border-bottom: 1px solid var(--border-muted);
	background: var(--surface-muted);
}
.menu-tenant-label {
	display: inline-flex;
	gap: 6px;
	align-items: center;
	color: var(--muted);
	font-size: 11px;
	font-weight: 700;
	letter-spacing: 0.04em;
	text-transform: uppercase;
}
.menu-tenant-options {
	display: flex;
	flex-wrap: wrap;
	gap: 4px;
}
.menu-tenant-pill {
	display: inline-flex;
	gap: 4px;
	align-items: center;
	padding: 4px 8px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--text);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 500;
}
.menu-tenant-pill:hover {
	border-color: var(--accent);
	background: var(--accent-soft);
	color: var(--accent-text);
}
.menu-tenant-pill.active {
	border-color: var(--accent);
	background: var(--accent-soft);
	color: var(--accent-text);
	font-weight: 600;
}
.menu-tenant-pill .pill-check {
	display: inline-flex;
	color: var(--accent);
}
.menu-section-label {
	padding: 8px 12px 4px;
	color: var(--muted);
	font-size: 11px;
	font-weight: 700;
	letter-spacing: 0.04em;
	text-transform: uppercase;
}
.menu-search-wrap {
	padding: 4px 10px 8px;
}
.menu-project-search {
	width: 100%;
	box-sizing: border-box;
	padding: 6px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface-muted);
	color: var(--text);
	font: inherit;
	font-size: 13px;
}
.menu-project-search:focus {
	outline: 2px solid var(--focus-ring);
	outline-offset: -1px;
}
.menu-project-list {
	max-height: 280px;
	overflow-y: auto;
}
.menu-empty {
	padding: 10px 12px;
	color: var(--muted);
	font-size: 12px;
}
.menu-footer {
	border-top: 1px solid var(--border-muted);
}
.menu-item {
	display: flex;
	gap: 10px;
	align-items: center;
	width: 100%;
	padding: 10px 12px;
	border: 0;
	background: transparent;
	color: var(--text);
	cursor: pointer;
	font: inherit;
	text-align: left;
}
.menu-item:hover {
	background: var(--surface-muted);
}
.menu-item .check {
	display: inline-flex;
	flex-shrink: 0;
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
.rail-personal {
	flex-shrink: 0;
	padding: 8px;
	border-top: 1px solid var(--border-muted);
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
	color: var(--accent-text);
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
	color: var(--accent-text);
}
.dev-user-popover {
	display: block;
	width: 100%;
	--popover-max-height: none;
}
.nav-item.dev-user-active .dev-user-badge {
	color: var(--accent-text);
	font-weight: 600;
}
.dev-user-badge {
	max-width: 96px;
	overflow: hidden;
	text-overflow: ellipsis;
	white-space: nowrap;
}
.dev-user-custom-form {
	display: flex;
	flex-direction: column;
	gap: 6px;
	padding: 8px 10px;
	border-top: 1px solid var(--border-muted);
}
.dev-user-custom-row {
	display: flex;
	gap: 6px;
	align-items: center;
}
.dev-user-custom-input {
	flex: 1;
	min-width: 0;
}
.dev-user-custom-error {
	color: var(--danger);
	font-size: 12px;
	line-height: 1.3;
}
.dev-user-custom-submit {
	flex-shrink: 0;
	padding: 6px 10px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--text);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 600;
}
.dev-user-custom-submit:hover {
	border-color: var(--accent);
	background: var(--accent-soft);
	color: var(--accent-text);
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
.live-orchestration-indicator {
	display: inline-flex;
	align-items: center;
	gap: 6px;
	padding: 4px 8px;
	border: 1px solid var(--accent);
	border-radius: 999px;
	background: var(--accent-soft);
	color: var(--accent-text);
	cursor: pointer;
	font: inherit;
	font-size: 11px;
	font-weight: 600;
	white-space: nowrap;
}
.live-orchestration-indicator.stale {
	border-color: var(--warning);
	background: var(--warn-bg);
	color: var(--warning);
}
.live-orchestration-dot {
	flex: 0 0 7px;
	width: 7px;
	height: 7px;
	border-radius: 50%;
	background: var(--accent);
	animation: live-sync-pulse 1.4s ease-in-out infinite;
}
.live-orchestration-indicator.stale .live-orchestration-dot {
	background: var(--warning);
}
.rail.rail-compact .live-orchestration-label {
	display: none;
}
.rail.rail-compact .live-orchestration-indicator {
	justify-content: center;
	width: 28px;
	height: 28px;
	padding: 0;
}
@keyframes live-sync-pulse {
	50% {
		opacity: 0.3;
	}
}
.rail-foot-spacer {
	flex: 1;
	min-width: 0;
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
	color: var(--accent-text);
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
	color: var(--accent-text);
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
.rail.rail-compact .global-search-icon-trigger {
	margin: 8px auto 0;
}
.rail.rail-compact .switcher-button .sw-text,
.rail.rail-compact .nav-label,
.rail.rail-compact .nav-count {
	display: none;
}
.rail.rail-compact .rail-nav {
	padding: 8px 6px;
}
.rail.rail-compact .rail-personal {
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
.rail.rail-medium .switcher-button .sw-text,
.rail.rail-narrow .switcher-button .sw-text,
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
.rail.rail-medium .rail-personal,
.rail.rail-narrow .rail-personal {
	display: flex;
	flex: 0 0 auto;
	gap: 2px;
	align-items: center;
	padding: 4px;
	border-top: 0;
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
@media (display-mode: window-controls-overlay) {
	.rail.rail-medium,
	.rail.rail-narrow {
		box-sizing: border-box;
		padding-left: env(titlebar-area-x, 0px);
		padding-right: calc(100vw - env(titlebar-area-x, 0px) - env(titlebar-area-width, 100vw));
		background: var(--surface-chrome, var(--surface));
		-webkit-app-region: drag;
		app-region: drag;
	}
	.rail.rail-medium button,
	.rail.rail-medium a,
	.rail.rail-medium input,
	.rail.rail-medium .menu,
	.rail.rail-narrow button,
	.rail.rail-narrow a,
	.rail.rail-narrow input,
	.rail.rail-narrow .menu {
		-webkit-app-region: no-drag;
		app-region: no-drag;
	}
}
`;
