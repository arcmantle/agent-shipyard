import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { map } from "lit/directives/map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "theme-studio";
import {
	ScreenHideController,
	THEME_CHANGED_EVENT,
	getCurrentTheme,
	getThemeApiClient,
	screenHideShellStyles,
	type CanvasParamValues,
	type LogbookSelect,
	type PopoverSelectOption,
	type PreviewCanvasScriptDetail,
	type ThemeApiClient,
	type ThemeItem,
	type ThemeScreenHideRestore
} from "theme-studio";
import "./components/context-view.js";
import "./components/markdown-view.js";
import { onTablistKeyDown } from "./components/tablist-keyboard.js";
import "./components/nav-rail.js";
import "./components/pane-resizer.js";
import "./components/global-search-overlay.js";
import { renderConsoleShell, consoleShellStyles } from "./components/console-shell.js";
import { renderIcon } from "./components/icons.js";
import type { RailScreenHideDetail, ShellLayoutMode, ShellPage } from "./components/nav-rail.js";
import { navRailStyles } from "./components/nav-rail.js";
import type { PaneCollapseDetail, PaneResizeDetail } from "./components/pane-resizer.js";
import "./components/initiative-detail-view.js";
import "./components/issue-detail-view.js";
import "./components/instructions-view.js";
import "./components/orchestration-view.js";
import "./components/project-settings-view.js";
import "./components/relationship-graph.js";
import "./components/relationship-graph-filters.js";
import type { GlobalSearchOpenTargetDetail } from "./components/global-search-overlay.js";
import type { AdrRailEntry, ConsoleSection, ContextDetails, ContextPageTab, DebtFilter, Entity, EpicInitiativeGroup, InitiativeBundle, InitiativeRollup, InitiativeSortCriterion, ProjectContextTermEntry, ProjectContextTermSource, ProjectGraphKind, ProjectRollup, ProjectSummaryEpicGroup } from "./models.js";
import { AgentLogbookStore } from "./services/agent-logbook-store.js";
import { MASTER_WIDTH_MAX, MASTER_WIDTH_MIN } from "./services/shell-layout.js";
import { initializeLogbookTheme, switchLogbookThemeMode } from "./services/theme-bootstrap.js";
import { issueBrowserControlStyles, issueBrowserTypographyStyles } from "./styles/issue-browser-shared-styles.js";

type SiteTheme = "light" | "dark";

const INITIATIVE_SORT_OPTIONS: readonly PopoverSelectOption[] = [
	{ value: "changed", label: "Last changed" },
	{ value: "created", label: "Date created" },
	{ value: "title", label: "Title" }
];

class AgentLogbookApp extends SignalWatcher(LitElement) {
	public store = new AgentLogbookStore();
	public themeApiClient?: ThemeApiClient;
	protected medium = false;
	protected narrow = false;
	protected mobileMasterOpen = false;
	protected projectChooserSearch = "";
	protected theme: SiteTheme = "light";
	protected activeTheme: ThemeItem | null = null;
	protected previewCanvasSource: string | null = null;
	protected previewCanvasParams: CanvasParamValues | null = null;
	protected globalSearchTrigger: HTMLElement | null = null;
	protected screenHide = new ScreenHideController({
		host: this,
		canAutoHide: () => false,
		onFocusRestoreButton: () => {
			this.renderRoot.querySelector<ThemeScreenHideRestore>("theme-screen-hide-restore")?.focusButton();
		}
	});

	protected onSelectInitiative = (event: Event) => {
		const initiativeId = (event.currentTarget as HTMLElement).dataset.initiative;
		if (!initiativeId) {
			return;
		}

		void this.store.openInitiative(initiativeId);
		this.mobileMasterOpen = false;
		this.requestUpdate();
	};

	protected onSelectProject = (event: Event) => {
		const projectId = (event.currentTarget as HTMLElement).dataset.project;
		if (!projectId) {
			return;
		}

		this.projectChooserSearch = "";
		void this.store.selectProject(projectId);
	};

	protected onProjectChooserSearchInput = (event: Event) => {
		this.projectChooserSearch = (event.target as HTMLInputElement).value;
		this.requestUpdate();
	};

	protected onRestoreScreen = (event: CustomEvent<{ keyboard: boolean }>) => {
		this.screenHide.show(Boolean(event.detail?.keyboard));
	};

	protected onPreviewCanvasScript = (event: CustomEvent<PreviewCanvasScriptDetail>) => {
		this.previewCanvasSource = event.detail.source;
		this.previewCanvasParams = event.detail.params ?? null;
		if (event.detail.committedTheme) {
			this.activeTheme = event.detail.committedTheme;
		}
		this.requestUpdate();
	};

	protected onThemeChanged = (event: Event) => {
		const theme = (event as CustomEvent<ThemeItem>).detail;
		if (!theme) {
			return;
		}
		this.activeTheme = theme;
		this.theme = document.documentElement.dataset.theme === "dark" ? "dark" : theme.baseMode === "dark" ? "dark" : "light";
		this.requestUpdate();
	};

	protected onSelectEntity = (event: Event) => {
		const entityId = (event.currentTarget as HTMLElement).dataset.id;
		if (!entityId) {
			return;
		}

		void this.store.openEntity(entityId);
		this.mobileMasterOpen = false;
		this.requestUpdate();
	};

	protected onSearchInput = (event: Event) => {
		this.store.search.set((event.target as HTMLInputElement).value);
	};

	protected onRailOpenSearch = (event: Event) => {
		this.globalSearchTrigger = (event as CustomEvent<{ trigger: HTMLElement }>).detail.trigger;
		this.store.openGlobalSearch();
	};

	protected onRailNavigate = () => {
		this.mobileMasterOpen = false;
		this.requestUpdate();
	};

	protected onRailScreenHide = (event: Event) => {
		const { event: originalEvent, trigger } = (event as CustomEvent<RailScreenHideDetail>).detail;
		this.screenHide.toggle(originalEvent, trigger);
	};

	protected onResizeMaster = (event: Event) => {
		this.store.setMasterWidth((event as CustomEvent<PaneResizeDetail>).detail.width);
	};

	protected onCollapseMaster = (event: Event) => {
		if (this.layoutMode !== "desktop") {
			return;
		}
		const previousWidth = (event as CustomEvent<PaneCollapseDetail>).detail?.previousWidth;
		if (typeof previousWidth === "number") {
			this.store.setMasterWidth(previousWidth);
		}
		this.store.setMasterCollapsed(true);
	};

	protected onResetMasterWidth = () => {
		this.store.resetMasterWidth();
	};

	protected onCloseGlobalSearch = () => {
		this.store.closeGlobalSearch();
		this.globalSearchTrigger?.focus();
	};

	protected onOpenGlobalSearchTarget = async (event: Event) => {
		const { projectId, target } = (event as CustomEvent<GlobalSearchOpenTargetDetail>).detail;
		if (await this.store.openSearchTarget(target, projectId)) {
			this.onCloseGlobalSearch();
		}
	};

	protected onRetryGlobalSearch = () => {
		void this.store.retryGlobalSearch();
	};

	protected onRetryProjectSection = (event: Event) => {
		const section = (event.currentTarget as HTMLElement).dataset.section as ConsoleSection | undefined;
		if (section === "adrs") {
			void this.store.retryProjectAdrs();
		} else if (section === "debt") {
			void this.store.retryProjectDebt();
		} else if (section === "context") {
			void this.store.retryProjectContext();
		} else if (section === "graph") {
			void this.store.retryProjectGraph();
		} else if (section === "orchestration") {
			void this.store.retryProjectOrchestrationRuns();
		} else if (section === "settings") {
			void this.store.retryProjectSettings();
		}
	};

