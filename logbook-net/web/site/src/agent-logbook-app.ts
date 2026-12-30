import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { guard } from "lit/directives/guard.js";
import { keyed } from "lit/directives/keyed.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import {
	ScreenHideController,
	THEME_CHANGED_EVENT,
	backgroundModeUsesImage,
	getCurrentTheme,
	getThemeApiClient,
	type CanvasParamValues,
	type PreviewCanvasScriptDetail,
	type ThemeApiClient,
	type ThemeItem
} from "@arcmantle/theme-studio";
import "./components/theme-studio/index.js";
import {
	screenHideShellStyles,
	type LogbookSearchSelect,
	type LogbookSelect,
	type PopoverSearchSelectOption,
	type PopoverSelectOption,
	type ThemeScreenHideRestore
} from "./components/theme-studio/index.js";
import "./components/context-view.js";
import "./components/markdown-view.js";
import { onTablistKeyDown } from "./components/tablist-keyboard.js";
import "./components/nav-rail.js";
import "./components/pane-resizer.js";
import "./components/global-search-overlay.js";
import { renderConsoleShell, consoleShellStyles } from "./components/console-shell.js";
import { renderIcon, renderProjectGroupIcon } from "./components/icons.js";
import type { RailScreenHideDetail, ShellLayoutMode, ShellPage } from "./components/nav-rail.js";
import { navRailStyles } from "./components/nav-rail.js";
import type { PaneCollapseDetail, PaneResizeDetail } from "./components/pane-resizer.js";
import "./components/project-assign-slot.js";
import type { ProjectAssignDetail, ProjectAssignOption } from "./components/project-assign-slot.js";
import "./components/project-group-dialog.js";
import type { ProjectGroupDialogSaveDetail } from "./components/project-group-dialog.js";
import { AuthenticatedImageController } from "./services/authenticated-image.js";

