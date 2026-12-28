import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, html } from "lit";
import { choose } from "lit/directives/choose.js";
import { when } from "lit/directives/when.js";
import type { InstructionManagedItem, InstructionComparison, InstructionDependencyInspection, InstructionHistory, InstructionKind, InstructionPreview, InstructionResetInspection, InstructionSourceResult } from "@agent-logbook/core/instructions";
import { InstructionRequestError } from "@agent-logbook/core/instructions";
import { InstructionResetRefreshError, describeInstructionError, type AgentLogbookStore, type SiteInstructionResetAllInspection } from "../services/agent-logbook-store.js";
import type { InstructionView } from "./instructions/item-header.js";
import { instructionsStyles } from "./instructions/styles.js";
import "./instructions/catalog.js";
import "./instructions/compare-panel.js";
import "./instructions/dependencies-panel.js";
import "./instructions/dialogs.js";
import "./instructions/editor-host.js";
import "./instructions/history-panel.js";
import "./instructions/item-header.js";
import "./instructions/preview-panel.js";
import "./instructions/save-error.js";
import "./instructions/toolbar.js";
import type { InstructionsPart } from "./instructions/part.js";

/**
 * The Instructions workspace. It owns the workspace state (editing, staging, save, navigation guard, loaders) and renders through focused
 * sub-components in ./instructions/: catalog, toolbar, staging bar, item header, editor host, Preview, Compare, Dependencies, History,
 * and the Restore, Reset, Fragment and Unsaved-changes dialogs. The workspace mounts in the Unified console shell (renderConsoleShell).
 */