	protected onWindowKeyDown = (event: KeyboardEvent) => {
		const target = event.target as HTMLElement | null;
		if (
			event.key.toLowerCase() !== "k" ||
			(!event.metaKey && !event.ctrlKey) ||
			target instanceof HTMLInputElement ||
			target instanceof HTMLTextAreaElement ||
			target?.isContentEditable
		) {
			return;
		}

		event.preventDefault();
		this.globalSearchTrigger = document.activeElement instanceof HTMLElement
			? document.activeElement
			: this.shadowRoot?.querySelector<HTMLElement>("[data-global-search-trigger]") ?? null;
		this.store.openGlobalSearch();
	};

	protected onToggleMobileMaster = async () => {
		this.mobileMasterOpen = !this.mobileMasterOpen;
		this.requestUpdate();
		if (this.mobileMasterOpen) {
			await this.updateComplete;
			this.shadowRoot?.querySelector<HTMLInputElement>(".master-search")?.focus();
		}
	};

	protected onToggleTheme = () => {
		const nextTheme: SiteTheme = this.theme === "light" ? "dark" : "light";
		this.theme = switchLogbookThemeMode(nextTheme);
		this.activeTheme = getCurrentTheme();
		this.requestUpdate();
	};

	protected onToggleEpic = (event: Event) => {
		const epicId = (event.currentTarget as HTMLElement).dataset.epicToggle;
		if (!epicId) {
			return;
		}

		this.store.toggleEpicExpanded(epicId);
	};

	protected onContextSearchInput = (event: Event) => {
		this.store.contextSearch.set((event.target as HTMLInputElement).value);
	};

	protected onSetContextTab = (event: Event) => {
		const tab = (event.currentTarget as HTMLElement).dataset.contextTab as ContextPageTab | undefined;
		if (!tab) {
			return;
		}

		this.store.setContextTab(tab);
	};

	protected onSetContextInitiativeFilter = (event: Event) => {
		const initiativeId = (event.currentTarget as HTMLElement).dataset.contextInitiative ?? "";
		this.store.setContextInitiativeFilter(initiativeId || null);
	};

	protected onSetMasterStatusFilter = (event: Event) => {
		const target = event.currentTarget as HTMLElement;
		const section = target.dataset.masterSection;
		const status = target.dataset.masterStatus;
		if ((section !== "initiatives" && section !== "adrs") || !status) {
			return;
		}

		this.store.setMasterStatusFilter(section, status);
	};

	protected onSetInitiativeSort = (event: Event) => {
		this.store.setInitiativeSort((event.currentTarget as LogbookSelect).value as InitiativeSortCriterion);
	};

	protected onSetDebtFilter = (event: Event) => {
		const target = event.currentTarget as HTMLElement;
		const filter = target.dataset.debtFilter as DebtFilter | undefined;
		const value = target.dataset.debtValue;
		if (!filter || !value) {
			return;
		}

		this.store.setDebtFilter(filter, value);
	};

	protected onToggleProjectGraphKind = (event: Event) => {
		const kind = (event as CustomEvent<{ kind: ProjectGraphKind }>).detail.kind;
		if (!kind) {
			return;
		}

		this.store.toggleProjectGraphKind(kind);
	};

	protected toAriaBoolean(value: boolean): "true" | "false" {
		return value ? "true" : "false";
	}

	protected formatStatusFilter(status: string): string {
		if (status === "all") {
			return "All";
		}

		return status.split("-").map((part) => `${part.charAt(0).toUpperCase()}${part.slice(1)}`).join(" ");
	}

	protected sortInitiatives(rollups: InitiativeRollup[], criterion: InitiativeSortCriterion): InitiativeRollup[] {
		return [...rollups].sort((left, right) => {
			if (criterion === "title") {
				return left.initiative.title.localeCompare(right.initiative.title) || left.initiative.id.localeCompare(right.initiative.id);
			}

			const field = criterion === "created" ? "createdAt" : "updatedAt";
			const dateComparison = new Date(right.initiative[field]).getTime() - new Date(left.initiative[field]).getTime();
			return dateComparison || left.initiative.id.localeCompare(right.initiative.id);
		});
	}

	protected onProjectNodeOpen = (event: Event) => {
		const { id, kind } = (event as CustomEvent<{ id: string; kind: string }>).detail;
		if (!id) {
			return;
		}

		if (kind === "initiative") {
			void this.store.openInitiative(id);
			return;
		}

		this.store.selectProjectGraphEntity(id, kind);
	};

	protected focusContextTarget() {
		for (const element of this.renderRoot.querySelectorAll<HTMLElement>(".is-context-target, .is-context-term-target")) {
			element.classList.remove("is-context-target", "is-context-term-target");
		}

		const target = this.store.selectedNestedTarget.get();
		if (!target || (target.type !== "context" && target.type !== "context-term")) {
			return;
		}

		const element = target.type === "context"
			? [...this.renderRoot.querySelectorAll<HTMLElement>(".ctx-context-summary")]
				.find((candidate) => candidate.dataset.contextScope === (target.scopeRef ?? "shared"))
			: [...this.renderRoot.querySelectorAll<HTMLElement>(".ctx-term")]
				.find((candidate) => candidate.dataset.term === target.id);
		if (!element) {
			return;
		}

		const targetClass = target.type === "context" ? "is-context-target" : "is-context-term-target";
		element.classList.remove(targetClass);
		void element.offsetWidth;
		element.classList.add(targetClass);
		element.focus({ preventScroll: true });
		if (typeof element.scrollIntoView === "function") {
			element.scrollIntoView({ behavior: "smooth", block: "center" });
		}
	}

	protected override updated() {
		this.focusContextTarget();
	}

	connectedCallback(): void {
		super.connectedCallback();
		if (this.themeApiClient || !getCurrentTheme()) {
			initializeLogbookTheme({ apiClient: this.themeApiClient, loadRemote: false });
		}
		this.activeTheme = getCurrentTheme();
		this.theme = document.documentElement.dataset.theme === "dark" ? "dark" : "light";
		this.updateNarrowMode();
		window.addEventListener("resize", this.updateNarrowMode);
		window.addEventListener("keydown", this.onWindowKeyDown);
		window.addEventListener(THEME_CHANGED_EVENT, this.onThemeChanged);
		this.store.connect();
	}

	disconnectedCallback(): void {
		window.removeEventListener("resize", this.updateNarrowMode);
		window.removeEventListener("keydown", this.onWindowKeyDown);
		window.removeEventListener(THEME_CHANGED_EVENT, this.onThemeChanged);
		this.store.disconnect();
		super.disconnectedCallback();
	}

	protected updateNarrowMode = () => {
		const narrow = window.innerWidth <= 900;
		const medium = !narrow && window.innerWidth <= 1200;
		if (this.narrow === narrow && this.medium === medium) {
			return;
		}

		this.narrow = narrow;
		this.medium = medium;
		if (!narrow) {
			this.mobileMasterOpen = false;
		}
		this.requestUpdate();
	};

	protected get layoutMode(): ShellLayoutMode {
		return this.narrow ? "narrow" : this.medium ? "medium" : "desktop";
	}

	protected renderRail(page: ShellPage, hasMaster = false) {
		return html`
		<agent-logbook-nav-rail
			.collapsed=${this.store.railCollapsed.get()}
			.hasMaster=${hasMaster}
			.layout=${this.layoutMode}
			.mobileMasterOpen=${this.mobileMasterOpen}
			.page=${page}
			.store=${this.store}
			.theme=${this.theme}
			@rail-mobile-master-toggle=${this.onToggleMobileMaster}
			@rail-navigate=${this.onRailNavigate}
			@rail-open-search=${this.onRailOpenSearch}
			@rail-screen-hide=${this.onRailScreenHide}
			@rail-theme-toggle=${this.onToggleTheme}
		></agent-logbook-nav-rail>
		`;
	}