interface ProjectGroupTreeNode {
	group: ProjectGroupRecord;
	directMembers: ProjectRollup[];
	children: ProjectGroupTreeNode[];
	siblingIndex: number;
	siblingCount: number;
	subtreeGroupCount: number;
	subtreeProjectCount: number;
	subtreeEpics: number;
	subtreeInitiatives: number;
	subtreeCompletedInitiatives: number;
	autoExpandedBySearch: boolean;
}
import "./components/initiative-detail-view.js";
import "./components/issue-detail-view.js";
import "./components/instructions-view.js";
import "./components/orchestration-view.js";
import "./components/project-settings-view.js";
import "./components/relationship-graph.js";
import "./components/relationship-graph-filters.js";
import "./tenancy/access-status-view.js";
import "./tenancy/tenants-access-view.js";
import { renderTenantBlocked, renderTenantNotice, tenantNoticeStyles } from "./tenancy/tenant-notice.js";
import { writeAsanaToken } from "./services/asana-token.js";
import { getHostedSession, getLocalDevUser, getLocalSession } from "./services/hosted-session.js";
import { getTenantSelection } from "./services/tenant-storage.js";
import { themeClientOfSelection } from "./tenancy/tenant-theme.js";
import type { GlobalSearchOpenTargetDetail } from "./components/global-search-overlay.js";
import { normalizeProjectGroupColor, type AdrRailEntry, type ConsoleSection, type ContextDetails, type ContextPageTab, type DebtFilter, type Entity, type EpicInitiativeGroup, type InitiativeBundle, type InitiativeRollup, type InitiativeSortCriterion, type ProjectContextTermEntry, type ProjectContextTermSource, type ProjectGraphKind, type ProjectGroupRecord, type ProjectRollup, type ProjectSummaryEpicGroup } from "./models.js";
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
	protected searchCollapsedGroupIds = new Set<string>();
	protected projectGroupDialogMode: "create" | "edit" | null = null;
	protected editingProjectGroup: ProjectGroupRecord | null = null;
	protected projectGroupDialogSaving = false;
	/** Counts the saves of the dialog, so only the newest one still in the same tenant changes it. */
	protected projectGroupSave = 0;
	protected projectGroupDialogError = "";
	protected confirmingDeleteGroupId: string | null = null;
	protected removeModeGroupIds = new Set<string>();
	protected projectGroupReorderMode = false;
	protected draggingGroupId: string | null = null;
	protected draggingGroupParentId: string | null = null;
	protected dragOverGroupId: string | null = null;
	protected dragOverPlacement: "before" | "after" | null = null;
	protected projectGroupActionError = "";
	protected projectGroupBusy = false;
	protected theme: SiteTheme = "light";
	protected activeTheme: ThemeItem | null = null;
	protected cachedBackdropThemeSource: ThemeItem | null = null;
	protected cachedBackdropThemeImageUrl: string | null = null;
	protected cachedBackdropTheme: ThemeItem | null = null;
	protected previewCanvasSource: string | null = null;
	protected previewCanvasParams: CanvasParamValues | null = null;
	protected globalSearchTrigger: HTMLElement | null = null;
	protected shownTenant: string | null = null;
	protected shownSelection = -1;
	protected readonly authImages = new AuthenticatedImageController(this);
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
		this.searchCollapsedGroupIds.clear();
		this.projectGroupReorderMode = false;
		this.clearProjectGroupDragState();
		void this.store.selectProject(projectId);
	};

	protected onProjectChooserSearchInput = (event: Event) => {
		this.projectChooserSearch = (event.target as HTMLInputElement).value;
		this.searchCollapsedGroupIds.clear();
		this.requestUpdate();
	};

	protected toggleProjectGroup(groupId: string, autoExpanded: boolean) {
		if (autoExpanded) {
			if (this.searchCollapsedGroupIds.has(groupId)) {
				this.searchCollapsedGroupIds.delete(groupId);
			} else {
				this.searchCollapsedGroupIds.add(groupId);
				this.removeModeGroupIds.delete(groupId);
			}
			this.requestUpdate();
			return;
		}
		if (this.store.isProjectGroupExpanded(groupId)) {
			this.removeModeGroupIds.delete(groupId);
		}
		this.store.toggleProjectGroupExpanded(groupId);
	}

	protected onToggleProjectGroup = (event: Event) => {
		const button = event.currentTarget as HTMLElement;
		const groupId = button.dataset.toggleProjectGroup;
		if (!groupId) {
			return;
		}
		this.toggleProjectGroup(groupId, button.dataset.autoExpanded === "true");
	};

	protected onProjectGroupHeaderClick = (event: Event) => {
		for (const node of event.composedPath()) {
			if (node === event.currentTarget) {
				break;
			}
			if (node instanceof Element && node.matches("button, logbook-search-select, .project-group-panel-controls")) {
				return;
			}
		}
		const header = event.currentTarget as HTMLElement;
		const groupId = header.dataset.toggleProjectGroupHeader;
		if (!groupId) {
			return;
		}
		this.toggleProjectGroup(groupId, header.dataset.autoExpanded === "true");
	};

	protected clearProjectGroupDragState() {
		this.draggingGroupId = null;
		this.draggingGroupParentId = null;
		this.dragOverGroupId = null;
		this.dragOverPlacement = null;
	}

	protected onToggleProjectGroupReorderMode = () => {
		this.projectGroupReorderMode = !this.projectGroupReorderMode;
		if (!this.projectGroupReorderMode) {
			this.clearProjectGroupDragState();
		}
		this.requestUpdate();
	};

	protected onToggleProjectGroupRemoveMode = (event: Event) => {
		const groupId = (event.currentTarget as HTMLElement).dataset.toggleRemoveMembers;
		if (!groupId) {
			return;
		}
		if (this.removeModeGroupIds.has(groupId)) {
			this.removeModeGroupIds.delete(groupId);
		} else {
			this.removeModeGroupIds.add(groupId);
		}
		this.requestUpdate();
	};

	protected onOpenCreateProjectGroup = () => {
		this.projectGroupDialogMode = "create";
		this.editingProjectGroup = null;
		this.projectGroupDialogError = "";
		this.projectGroupActionError = "";
		this.requestUpdate();
	};

	protected onOpenEditProjectGroup = (event: Event) => {
		const groupId = (event.currentTarget as HTMLElement).dataset.editProjectGroup;
		if (!groupId) {
			return;
		}
		const group = this.store.projectGroups.get().find((entry) => entry.id === groupId);
		if (!group) {
			return;
		}
		this.projectGroupDialogMode = "edit";
		this.editingProjectGroup = group;
		this.projectGroupDialogError = "";
		this.projectGroupActionError = "";
		this.requestUpdate();
	};

	protected onProjectGroupDialogCancel = () => {
		if (this.projectGroupDialogSaving) {
			return;
		}
		this.projectGroupDialogMode = null;
		this.editingProjectGroup = null;
		this.projectGroupDialogError = "";
		this.requestUpdate();
	};

	protected onProjectGroupDialogSave = async (event: CustomEvent<ProjectGroupDialogSaveDetail>) => {
		if (this.projectGroupDialogSaving) {
			return;
		}
		this.projectGroupDialogSaving = true;
		this.projectGroupDialogError = "";
		this.requestUpdate();
		const tenant = this.store.selectedTenant.get();
		const save = ++this.projectGroupSave;
		// The dialog of a tenant that the user left is gone, so the end of its save changes nothing on screen.
		const isCurrent = () => save === this.projectGroupSave && tenant === this.store.selectedTenant.get();
		try {
			const detail = event.detail;
			if (detail.mode === "create") {
				const created = await this.store.createProjectGroup(detail.request);
				if (detail.customIconFile) {
					try {
						await this.store.uploadProjectGroupIcon(created.id, detail.customIconFile, tenant);
					} catch (uploadError) {
						if (isCurrent()) {
							this.projectGroupDialogMode = "edit";
							this.editingProjectGroup = created;
						}
						throw uploadError;
					}
				}
			} else {
				const updated = await this.store.editProjectGroup(detail.request);
				if (detail.customIconFile) {
					await this.store.uploadProjectGroupIcon(updated.id, detail.customIconFile, tenant);
				} else if (detail.removeCustomIcon) {
					await this.store.deleteProjectGroupIcon(updated.id, tenant);
				}
			}
			if (isCurrent()) {
				this.projectGroupDialogMode = null;
				this.editingProjectGroup = null;
			}
		} catch (error) {
			if (isCurrent()) this.projectGroupDialogError = error instanceof Error ? error.message : String(error);
		} finally {
			if (isCurrent()) {
				this.projectGroupDialogSaving = false;
				this.requestUpdate();
			}
		}
	};

	protected onRequestDeleteProjectGroup = (event: Event) => {
		const groupId = (event.currentTarget as HTMLElement).dataset.deleteProjectGroup;
		if (!groupId) {
			return;
		}
		this.confirmingDeleteGroupId = groupId;
		this.projectGroupActionError = "";
		this.requestUpdate();
	};

	protected onCancelDeleteProjectGroup = () => {
		this.confirmingDeleteGroupId = null;
		this.requestUpdate();
	};

	protected onConfirmDeleteProjectGroup = async (event: Event) => {
		const groupId = (event.currentTarget as HTMLElement).dataset.confirmDeleteProjectGroup;
		if (!groupId || this.projectGroupBusy) {
			return;
		}
		this.projectGroupBusy = true;
		this.projectGroupActionError = "";
		this.requestUpdate();
		try {
			await this.store.deleteProjectGroup(groupId);
			this.confirmingDeleteGroupId = null;
			this.removeModeGroupIds.delete(groupId);
		} catch (error) {
			this.projectGroupActionError = error instanceof Error ? error.message : String(error);
		} finally {
			this.projectGroupBusy = false;
			this.requestUpdate();
		}
	};

	protected computeGroupDropPlacement(element: HTMLElement, event: DragEvent): "before" | "after" {
		const rect = element.getBoundingClientRect();
		if (element.classList.contains("project-group-card")) {
			if (rect.width <= 0) {
				return "before";
			}
			return event.clientX >= rect.left + rect.width / 2 ? "after" : "before";
		}
		if (rect.height <= 0) {
			return "before";
		}
		return event.clientY >= rect.top + rect.height / 2 ? "after" : "before";
	}

	protected onProjectGroupDragStart = (event: DragEvent) => {
		const element = event.currentTarget as HTMLElement;
		const groupId = element.dataset.draggableGroup;
		if (!groupId || !this.projectGroupReorderMode || this.projectGroupBusy) {
			event.preventDefault();
			return;
		}
		event.stopPropagation();
		this.draggingGroupId = groupId;
		this.draggingGroupParentId = element.dataset.dragParent ?? "";
		this.dragOverGroupId = null;
		this.dragOverPlacement = null;
		if (event.dataTransfer) {
			event.dataTransfer.effectAllowed = "move";
			event.dataTransfer.setData("text/plain", groupId);
		}
		this.requestUpdate();
	};

	protected onProjectGroupDragOver = (event: DragEvent) => {
		const element = event.currentTarget as HTMLElement;
		const targetGroupId = element.dataset.draggableGroup;
		const targetParentId = element.dataset.dragParent ?? "";
		if (
			!targetGroupId
			|| !this.draggingGroupId
			|| targetGroupId === this.draggingGroupId
			|| targetParentId !== this.draggingGroupParentId
		) {
			return;
		}
		event.preventDefault();
		event.stopPropagation();
		if (event.dataTransfer) {
			event.dataTransfer.dropEffect = "move";
		}
		const placement = this.computeGroupDropPlacement(element, event);
		if (this.dragOverGroupId !== targetGroupId || this.dragOverPlacement !== placement) {
			this.dragOverGroupId = targetGroupId;
			this.dragOverPlacement = placement;
			this.requestUpdate();
		}
	};

	protected onProjectGroupDragLeave = (event: DragEvent) => {
		const element = event.currentTarget as HTMLElement;
		const targetGroupId = element.dataset.draggableGroup;
		if (!targetGroupId || this.dragOverGroupId !== targetGroupId) {
			return;
		}
		const related = event.relatedTarget as Node | null;
		if (related && element.contains(related)) {
			return;
		}
		event.stopPropagation();
		this.dragOverGroupId = null;
		this.dragOverPlacement = null;
		this.requestUpdate();
	};

	protected onProjectGroupDrop = async (event: DragEvent) => {
		const element = event.currentTarget as HTMLElement;
		const targetGroupId = element.dataset.draggableGroup;
		const targetParentId = element.dataset.dragParent ?? "";
		const sourceGroupId = this.draggingGroupId ?? event.dataTransfer?.getData("text/plain") ?? null;
		if (
			!targetGroupId
			|| !sourceGroupId
			|| sourceGroupId === targetGroupId
			|| (this.draggingGroupParentId !== null && targetParentId !== this.draggingGroupParentId)
			|| this.projectGroupBusy
		) {
			this.clearProjectGroupDragState();
			this.requestUpdate();
			return;
		}
		event.preventDefault();
		event.stopPropagation();
		const placement = this.dragOverGroupId === targetGroupId && this.dragOverPlacement
			? this.dragOverPlacement
			: this.computeGroupDropPlacement(element, event);
		this.clearProjectGroupDragState();
		this.projectGroupBusy = true;
		this.projectGroupActionError = "";
		this.requestUpdate();
		try {
			await this.store.reorderProjectGroupTo(sourceGroupId, targetGroupId, placement);
		} catch (error) {
			this.projectGroupActionError = error instanceof Error ? error.message : String(error);
		} finally {
			this.projectGroupBusy = false;
			this.requestUpdate();
		}
	};

	protected onProjectGroupDragEnd = (event: DragEvent) => {
		event.stopPropagation();
		this.clearProjectGroupDragState();
		this.requestUpdate();
	};

	protected onAssignProjectToGroup = async (event: CustomEvent<ProjectAssignDetail>) => {
		const slot = event.currentTarget as HTMLElement;
		const groupId = slot.dataset.assignProjectSelect;
		const projectId = event.detail?.projectId;
		if (!groupId || !projectId || this.projectGroupBusy) {
			return;
		}
		this.projectGroupBusy = true;
		this.projectGroupActionError = "";
		this.requestUpdate();
		try {
			await this.store.assignProjectToGroup(groupId, projectId);
		} catch (error) {
			this.projectGroupActionError = error instanceof Error ? error.message : String(error);
		} finally {
			this.projectGroupBusy = false;
			this.requestUpdate();
		}
	};

	protected onUnassignProjectFromGroup = async (event: Event) => {
		const projectId = (event.currentTarget as HTMLElement).dataset.unassignProject;
		if (!projectId || this.projectGroupBusy) {
			return;
		}
		this.projectGroupBusy = true;
		this.projectGroupActionError = "";
		this.requestUpdate();
		try {
			await this.store.unassignProjectFromGroup(projectId);
		} catch (error) {
			this.projectGroupActionError = error instanceof Error ? error.message : String(error);
		} finally {
			this.projectGroupBusy = false;
			this.requestUpdate();
		}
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

	protected onSignOut = () => {
		writeAsanaToken(null);
		void getHostedSession()?.signOut();
	};

	protected onResetLocalDevUser = () => {
		void this.store.selectDevUser(null);
	};

	protected onDismissTenantNotice = () => {
		this.store.tenantNotice.set(null);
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

	/** A dialog or a pending confirmation of one tenant or Dev user never applies to the next one. */
	protected override willUpdate() {
		const tenant = this.store.selectedTenant.get();
		const selection = getTenantSelection();
		if (tenant === this.shownTenant && selection === this.shownSelection) {
			return;
		}
		this.shownTenant = tenant;
		this.shownSelection = selection;
		this.projectGroupDialogMode = null;
		this.editingProjectGroup = null;
		this.projectGroupDialogError = "";
		this.projectGroupDialogSaving = false;
		this.projectGroupSave++;
		this.projectGroupActionError = "";
		this.confirmingDeleteGroupId = null;
		this.removeModeGroupIds = new Set();
		this.projectGroupReorderMode = false;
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

	protected renderProjectGroupDeleteConfirm(group: ProjectGroupRecord) {
		return html`
		<div class="project-group-confirm" role="alert">
			<span>Delete "${group.name}"? Projects remain ungrouped.</span>
			<div class="project-group-confirm-actions">
				<button
					class="group-action-btn"
					type="button"
					?disabled=${this.projectGroupBusy}
					@click=${this.onCancelDeleteProjectGroup}
				>
					Cancel
				</button>
				<button
					class="group-action-btn danger"
					data-confirm-delete-project-group=${group.id}
					type="button"
					?disabled=${this.projectGroupBusy}
					@click=${this.onConfirmDeleteProjectGroup}
				>
					Delete
				</button>
			</div>
		</div>
		`;
	}

	protected renderProjectGroupActions(group: ProjectGroupRecord) {
		return html`
		<div class="project-group-actions">
			<button
				aria-label=${`Edit ${group.name}`}
				class="group-icon-btn"
				data-edit-project-group=${group.id}
				title="Edit group"
				type="button"
				?disabled=${this.projectGroupBusy}
				@click=${this.onOpenEditProjectGroup}
			>
				${renderIcon("edit", { size: 14 })}
			</button>
			<button
				aria-label=${`Delete ${group.name}`}
				class="group-icon-btn danger"
				data-delete-project-group=${group.id}
				title="Delete group"
				type="button"
				?disabled=${this.projectGroupBusy}
				@click=${this.onRequestDeleteProjectGroup}
			>
				${renderIcon("delete", { size: 14 })}
			</button>
		</div>
		`;
	}

	protected renderProjectGroupBadgeIcon(group: ProjectGroupRecord, size = 18) {
		const customIconUrl = this.authImages.resolve(this.store.getProjectGroupIconUrl(group));
		return when(
			customIconUrl,
			(src) => html`
			<img
				alt=""
				class="project-group-custom-icon"
				data-project-group-custom-icon=${group.id}
				src=${src}
			/>
			`,
			() => renderProjectGroupIcon(group.icon, { size })
		);
	}

	protected formatProjectGroupSummary(subtreeGroupCount: number, subtreeProjectCount: number): string {
		const projectLabel = subtreeProjectCount === 1 ? "1 project" : `${subtreeProjectCount} projects`;
		if (subtreeGroupCount <= 0) {
			return projectLabel;
		}
		const subGroupLabel = subtreeGroupCount === 1 ? "1 sub-group" : `${subtreeGroupCount} sub-groups`;
		return `${subGroupLabel} · ${projectLabel}`;
	}

	protected buildAssignableProjectOptions(
		group: ProjectGroupRecord,
		allProjects: ProjectRollup[],
		groupNameById: Map<string, string>
	): ProjectAssignOption[] {
		return allProjects
			.filter((entry) => entry.groupId !== group.id)
			.map((entry) => ({
				id: entry.project.id,
				title: entry.project.title,
				currentGroupName: entry.groupId ? (groupNameById.get(entry.groupId) ?? null) : null
			}));
	}

	protected renderProjectGroupRemoveModeToggle(group: ProjectGroupRecord, active: boolean) {
		return html`
		<button
			aria-label=${active ? `Finish removing projects from ${group.name}` : `Remove projects from ${group.name}`}
			aria-pressed=${String(active)}
			class=${classMap({ "group-remove-mode-btn": true, active })}
			data-toggle-remove-members=${group.id}
			title=${active ? "Exit remove mode" : "Remove projects from group"}
			type="button"
			?disabled=${this.projectGroupBusy}
			@click=${this.onToggleProjectGroupRemoveMode}
		>
			${when(
				active,
				() => html`${renderIcon("check", { size: 13 })}<span>Done</span>`,
				() => html`${renderIcon("close", { size: 13 })}<span>Remove</span>`
			)}
		</button>
		`;
	}

	protected renderProjectGroupMembers(
		group: ProjectGroupRecord,
		members: ProjectRollup[],
		removeMode: boolean,
		assignableOptions: ProjectAssignOption[]
	) {
		return html`
		<div class="project-group-members">
			${repeat(
				members,
				(entry) => entry.project.id,
				(entry) => html`
				<div class=${classMap({ "project-group-member-item": true, "remove-mode": removeMode })}>
					${this.renderProjectCard(entry)}
					${when(
						removeMode,
						() => html`
						<button
							aria-label=${`Remove ${entry.project.title} from ${group.name}`}
							class="project-unassign-btn"
							data-unassign-project=${entry.project.id}
							title=${`Remove ${entry.project.title} from ${group.name}`}
							type="button"
							?disabled=${this.projectGroupBusy}
							@click=${this.onUnassignProjectFromGroup}
						>
							${renderIcon("close", { size: 13 })}
						</button>
						`
					)}
				</div>
				`
			)}
			${when(
				assignableOptions.length > 0,
				() => html`
				<agent-logbook-project-assign-slot
					data-assign-project-select=${group.id}
					group-name=${group.name}
					?disabled=${this.projectGroupBusy}
					.options=${assignableOptions}
					@assign-project=${this.onAssignProjectToGroup}
				></agent-logbook-project-assign-slot>
				`
			)}
		</div>
		`;
	}

	protected renderProjectGroupSubrow(
		node: ProjectGroupTreeNode,
		depth: number,
		allProjects: ProjectRollup[],
		groupNameById: Map<string, string>,
		reorderEnabled: boolean
	): unknown {
		const { group, directMembers, children } = node;
		const expanded = node.autoExpandedBySearch
			? !this.searchCollapsedGroupIds.has(group.id)
			: this.store.isProjectGroupExpanded(group.id);
		const color = normalizeProjectGroupColor(group.color);
		const styleVars = `--group-accent:var(--group-color-${color});--group-panel-bg:var(--group-panel-bg-${color})`;
		const summaryLabel = this.formatProjectGroupSummary(node.subtreeGroupCount, node.subtreeProjectCount);
		const assignableOptions = this.buildAssignableProjectOptions(group, allProjects, groupNameById);
		const confirmingDelete = this.confirmingDeleteGroupId === group.id;
		const removeMode = expanded && directMembers.length > 0 && this.removeModeGroupIds.has(group.id);
		const showMembersGrid = directMembers.length > 0 || assignableOptions.length > 0;
		const hasBodyContent = children.length > 0 || showMembersGrid;
		const canDrag = this.projectGroupReorderMode && reorderEnabled && node.siblingCount > 1;
		const dragParent = group.parentGroupId ?? "";

		return html`
		<div
			aria-label=${`${group.name} project group`}
			class=${classMap({
				"project-group-subrow": true,
				"project-group-subrow-alt": depth >= 2 && depth % 2 === 0,
				"project-group-reorderable": canDrag,
				"is-dragging": this.draggingGroupId === group.id,
				"is-drop-before": this.dragOverGroupId === group.id && this.dragOverPlacement === "before",
				"is-drop-after": this.dragOverGroupId === group.id && this.dragOverPlacement === "after"
			})}
			data-depth=${String(depth)}
			data-drag-parent=${dragParent}
			data-draggable-group=${canDrag ? group.id : nothing}
			data-expanded=${String(expanded)}
			data-group-color=${color}
			data-project-group=${group.id}
			draggable=${canDrag ? "true" : "false"}
			style=${styleVars}
			@dragend=${this.onProjectGroupDragEnd}
			@dragleave=${this.onProjectGroupDragLeave}
			@dragover=${this.onProjectGroupDragOver}
			@dragstart=${this.onProjectGroupDragStart}
			@drop=${this.onProjectGroupDrop}
		>
			<div
				class="project-group-subrow-header"
				data-auto-expanded=${String(node.autoExpandedBySearch)}
				data-toggle-project-group-header=${group.id}
				@click=${this.onProjectGroupHeaderClick}
			>
				${when(
					canDrag,
					() => html`
					<span
						aria-hidden="true"
						class="project-group-drag-handle"
						title="Drag to reorder"
					>
						${renderIcon("gripVertical", { size: 15 })}
					</span>
					`
				)}
				<button
					aria-expanded=${String(expanded)}
					class="project-group-subrow-toggle"
					data-auto-expanded=${String(node.autoExpandedBySearch)}
					data-toggle-project-group=${group.id}
					type="button"
					@click=${this.onToggleProjectGroup}
				>
					<span class="project-group-chevron">
						${when(
							expanded,
							() => renderIcon("chevronDown", { size: 15 }),
							() => renderIcon("chevronRight", { size: 15 })
						)}
					</span>
					<span class="project-group-icon-badge project-group-subrow-icon">
						${this.renderProjectGroupBadgeIcon(group, 15)}
					</span>
					<div class="project-group-title-wrap">
						<div class="project-group-title-line">
							<h3>${group.name}</h3>
							<span class="counter">${summaryLabel}</span>
						</div>
						${when(
							Boolean(group.description),
							() => html`<p class="project-group-desc">${group.description}</p>`
						)}
					</div>
				</button>
				<div class="project-group-panel-controls">
					${when(
						expanded && directMembers.length > 0,
						() => this.renderProjectGroupRemoveModeToggle(group, removeMode)
					)}
					${this.renderProjectGroupActions(group)}
				</div>
			</div>
			${when(confirmingDelete, () => this.renderProjectGroupDeleteConfirm(group))}
			${when(
				expanded,
				() => html`
				<div class="project-group-subrow-body">
					${when(
						children.length > 0,
						() => html`
						<div class="project-group-subrows">
							${repeat(
								children,
								(child) => child.group.id,
								(child) => this.renderProjectGroupSubrow(
									child,
									depth + 1,
									allProjects,
									groupNameById,
									reorderEnabled
								)
							)}
						</div>
						`
					)}
					${when(
						showMembersGrid,
						() => this.renderProjectGroupMembers(group, directMembers, removeMode, assignableOptions)
					)}
					${when(
						!hasBodyContent,
						() => html`
						<div class="project-group-empty">
							No projects in this group yet.
						</div>
						`
					)}
				</div>
				`
			)}
		</div>
		`;
	}

	protected renderProjectGroupEntry(
		node: ProjectGroupTreeNode,
		allProjects: ProjectRollup[],
		groupNameById: Map<string, string>,
		reorderEnabled: boolean
	) {
		const { group, directMembers, children } = node;
		const expanded = node.autoExpandedBySearch
			? !this.searchCollapsedGroupIds.has(group.id)
			: this.store.isProjectGroupExpanded(group.id);
		const color = normalizeProjectGroupColor(group.color);
		const styleVars = `--group-accent:var(--group-color-${color});--group-panel-bg:var(--group-panel-bg-${color})`;
		const summaryLabel = this.formatProjectGroupSummary(node.subtreeGroupCount, node.subtreeProjectCount);
		const assignableOptions = this.buildAssignableProjectOptions(group, allProjects, groupNameById);
		const confirmingDelete = this.confirmingDeleteGroupId === group.id;
		const removeMode = expanded && directMembers.length > 0 && this.removeModeGroupIds.has(group.id);
		const showMembersGrid = directMembers.length > 0 || assignableOptions.length > 0;
		const hasBodyContent = children.length > 0 || showMembersGrid;
		const canDrag = this.projectGroupReorderMode && reorderEnabled && node.siblingCount > 1;
		const dragParent = group.parentGroupId ?? "";

		return when(
			expanded,
			() => html`
			<section
				aria-label=${`${group.name} project group`}
				class=${classMap({
					"project-group-panel": true,
					"project-group-reorderable": canDrag,
					"is-dragging": this.draggingGroupId === group.id,
					"is-drop-before": this.dragOverGroupId === group.id && this.dragOverPlacement === "before",
					"is-drop-after": this.dragOverGroupId === group.id && this.dragOverPlacement === "after"
				})}
				data-depth="0"
				data-drag-parent=${dragParent}
				data-draggable-group=${canDrag ? group.id : nothing}
				data-expanded="true"
				data-group-color=${color}
				data-project-group=${group.id}
				draggable=${canDrag ? "true" : "false"}
				style=${styleVars}
				@dragend=${this.onProjectGroupDragEnd}
				@dragleave=${this.onProjectGroupDragLeave}
				@dragover=${this.onProjectGroupDragOver}
				@dragstart=${this.onProjectGroupDragStart}
				@drop=${this.onProjectGroupDrop}
			>
				<div
					class="project-group-panel-header"
					data-auto-expanded=${String(node.autoExpandedBySearch)}
					data-toggle-project-group-header=${group.id}
					@click=${this.onProjectGroupHeaderClick}
				>
					${when(
						canDrag,
						() => html`
						<span
							aria-hidden="true"
							class="project-group-drag-handle"
							title="Drag to reorder"
						>
							${renderIcon("gripVertical", { size: 16 })}
						</span>
						`
					)}
					<button
						aria-expanded="true"
						class="project-group-header-toggle"
						data-auto-expanded=${String(node.autoExpandedBySearch)}
						data-toggle-project-group=${group.id}
						type="button"
						@click=${this.onToggleProjectGroup}
					>
						<span class="project-group-chevron">
							${renderIcon("chevronDown", { size: 16 })}
						</span>
						<span class="project-group-icon-badge">
							${this.renderProjectGroupBadgeIcon(group)}
						</span>
						<div class="project-group-title-wrap">
							<div class="project-group-title-line">
								<h2>${group.name}</h2>
								<span class="counter">${summaryLabel}</span>
							</div>
							${when(
								Boolean(group.description),
								() => html`<p class="project-group-desc">${group.description}</p>`
							)}
						</div>
					</button>
					<div class="project-group-panel-controls">
						${when(
							directMembers.length > 0,
							() => this.renderProjectGroupRemoveModeToggle(group, removeMode)
						)}
						${this.renderProjectGroupActions(group)}
					</div>
				</div>
				${when(confirmingDelete, () => this.renderProjectGroupDeleteConfirm(group))}
				${when(
					children.length > 0,
					() => html`
					<div class="project-group-subrows">
						${repeat(
							children,
							(child) => child.group.id,
							(child) => this.renderProjectGroupSubrow(
								child,
								1,
								allProjects,
								groupNameById,
								reorderEnabled
							)
						)}
					</div>
					`
				)}
				${when(
					showMembersGrid,
					() => this.renderProjectGroupMembers(group, directMembers, removeMode, assignableOptions)
				)}
				${when(
					!hasBodyContent,
					() => html`
					<div class="project-group-empty">
						No projects in this group yet.
					</div>
					`
				)}
			</section>
			`,
			() => html`
			<article
				class=${classMap({
					"project-group-card": true,
					"project-group-reorderable": canDrag,
					"is-dragging": this.draggingGroupId === group.id,
					"is-drop-before": this.dragOverGroupId === group.id && this.dragOverPlacement === "before",
					"is-drop-after": this.dragOverGroupId === group.id && this.dragOverPlacement === "after"
				})}
				data-depth="0"
				data-drag-parent=${dragParent}
				data-draggable-group=${canDrag ? group.id : nothing}
				data-expanded="false"
				data-group-color=${color}
				data-project-group=${group.id}
				draggable=${canDrag ? "true" : "false"}
				style=${styleVars}
				@dragend=${this.onProjectGroupDragEnd}
				@dragleave=${this.onProjectGroupDragLeave}
				@dragover=${this.onProjectGroupDragOver}
				@dragstart=${this.onProjectGroupDragStart}
				@drop=${this.onProjectGroupDrop}
			>
				<button
					aria-expanded="false"
					class="project-group-toggle"
					data-auto-expanded=${String(node.autoExpandedBySearch)}
					data-toggle-project-group=${group.id}
					type="button"
					@click=${this.onToggleProjectGroup}
				>
					<div class="project-card-head">
						<div class="project-group-card-title">
							${when(
								canDrag,
								() => html`
								<span
									aria-hidden="true"
									class="project-group-drag-handle"
									title="Drag to reorder"
								>
									${renderIcon("gripVertical", { size: 15 })}
								</span>
								`
							)}
							<span class="project-group-icon-badge">
								${this.renderProjectGroupBadgeIcon(group)}
							</span>
							<div>
								<h2>${group.name}</h2>
								${when(
									Boolean(group.description),
									() => html`<p class="project-group-desc">${group.description}</p>`,
									() => html`<p class="project-group-desc">${summaryLabel}</p>`
								)}
							</div>
						</div>
						<span class="project-group-chevron">
							${renderIcon("chevronDown", { size: 16 })}
						</span>
					</div>
					<div class="project-counts">
						<span>${summaryLabel}</span>
						${when(
							node.subtreeProjectCount > 0,
							() => html`
							<span>${node.subtreeEpics} epics</span>
							<span>${node.subtreeInitiatives} initiatives</span>
							<span>${node.subtreeCompletedInitiatives}/${node.subtreeInitiatives} completed</span>
							`
						)}
					</div>
				</button>
				<div class="project-group-card-footer">
					${this.renderProjectGroupActions(group)}
				</div>
				${when(confirmingDelete, () => this.renderProjectGroupDeleteConfirm(group))}
			</article>
			`
		);
	}

	protected renderProjectChooser() {
		const store = this.store;
		const tenantName = store.selectedTenantDisplayName.get() ?? "Selected tenant";
		const discovery = store.projectDiscovery.get();
		const availableProjects = discovery?.kind === "available" ? discovery.projects : [];
		const groups = store.projectGroups.get();
		const groupById = new Map(groups.map((group) => [group.id, group]));
		const groupNameById = new Map(groups.map((group) => [group.id, group.name]));
		const projectById = new Map(availableProjects.map((entry) => [entry.project.id, entry]));
		const query = this.projectChooserSearch.trim().toLowerCase();
		const matchesProject = (entry: ProjectRollup) =>
			`${entry.project.title} ${entry.project.id} ${store.shortRef(entry.project)} ${entry.project.status}`.toLowerCase().includes(query);
		const matchesGroupText = (group: ProjectGroupRecord) =>
			`${group.name} ${group.description ?? ""}`.toLowerCase().includes(query);

		const childrenByParent = new Map<string | null, ProjectGroupRecord[]>();
		for (const group of groups) {
			const effectiveParentId =
				group.parentGroupId && groupById.has(group.parentGroupId) && group.parentGroupId !== group.id
					? group.parentGroupId
					: null;
			const siblings = childrenByParent.get(effectiveParentId);
			if (siblings) {
				siblings.push(group);
			} else {
				childrenByParent.set(effectiveParentId, [group]);
			}
		}

		const groupedProjectIds = new Set<string>();
		const visitedGroupIds = new Set<string>();

		const buildFullNode = (
			group: ProjectGroupRecord,
			siblingIndex: number,
			siblingCount: number
		): ProjectGroupTreeNode => {
			visitedGroupIds.add(group.id);
			const directMembers = group.projectIds
				.map((id) => projectById.get(id))
				.filter((entry): entry is ProjectRollup => Boolean(entry));
			for (const member of directMembers) {
				groupedProjectIds.add(member.project.id);
			}
			const childRecords = childrenByParent.get(group.id) ?? [];
			const children: ProjectGroupTreeNode[] = [];
			for (let i = 0; i < childRecords.length; i += 1) {
				const child = childRecords[i]!;
				if (!visitedGroupIds.has(child.id)) {
					children.push(buildFullNode(child, i, childRecords.length));
				}
			}
			let subtreeGroupCount = children.length;
			let subtreeProjectCount = directMembers.length;
			let subtreeEpics = directMembers.reduce((sum, entry) => sum + entry.epicCount, 0);
			let subtreeInitiatives = directMembers.reduce((sum, entry) => sum + entry.initiativeCount, 0);
			let subtreeCompletedInitiatives = directMembers.reduce(
				(sum, entry) => sum + entry.completedInitiativeCount,
				0
			);
			for (const child of children) {
				subtreeGroupCount += child.subtreeGroupCount;
				subtreeProjectCount += child.subtreeProjectCount;
				subtreeEpics += child.subtreeEpics;
				subtreeInitiatives += child.subtreeInitiatives;
				subtreeCompletedInitiatives += child.subtreeCompletedInitiatives;
			}
			return {
				group,
				directMembers,
				children,
				siblingIndex,
				siblingCount,
				subtreeGroupCount,
				subtreeProjectCount,
				subtreeEpics,
				subtreeInitiatives,
				subtreeCompletedInitiatives,
				autoExpandedBySearch: false
			};
		};

		const rootRecords = childrenByParent.get(null) ?? [];
		const fullRootNodes = rootRecords.map((group, index) => buildFullNode(group, index, rootRecords.length));
		for (const group of groups) {
			if (!visitedGroupIds.has(group.id)) {
				fullRootNodes.push(buildFullNode(group, fullRootNodes.length, fullRootNodes.length + 1));
			}
		}
		if (fullRootNodes.length !== rootRecords.length) {
			for (let i = 0; i < fullRootNodes.length; i += 1) {
				fullRootNodes[i]!.siblingIndex = i;
				fullRootNodes[i]!.siblingCount = fullRootNodes.length;
			}
		}

		const filterNode = (node: ProjectGroupTreeNode): ProjectGroupTreeNode | null => {
			if (!query) {
				return node;
			}
			const selfMatches = matchesGroupText(node.group);
			const filteredChildren = node.children
				.map((child) => filterNode(child))
				.filter((child): child is ProjectGroupTreeNode => Boolean(child));
			const matchingDirectMembers = node.directMembers.filter(matchesProject);

			if (selfMatches) {
				const hasDescendantMatch = filteredChildren.length > 0 || matchingDirectMembers.length > 0;
				const filteredChildById = new Map(filteredChildren.map((child) => [child.group.id, child]));
				return {
					...node,
					children: node.children.map((child) => filteredChildById.get(child.group.id) ?? child),
					autoExpandedBySearch: hasDescendantMatch
				};
			}
			if (matchingDirectMembers.length > 0 || filteredChildren.length > 0) {
				let subtreeGroupCount = filteredChildren.length;
				let subtreeProjectCount = matchingDirectMembers.length;
				let subtreeEpics = matchingDirectMembers.reduce((sum, entry) => sum + entry.epicCount, 0);
				let subtreeInitiatives = matchingDirectMembers.reduce((sum, entry) => sum + entry.initiativeCount, 0);
				let subtreeCompletedInitiatives = matchingDirectMembers.reduce(
					(sum, entry) => sum + entry.completedInitiativeCount,
					0
				);
				for (const child of filteredChildren) {
					subtreeGroupCount += child.subtreeGroupCount;
					subtreeProjectCount += child.subtreeProjectCount;
					subtreeEpics += child.subtreeEpics;
					subtreeInitiatives += child.subtreeInitiatives;
					subtreeCompletedInitiatives += child.subtreeCompletedInitiatives;
				}
				return {
					...node,
					directMembers: matchingDirectMembers,
					children: filteredChildren,
					subtreeGroupCount,
					subtreeProjectCount,
					subtreeEpics,
					subtreeInitiatives,
					subtreeCompletedInitiatives,
					autoExpandedBySearch: true
				};
			}
			return null;
		};

		const visibleRootNodes = fullRootNodes
			.map((node) => filterNode(node))
			.filter((node): node is ProjectGroupTreeNode => Boolean(node));

		const ungroupedProjects = availableProjects.filter((entry) => {
			if (groupedProjectIds.has(entry.project.id) || (entry.groupId && groupNameById.has(entry.groupId))) {
				return false;
			}
			return query ? matchesProject(entry) : true;
		});

		const hasAnyContent = availableProjects.length > 0 || groups.length > 0;
		const hasVisibleEntries = visibleRootNodes.length > 0 || ungroupedProjects.length > 0;
		const hasReorderableGroups = Array.from(childrenByParent.values()).some((siblings) => siblings.length > 1);
		const reorderButtonLabel = this.projectGroupReorderMode ? "Done reordering" : "Reorder groups";
		const reorderButtonTitle = this.projectGroupReorderMode ? "Exit group reorder mode" : "Reorder project groups";

		return html`
		<main class="detail project-chooser" data-view="project-chooser">
			<div class="project-chooser-inner">
				<div class="ai-crumbs">${tenantName}</div>
				<div class="project-chooser-head">
					<h1>Projects</h1>
					${when(
						discovery?.kind === "available",
						() => html`
						<div class="project-chooser-head-actions">
							${when(
								hasReorderableGroups,
								() => html`
								<button
									aria-pressed=${String(this.projectGroupReorderMode)}
									class=${classMap({
										"project-group-new-btn": true,
										"project-group-reorder-btn": true,
										active: this.projectGroupReorderMode
									})}
									data-toggle-reorder-groups
									title=${reorderButtonTitle}
									type="button"
									?disabled=${this.projectGroupBusy || (!this.projectGroupReorderMode && query.length > 0)}
									@click=${this.onToggleProjectGroupReorderMode}
								>
									${renderIcon("gripVertical", { size: 14 })}
									<span>${reorderButtonLabel}</span>
								</button>
								`
							)}
							<button
								class="project-group-new-btn"
								data-create-project-group
								type="button"
								@click=${this.onOpenCreateProjectGroup}
							>
								${renderIcon("plus", { size: 14 })}
								<span>New group</span>
							</button>
						</div>
						`
					)}
				</div>
				${when(
					this.projectGroupActionError.length > 0,
					() => html`<div class="project-group-error" role="alert">${this.projectGroupActionError}</div>`
				)}
				${when(
					hasAnyContent,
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
						hasVisibleEntries,
						() => html`
						<div class="project-grid">
							${repeat(
								visibleRootNodes,
								(node) => node.group.id,
								(node) => this.renderProjectGroupEntry(
									node,
									availableProjects,
									groupNameById,
									query.length === 0
								)
							)}
							${repeat(ungroupedProjects, (entry) => entry.project.id, (entry) => this.renderProjectCard(entry))}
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
			${when(
				this.projectGroupDialogMode !== null,
				() => html`
				<agent-logbook-project-group-dialog
					.availableGroups=${groups}
					.customIconUrl=${this.editingProjectGroup ? this.store.getProjectGroupIconUrl(this.editingProjectGroup) : null}
					.error=${this.projectGroupDialogError}
					.group=${this.editingProjectGroup}
					?saving=${this.projectGroupDialogSaving}
					@project-group-cancel=${this.onProjectGroupDialogCancel}
					@project-group-save=${this.onProjectGroupDialogSave}
				></agent-logbook-project-group-dialog>
				`
			)}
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
					${keyed(getTenantSelection(), html`
					<theme-studio
						.apiClient=${guard([this.themeApiClient], () => themeClientOfSelection(this.themeApiClient ?? getThemeApiClient()))}
						@preview-canvas-script=${this.onPreviewCanvasScript}
					></theme-studio>
					`)}
				</main>
				`,
				hasDetail: true,
				master: null,
				page: "themes",
				rail: this.renderRail("themes")
			});
		}

		if (page === "tenants") {
			return renderConsoleShell({
				...base,
				detail: html`
				<section class="detail" data-view="tenants">
					${keyed(`${getTenantSelection()}:${store.activeDevUser.get() ?? ""}`, html`
					<agent-logbook-tenants-view .store=${store}></agent-logbook-tenants-view>
					`)}
				</section>
				`,
				hasDetail: true,
				master: null,
				page: "tenants",
				rail: this.renderRail("tenants")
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

	protected getBackdropTheme(): ThemeItem | null {
		const theme = this.activeTheme;
		if (!theme || !backgroundModeUsesImage(theme.backgroundMode) || !theme.backgroundImageUrl) {
			this.cachedBackdropThemeSource = theme;
			this.cachedBackdropThemeImageUrl = null;
			this.cachedBackdropTheme = theme;
			return theme;
		}
		const resolvedUrl = this.authImages.resolve(theme.backgroundImageUrl);
		if (resolvedUrl === theme.backgroundImageUrl) {
			this.cachedBackdropThemeSource = theme;
			this.cachedBackdropThemeImageUrl = resolvedUrl;
			this.cachedBackdropTheme = theme;
			return theme;
		}
		if (this.cachedBackdropThemeSource === theme && this.cachedBackdropThemeImageUrl === resolvedUrl) {
			return this.cachedBackdropTheme;
		}
		const derived: ThemeItem = {
			...theme,
			backgroundImageUrl: resolvedUrl
		};
		this.cachedBackdropThemeSource = theme;
		this.cachedBackdropThemeImageUrl = resolvedUrl;
		this.cachedBackdropTheme = derived;
		return derived;
	}

	protected renderAccessApprovalState() {
		const approval = this.store.accessApproval.get()!;
		if (getHostedSession()) {
			return html`
			<agent-logbook-access-status-view
				actionLabel="Sign out"
				?canSignOut=${true}
				.message=${approval.message}
				.status=${approval.status}
				.store=${this.store}
				@access-status-action=${this.onSignOut}
			></agent-logbook-access-status-view>
			`;
		}
		const localSession = getLocalSession();
		if (localSession && getLocalDevUser()) {
			return html`
			<agent-logbook-access-status-view
				.actionLabel=${`Switch to ${localSession.osUser}`}
				?canSignOut=${true}
				.message=${approval.message}
				.status=${approval.status}
				.store=${this.store}
				@access-status-action=${this.onResetLocalDevUser}
			></agent-logbook-access-status-view>
			`;
		}
		return html`
		<agent-logbook-access-status-view
			?canSignOut=${false}
			.message=${approval.message}
			.status=${approval.status}
			.store=${this.store}
		></agent-logbook-access-status-view>
		`;
	}

	protected renderBlockedState() {
		const message = this.store.tenantBlocked.get()!;
		if (getHostedSession()) {
			return renderTenantBlocked(message, this.onSignOut, "Sign out");
		}
		const localSession = getLocalSession();
		if (localSession && getLocalDevUser()) {
			return renderTenantBlocked(message, this.onResetLocalDevUser, `Switch to ${localSession.osUser}`);
		}
		return renderTenantBlocked(message, null);
	}

	render() {
		if (!this.store.accessGateReady.get()) {
			return html`
			<theme-canvas-backdrop
				.theme=${this.getBackdropTheme()}
				.previewScriptSource=${this.previewCanvasSource}
				.previewParams=${this.previewCanvasParams}
			></theme-canvas-backdrop>
			<div class="app-shell auth-gate-loading" aria-live="polite" role="status">
				<span aria-hidden="true" class="master-loading-spinner"></span>
			</div>
			`;
		}

		const isGated = Boolean(this.store.accessApproval.get() || this.store.tenantBlocked.get());
		return html`
		<theme-canvas-backdrop
			.theme=${this.getBackdropTheme()}
			.previewScriptSource=${this.previewCanvasSource}
			.previewParams=${this.previewCanvasParams}
		></theme-canvas-backdrop>
		<div class=${classMap({ "app-shell": true, "screen-hide-shell": true, "screen-hidden": this.screenHide.hidden })}>
			${when(
				this.store.accessApproval.get(),
				() => this.renderAccessApprovalState(),
				() => when(
					this.store.tenantBlocked.get(),
					() => this.renderBlockedState(),
					() => html`
					<div class="nav-progress" ?hidden=${!this.store.navigationPending.get()} role="progressbar" aria-label="Loading"></div>
					${this.renderShellContent()}
					${this.renderGlobalSearch()}
					${when(this.store.tenantNotice.get(), () => renderTenantNotice(this.store.tenantNotice.get()!, this.onDismissTenantNotice))}
					`
				)
			)}
		</div>
		${when(
			!isGated && this.screenHide.hidden,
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
		tenantNoticeStyles,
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
		.auth-gate-loading {
			display: grid;
			place-items: center;
			min-height: 100vh;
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
		.project-chooser-head {
			display: flex;
			gap: 12px;
			justify-content: space-between;
			align-items: center;
			flex-wrap: wrap;
		}
		.project-chooser-head-actions {
			display: flex;
			gap: 8px;
			align-items: center;
			flex-wrap: wrap;
		}
		.project-group-new-btn {
			display: inline-flex;
			align-items: center;
			gap: 6px;
			min-height: 34px;
			padding: 0 12px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			font-size: 13px;
			font-weight: 600;
			cursor: pointer;
		}
		.project-group-new-btn:hover:not(:disabled) {
			border-color: var(--accent);
			color: var(--accent-text);
		}
		.project-group-new-btn:disabled {
			opacity: 0.45;
			cursor: default;
		}
		.project-group-reorder-btn.active {
			border-color: var(--accent);
			background: color-mix(in srgb, var(--accent) 12%, var(--surface));
			color: var(--accent-text);
		}
		.project-group-drag-handle {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			color: var(--muted);
			cursor: grab;
			flex-shrink: 0;
		}
		.project-group-reorderable {
			cursor: grab;
		}
		.project-group-reorderable.is-dragging {
			opacity: 0.55;
			cursor: grabbing;
		}
		.project-group-card.is-drop-before {
			box-shadow: -3px 0 0 0 var(--accent);
		}
		.project-group-card.is-drop-after {
			box-shadow: 3px 0 0 0 var(--accent);
		}
		.project-group-panel.is-drop-before,
		.project-group-subrow.is-drop-before {
			box-shadow: 0 -3px 0 0 var(--accent);
		}
		.project-group-panel.is-drop-after,
		.project-group-subrow.is-drop-after {
			box-shadow: 0 3px 0 0 var(--accent);
		}
		.project-group-error {
			margin-top: 12px;
			padding: 10px 12px;
			border: 1px solid color-mix(in srgb, var(--danger) 30%, transparent);
			border-radius: 6px;
			background: var(--danger-bg);
			color: var(--danger);
			font-size: 13px;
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
			grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
			gap: 12px;
			margin-top: 20px;
		}
		.project-group-card {
			position: relative;
			display: grid;
			grid-template-rows: 1fr auto;
			min-height: 116px;
			border: 1px solid color-mix(in srgb, var(--group-accent) 40%, var(--border));
			border-radius: 8px;
			background: var(--group-panel-bg);
		}
		.project-group-card::before {
			content: "";
			position: absolute;
			top: 2px;
			right: 10px;
			left: 10px;
			height: 3px;
			border-radius: 999px;
			background: var(--group-accent);
			pointer-events: none;
		}
		.project-group-toggle {
			display: grid;
			gap: 10px;
			align-content: space-between;
			padding: 14px 14px 10px;
			border: 0;
			border-radius: 6px 6px 0 0;
			background: transparent;
			color: var(--text);
			cursor: pointer;
			text-align: left;
		}
		.project-group-toggle:focus-visible,
		.project-group-header-toggle:focus-visible,
		.project-group-subrow-toggle:focus-visible,
		.group-icon-btn:focus-visible,
		.group-action-btn:focus-visible,
		.project-unassign-btn:focus-visible,
		.project-group-new-btn:focus-visible {
			outline: 2px solid var(--focus-ring);
			outline-offset: 2px;
		}
		.project-group-card-title {
			display: flex;
			gap: 10px;
			align-items: start;
			min-width: 0;
		}
		.project-group-icon-badge {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			width: 34px;
			height: 34px;
			border-radius: 8px;
			background: color-mix(in srgb, var(--group-accent) 16%, var(--surface));
			color: var(--group-accent);
			flex-shrink: 0;
			overflow: hidden;
		}
		.project-group-custom-icon {
			display: block;
			width: 100%;
			height: 100%;
			border-radius: inherit;
			object-fit: cover;
		}
		.project-group-card h2,
		.project-group-panel h2 {
			font-size: 16px;
		}
		.project-group-desc {
			margin: 4px 0 0;
			color: var(--muted);
			font-size: 13px;
		}
		.project-group-chevron {
			display: inline-flex;
			color: var(--muted);
			flex-shrink: 0;
		}
		.project-group-card-footer {
			display: flex;
			justify-content: flex-end;
			padding: 8px 12px;
			border-top: 1px solid color-mix(in srgb, var(--group-accent) 20%, var(--border-muted));
		}
		.project-group-panel {
			position: relative;
			grid-column: 1 / -1;
			display: grid;
			gap: 12px;
			padding: 0 14px 14px 18px;
			border: 1px solid color-mix(in srgb, var(--group-accent) 42%, var(--border));
			border-radius: 10px;
			background: var(--group-panel-bg);
		}
		.project-group-panel::before {
			content: "";
			position: absolute;
			top: 10px;
			bottom: 10px;
			left: 6px;
			width: 3px;
			border-radius: 999px;
			background: var(--group-accent);
			pointer-events: none;
		}
		.project-group-panel-header {
			display: flex;
			gap: 8px 12px;
			justify-content: space-between;
			align-items: center;
			flex-wrap: wrap;
			margin: 0 -14px 0 -18px;
			padding: 12px 14px 10px 18px;
			border-bottom: 1px solid color-mix(in srgb, var(--group-accent) 18%, var(--border-muted));
			border-radius: 9px 9px 0 0;
			cursor: pointer;
		}
		.project-group-panel-header:hover {
			background: color-mix(in srgb, var(--group-accent) 6%, transparent);
		}
		.project-group-header-toggle {
			display: flex;
			gap: 10px;
			align-items: center;
			flex: 1 1 180px;
			min-width: 0;
			padding: 0;
			border: 0;
			border-radius: 6px;
			background: transparent;
			color: var(--text);
			cursor: pointer;
			text-align: left;
		}
		.project-group-title-wrap {
			display: grid;
			gap: 2px;
			flex: 1;
			min-width: 0;
		}
		.project-group-title-line {
			display: flex;
			gap: 8px;
			align-items: center;
			flex-wrap: wrap;
		}
		.project-group-panel-controls {
			display: flex;
			gap: 8px;
			align-items: center;
			flex-wrap: wrap;
		}
		.group-assign-select {
			width: auto;
			min-width: 170px;
		}
		.project-group-actions {
			display: inline-flex;
			gap: 4px;
			align-items: center;
		}
		.group-icon-btn {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			width: 28px;
			height: 28px;
			padding: 0;
			border: 1px solid var(--border-muted);
			border-radius: 6px;
			background: var(--surface);
			color: var(--muted);
			cursor: pointer;
		}
		.group-icon-btn:hover:not(:disabled) {
			border-color: var(--border);
			color: var(--text);
		}
		.group-icon-btn.danger:hover:not(:disabled) {
			border-color: color-mix(in srgb, var(--danger) 40%, var(--border));
			color: var(--danger);
		}
		.group-icon-btn:disabled {
			opacity: 0.4;
			cursor: default;
		}
		.project-group-confirm {
			display: flex;
			gap: 10px;
			justify-content: space-between;
			align-items: center;
			flex-wrap: wrap;
			padding: 10px 12px;
			border: 1px solid color-mix(in srgb, var(--danger) 30%, transparent);
			border-radius: 6px;
			background: var(--danger-bg);
			color: var(--danger);
			font-size: 12px;
		}
		.project-group-confirm-actions {
			display: inline-flex;
			gap: 6px;
		}
		.group-action-btn {
			min-height: 26px;
			padding: 0 10px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			font-size: 12px;
			font-weight: 600;
			cursor: pointer;
		}
		.group-action-btn.danger {
			border-color: var(--danger);
			background: var(--danger);
			color: var(--on-accent);
		}
		.project-group-members {
			display: grid;
			grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
			gap: 12px;
		}
		.project-group-subrows {
			display: grid;
			gap: 10px;
		}
		.project-group-subrow {
			position: relative;
			display: grid;
			gap: 10px;
			padding: 0 12px 10px 16px;
			border: 1px solid var(--border);
			border-radius: 10px;
			background: var(--surface, var(--bg-panel));
		}
		.project-group-subrow[data-expanded="false"] {
			gap: 0;
			padding-bottom: 0;
		}
		.project-group-subrow::before {
			content: "";
			position: absolute;
			top: 10px;
			bottom: 10px;
			left: 5px;
			width: 3px;
			border-radius: 999px;
			background: var(--group-accent);
			pointer-events: none;
		}
		.project-group-subrow.project-group-subrow-alt {
			background: var(--surface-muted, var(--bg-panel));
		}
		.project-group-subrow-header {
			display: flex;
			gap: 10px;
			justify-content: space-between;
			align-items: center;
			flex-wrap: wrap;
			margin: 0 -12px 0 -16px;
			padding: 10px 12px 10px 16px;
			border-radius: 9px 9px 0 0;
			cursor: pointer;
		}
		.project-group-subrow[data-expanded="false"] .project-group-subrow-header {
			border-radius: 9px;
		}
		.project-group-subrow-header:hover {
			background: color-mix(in srgb, var(--group-accent) 6%, transparent);
		}
		.project-group-subrow-toggle {
			display: flex;
			gap: 10px;
			align-items: center;
			flex: 1 1 220px;
			min-width: 0;
			padding: 2px 4px;
			border: 0;
			border-radius: 6px;
			background: transparent;
			color: var(--text);
			cursor: pointer;
			text-align: left;
		}
		.project-group-subrow-icon {
			width: 28px;
			height: 28px;
			border-radius: 7px;
		}
		.project-group-subrow h3 {
			margin: 0;
			font-size: 14px;
			font-weight: 700;
		}
		.project-group-subrow-body {
			display: grid;
			gap: 12px;
			padding-top: 12px;
			border-top: 1px solid var(--border);
		}
		.group-remove-mode-btn {
			display: inline-flex;
			align-items: center;
			gap: 5px;
			height: 28px;
			padding: 0 10px;
			border: 1px solid var(--border-muted);
			border-radius: 6px;
			background: var(--surface);
			color: var(--muted);
			font: 500 12px/1 var(--font-sans, system-ui, sans-serif);
			cursor: pointer;
			transition: border-color 120ms ease, background 120ms ease, color 120ms ease;
		}
		.group-remove-mode-btn:hover:not(:disabled) {
			border-color: var(--border);
			color: var(--text);
		}
		.group-remove-mode-btn.active {
			border-color: color-mix(in srgb, var(--danger) 48%, var(--border));
			background: color-mix(in srgb, var(--danger) 12%, var(--surface));
			color: var(--danger);
		}
		.group-remove-mode-btn:disabled {
			opacity: 0.4;
			cursor: default;
		}
		.project-group-member-item {
			position: relative;
			display: grid;
		}
		.project-group-member-item.remove-mode .project-card-head {
			padding-right: 32px;
		}
		.project-unassign-btn {
			position: absolute;
			z-index: 1;
			top: 12px;
			right: 12px;
			display: inline-flex;
			align-items: center;
			justify-content: center;
			width: 24px;
			height: 24px;
			padding: 0;
			border: 1px solid color-mix(in srgb, var(--danger) 36%, var(--border));
			border-radius: 6px;
			background: color-mix(in srgb, var(--danger) 10%, var(--surface));
			color: var(--danger);
			cursor: pointer;
			transition: background 120ms ease, border-color 120ms ease, color 120ms ease;
		}
		.project-unassign-btn:hover:not(:disabled) {
			border-color: var(--danger);
			background: color-mix(in srgb, var(--danger) 20%, var(--surface));
		}
		.project-unassign-btn:focus-visible {
			outline: 2px solid var(--focus-ring);
			outline-offset: 2px;
		}
		.project-unassign-btn:disabled {
			opacity: 0.35;
			cursor: default;
		}
		.project-group-empty {
			padding: 16px;
			border: 1px dashed var(--border);
			border-radius: 8px;
			background: var(--surface);
			color: var(--muted);
			font-size: 13px;
		}
		.project-card {
			display: grid;
			gap: 10px;
			align-content: space-between;
			min-height: 116px;
			padding: 14px;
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