export class InstructionsView extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false }, dirty: { state: true }, saving: { state: true }, pendingNavigation: { state: true },
		editTogether: { state: true }, stagedItems: { state: true }, switchingItem: { state: true },
		activeView: { state: true }, preview: { state: true }, previewLoading: { state: true }, previewError: { state: true },
		comparison: { state: true }, comparisonLoading: { state: true }, comparisonError: { state: true },
		dependencies: { state: true }, dependenciesLoading: { state: true }, dependenciesError: { state: true },
		history: { state: true }, historyLoading: { state: true }, historyError: { state: true }, historyRevision: { state: true },
		restoreOpen: { state: true }, restoreImpact: { state: true }, restoreError: { state: true },
		resetOpen: { state: true }, resetInspection: { state: true }, resetAllInspection: { state: true }, resettingAll: { state: true }, resetError: { state: true }, resetCompleted: { state: true },
		creatingFragment: { state: true }, removingFragment: { state: true }, fragmentKey: { state: true }, fragmentError: { state: true }, fragmentConflict: { state: true }, fragmentReferences: { state: true }
	};
	public store!: AgentLogbookStore;
	protected editTogether = false;
	protected stagedItems = new Map<string, { source: InstructionSourceResult; body: string }>();
	protected editorSource: InstructionSourceResult | null = null;
	protected switchingItem = false;
	protected internalNavigation = false;
	protected resetOpen = false;
	protected resetInspection: InstructionResetInspection | null = null;
	protected resetAllInspection: SiteInstructionResetAllInspection | null = null;
	protected resettingAll = false;
	protected resetError = "";
	protected resetCompleted = false;
	protected resetGeneration = 0;
	protected creatingFragment = false;
	protected removingFragment: InstructionManagedItem | null = null;
	protected fragmentKey = "fragment/";
	protected fragmentError = "";
	protected fragmentConflict: InstructionSourceResult | null = null;
	protected fragmentReferences: string[] = [];
	protected fragmentGeneration = 0;
	protected dirty = false;
	protected saving = false;
	protected pendingNavigation: (() => void) | null = null;
	protected activeView: InstructionView = "edit";
	protected history: InstructionHistory | null = null;
	protected historyLoading = false;
	protected historyError = "";
	protected historyRevision: InstructionSourceResult | null = null;
	protected historyGeneration = 0;
	protected restoreOpen = false;
	protected restoreImpact: InstructionDependencyInspection | null = null;
	protected restoreError = "";
	protected dependencies: InstructionDependencyInspection | null = null;
	protected dependenciesLoading = false;
	protected dependenciesError = "";
	protected dependenciesGeneration = 0;
	protected comparison: InstructionComparison | null = null;
	protected comparisonLoading = false;
	protected comparisonError = "";
	protected comparisonGeneration = 0;
	protected preview: InstructionPreview | null = null;
	protected previewLoading = false;
	protected previewError = "";
	protected previewGeneration = 0;
	protected previewSource: InstructionSourceResult | null = null;
	protected previewTenant: string | null = null;

	override connectedCallback() {
		super.connectedCallback();
		this.store.instructionNavigationGuard = this.allowNavigation;
		window.addEventListener("beforeunload", this.onBeforeUnload);
	}

	override disconnectedCallback() {
		super.disconnectedCallback();
		this.editTogether = false;
		this.stagedItems = new Map();
		if (this.store.instructionItemNavigator === this.navigateStagedRoute) this.store.instructionItemNavigator = null;
		this.clearReset();
		this.resetFragmentDialog();
		this.invalidatePreview();
		this.invalidateComparison();
		this.invalidateDependencies();
		this.invalidateHistory();
		this.activeView = "edit";
		if (this.store.instructionNavigationGuard === this.allowNavigation) this.store.instructionNavigationGuard = null;
		window.removeEventListener("beforeunload", this.onBeforeUnload);
	}

	protected override willUpdate() {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		if (tenant !== this.previewTenant) {
			this.resetFragmentDialog();
			this.editTogether = false;
			this.stagedItems = new Map();
			if (this.store.instructionItemNavigator === this.navigateStagedRoute) this.store.instructionItemNavigator = null;
		}
		if (source !== this.previewSource || tenant !== this.previewTenant) {
			const staged = source && this.stagedItems.get(source.key);
			this.editorSource = staged ? { ...staged.source, body: staged.body } : source;
			this.dirty = !!staged && staged.body !== staged.source.body;
			this.clearReset();
			this.previewSource = source;
			this.previewTenant = tenant;
			this.invalidatePreview();
			this.invalidateComparison();
			this.invalidateDependencies();
			this.invalidateHistory();
			this.activeView = "edit";
		}
	}

	override async getUpdateComplete() {
		const result = await super.getUpdateComplete();
		// The sub-components render after this element. Wait for them, so one await sees the whole workspace.
		await Promise.all(Array.from(this.shadowRoot?.querySelectorAll<InstructionsPart>("[data-part]") ?? [], (part) => part.updateComplete));
		return result;
	}

	protected onBeforeUnload = (event: BeforeUnloadEvent) => {
		if (!this.hasPendingChanges() && !this.saving && !this.store.instructionSaving.get()) return;
		event.preventDefault();
		event.returnValue = "";
	};

	protected allowNavigation = (navigate: () => void) => {
		if (this.internalNavigation) return true;
		if (this.switchingItem) return false;
		if (this.saving || this.store.instructionSaving.get() || this.pendingNavigation || this.creatingFragment || this.removingFragment || this.restoreOpen || this.resetOpen) return false;
		if (!this.dirty && !this.editTogether) return true;
		this.pendingNavigation = navigate;
		return false;
	};

	public requestNavigation(navigate: () => void) {
		if (this.allowNavigation(navigate)) navigate();
	}

	protected onCancelNavigation() {
		if (this.saving || this.store.instructionSaving.get()) return;
		this.shadowRoot?.querySelector("dialog")?.close();
		this.pendingNavigation = null;
	}

	protected onDialogCancel(event: Event) {
		event.preventDefault();
		this.onCancelNavigation();
	}

	protected onDialogKeyDown(event: KeyboardEvent) {
		if (event.key !== "Escape") return;
		event.preventDefault();
		event.stopPropagation();
		this.onCancelNavigation();
	}

	protected onDiscardNavigation() {
		if (this.saving || this.store.instructionSaving.get()) return;
		const navigate = this.pendingNavigation;
		this.shadowRoot?.querySelector("dialog")?.close();
		this.pendingNavigation = null;
		this.dirty = false;
		if (this.editTogether) this.clearTogether();
		this.store.resumeAfterDiscard(navigate);
	}

	protected async onSaveNavigation() {
		await this.saveAndNavigate();
	}

	protected async saveAndNavigate(expectedRevision?: number) {
		if (!await (this.editTogether ? this.onSaveAll() : this.saveInstruction(expectedRevision))) return;
		const navigate = this.pendingNavigation;
		this.shadowRoot?.querySelector("dialog")?.close();
		this.pendingNavigation = null;
		this.dirty = false;
		if (this.editTogether) this.clearTogether();
		navigate?.();
	}

	protected onEditorChange(event: CustomEvent<{ dirty: boolean }>) {
		const staged = this.stagedItems.get(this.store.selectedInstructionKey.get() ?? "");
		this.dirty = event.detail.dirty || !!staged && staged.body !== staged.source.body;
		this.invalidatePreview();
	}

	protected onEditTogether() {
		this.editTogether = true;
		this.store.instructionItemNavigator = this.navigateStagedRoute;
	}

	protected navigateStagedRoute = async (key: string | null, category: InstructionKind) => {
		await this.selectStagedItem(key, category, false);
	};

	protected clearTogether() {
		this.editTogether = false;
		this.stagedItems = new Map();
		if (this.store.instructionItemNavigator === this.navigateStagedRoute) this.store.instructionItemNavigator = null;
		this.dirty = false;
		const source = this.store.instructionSource.get();
		this.editorSource = source ? { ...source } : null;
		this.invalidatePreview();
	}

	protected onExitTogether() {
		this.requestNavigation(() => this.clearTogether());
	}

	protected async onInspectPending() {
		if (this.saving || this.switchingItem || this.store.instructionSaving.get()) return;
		try {
			await this.captureStagedItem();
		} catch (error) {
			this.store.instructionError.set(describeInstructionError(error));
		}
	}

	protected hasPendingChanges() {
		return this.dirty || [...this.stagedItems.values()].some((item) => item.body !== item.source.body);
	}

	protected async onSaveAll() {
		if (this.saving || this.switchingItem || this.store.instructionSaving.get()) return false;
		const tenant = this.store.selectedTenant.get();
		this.saving = true;
		try {
			await this.captureStagedItem();
			const changes = [...this.stagedItems].filter(([, item]) => item.body !== item.source.body).map(([key, item]) => ({
				operation: "save" as const, key, frontmatter: item.source.frontmatter, body: item.body, expectedRevision: item.source.source.revision
			}));
			if (changes.length) await this.store.commitInstructionChanges(changes);
			if (tenant !== this.store.selectedTenant.get()) return false;
			this.stagedItems = new Map();
			this.dirty = false;
			return true;
		} catch (error) {
			if (tenant === this.store.selectedTenant.get()) {
				this.store.instructionError.set(describeInstructionError(error));
				const refused = error instanceof InstructionRequestError && error.data && "instructionWriteError" in error.data ? error.data : null;
				if (refused && refused.currentSource.key === this.store.selectedInstructionKey.get()) this.store.instructionConflict.set(refused.currentSource);
			}
			return false;
		} finally {
			this.saving = false;
		}
	}

	protected async captureStagedItem() {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		const editor = this.shadowRoot?.querySelector("agent-logbook-instruction-editor");
		if (!source || !editor) return;
		const body = this.dirty ? await editor.readMarkdown() : this.stagedItems.get(source.key)?.body ?? source.body;
		if (!this.isConnected || this.store.instructionSource.get() !== source || this.store.selectedTenant.get() !== tenant) throw new Error("The instruction owner or source changed.");
		const original = this.stagedItems.get(source.key)?.source ?? source;
		this.stagedItems = new Map(this.stagedItems).set(source.key, { source: original, body });
	}

	protected async selectStagedItem(key: string | null, category?: InstructionKind, writeRoute = true) {
		if (this.switchingItem || this.saving || this.pendingNavigation || this.store.instructionSaving.get()) return;
		this.switchingItem = true;
		try {
			await this.captureStagedItem();
			this.internalNavigation = true;
			if (category && category !== this.store.instructionCategory.get()) this.store.selectInstructionCategory(category, { writeRoute });
			const selection = this.store.selectInstruction(key, { writeRoute });
			this.internalNavigation = false;
			await selection;
		} catch (error) {
			this.store.instructionError.set(describeInstructionError(error));
		} finally {
			this.internalNavigation = false;
			this.switchingItem = false;
		}
	}

	protected onPendingItem(event: CustomEvent<{ key: string }>) {
		const key = event.detail.key;
		void this.selectStagedItem(key, key.slice(0, key.indexOf("/")) as InstructionKind);
	}

	protected invalidatePreview() {
		this.previewGeneration += 1;
		this.preview = null;
		this.previewError = "";
		this.previewLoading = false;
	}

	protected onView(event: CustomEvent<{ view: InstructionView }>) {
		if (this.restoreOpen || this.resetOpen || this.store.instructionSaving.get()) return;
		this.invalidatePreview();
		this.invalidateComparison();
		this.invalidateDependencies();
		this.invalidateHistory();
		this.activeView = event.detail.view;
		if (this.activeView === "preview") void this.loadPreview();
		if (this.activeView === "compare") void this.loadComparison();
		if (this.activeView === "dependencies") void this.loadDependencies();
		if (this.activeView === "history") void this.loadHistory();
	}

	protected invalidateHistory() {
		this.historyGeneration += 1;
		this.history = null;
		this.historyRevision = null;
		this.historyLoading = false;
		this.historyError = "";
		this.restoreOpen = false;
		this.restoreImpact = null;
		this.restoreError = "";
	}

	protected async readHistory(read: () => Promise<InstructionHistory | InstructionSourceResult>, revision = false) {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		const generation = ++this.historyGeneration;
		const isCurrent = () => this.isConnected && generation === this.historyGeneration
			&& this.store.instructionSource.get() === source && this.store.selectedTenant.get() === tenant;
		this.historyRevision = null;
		if (!revision) this.history = null;
		this.historyError = "";
		this.historyLoading = true;
		try {
			const result = await read();
			if (!isCurrent()) return;
			if (revision) this.historyRevision = result as InstructionSourceResult;
			else this.history = result as InstructionHistory;
		} catch (error) {
			if (isCurrent()) this.historyError = error instanceof Error ? error.message : String(error);
		} finally {
			if (isCurrent()) this.historyLoading = false;
		}
	}

	protected async loadHistory() {
		const source = this.store.instructionSource.get();
		if (source) await this.readHistory(() => this.store.listInstructionHistory(source.key));
	}

	protected async onHistoryRevision(event: CustomEvent<{ revision: number }>) {
		const source = this.store.instructionSource.get();
		const revision = event.detail.revision;
		if (source) await this.readHistory(() => this.store.readInstructionRevision(source.key, revision), true);
	}

	protected onRestoreRevision() {
		const dirty = this.dirty;
		const revision = this.historyRevision;
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		if (!revision || !source) return;
		this.requestNavigation(() => {
			// The operation would fail, and it would put the draft back.
			if (this.store.isSelectedTenantLost()) return;
			this.dirty = this.store.instructionSource.get() === source && dirty;
			void this.updateComplete.then(() => {
				if (!this.isConnected || this.store.instructionSource.get()?.key !== source.key || this.store.selectedTenant.get() !== tenant) return;
				this.historyRevision = revision;
				void this.prepareRestore();
			});
		});
	}

	protected async prepareRestore() {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		const generation = this.historyGeneration;
		if (!source || !this.historyRevision) return;
		this.restoreOpen = true;
		this.restoreImpact = null;
		this.restoreError = "";
		try {
			const impact = await this.store.inspectInstructionDependencies(source.key);
			if (this.isConnected && this.restoreOpen && generation === this.historyGeneration
				&& this.store.instructionSource.get() === source && this.store.selectedTenant.get() === tenant) this.restoreImpact = impact;
		} catch (error) {
			if (this.isConnected && this.restoreOpen && generation === this.historyGeneration
				&& this.store.selectedTenant.get() === tenant) this.restoreError = error instanceof Error ? error.message : String(error);
		}
	}

	protected onCancelRestore(event?: Event) {
		event?.preventDefault();
		if (this.store.instructionSaving.get()) return;
		this.historyGeneration += 1;
		this.restoreOpen = false;
		this.restoreImpact = null;
		this.restoreError = "";
	}

	protected async onConfirmRestore() {
		if (!this.historyRevision || !this.restoreImpact || this.store.instructionSaving.get()) return;
		const generation = this.historyGeneration;
		this.restoreError = "";
		try {
			await this.store.restoreInstructionRevision(this.historyRevision.source.revision);
			this.dirty = false;
			this.restoreOpen = false;
		} catch (error) {
			if (this.isConnected && generation === this.historyGeneration) this.restoreError = error instanceof Error ? error.message : String(error);
		}
	}

	protected clearReset() {
		this.resetGeneration += 1;
		this.resetOpen = false;
		this.resetInspection = null;
		this.resetAllInspection = null;
		this.resetError = "";
		this.resetCompleted = false;
	}

	protected onResetInstruction() {
		this.requestReset(false);
	}

	protected onResetAll() {
		this.requestReset(true);
	}

	protected requestReset(all: boolean) {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		const dirty = this.dirty;
		if (!all && (!source || source.source.type === "personal")) return;
		this.shadowRoot?.querySelector<HTMLDetailsElement>(all ? ".set-actions" : ".item-actions")?.removeAttribute("open");
		this.requestNavigation(() => {
			if (this.store.isSelectedTenantLost()) return;
			this.dirty = this.store.instructionSource.get() === source && dirty;
			void this.updateComplete.then(() => {
				if (this.isConnected && this.store.instructionSource.get()?.key === source?.key && this.store.selectedTenant.get() === tenant) void this.prepareReset(all);
			});
		});
	}

	protected async prepareReset(all: boolean) {
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		const generation = ++this.resetGeneration;
		if (!all && !source) return;
		this.resettingAll = all;
		this.resetOpen = true;
		this.resetInspection = null;
		this.resetAllInspection = null;
		this.resetError = "";
		try {
			if (all) {
				const inspection = await this.store.inspectInstructionResetAll();
				if (this.isConnected && generation === this.resetGeneration && this.store.selectedTenant.get() === tenant) this.resetAllInspection = inspection;
			} else {
				const inspection = await this.store.inspectInstructionReset(source!.key);
				if (this.isConnected && generation === this.resetGeneration && this.store.selectedTenant.get() === tenant) this.resetInspection = inspection;
			}
		} catch (error) {
			if (this.isConnected && generation === this.resetGeneration) this.resetError = error instanceof Error ? error.message : String(error);
		}
	}

	protected onCancelReset(event?: Event) {
		event?.preventDefault();
		if (!this.store.instructionSaving.get()) this.clearReset();
	}

	protected async onRefreshReset() {
		if (this.store.instructionSaving.get()) return;
		if (!this.resetCompleted) {
			await this.prepareReset(this.resettingAll);
			return;
		}
		const generation = this.resetGeneration;
		const tenant = this.store.selectedTenant.get();
		try {
			await this.store.reloadResetInstructions();
			if (!this.isConnected || this.store.selectedTenant.get() !== tenant) return;
			this.dirty = false;
			this.clearReset();
		} catch (error) {
			if (this.isConnected && generation === this.resetGeneration) this.resetError = `Reset All completed. ${error instanceof Error ? error.message : String(error)}`;
		}
	}

	protected async onConfirmReset() {
		if ((!this.resetInspection && !this.resetAllInspection) || this.resetError || this.store.instructionSaving.get()) return;
		const generation = this.resetGeneration;
		const tenant = this.store.selectedTenant.get();
		this.resetError = "";
		try {
			if (this.resetAllInspection) await this.store.resetInstructionAll(this.resetAllInspection);
			else await this.store.resetInstructionSource(this.resetInspection!);
			if (!this.isConnected || this.store.selectedTenant.get() !== tenant) return;
			this.dirty = false;
			this.clearReset();
		} catch (error) {
			if (this.isConnected && generation === this.resetGeneration) {
				this.resetCompleted = error instanceof InstructionResetRefreshError;
				this.resetError = error instanceof Error ? error.message : String(error);
			}
		}
	}

	protected invalidateDependencies() {
		this.dependenciesGeneration += 1;
		this.dependencies = null;
		this.dependenciesError = "";
		this.dependenciesLoading = false;
	}

	protected async loadDependencies() {
		const source = this.store.instructionSource.get();
		if (!source) return;
		const tenant = this.store.selectedTenant.get();
		const generation = ++this.dependenciesGeneration;
		const isCurrent = () => generation === this.dependenciesGeneration && this.isConnected
			&& this.store.instructionSource.get() === source && this.store.selectedTenant.get() === tenant;
		this.dependencies = null;
		this.dependenciesError = "";
		this.dependenciesLoading = true;
		try {
			const dependencies = await this.store.inspectInstructionDependencies(source.key);
			if (isCurrent()) this.dependencies = dependencies;
		} catch (error) {
			if (isCurrent()) this.dependenciesError = error instanceof Error ? error.message : String(error);
		} finally {
			if (isCurrent()) this.dependenciesLoading = false;
		}
	}

	protected invalidateComparison() {
		this.comparisonGeneration += 1;
		this.comparison = null;
		this.comparisonError = "";
		this.comparisonLoading = false;
	}

	protected async loadComparison() {
		const source = this.store.instructionSource.get();
		if (!source) return;
		const tenant = this.store.selectedTenant.get();
		const generation = ++this.comparisonGeneration;
		const isCurrent = () => generation === this.comparisonGeneration && this.isConnected
			&& this.store.instructionSource.get() === source && this.store.selectedTenant.get() === tenant;
		this.comparison = null;
		this.comparisonError = "";
		this.comparisonLoading = true;
		try {
			const comparison = await this.store.compareInstructionSource(source.key);
			if (isCurrent()) this.comparison = comparison;
		} catch (error) {
			if (isCurrent()) this.comparisonError = error instanceof Error ? error.message : String(error);
		} finally {
			if (isCurrent()) this.comparisonLoading = false;
		}
	}

	protected async loadPreview() {
		const editor = this.shadowRoot?.querySelector("agent-logbook-instruction-editor");
		const source = this.store.instructionSource.get();
		if (!editor || !source) return;
		const tenant = this.store.selectedTenant.get();
		const generation = ++this.previewGeneration;
		const isCurrent = () => generation === this.previewGeneration && this.isConnected
			&& this.store.instructionSource.get() === source && this.store.selectedTenant.get() === tenant;
		this.preview = null;
		this.previewError = "";
		this.previewLoading = true;
		try {
			const body = await editor.readMarkdown();
			if (!isCurrent()) return;
			if (this.editTogether) await this.captureStagedItem();
			if (!isCurrent()) return;
			const changes = this.editTogether ? [...this.stagedItems].map(([key, item]) => ({ key, frontmatter: item.source.frontmatter, body: item.body })) : undefined;
			const preview = await this.store.previewInstructionSource(source.key, source.frontmatter, body, changes);
			if (isCurrent()) this.preview = preview;
		} catch (error) {
			if (isCurrent()) this.previewError = describeInstructionError(error);
		} finally {
			if (isCurrent()) this.previewLoading = false;
		}
	}

	protected onOpenFragment(event: CustomEvent<{ key: string }>) {
		this.openInstruction(event.detail.key);
	}

	protected onOpenDependency(event: CustomEvent<{ key: string }>) {
		this.openInstruction(event.detail.key);
	}

	protected openInstruction(key: string) {
		if (this.editTogether) {
			void this.selectStagedItem(key, key.slice(0, key.indexOf("/")) as InstructionKind);
			return;
		}
		this.requestNavigation(() => {
			const category = key.slice(0, key.indexOf("/")) as InstructionKind;
			if (category !== this.store.instructionCategory.get()) this.store.selectInstructionCategory(category);
			void this.store.selectInstruction(key);
		});
	}

	protected async onSave() {
		if (this.editTogether) return this.onSaveAll();
		return this.saveInstruction();
	}

	protected async onRetrySave() {
		const revision = this.store.instructionConflict.get()?.source.revision;
		if (revision === undefined) return;
		if (this.pendingNavigation) await this.saveAndNavigate(revision);
		else await this.saveInstruction(revision);
	}

	protected async saveInstruction(expectedRevision?: number) {
		const editor = this.shadowRoot?.querySelector("agent-logbook-instruction-editor");
		const source = this.store.instructionSource.get();
		const tenant = this.store.selectedTenant.get();
		if (!editor || !source || this.saving || this.store.instructionSaving.get()) return false;
		this.saving = true;
		try {
			const body = await editor.readMarkdown();
			if (this.store.instructionSource.get() !== source || this.store.selectedTenant.get() !== tenant) {
				throw new Error("The instruction owner or source changed. The changes were not saved.");
			}
			const saved = await this.store.saveInstructionSource(body, expectedRevision);
			if (saved) this.dirty = false;
			return saved;
		} catch (error) {
			this.store.instructionError.set(describeInstructionError(error));
			return false;
		} finally {
			this.saving = false;
		}
	}

	protected onCategory(event: CustomEvent<{ kind: InstructionKind }>) {
		const category = event.detail.kind;
		if (category === this.store.instructionCategory.get()) return;
		if (this.editTogether) {
			void this.selectStagedItem(null, category);
			return;
		}
		this.store.selectInstructionCategory(category);
	}

	protected onSelect(event: CustomEvent<{ key: string }>) {
		const key = event.detail.key;
		if (key === this.store.selectedInstructionKey.get()) return;
		if (this.editTogether) {
			void this.selectStagedItem(key);
			return;
		}
		void this.store.selectInstruction(key);
	}

	protected onBack() {
		if (this.editTogether) {
			void this.selectStagedItem(null);
			return;
		}
		void this.store.selectInstruction(null);
	}

	protected onCreateFragment() {
		this.resetFragmentDialog();
		this.fragmentKey = "fragment/";
		this.creatingFragment = true;
	}

	protected onRemoveFragment(event: CustomEvent<{ key: string }>) {
		const key = event.detail.key;
		const source = this.store.instructionSource.get();
		const dirty = !this.editTogether && this.dirty;
		const confirm = () => {
			if (this.store.isSelectedTenantLost()) return;
			const catalog = this.store.instructionCatalog.get();
			const item = catalog?.items.find((candidate) => candidate.key === key);
			if (!item || item.source.type !== "personal") return;
			if (this.store.instructionSource.get() === source) this.dirty = dirty;
			this.resetFragmentDialog();
			this.removingFragment = item;
		};
		if (this.editTogether || key === this.store.selectedInstructionKey.get()) this.requestNavigation(confirm);
		else confirm();
	}

	protected async onConfirmRemoveFragment() {
		const fragment = this.removingFragment;
		if (!fragment || this.store.instructionSaving.get()) return;
		const generation = this.fragmentGeneration;
		const selected = fragment.key === this.store.selectedInstructionKey.get();
		this.fragmentError = "";
		try {
			await this.store.removeInstructionFragment(fragment);
			if (!this.isConnected || generation !== this.fragmentGeneration) return;
			this.resetFragmentDialog();
			if (selected) this.dirty = false;
		} catch (error) {
			if (!this.isConnected || generation !== this.fragmentGeneration) return;
			this.fragmentError = describeInstructionError(error);
			const refused = error instanceof InstructionRequestError && error.data && "instructionFragmentError" in error.data ? error.data : null;
			this.fragmentConflict = refused?.currentSource ?? null;
			this.fragmentReferences = refused?.affectedReferences ?? [];
		}
	}

	protected onFragmentKey(event: CustomEvent<{ key: string }>) {
		this.fragmentKey = event.detail.key;
	}

	protected onCancelFragment(event?: Event) {
		event?.preventDefault();
		if (this.store.instructionSaving.get()) return;
		this.resetFragmentDialog();
	}

	protected resetFragmentDialog() {
		this.fragmentGeneration += 1;
		this.shadowRoot?.querySelector<HTMLDialogElement>(".fragment-dialog")?.close();
		this.creatingFragment = false;
		this.removingFragment = null;
		this.fragmentError = "";
		this.fragmentConflict = null;
		this.fragmentReferences = [];
	}

	protected async onConfirmCreateFragment(event: Event) {
		event.preventDefault();
		if (this.store.instructionSaving.get()) return;
		const generation = this.fragmentGeneration;
		this.fragmentError = "";
		try {
			const created = await this.store.createInstructionFragment(this.fragmentKey.trim());
			if (!this.isConnected || generation !== this.fragmentGeneration) return;
			this.resetFragmentDialog();
			if (this.editTogether) {
				this.store.instructionSearch.set("");
				await this.selectStagedItem(created.key, "fragment");
				return;
			}
			this.requestNavigation(() => {
				this.store.instructionSearch.set("");
				void this.store.selectInstruction(created.key);
			});
		} catch (error) {
			if (this.isConnected && generation === this.fragmentGeneration) this.fragmentError = error instanceof Error ? error.message : String(error);
		}
	}

	protected onRetry() {
		if (this.dirty) {
			if (this.pendingNavigation) void this.saveAndNavigate();
			else void this.onSave();
		} else void this.store.loadInstructionCatalog();
	}

	override render() {
		const store = this.store;
		const catalog = store.instructionCatalog.get();
		const source = store.instructionSource.get();
		const busy = this.saving || this.switchingItem;
		const saveDisabled = (this.editTogether ? !this.hasPendingChanges() : !this.dirty)
			|| busy || store.instructionSaving.get() || store.instructionSourceLoading.get();
		return html`
		<agent-logbook-instructions-toolbar
			.store=${store}
			.editTogether=${this.editTogether}
			.busy=${this.saving}
			@toolbar-edit-together=${this.onEditTogether}
			@toolbar-reset-all=${this.onResetAll}
		></agent-logbook-instructions-toolbar>
		${when(this.editTogether, () => html`
		<agent-logbook-instructions-staging-bar
			.store=${store}
			.stagedItems=${this.stagedItems}
			.busy=${busy}
			.hasPending=${this.hasPendingChanges()}
			@staging-inspect=${this.onInspectPending}
			@staging-exit=${this.onExitTogether}
			@staging-save-all=${this.onSaveAll}
			@staging-open=${this.onPendingItem}
		></agent-logbook-instructions-staging-bar>
		`)}
		${when(!this.pendingNavigation, () => this.renderSaveError())}
		<div
			class="workspace"
			data-selected=${String(!!store.selectedInstructionKey.get())}
		>
			<agent-logbook-instructions-catalog
				.store=${store}
				.busy=${this.saving}
				@catalog-category=${this.onCategory}
				@catalog-select=${this.onSelect}
				@catalog-create-fragment=${this.onCreateFragment}
				@catalog-remove-fragment=${this.onRemoveFragment}
			></agent-logbook-instructions-catalog>
			<section class="detail" aria-label="Instruction source">
				<agent-logbook-instructions-item-header
					.store=${store}
					.source=${source}
					.dirty=${this.dirty}
					.editTogether=${this.editTogether}
					.busy=${this.saving}
					.saveDisabled=${saveDisabled}
					@item-back=${this.onBack}
					@item-save=${this.onSave}
					@item-reset=${this.onResetInstruction}
				></agent-logbook-instructions-item-header>
				${when(store.instructionSourceLoading.get(), () => html`<p role="status">Loading source...</p>`)}
				${when(source, () => html`
				<agent-logbook-instructions-view-tabs
					.activeView=${this.activeView}
					@view-select=${this.onView}
				></agent-logbook-instructions-view-tabs>
				<agent-logbook-instructions-editor-host
					.source=${this.editorSource}
					.fragments=${catalog?.items ?? []}
					.busy=${busy || store.instructionSaving.get()}
					.active=${this.activeView === "edit"}
					@instruction-editor-change=${this.onEditorChange}
					@instruction-fragment-open=${this.onOpenFragment}
				></agent-logbook-instructions-editor-host>
				${choose(this.activeView, [
					["preview", () => html`
					<agent-logbook-instructions-preview-panel
						.preview=${this.preview}
						.loading=${this.previewLoading}
						.error=${this.previewError}
						@panel-refresh=${this.loadPreview}
					></agent-logbook-instructions-preview-panel>
					`],
					["compare", () => html`
					<agent-logbook-instructions-compare-panel
						.comparison=${this.comparison}
						.loading=${this.comparisonLoading}
						.error=${this.comparisonError}
						@panel-refresh=${this.loadComparison}
					></agent-logbook-instructions-compare-panel>
					`],
					["dependencies", () => html`
					<agent-logbook-instructions-dependencies-panel
						.inspection=${this.dependencies}
						.source=${source}
						.loading=${this.dependenciesLoading}
						.error=${this.dependenciesError}
						@panel-refresh=${this.loadDependencies}
						@open-instruction=${this.onOpenDependency}
					></agent-logbook-instructions-dependencies-panel>
					`],
					["history", () => html`
					<agent-logbook-instructions-history-panel
						.history=${this.history}
						.selected=${this.historyRevision}
						.loading=${this.historyLoading}
						.error=${this.historyError}
						.busy=${this.saving || store.instructionSaving.get()}
						@panel-refresh=${this.loadHistory}
						@history-revision=${this.onHistoryRevision}
						@history-restore=${this.onRestoreRevision}
					></agent-logbook-instructions-history-panel>
					`]
				])}
				`)}
			</section>
		</div>
		${when(this.restoreOpen, () => html`
		<agent-logbook-instructions-restore-dialog
			.store=${store}
			.source=${source}
			.revision=${this.historyRevision}
			.impact=${this.restoreImpact}
			.error=${this.restoreError}
			.dirty=${this.dirty}
			@dialog-cancel=${this.onCancelRestore}
			@dialog-confirm=${this.onConfirmRestore}
		></agent-logbook-instructions-restore-dialog>
		`)}
		${when(this.resetOpen, () => html`
		<agent-logbook-instructions-reset-dialog
			.store=${store}
			.inspection=${this.resetInspection}
			.allInspection=${this.resetAllInspection}
			.all=${this.resettingAll}
			.error=${this.resetError}
			.completed=${this.resetCompleted}
			.dirty=${this.dirty}
			@dialog-cancel=${this.onCancelReset}
			@dialog-confirm=${this.onConfirmReset}
			@dialog-refresh=${this.onRefreshReset}
		></agent-logbook-instructions-reset-dialog>
		`)}
		${when(this.creatingFragment || this.removingFragment, () => html`
		<agent-logbook-instructions-fragment-dialog
			.store=${store}
			.creating=${this.creatingFragment}
			.removing=${this.removingFragment}
			.fragmentKey=${this.fragmentKey}
			.error=${this.fragmentError}
			.conflict=${this.fragmentConflict}
			.references=${this.fragmentReferences}
			.dirty=${this.dirty}
			@dialog-cancel=${this.onCancelFragment}
			@dialog-key=${this.onFragmentKey}
			@dialog-create=${this.onConfirmCreateFragment}
			@dialog-confirm=${this.onConfirmRemoveFragment}
		></agent-logbook-instructions-fragment-dialog>
		`)}
		${when(this.pendingNavigation, () => html`
		<agent-logbook-instructions-navigation-dialog
			.store=${store}
			.busy=${this.saving}
			.editTogether=${this.editTogether}
			@dialog-cancel=${this.onCancelNavigation}
			@dialog-discard=${this.onDiscardNavigation}
			@dialog-save=${this.onSaveNavigation}
			@save-error-retry=${this.onRetry}
			@save-error-retry-save=${this.onRetrySave}
		></agent-logbook-instructions-navigation-dialog>
		`)}
		`;
	}

	protected renderSaveError() {
		return html`
		<agent-logbook-instructions-save-error
			.store=${this.store}
			.busy=${this.saving}
			@save-error-retry=${this.onRetry}
			@save-error-retry-save=${this.onRetrySave}
		></agent-logbook-instructions-save-error>
		`;
	}

	static styles = instructionsStyles;
}

customElements.define("agent-logbook-instructions-view", InstructionsView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-instructions-view": InstructionsView;
	}
}