	protected renderProjectCard(rollup: ProjectRollup) {
		const progress = rollup.initiativeCount > 0 ? Math.round((rollup.completedInitiativeCount / rollup.initiativeCount) * 100) : 0;

		return html`
		<button
			class="project-card"
			data-project=${rollup.project.id}
			@click=${this.onSelectProject}
		>
			<div class="project-card-head">
				<div>
					<h2>${rollup.project.title}</h2>
					<p>${this.store.shortRef(rollup.project)}</p>
				</div>
				<span class="badge ${this.store.badgeTone(rollup.project.status)}">${rollup.project.status}</span>
			</div>
			<div class="project-counts">
				<span>${rollup.epicCount} epics</span>
				<span>${rollup.initiativeCount} initiatives</span>
				<span>${rollup.completedInitiativeCount}/${rollup.initiativeCount} completed</span>
			</div>
			<div
				aria-label=${`${progress}% of initiatives completed`}
				class="project-progress"
				role="progressbar"
				aria-valuemax="100"
				aria-valuemin="0"
				aria-valuenow=${String(progress)}
			>
				<span style=${`width:${progress}%`}></span>
			</div>
		</button>
		`;
	}

	protected renderProjectChooser() {
		const store = this.store;
		const tenantName = store.selectedTenantDisplayName.get() ?? "Selected tenant";
		const discovery = store.projectDiscovery.get();
		const availableProjects = discovery?.kind === "available" ? discovery.projects : [];
		const query = this.projectChooserSearch.trim().toLowerCase();
		const filteredProjects = query
			? availableProjects.filter((entry) =>
				`${entry.project.title} ${entry.project.id} ${store.shortRef(entry.project)} ${entry.project.status}`.toLowerCase().includes(query)
			)
			: availableProjects;

		return html`
		<main class="detail project-chooser" data-view="project-chooser">
			<div class="project-chooser-inner">
				<div class="ai-crumbs">${tenantName}</div>
				<h1>Projects</h1>
				${when(
					availableProjects.length > 0,
					() => html`
					<p class="project-chooser-copy">Choose a project to open its console.</p>
					<input
						aria-label="Search projects"
						class="project-chooser-search"
						data-project-chooser-search
						placeholder="Search projects…"
						type="search"
						.value=${this.projectChooserSearch}
						@input=${this.onProjectChooserSearchInput}
					/>
					${when(
						filteredProjects.length > 0,
						() => html`
						<div class="project-grid">
							${repeat(filteredProjects, (entry) => entry.project.id, (entry) => this.renderProjectCard(entry))}
						</div>
						`,
						() => html`<div class="project-state">No projects match "${this.projectChooserSearch.trim()}".</div>`
					)}
					`,
					() => when(
						discovery?.kind === "unavailable",
						() => html`<div class="project-state unavailable">This tenant is unavailable. Choose an available tenant from the switcher.</div>`,
						() => when(
							discovery?.kind === "available",
							() => html`<div class="project-state">This tenant has no available projects.</div>`,
							() => html`<div class="project-state">Loading projects…</div>`
						)
					)
				)}
			</div>
		</main>
		`;
	}

	protected renderInitiativeCard(rollup: InitiativeRollup) {
		const store = this.store;
		const { initiative } = rollup;
		const progress = rollup.issueCount > 0 ? Math.round((rollup.completedIssueCount / rollup.issueCount) * 100) : 0;
		const orchestrationBadge = store.orchestrationBadgeForInitiative(initiative.id);
		const activeSubRunLabel = orchestrationBadge?.activeSubRunCount === 1 ? "active sub-run" : "active sub-runs";

		return html`
		<button
			class=${classMap({ active: store.activeInitiativeId.get() === initiative.id, "m-item": true })}
			data-initiative=${initiative.id}
			@click=${this.onSelectInitiative}
		>
			<div class="m-top">
				<span class="m-title">${initiative.title}</span>
				<span class=${`badge ${store.badgeTone(initiative.status)}`}>${initiative.status}</span>
			</div>
			${when(
				orchestrationBadge,
				() => html`
				<div class="m-orch">
					<span
						class=${`orch-badge orch-${orchestrationBadge!.kind}`}
						data-orchestration-badge=${orchestrationBadge!.kind}
					>
						${orchestrationBadge!.label}
					</span>
					${when(
						orchestrationBadge!.activeSubRunCount > 0,
						() => html`
						<span class="orch-subruns" data-orchestration-subruns>
							<b>${orchestrationBadge!.activeSubRunCount}</b> ${activeSubRunLabel}
						</span>
						`,
						() => nothing
					)}
				</div>
				`,
				() => nothing
			)}
			<div class="m-meta">
				<span><b>${rollup.completedIssueCount}/${rollup.issueCount}</b> issues</span>
			</div>
			<div class="miniprog"><span style=${`width:${progress}%`}></span></div>
			<div class="m-dates">
				<span><i>created</i> <b>${store.formatTimestamp(initiative.createdAt)}</b></span>
				<span><i>changed</i> <b>${store.formatTimestamp(initiative.updatedAt)}</b></span>
			</div>
		</button>
		`;
	}

	protected renderEpicInitiativeGroup(group: ProjectSummaryEpicGroup) {
		const expanded = this.store.isEpicExpanded(group.epic.id);
		const label = group.epic.id === "EPIC0" ? "Uncategorized work" : group.epic.title;
		const completedInitiativeCount = group.initiatives.filter((rollup) => this.store.isDoneStatus(rollup.initiative.status)).length;
		const completionPercentage = group.initiatives.length > 0 ? Math.round((completedInitiativeCount / group.initiatives.length) * 100) : 0;

		return html`
		<section
			class="epic-group"
			data-epic=${group.epic.id}
		>
			<button
				aria-expanded=${String(expanded)}
				class="epic-group-head"
				data-epic-toggle=${group.epic.id}
				@click=${this.onToggleEpic}
			>
				<h2>${label}</h2>
				<span>${group.initiatives.length} initiatives</span>
				<span>${completedInitiativeCount}/${group.initiatives.length} completed</span>
			</button>
			<div
				aria-label=${`${completionPercentage}% of ${label} initiatives completed`}
				class="epic-progress"
				role="progressbar"
				aria-valuemax="100"
				aria-valuemin="0"
				aria-valuenow=${String(completionPercentage)}
			>
				<span style=${`width:${completionPercentage}%`}></span>
			</div>
			${when(
				expanded,
				() => html`
				<div class="epic-group-items">
					${repeat(group.initiatives, (rollup) => rollup.initiative.id, (rollup) => this.renderInitiativeCard(rollup))}
				</div>
				`,
				() => nothing
			)}
		</section>
		`;
	}

	protected renderAdrCard(entry: AdrRailEntry) {
		const store = this.store;
		const adr = entry.adr;

		return html`
		<button
			class=${classMap({ active: store.selectedId.get() === adr.id, "m-item": true })}
			data-id=${adr.id}
			data-scope=${entry.scope}
			@click=${this.onSelectEntity}
		>
			<div class="m-top">
				<span class="m-title">${adr.title}</span>
				<span class=${`badge ${store.badgeTone(adr.status)}`}>${adr.status}</span>
			</div>
			<div class="m-meta">
				<span class="idtag">${store.shortRef(adr)}</span>
				<span>${entry.scopeLabel}</span>
				<span>updated ${store.formatTimestamp(adr.updatedAt)}</span>
			</div>
		</button>
		`;
	}

	protected renderDebtCard(debt: Entity) {
		const store = this.store;

		return html`
		<button
			class=${classMap({ active: store.selectedId.get() === debt.id, "m-item": true })}
			data-id=${debt.id}
			@click=${this.onSelectEntity}
		>
			<div class="m-top">
				<span class="m-title">${debt.title}</span>
				<span class=${`badge ${store.badgeTone(debt.status)}`}>${debt.status}</span>
			</div>
			<div class="m-meta">
				<span class="idtag">${store.shortRef(debt)}</span>
				<span>${debt.category ?? "uncategorized"}</span>
				<span>${debt.priority ?? "no priority"}</span>
				<span>updated ${store.formatTimestamp(debt.updatedAt)}</span>
			</div>
		</button>
		`;
	}

	protected renderDebtFilter(filter: DebtFilter, label: string, values: string[], selected: string) {
		return html`
		<div
			aria-label=${`Filter debt by ${label.toLowerCase()}`}
			class="master-status-filters"
			role="group"
		>
			<span class="master-filter-label">${label}</span>
			${repeat(
				["all", ...values],
				(value) => value,
				(value) => html`
				<button
					aria-pressed=${this.toAriaBoolean(selected === value)}
					class=${classMap({ active: selected === value, "master-status-chip": true })}
					data-debt-filter=${filter}
					data-debt-value=${value}
					@click=${this.onSetDebtFilter}
				>
					${this.formatStatusFilter(value)}
				</button>
				`
			)}
		</div>
		`;
	}

	protected renderProjectContextSource(source: ProjectContextTermSource) {
		const scopeLabel = source.scopeKind === "default" ? "Shared context" : source.scopeLabel;

		return html`
		<div
			class="ctx-source"
			data-scope=${source.scopeKind}
		>
			<div class="ctx-source-head">
				<span class="ctx-scope">${scopeLabel}</span>
				<span class="ctx-source-title">${source.contextTitle}</span>
			</div>
			<p class="ctx-def">${source.definition}</p>
			${when(
				source.avoid.length > 0,
				() => html`
				<div class="ctx-avoid">
					<span class="ctx-avoid-label">Avoid</span>
					${repeat(source.avoid, (phrase) => phrase, (phrase) => html`<span class="ctx-avoid-chip">${phrase}</span>`)}
				</div>
				`,
				() => nothing
			)}
		</div>
		`;
	}

	protected renderProjectContextTerm(entry: ProjectContextTermEntry) {
		const duplicateLabel = entry.hasConflictingDefinitions
			? `conflicting definitions across ${entry.sources.length} scopes`
			: `defined in ${entry.sources.length} scopes`;

		return html`
		<article
			class="ctx-term"
			data-term=${entry.term}
			tabindex="-1"
		>
			<div class="ctx-top">
				<span class="ctx-name">${entry.term}</span>
				${when(entry.hasSharedSource, () => html`<span class="ctx-badge shared">shared</span>`, () => nothing)}
				${when(entry.hasDuplicates, () => html`<span class="ctx-badge warn">${duplicateLabel}</span>`, () => nothing)}
			</div>
			<div class="ctx-sources">
				${repeat(
					entry.sources,
					(source) => `${source.contextKey}:${source.scopeLabel}`,
					(source) => this.renderProjectContextSource(source)
				)}
			</div>
		</article>
		`;
	}

	protected renderSharedContextPanel() {
		const target = this.store.selectedNestedTarget.get();
		const targetTerm = target?.type === "context-term" && !target.scopeRef ? target.id : null;
		return html`
		<section class="ctx-block">
			<div class="ctx-section-head">
				<div>
					<h2 class="ctx-section-title">Shared context</h2>
					<p class="ctx-section-copy">Project-canonical terms and preferred language that should be safe anywhere in this tenant.</p>
				</div>
			</div>
			<div
				class="ctx-context-summary"
				data-context-scope="shared"
				tabindex="-1"
			>
				<agent-logbook-context-view
					.context=${this.store.filteredSharedContext.get()}
					.emptyMessage=${"No shared context matches the current search."}
					.targetTerm=${targetTerm}
				></agent-logbook-context-view>
			</div>
		</section>
		`;
	}

	protected renderInitiativeContextIndexPanel(showInitiativeFilter = false) {
		const store = this.store;
		const filteredTerms = showInitiativeFilter
			? store.filteredInitiativeContextTerms.get()
			: store.filteredProjectContextTerms.get();
		const totalTerms = filteredTerms.length;
		const duplicateCount = store.projectContextDuplicateCount.get();
		const contextInitiatives = store.projectInitiatives.get();
		const initiativeCount = contextInitiatives.length;
		const selectedInitiativeId = store.selectedContextInitiativeId.get();
		const selectedContext = selectedInitiativeId ? store.getContextForInitiative(selectedInitiativeId) : null;
		const stats = [
			`${totalTerms} discovered terms`,
			`${initiativeCount} initiative contexts`,
			duplicateCount > 0 ? `${duplicateCount} duplicate labels` : null
		]
			.filter((value): value is string => Boolean(value))
			.join(" · ");
		return html`
		<section class="ctx-block">
			<div class="ctx-section-head">
				<div>
					<h2 class="ctx-section-title">Initiative term index</h2>
					<p class="ctx-section-copy">Discover initiative-local terminology without flattening it into project-canonical language.</p>
				</div>
				<div class="ctx-stats">${stats}</div>
			</div>
			${when(
				showInitiativeFilter,
				() => html`
				<div
					aria-label="Filter initiative context"
					class="ctx-initiative-tabs"
					role="tablist"
					@keydown=${onTablistKeyDown}
				>
					<button
						aria-selected=${this.toAriaBoolean(selectedInitiativeId === null)}
						class=${classMap({ active: selectedInitiativeId === null, "ctx-initiative-tab": true })}
						role="tab"
						tabindex=${selectedInitiativeId === null ? "0" : "-1"}
						@click=${this.onSetContextInitiativeFilter}
					>
						All initiatives
					</button>
					${repeat(
						contextInitiatives,
						(bundle) => bundle.initiative.id,
						(bundle) => html`
						<button
							aria-selected=${this.toAriaBoolean(selectedInitiativeId === bundle.initiative.id)}
							class=${classMap({ active: selectedInitiativeId === bundle.initiative.id, "ctx-initiative-tab": true })}
							data-context-initiative=${bundle.initiative.id}
							role="tab"
							tabindex=${selectedInitiativeId === bundle.initiative.id ? "0" : "-1"}
							@click=${this.onSetContextInitiativeFilter}
						>
							${bundle.initiative.title}
						</button>
						`
					)}
				</div>
				`,
				() => nothing
			)}
			${when(
				selectedContext !== null,
				() => {
					const context = selectedContext;
					if (!context) {
						return nothing;
					}

					return html`
				<div
					class="ctx-context-summary"
					data-context-scope=${context.context.scopeEntityId ?? context.context.key}
					tabindex="-1"
				>
					<h3 class="ctx-context-title">${context.context.title}</h3>
					<agent-logbook-markdown class="ctx-context-copy" .markdown=${context.context.summary ?? ""}></agent-logbook-markdown>
				</div>
					`;
				},
				() => nothing
			)}
			${when(
				filteredTerms.length > 0,
				() => html`
				<div class="ctx-list">
					${repeat(filteredTerms, (entry) => entry.term, (entry) => this.renderProjectContextTerm(entry))}
				</div>
				`,
				() => html`<p class="ctx-empty">No initiative-scoped terms match the current search.</p>`
			)}
		</section>
		`;
	}

	protected renderMaster() {
		const store = this.store;
		const section = store.activeSection.get();
		const query = store.search.get().trim().toLowerCase();
		const isAdrs = section === "adrs";
		const isDebt = section === "debt";
		const masterSection = isAdrs ? "adrs" : "initiatives";
		const statusFilter = isAdrs ? store.adrStatusFilter.get() : store.initiativeStatusFilter.get();
		const statusValues = isAdrs
			? store.adrRailEntries.get().map((entry) => entry.adr.status)
			: store.projectSummaryInitiatives.get().map((rollup) => rollup.initiative.status);
		const statusOptions = ["all", ...new Set(statusValues)].sort((left, right) => {
			if (left === "all") {
				return -1;
			}
			if (right === "all") {
				return 1;
			}
			return left.localeCompare(right);
		});

		const initiativeSort = store.initiativeSort.get();
		const epicGroups = store.projectSummaryEpicGroups.get().map((group) => ({
			...group,
			initiatives: this.sortInitiatives(group.initiatives.filter((rollup) =>
				(statusFilter === "all" || rollup.initiative.status === statusFilter) &&
				`${rollup.initiative.title} ${rollup.initiative.id}`.toLowerCase().includes(query)
			), initiativeSort)
		})).filter((group) => group.initiatives.length > 0);
		const adrEntries = store.adrRailEntries.get().filter((entry) =>
			(statusFilter === "all" || entry.adr.status === statusFilter) &&
			`${entry.adr.title} ${entry.adr.id}`.toLowerCase().includes(query)
		);
		const allDebtRecords = store.allDebtRecords.get();
		const debtEntries = store.debtRecords.get().filter((debt) =>
			`${debt.title} ${debt.id} ${debt.category ?? ""} ${debt.priority ?? ""}`.toLowerCase().includes(query)
		);
		const debtCategories = [...new Set(allDebtRecords.map((debt) => debt.category).filter((category): category is string => Boolean(category)))].sort();
		const debtPriorities = [...new Set(allDebtRecords.map((debt) => debt.priority).filter((priority): priority is string => Boolean(priority)))].sort();
		const debtLifecycles = [...new Set(allDebtRecords.map((debt) => debt.status))].sort();
		const sectionFeedback = this.renderSectionFeedback(section);
		const initiativesLoading = section === "initiatives" && store.selectedProjectId.get() !== null && store.projectSummary.get() === null && store.syncLabel.get() === "connecting";

		const showResizer = !(this.layoutMode === "desktop" && store.masterCollapsed.get()) && this.layoutMode !== "narrow";

		return html`
		<section class="master" data-pane="master">
			<div class="master-head">
				<h1>${choose(section, [["adrs", () => html`Architecture decisions`], ["debt", () => html`Debt records`]], () => html`Initiatives`)}</h1>
				<p>${when(
					isDebt,
					() => html`Review accepted debt by lifecycle, category, and priority.`,
					() => when(
						isAdrs,
						() => html`Open a decision to read its context, decision and consequences.`,
						() => html`Select an initiative to explore its issues and user stories.`
					)
				)}</p>
				<input
					class="master-search"
					placeholder="Filter…"
					.value=${store.search.get()}
					@input=${this.onSearchInput}
				/>
				${when(
					isDebt,
					() => html`
					${this.renderDebtFilter("lifecycle", "Lifecycle", debtLifecycles, store.debtLifecycleFilter.get())}
					${this.renderDebtFilter("category", "Category", debtCategories, store.debtCategoryFilter.get())}
					${this.renderDebtFilter("priority", "Priority", debtPriorities, store.debtPriorityFilter.get())}
					`,
					() => html`
					<div
						aria-label=${`Filter ${isAdrs ? "ADRs" : "initiatives"} by status`}
						class="master-status-filters"
						role="group"
					>
						${repeat(
							statusOptions,
							(status) => status,
							(status) => html`
							<button
								aria-pressed=${this.toAriaBoolean(statusFilter === status)}
								class=${classMap({ active: statusFilter === status, "master-status-chip": true })}
								data-master-section=${masterSection}
								data-master-status=${status}
								@click=${this.onSetMasterStatusFilter}
							>
								${this.formatStatusFilter(status)}
							</button>
							`
						)}
					</div>
					${when(
						!isAdrs,
						() => html`
						<label class="master-sort-control">
							<span>Sort by</span>
							<logbook-select
								aria-label="Sort by"
								data-initiative-sort
								.options=${INITIATIVE_SORT_OPTIONS}
								.value=${initiativeSort}
								@change=${this.onSetInitiativeSort}
							></logbook-select>
						</label>
						`,
						() => nothing
					)}
					`
				)}
			</div>
			<div class="master-feedback">${sectionFeedback}</div>
			<div class="master-list">
				${when(
					initiativesLoading,
					() => html`
					<div aria-live="polite" class="master-loading" role="status">
						<span aria-hidden="true" class="master-loading-spinner"></span>
						<span>Loading initiatives</span>
					</div>
					`,
					() => choose(section, [
						["adrs", () => html`${repeat(adrEntries, (entry) => entry.adr.id, (entry) => this.renderAdrCard(entry))}`],
						["debt", () => html`${repeat(debtEntries, (debt) => debt.id, (debt) => this.renderDebtCard(debt))}`]
					], () => html`${repeat(epicGroups, (group) => group.epic.id, (group) => this.renderEpicInitiativeGroup(group))}`)
				)}
			</div>
			${when(
				showResizer,
				() => html`
				<agent-logbook-pane-resizer
					.collapseThreshold=${this.layoutMode === "desktop" ? 100 : 0}
					.max=${MASTER_WIDTH_MAX}
					.min=${MASTER_WIDTH_MIN}
					.value=${store.masterWidth.get()}
					@pane-collapse=${this.onCollapseMaster}
					@pane-reset=${this.onResetMasterWidth}
					@pane-resize=${this.onResizeMaster}
				></agent-logbook-pane-resizer>
				`,
				() => nothing
			)}
		</section>
		`;
	}

	protected renderSectionFeedback(section: ConsoleSection) {
		const cache = section === "adrs"
			? this.store.projectAdrsCache.get()
			: section === "debt"
				? this.store.projectDebtCache.get()
				: section === "context"
					? this.store.projectContextCache.get()
					: section === "graph"
						? this.store.projectGraphCache.get()
						: section === "orchestration"
							? this.store.projectOrchestrationRunsCache.get()
							: null;
		if (!cache) {
			return nothing;
		}
		if (cache.error) {
			return html`
			<div class="project-state unavailable">
				Could not refresh this section.
				<button
					data-section=${section}
					@click=${this.onRetryProjectSection}
				>
					Retry
				</button>
			</div>
			`;
		}
		if (cache.loading) {
			return html`<div class="project-state">Loading section...</div>`;
		}
		return nothing;
	}

	protected renderDetail() {
		const store = this.store;
		const section = store.activeSection.get();
		const selectedInitiativeId = store.selectedInitiativeId.get();
		const selectedId = store.selectedId.get();

		if (section === "orchestration" && !selectedId && !selectedInitiativeId) {
			return html`
			<section class="detail" data-pane="detail">
				<agent-logbook-orchestration-view .store=${store}></agent-logbook-orchestration-view>
			</section>
			`;
		}

		if (section === "settings") {
			return html`
			<section class="detail" data-pane="detail">
				<agent-logbook-project-settings-view .store=${store}></agent-logbook-project-settings-view>
			</section>
			`;
		}

		if (section === "context") {
			const sharedContext = store.sharedContext.get();
			if (!sharedContext) {
				return html`
				<section class="detail" data-pane="detail">
					<div class="detail-inner wide-inner">
						<div class="ai-crumbs">${store.selectedTenantDisplayName.get()} · Context</div>
						<h1 class="d-title">${when(store.projectContextCache.get().error, () => html`Context unavailable`, () => html`Loading context`)}</h1>
						${this.renderSectionFeedback("context")}
					</div>
				</section>
				`;
			}
			const contextTab = store.contextTab.get();
			const searchPlaceholder = {
				all: "Search all context…",
				global: "Search shared context…",
				initiatives: "Search initiative terminology…"
			}[contextTab];

			return html`
			<section class="detail" data-pane="detail">
				<div class="detail-inner wide-inner">
					<div class="ai-crumbs">${store.selectedTenantDisplayName.get()} · Context</div>
					<h1 class="d-title">${sharedContext.context.title}</h1>
					<p class="d-sub">Shared glossary plus initiative-scoped term discovery, with scope preserved so local language stays findable without becoming silently global.</p>
					${this.renderSectionFeedback("context")}
					<div class="ctx-controls">
						<input
							class="master-search"
							placeholder=${searchPlaceholder}
							.value=${store.contextSearch.get()}
							@input=${this.onContextSearchInput}
						/>
						<div class="ctx-tabs">
							${repeat(
								[
									{ label: "All", tab: "all" },
									{ label: "Global", tab: "global" },
									{ label: "Initiatives", tab: "initiatives" }
								],
								(item) => item.tab,
								(item) => html`
								<button
									class=${classMap({ active: contextTab === item.tab, "ctx-tab": true })}
									data-context-tab=${item.tab}
									@click=${this.onSetContextTab}
								>
									${item.label}
								</button>
								`
							)}
						</div>
					</div>
					<div class="ctx-shell">
						${choose(contextTab, [
							["all", () => html`${this.renderSharedContextPanel()}${this.renderInitiativeContextIndexPanel()}`],
							["global", () => html`${this.renderSharedContextPanel()}`],
							["initiatives", () => html`${this.renderInitiativeContextIndexPanel(true)}`]
						])}
					</div>
				</div>
			</section>
			`;
		}

		if (section === "graph") {
			const visibleGraphKinds = store.visibleProjectGraphKinds.get();
			return html`
			<section class="detail" data-pane="detail">
				<div class="detail-inner wide-inner">
					<div class="ai-crumbs">${store.selectedTenantDisplayName.get()} · Graph</div>
					<h1 class="d-title">Project relationship graph</h1>
					<p class="d-sub">Project decisions, epics, initiatives, and their PRDs, ADRs, and issues. Click an initiative or record to open it.</p>
					${this.renderSectionFeedback("graph")}
					<div class="ai-graph-wrap">
						<div class="graph-scroll-content">
							<div class="ai-graph-legend">
								<agent-logbook-relationship-graph-filters
									.visibleKinds=${visibleGraphKinds}
									@graph-kind-toggle=${this.onToggleProjectGraphKind}
								></agent-logbook-relationship-graph-filters>
								<span class="ai-graph-hint">Tip: hover a node for its full title</span>
							</div>
							<div class="graph-host">
								<agent-logbook-relationship-graph
									.graph=${store.buildProjectGraph()}
									@node-open=${this.onProjectNodeOpen}
								></agent-logbook-relationship-graph>
							</div>
						</div>
					</div>
				</div>
			</section>
			`;
		}

		if (selectedId) {
			return html`
			<section class="detail" data-pane="detail">
				<agent-logbook-detail-view .store=${store}></agent-logbook-detail-view>
			</section>
			`;
		}

		if (selectedInitiativeId) {
			return html`
			<section class="detail" data-pane="detail">
				<agent-logbook-initiative-detail-view .store=${store}></agent-logbook-initiative-detail-view>
			</section>
			`;
		}

		return html`
		<section class="detail" data-pane="detail">
			<div class="empty">
				<div>
					<div class="empty-glyph">${renderIcon("initiatives", { size: 40 })}</div>
					<p>Select ${choose(section, [["adrs", () => html`an ADR`], ["debt", () => html`a debt record`]], () => html`an initiative`)} from the list</p>
				</div>
			</div>
		</section>
		`;
	}

	protected renderShellContent() {
		const store = this.store;
		const page = store.activePage.get();
		const layout = this.layoutMode;
		const base = {
			layout,
			masterCollapsed: store.masterCollapsed.get(),
			masterWidth: store.masterWidth.get(),
			mobileMasterOpen: this.mobileMasterOpen,
			railCollapsed: store.railCollapsed.get()
		};

		if (page === "instructions") {
			return renderConsoleShell({
				...base,
				detail: html`
				<section class="detail detail-fill" data-view="instructions">
					<agent-logbook-instructions-view .store=${store}></agent-logbook-instructions-view>
				</section>
				`,
				hasDetail: true,
				master: null,
				page: "instructions",
				rail: this.renderRail("instructions")
			});
		}

		if (page === "themes") {
			return renderConsoleShell({
				...base,
				dataView: "themes-studio",
				detail: html`
				<main class="detail themes-main">
					<theme-studio
						.apiClient=${this.themeApiClient ?? getThemeApiClient()}
						@preview-canvas-script=${this.onPreviewCanvasScript}
					></theme-studio>
				</main>
				`,
				hasDetail: true,
				master: null,
				page: "themes",
				rail: this.renderRail("themes")
			});
		}

		if (store.selectedTenant.get() && !store.selectedProjectId.get()) {
			return renderConsoleShell({
				...base,
				detail: this.renderProjectChooser(),
				hasDetail: true,
				master: null,
				page: "chooser",
				rail: this.renderRail("chooser")
			});
		}

		const section = store.activeSection.get();
		const wide = layout !== "narrow" && (section === "graph" || section === "context" || section === "orchestration" || section === "settings");
		const hasDetail = store.selectedId.get() !== null || store.selectedInitiativeId.get() !== null || section === "context" || section === "graph" || section === "orchestration" || section === "settings";

		return renderConsoleShell({
			...base,
			detail: this.renderDetail(),
			hasDetail,
			master: wide ? null : this.renderMaster(),
			page: "console",
			rail: this.renderRail("console", !wide)
		});
	}

	protected renderGlobalSearch() {
		return when(
			this.store.globalSearchOpen.get(),
			() => html`
			<agent-logbook-global-search-overlay
				.store=${this.store}
				@global-search-close=${this.onCloseGlobalSearch}
				@global-search-open-target=${this.onOpenGlobalSearchTarget}
				@global-search-retry=${this.onRetryGlobalSearch}
			></agent-logbook-global-search-overlay>
			`,
			() => nothing
		);
	}

	render() {
		return html`
		<theme-canvas-backdrop
			.theme=${this.activeTheme}
			.previewScriptSource=${this.previewCanvasSource}
			.previewParams=${this.previewCanvasParams}
		></theme-canvas-backdrop>
		<div class=${classMap({ "app-shell": true, "screen-hide-shell": true, "screen-hidden": this.screenHide.hidden })}>
			<div class="nav-progress" ?hidden=${!this.store.navigationPending.get()} role="progressbar" aria-label="Loading"></div>
			${this.renderShellContent()}
			${this.renderGlobalSearch()}
		</div>
		${when(
			this.screenHide.hidden,
			() => html`<theme-screen-hide-restore @restore-screen=${this.onRestoreScreen}></theme-screen-hide-restore>`,
			() => nothing
		)}
		`;
	}

	static styles = [
		issueBrowserTypographyStyles,
		issueBrowserControlStyles,
		screenHideShellStyles,
		consoleShellStyles,
		navRailStyles,
		css`
		:host {
			display: block;
			position: relative;
			height: 100vh;
			background: transparent;
			color: var(--text);
		}
		theme-canvas-backdrop {
			z-index: 0;
		}
		.nav-progress {
			position: absolute;
			z-index: 20;
			top: 0;
			left: 0;
			width: 100%;
			height: 2px;
			overflow: hidden;
			pointer-events: none;
		}
		.nav-progress::after {
			content: "";
			display: block;
			width: 35%;
			height: 100%;
			background: linear-gradient(90deg, transparent, var(--accent), var(--done));
			animation: nav-progress-slide 1s ease-in-out infinite;
		}
		@keyframes nav-progress-slide {
			from { transform: translateX(-100%); }
			to { transform: translateX(290%); }
		}
		.app-shell {
			position: relative;
			z-index: 1;
			height: 100%;
			background: var(--page-bg);
		}
		.themes-main {
			overflow-y: auto;
			padding: 24px;
			min-width: 0;
			background: var(--page-bg);
		}
		.master-head {
			padding: 16px;
			border-bottom: 1px solid var(--border-muted);
		}
		.master-head h1 {
			font-size: 16px;
		}
		.master-head p {
			margin: 4px 0 0;
			color: var(--muted);
			font-size: 13px;
		}
		.master-search {
			margin-top: 12px;
			background: var(--surface-muted);
		}
		.master-status-filters {
			display: flex;
			gap: 6px;
			flex-wrap: wrap;
			margin-top: 10px;
		}
		.master-status-chip {
			padding: 4px 8px;
			border: 1px solid var(--border);
			border-radius: 999px;
			background: var(--surface);
			color: var(--muted);
			cursor: pointer;
			font: inherit;
			font-size: 12px;
		}
		.master-status-chip.active {
			border-color: var(--accent);
			background: var(--accent-soft);
			color: var(--text);
			font-weight: 600;
		}
		.master-sort-control {
			display: grid;
			grid-template-columns: auto minmax(0, 1fr);
			gap: 8px;
			align-items: center;
			margin-top: 10px;
			color: var(--muted);
			font-size: 12px;
		}
		.master-sort-control logbook-select {
			min-width: 0;
			--select-min-height: 30px;
			--select-padding: 5px 8px;
			--select-bg: var(--surface);
			--select-font-size: inherit;
		}
		.master-list {
			flex: 1;
			overflow-y: auto;
		}
		.master-loading {
			display: grid;
			gap: 10px;
			min-height: 160px;
			place-content: center;
			place-items: center;
			color: var(--muted);
			font-size: 12px;
			font-weight: 600;
		}
		.master-loading-spinner {
			box-sizing: border-box;
			width: 18px;
			height: 18px;
			border: 2px solid var(--border);
			border-top-color: var(--accent);
			border-radius: 50%;
			animation: master-loading-spin 700ms linear infinite;
		}
		@keyframes master-loading-spin {
			to {
				transform: rotate(360deg);
			}
		}
		@media (prefers-reduced-motion: reduce) {
			.master-loading-spinner {
				animation: none;
			}
		}
		.m-item {
			display: block;
			width: 100%;
			padding: 14px 16px;
			border: 0;
			border-bottom: 1px solid var(--border-muted);
			background: transparent;
			cursor: pointer;
			text-align: left;
		}
		.epic-group + .epic-group {
			border-top: 1px solid var(--border);
		}
		.epic-group-head {
			display: flex;
			gap: 8px;
			align-items: baseline;
			width: 100%;
			padding: 12px 16px;
			border: 0;
			background: var(--surface-muted);
			color: var(--muted);
			cursor: pointer;
			font: inherit;
			font-size: 12px;
			text-align: left;
		}
		.epic-group-head:hover {
			background: var(--accent-soft);
		}
		.epic-group-head:focus-visible {
			outline: 2px solid var(--focus-ring);
			outline-offset: -2px;
		}
		.epic-group-head h2 {
			flex: 1;
			margin: 0;
			color: var(--text);
			font-size: 13px;
		}
		.epic-progress {
			height: 3px;
			background: var(--border-muted);
		}
		.epic-progress span {
			display: block;
			height: 100%;
			background: var(--done);
		}
		.m-item:hover {
			background: var(--surface-muted);
		}
		.m-item.active {
			background: var(--accent-soft);
		}
		.m-top {
			display: flex;
			gap: 8px;
			justify-content: space-between;
			align-items: center;
		}
		.m-title {
			font-size: 14px;
			font-weight: 600;
		}
		.m-sub {
			display: -webkit-box;
			-webkit-line-clamp: 2;
			-webkit-box-orient: vertical;
			overflow: hidden;
			margin-top: 4px;
			color: var(--muted);
			font-size: 12px;
			line-height: 1.4;
		}
		.m-meta {
			display: flex;
			gap: 10px;
			margin-top: 8px;
			color: var(--muted);
			font-size: 12px;
		}
		.m-orch {
			display: flex;
			flex-wrap: wrap;
			align-items: center;
			gap: 6px;
			margin-top: 6px;
		}
		.orch-badge {
			display: inline-flex;
			align-items: center;
			padding: 2px 7px;
			border-radius: 999px;
			font-size: 11px;
			font-weight: 600;
		}
		.orch-badge.orch-orchestrating {
			background: var(--accent-soft);
			color: var(--accent-text);
		}
		.orch-badge.orch-blocked {
			background: var(--danger-bg);
			color: var(--danger);
		}
		.orch-badge.orch-stale {
			background: var(--warn-bg);
			color: var(--warning);
		}
		.orch-subruns {
			color: var(--muted);
			font-size: 11px;
		}
		.orch-subruns b {
			color: var(--text);
		}
		.m-meta b {
			color: var(--text);
		}
		.idtag {
			color: var(--muted);
			font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
			font-size: 12px;
		}
		.miniprog {
			overflow: hidden;
			height: 4px;
			margin-top: 10px;
			border-radius: 999px;
			background: var(--border-muted);
		}
		.miniprog > span {
			display: block;
			height: 100%;
			background: var(--done);
		}
		.m-dates {
			display: flex;
			gap: 6px 12px;
			justify-content: space-between;
			flex-wrap: wrap;
			margin-top: 8px;
			color: var(--muted);
			font-size: 11px;
		}
		.m-dates i {
			font-style: italic;
		}
		.m-dates b {
			color: var(--text);
			font-weight: 600;
		}
		.detail-inner {
			max-width: 920px;
			margin: 0 auto;
			padding: 28px 32px 64px;
		}
		.wide-inner {
			max-width: none;
		}
		.ai-crumbs {
			color: var(--muted);
			font-size: 12px;
		}
		.d-title {
			margin: 6px 0 0;
			font-size: 24px;
		}
		.d-sub {
			max-width: 70ch;
			margin: 10px 0 0;
			color: var(--muted);
		}
		.ctx-controls {
			display: grid;
			gap: 14px;
			margin-top: 18px;
		}
		.ctx-tabs {
			display: flex;
			gap: 18px;
			border-bottom: 1px solid var(--border-muted);
		}
		.ctx-tab {
			padding: 8px 2px;
			border: 0;
			border-bottom: 2px solid transparent;
			background: transparent;
			color: var(--muted);
			cursor: pointer;
			font: inherit;
		}
		.ctx-tab.active {
			border-bottom-color: var(--accent);
			color: var(--text);
			font-weight: 600;
		}
		.ctx-shell {
			display: grid;
			gap: 18px;
			margin-top: 16px;
		}
		.ctx-block {
			padding: 16px;
			border: 1px solid var(--border);
			border-radius: 12px;
			background: var(--surface);
		}
		.ctx-section-head {
			display: flex;
			gap: 16px;
			justify-content: space-between;
			align-items: baseline;
		}
		.ctx-section-title {
			margin: 0;
			font-size: 16px;
		}
		.ctx-section-copy {
			margin: 4px 0 0;
			color: var(--muted);
		}
		.ctx-stats {
			color: var(--muted);
			font-size: 12px;
			text-align: right;
		}
		.ctx-initiative-tabs {
			display: flex;
			gap: 8px;
			flex-wrap: wrap;
			margin-top: 16px;
		}
		.ctx-initiative-tab {
			padding: 7px 10px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			cursor: pointer;
			font: inherit;
		}
		.ctx-initiative-tab.active {
			border-color: var(--accent);
			background: var(--accent-soft);
			font-weight: 600;
		}
		.ctx-list {
			display: grid;
			gap: 12px;
			margin-top: 14px;
		}
		.ctx-term {
			padding: 14px 16px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background: var(--surface-muted);
		}
		.ctx-term:focus {
			outline: 2px solid var(--focus-ring);
			outline-offset: -2px;
		}
		.ctx-term.is-context-term-target {
			animation: context-term-target 1.8s ease-out;
		}
		.ctx-context-summary:focus {
			outline: 2px solid var(--focus-ring);
			outline-offset: 4px;
		}
		.ctx-context-summary.is-context-target {
			animation: context-term-target 1.8s ease-out;
		}
		@keyframes context-term-target {
			0% {
				background: var(--accent-soft);
				box-shadow: 0 0 0 3px color-mix(in srgb, var(--accent) 32%, transparent);
			}
			100% {
				background: var(--surface-muted);
				box-shadow: 0 0 0 0 transparent;
			}
		}
		@media (prefers-reduced-motion: reduce) {
			.ctx-context-summary.is-context-target,
			.ctx-term.is-context-term-target {
				animation: none;
				outline: 2px solid var(--focus-ring);
			}
		}
		.ctx-top {
			display: flex;
			gap: 8px;
			align-items: center;
			flex-wrap: wrap;
		}
		.ctx-name {
			font-size: 16px;
			font-weight: 600;
		}
		.ctx-badge {
			padding: 2px 8px;
			border-radius: 999px;
			font-size: 12px;
			font-weight: 600;
		}
		.ctx-badge.shared {
			background: var(--accent-soft);
			color: var(--accent-text);
		}
		.ctx-badge.warn {
			background: var(--warn-bg);
			color: var(--warn);
		}
		.ctx-sources {
			display: grid;
			gap: 10px;
			margin-top: 12px;
		}
		.ctx-source {
			padding-left: 12px;
			border-left: 3px solid var(--border);
		}
		.ctx-source[data-scope="default"] {
			border-left-color: var(--accent);
		}
		.ctx-source[data-scope="initiative"] {
			border-left-color: var(--success);
		}
		.ctx-source-head {
			display: flex;
			gap: 8px;
			align-items: baseline;
			flex-wrap: wrap;
		}
		.ctx-scope {
			font-weight: 600;
		}
		.ctx-source-title {
			color: var(--muted);
			font-size: 12px;
		}
		.ctx-def {
			max-width: 75ch;
			margin: 6px 0 0;
		}
		.ctx-avoid {
			display: flex;
			gap: 6px;
			align-items: center;
			flex-wrap: wrap;
			margin-top: 8px;
		}
		.ctx-avoid-label {
			color: var(--muted);
			font-size: 11px;
			letter-spacing: 0.04em;
			text-transform: uppercase;
		}
		.ctx-avoid-chip {
			padding: 2px 8px;
			border: 1px solid var(--border);
			border-radius: 999px;
			background: var(--surface);
			color: var(--muted);
			font-size: 12px;
		}
		.ctx-empty {
			margin: 14px 0 0;
			color: var(--muted);
		}
		.ai-graph-wrap {
			margin-top: 18px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background:
				radial-gradient(circle, color-mix(in srgb, var(--border) 50%, transparent) 1px, transparent 1px) 0 0 / 22px 22px,
				var(--surface);
			overflow-x: auto;
			overflow-y: hidden;
		}
			.graph-scroll-content,
			.graph-host {
				width: max-content;
				min-width: 100%;
			}
		.ai-graph-legend {
			display: flex;
			gap: 16px;
			flex-wrap: wrap;
			padding: 10px 14px;
			border-bottom: 1px solid var(--border-muted);
			font-size: 12px;
			color: var(--muted);
			background: var(--surface);
			position: sticky;
			top: 0;
			z-index: 1;
		}
		.ai-graph-hint {
			margin-left: auto;
		}
		.graph-host {
			padding: 0;
		}
		.empty {
			display: grid;
			place-items: center;
			height: 100%;
			color: var(--muted);
			text-align: center;
		}
		.empty-glyph {
			display: inline-flex;
			color: var(--muted);
		}
		.project-chooser {
			min-height: 100%;
			overflow-y: auto;
			background: var(--page-bg);
		}
		.project-chooser-inner {
			max-width: 1040px;
			margin: 0 auto;
			padding: 40px 32px 64px;
		}
		.project-chooser h1 {
			margin-top: 6px;
			font-size: 28px;
		}
		.project-chooser-copy {
			margin: 10px 0 0;
			color: var(--muted);
		}
		.project-chooser-search {
			max-width: 360px;
			margin-top: 16px;
			background: var(--surface);
		}
		.project-grid {
			display: grid;
			grid-template-columns: repeat(auto-fit, minmax(250px, 1fr));
			gap: 12px;
			margin-top: 24px;
		}
		.project-card {
			display: grid;
			gap: 16px;
			min-height: 180px;
			padding: 18px;
			border: 1px solid var(--border);
			border-radius: 8px;
			background: var(--surface);
			cursor: pointer;
			text-align: left;
		}
		.project-card:hover {
			border-color: var(--accent);
			box-shadow: 0 2px 8px var(--shadow);
		}
		.project-card:focus-visible {
			outline: 2px solid var(--focus-ring);
			outline-offset: 2px;
		}
		.project-card-head {
			display: flex;
			gap: 12px;
			justify-content: space-between;
			align-items: start;
		}
		.project-card h2 {
			font-size: 16px;
		}
		.project-card p {
			margin: 4px 0 0;
			color: var(--muted);
			font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
			font-size: 12px;
		}
		.project-counts {
			display: flex;
			gap: 8px;
			flex-wrap: wrap;
			color: var(--muted);
			font-size: 13px;
		}
		.project-progress {
			overflow: hidden;
			height: 6px;
			border-radius: 3px;
			background: var(--border-muted);
		}
		.project-progress span {
			display: block;
			height: 100%;
			background: var(--done);
		}
		.project-state {
			max-width: 560px;
			margin-top: 24px;
			padding: 18px;
			border: 1px solid var(--border);
			border-radius: 8px;
			background: var(--surface);
			color: var(--muted);
		}
		.project-state.unavailable {
			border-color: color-mix(in srgb, var(--danger) 30%, transparent);
			background: var(--danger-bg);
			color: var(--danger);
		}
		.detail-fill {
			display: grid;
			min-height: 0;
			overflow: hidden;
			scrollbar-gutter: auto;
		}
		.console.narrow .detail-inner {
			padding: 20px 16px 40px;
		}
		.console.narrow .project-chooser-inner {
			padding: 28px 16px 40px;
		}
		`
	];
}

customElements.define("agent-logbook-app", AgentLogbookApp);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-app": AgentLogbookApp;
	}
	interface HTMLElementEventMap {
		"agent-logbook-app-event": CustomEvent<{ detail: string }>;
	}
}