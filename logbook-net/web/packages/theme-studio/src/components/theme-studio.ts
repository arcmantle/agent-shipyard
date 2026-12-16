import "./backgrounds-tab.js";
import "./canvas-tab.js";
import "./themes-tab.js";

import { LitElement, css, html, type PropertyValues, type TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";
import {
	STARTER_CANVAS_SCRIPT_TS,
	extractCanvasParameters,
	resolveCanvasParamValues,
	type CanvasParameterEntry
} from "../canvas-parameters.js";
import { validateCanvasScript, type CanvasScriptDiagnostic } from "../canvas-worker-source.js";
import { themeStudioBaseStyles } from "../styles/studio-styles.js";
import { formatByteLimit, formatBytes } from "../theme-api.js";
import {
	CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT,
	THEME_COMMITTED_EVENT,
	applyTheme,
	getCurrentTheme,
	getThemeApiClient,
	hasCommittedTheme,
	persistCachedTheme,
	type CanvasScriptExternalUpdateDetail
} from "../theme-engine.js";
import type {
	BackgroundAssetItem,
	CanvasExternalEditor,
	CanvasParamValues,
	CanvasScriptItem,
	ThemeApiClient,
	ThemeBackgroundMode,
	ThemeItem,
	UpsertThemePayload
} from "../types.js";
import { CANVAS_ERROR_EVENT, CANVAS_PARAMETERS_EVENT } from "./canvas-backdrop.js";
import type { CanvasParamsChangeDetail } from "./canvas-params-form.js";
import type { CanvasDraftState } from "./canvas-tab.js";
import type { CodeEditorValueChangeDetail } from "./code-editor.js";
import type { ThemeDraftState } from "./themes-tab.js";

export type ThemesStudioTab = "themes" | "backgrounds" | "canvas";

export interface PreviewCanvasScriptDetail {
	source: string | null;
	params?: CanvasParamValues;
	saveCommitted?: boolean;
	committedTheme?: ThemeItem;
}

export interface ExternalEditorRequest {
	editor: CanvasExternalEditor;
	scriptId: string | null;
	name: string;
	description: string;
	sourceTs: string;
	isSystem: boolean;
}

export type ExternalEditorHandler = (request: ExternalEditorRequest) => void | Promise<void>;

const DEFAULT_CANVAS_SCRIPT_SLUG = "constellation-mesh";
export const DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES = 5 * 1024 * 1024;

export class ThemeStudio extends LitElement {
	static properties = {
		tab: { type: String },
		apiClient: { attribute: false },
		maxBackgroundUploadBytes: { type: Number },
		externalEditorHandler: { attribute: false },
		externalEditorLabel: { type: String },
		localEditorSupported: { state: true },
		themes: { state: true },
		backgrounds: { state: true },
		scripts: { state: true },
		themeDraft: { state: true },
		canvasDraft: { state: true },
		extractedParams: { state: true },
		previewParams: { state: true },
		livePreviewScript: { state: true },
		syntaxDiagnostic: { state: true },
		canvasError: { state: true },
		busy: { state: true },
		feedback: { state: true },
		isError: { state: true },
		committedActiveTheme: { state: true },
		hasDraftPreview: { state: true }
	};

	public tab: ThemesStudioTab = "themes";
	public apiClient: ThemeApiClient | null = null;
	public maxBackgroundUploadBytes = DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES;
	public externalEditorHandler: ExternalEditorHandler | null = null;
	public externalEditorLabel = "Open in";

	protected localEditorSupported = false;
	protected themes: ThemeItem[] = [];
	protected backgrounds: BackgroundAssetItem[] = [];
	protected scripts: CanvasScriptItem[] = [];
	protected themeDraft: ThemeDraftState = {
		editingThemeId: null,
		name: "",
		baseMode: "dark",
		tokens: {},
		backgroundMode: "none",
		backgroundImageId: null,
		canvasScriptId: null,
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14,
		isSystem: false
	};
	protected canvasDraft: CanvasDraftState = {
		editingScriptId: null,
		name: "",
		description: "",
		sourceTs: STARTER_CANVAS_SCRIPT_TS,
		isSystem: false
	};
	protected extractedParams: CanvasParameterEntry[] = extractCanvasParameters(STARTER_CANVAS_SCRIPT_TS) ?? [];
	protected previewParams: CanvasParamValues = {};
	protected livePreviewScript = false;
	protected syntaxDiagnostic: CanvasScriptDiagnostic | null = null;
	protected canvasError: string | null = null;
	protected busy = false;
	protected feedback = "";
	protected isError = false;
	protected committedActiveTheme: ThemeItem | null = getCurrentTheme();
	protected hasDraftPreview = false;

	protected loadSequence = 0;
	protected scriptParamsCache = new Map<string, CanvasParameterEntry[]>();

	protected get client(): ThemeApiClient {
		return this.apiClient ?? getThemeApiClient();
	}

	override connectedCallback(): void {
		super.connectedCallback();
		window.addEventListener(CANVAS_ERROR_EVENT, this.handleCanvasError);
		window.addEventListener(CANVAS_PARAMETERS_EVENT, this.handleCanvasParameters);
		window.addEventListener(THEME_COMMITTED_EVENT, this.handleThemeCommitted);
		window.addEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, this.handleExternalScriptUpdate);
		void this.load();
		void this.detectLocalEditorSupport();
	}

	override disconnectedCallback(): void {
		super.disconnectedCallback();
		window.removeEventListener(CANVAS_ERROR_EVENT, this.handleCanvasError);
		window.removeEventListener(CANVAS_PARAMETERS_EVENT, this.handleCanvasParameters);
		window.removeEventListener(THEME_COMMITTED_EVENT, this.handleThemeCommitted);
		window.removeEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, this.handleExternalScriptUpdate);
		const hadLivePreview = this.livePreviewScript;
		const hadDraftPreview = this.hasDraftPreview;
		this.livePreviewScript = false;
		this.hasDraftPreview = false;
		if (hadLivePreview) {
			this.emitPreviewScript(null, false, this.committedActiveTheme ?? undefined);
		}
		if ((hadLivePreview || hadDraftPreview) && this.committedActiveTheme) {
			const isCommitted = hasCommittedTheme();
			applyTheme(this.committedActiveTheme, {
				persistCache: false,
				isPreview: !isCommitted,
				fromCache: !isCommitted
			});
		}
	}

	protected override updated(changedProperties: PropertyValues<this>): void {
		if (changedProperties.has("tab") && this.tab !== "canvas" && this.livePreviewScript) {
			this.stopLivePreview(false);
		}
	}

	public async reload(): Promise<void> {
		await this.load();
	}

	public applyExternalScriptUpdate(scriptId: string, sourceTs: string): void {
		this.scripts = this.scripts.map((s) => (s.id === scriptId ? { ...s, sourceTs } : s));
		if (this.canvasDraft.editingScriptId === scriptId) {
			this.updateScriptSource(sourceTs);
		}
		if (this.committedActiveTheme?.canvasScriptId === scriptId) {
			const updated = { ...this.committedActiveTheme, canvasScriptSource: sourceTs };
			this.committedActiveTheme = updated;
			if (!this.livePreviewScript && !this.hasDraftPreview) {
				applyTheme(updated);
			}
		}
	}

	protected handleExternalScriptUpdate = (event: Event): void => {
		const detail = (event as CustomEvent<CanvasScriptExternalUpdateDetail>).detail;
		if (detail?.scriptId) {
			this.applyExternalScriptUpdate(detail.scriptId, detail.sourceTs);
		}
	};

	protected async detectLocalEditorSupport(): Promise<void> {
		try {
			this.localEditorSupported = (await this.client.getExternalEditorSupport?.()) === true;
		} catch {
			this.localEditorSupported = false;
		}
	}

	protected handleCanvasError = (event: CustomEvent<{ error: string | null }>): void => {
		this.canvasError = event.detail?.error ?? null;
	};

	protected getScriptParameters(sourceTs: string): CanvasParameterEntry[] {
		const cached = this.scriptParamsCache.get(sourceTs);
		if (cached !== undefined) {
			return cached;
		}
		const extracted = extractCanvasParameters(sourceTs);
		if (extracted !== null) {
			if (this.scriptParamsCache.size >= 32) {
				this.scriptParamsCache.clear();
			}
			this.scriptParamsCache.set(sourceTs, extracted);
			return extracted;
		}
		return [];
	}

	protected handleCanvasParameters = (
		event: CustomEvent<{ source: string; parameters: CanvasParameterEntry[] }>
	): void => {
		if (!event.detail?.source || !Array.isArray(event.detail.parameters)) {
			return;
		}
		this.scriptParamsCache.set(event.detail.source, event.detail.parameters);
		if (event.detail.source === this.canvasDraft.sourceTs) {
			this.extractedParams = event.detail.parameters;
		}
		this.requestUpdate();
	};

	protected handleThemeCommitted = (event: Event): void => {
		const active = (event as CustomEvent<ThemeItem>).detail;
		if (!active) {
			return;
		}
		this.loadSequence++;
		this.committedActiveTheme = active;
		if (!this.livePreviewScript) {
			this.hasDraftPreview = false;
		}
		const hasMatch = this.themes.some((t) => t.id === active.id);
		if (hasMatch) {
			this.themes = this.themes.map((t) =>
				t.id === active.id ? { ...t, ...active, isActive: true } : { ...t, isActive: false }
			);
		} else {
			void this.load({ preserveCommittedActive: true });
		}
		if (!this.hasDraftPreview && this.themeDraft.editingThemeId === active.id) {
			this.syncEditingThemeFields(active);
		}
	};

	protected stopLivePreview(saveCommitted = false): void {
		if (!this.livePreviewScript) {
			return;
		}
		this.livePreviewScript = false;
		this.emitPreviewScript(
			null,
			saveCommitted,
			saveCommitted ? undefined : (this.committedActiveTheme ?? undefined)
		);
	}

	protected hydrateTheme(theme: ThemeItem, scripts: readonly CanvasScriptItem[]): ThemeItem {
		const script = theme.canvasScriptId ? scripts.find((s) => s.id === theme.canvasScriptId) : undefined;
		return {
			...theme,
			canvasScriptName: theme.canvasScriptName ?? script?.name ?? null,
			canvasScriptSource: theme.canvasScriptSource ?? script?.sourceTs ?? null
		};
	}

	protected syncEditingThemeFields(theme: ThemeItem): void {
		this.themeDraft = {
			editingThemeId: theme.id,
			name: theme.name,
			baseMode: theme.baseMode,
			tokens: { ...theme.tokens },
			backgroundMode: theme.backgroundMode,
			backgroundImageId: theme.backgroundImageId,
			canvasScriptId: theme.canvasScriptId,
			canvasScriptParams: { ...(theme.canvasScriptParams ?? {}) },
			backgroundOpacity: theme.backgroundOpacity,
			backgroundBlurPx: theme.backgroundBlurPx,
			surfaceOpacity: theme.surfaceOpacity,
			surfaceBlurPx: theme.surfaceBlurPx,
			isSystem: theme.isSystem
		};
	}

	protected activeThemeChangedFrom(current: ThemeItem | null, next: ThemeItem): boolean {
		if (!current) {
			return true;
		}
		return (
			current.id !== next.id ||
			current.backgroundMode !== next.backgroundMode ||
			current.backgroundImageId !== next.backgroundImageId ||
			current.canvasScriptId !== next.canvasScriptId ||
			current.canvasScriptSource !== next.canvasScriptSource ||
			JSON.stringify(current.canvasScriptParams ?? {}) !== JSON.stringify(next.canvasScriptParams ?? {}) ||
			current.backgroundOpacity !== next.backgroundOpacity ||
			current.backgroundBlurPx !== next.backgroundBlurPx ||
			current.surfaceOpacity !== next.surfaceOpacity ||
			current.surfaceBlurPx !== next.surfaceBlurPx ||
			current.baseMode !== next.baseMode ||
			(next.updatedAt !== undefined && current.updatedAt !== next.updatedAt)
		);
	}

	protected emitPreviewScript(
		source: string | null,
		saveCommitted = false,
		committedTheme?: ThemeItem,
		params?: CanvasParamValues
	): void {
		const detail: PreviewCanvasScriptDetail = { source, saveCommitted };
		if (committedTheme !== undefined) {
			detail.committedTheme = committedTheme;
		}
		if (params !== undefined) {
			detail.params = params;
		}
		this.dispatchEvent(
			new CustomEvent<PreviewCanvasScriptDetail>("preview-canvas-script", {
				detail,
				bubbles: true,
				composed: true
			})
		);
	}

	protected async load(options?: { preserveCommittedActive?: boolean }): Promise<void> {
		const seq = ++this.loadSequence;
		try {
			const [themes, backgrounds, scripts] = await Promise.all([
				this.client.getThemes(),
				this.client.getBackgrounds(),
				this.client.getCanvasScripts()
			]);
			if (seq !== this.loadSequence) {
				return;
			}

			const committed = options?.preserveCommittedActive ? this.committedActiveTheme : null;
			this.themes = committed
				? themes.map((t) =>
						t.id === committed.id ? { ...t, ...committed, isActive: true } : { ...t, isActive: false }
					)
				: themes;
			this.backgrounds = backgrounds;
			this.scripts = scripts;

			const active = this.themes.find((t) => t.isActive) ?? this.themes[0] ?? null;
			const hydratedActive = active ? this.hydrateTheme(active, scripts) : null;
			if (!options?.preserveCommittedActive && hydratedActive) {
				this.committedActiveTheme = hydratedActive;
				if (this.livePreviewScript) {
					this.emitPreviewScript(this.canvasDraft.sourceTs, false, hydratedActive, this.previewParams);
				} else if (!this.hasDraftPreview && !hasCommittedTheme()) {
					const current = getCurrentTheme();
					if (this.activeThemeChangedFrom(current, hydratedActive)) {
						applyTheme(hydratedActive);
					}
				}
			}

			if (!this.themeDraft.editingThemeId && active) {
				this.selectTheme(active);
			} else if (!this.hasDraftPreview && this.themeDraft.editingThemeId) {
				const refreshed = this.themes.find((t) => t.id === this.themeDraft.editingThemeId);
				if (refreshed) {
					this.syncEditingThemeFields(refreshed);
				}
			}

			if (!this.canvasDraft.editingScriptId && scripts.length > 0) {
				const activeScript = active?.canvasScriptId
					? scripts.find((s) => s.id === active.canvasScriptId)
					: undefined;
				const initialScript = activeScript ?? this.getDefaultCanvasScript();
				if (initialScript) {
					this.selectScript(initialScript);
				}
			}
		} catch (error) {
			if (seq === this.loadSequence) {
				this.showMsg(error instanceof Error ? error.message : "Failed to load theme data.", true);
			}
		}
	}

	protected getDefaultCanvasScript(): CanvasScriptItem | null {
		return this.scripts.find((s) => s.slug === DEFAULT_CANVAS_SCRIPT_SLUG) ?? this.scripts[0] ?? null;
	}

	protected showMsg(message: string, isError = false): void {
		this.feedback = message;
		this.isError = isError;
	}

	protected restoreCommittedActiveTheme(): void {
		if (!this.hasDraftPreview) {
			return;
		}
		this.hasDraftPreview = false;
		if (!this.livePreviewScript && this.committedActiveTheme) {
			const isCommitted = hasCommittedTheme();
			applyTheme(this.committedActiveTheme, {
				persistCache: false,
				isPreview: !isCommitted,
				fromCache: !isCommitted
			});
		}
	}

	protected selectTheme(theme: ThemeItem): void {
		this.restoreCommittedActiveTheme();
		this.syncEditingThemeFields(theme);
	}

	protected buildThemePayload(): UpsertThemePayload {
		const d = this.themeDraft;
		return {
			name: d.name.trim() || "Custom Theme",
			baseMode: d.baseMode,
			tokens: d.tokens,
			backgroundMode: d.backgroundMode,
			backgroundImageId: d.backgroundImageId,
			canvasScriptId: d.canvasScriptId,
			canvasScriptParams: d.backgroundMode === "canvas" ? { ...d.canvasScriptParams } : {},
			backgroundOpacity: d.backgroundOpacity,
			backgroundBlurPx: d.backgroundBlurPx,
			surfaceOpacity: d.surfaceOpacity,
			surfaceBlurPx: d.surfaceBlurPx
		};
	}

	protected previewDraftThemeLocally(): void {
		this.stopLivePreview(true);
		this.hasDraftPreview = true;
		const d = this.themeDraft;
		const script = this.scripts.find((s) => s.id === d.canvasScriptId);
		const img = this.backgrounds.find((b) => b.id === d.backgroundImageId);
		const existingTheme = d.editingThemeId ? this.themes.find((t) => t.id === d.editingThemeId) : undefined;
		const fallbackImageUrl =
			existingTheme?.backgroundImageId === d.backgroundImageId ? existingTheme.backgroundImageUrl : null;
		applyTheme(
			{
				id: d.editingThemeId ?? "preview",
				name: d.name,
				slug: "preview",
				baseMode: d.baseMode,
				isSystem: d.isSystem,
				isActive: true,
				tokens: d.tokens,
				backgroundMode: d.backgroundMode,
				backgroundImageId: d.backgroundImageId,
				backgroundImageUrl:
					img?.url ?? fallbackImageUrl ?? (d.backgroundImageId ? `/api/themes/backgrounds/${d.backgroundImageId}` : null),
				canvasScriptId: d.canvasScriptId,
				canvasScriptName: script?.name ?? null,
				canvasScriptSource: script?.sourceTs ?? null,
				canvasScriptParams: d.backgroundMode === "canvas" ? { ...d.canvasScriptParams } : {},
				backgroundOpacity: d.backgroundOpacity,
				backgroundBlurPx: d.backgroundBlurPx,
				surfaceOpacity: d.surfaceOpacity,
				surfaceBlurPx: d.surfaceBlurPx
			},
			{ persistCache: false, isPreview: true }
		);
	}

	protected async saveTheme(activateAfter: boolean): Promise<void> {
		if (this.busy) {
			return;
		}
		this.busy = true;
		try {
			const payload = this.buildThemePayload();
			let saved: ThemeItem;
			if (this.themeDraft.editingThemeId) {
				saved = await this.client.updateTheme(this.themeDraft.editingThemeId, payload);
			} else {
				saved = await this.client.createTheme(payload);
				this.themeDraft = { ...this.themeDraft, editingThemeId: saved.id };
			}

			if (activateAfter || saved.isActive) {
				const active = await this.client.activateTheme(saved.id);
				this.stopLivePreview(true);
				this.committedActiveTheme = active;
				this.hasDraftPreview = false;
				this.themes = this.themes.some((t) => t.id === active.id)
					? this.themes.map((t) =>
							t.id === active.id ? { ...t, ...active, isActive: true } : { ...t, isActive: false }
						)
					: this.themes;
				applyTheme(active);
				await this.load({ preserveCommittedActive: true });
			} else {
				this.restoreCommittedActiveTheme();
				await this.load();
			}

			this.showMsg(activateAfter ? `Saved and activated "${saved.name}".` : `Saved "${saved.name}".`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to save theme.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async applyBackdropToActiveTheme(
		backgroundMode: ThemeBackgroundMode,
		backgroundImageId: string | null | undefined,
		canvasScriptId: string | null | undefined,
		canvasScriptParams?: CanvasParamValues
	): Promise<ThemeItem> {
		const target =
			(this.committedActiveTheme
				? (this.themes.find((t) => t.id === this.committedActiveTheme!.id) ?? this.committedActiveTheme)
				: null) ??
			this.themes.find((t) => t.isActive) ??
			(await this.client.getActiveTheme());
		const nextScriptId = canvasScriptId !== undefined ? canvasScriptId : target.canvasScriptId;
		const nextScriptParams =
			canvasScriptParams !== undefined
				? canvasScriptParams
				: nextScriptId === target.canvasScriptId
					? (target.canvasScriptParams ?? {})
					: {};
		const payload: UpsertThemePayload = {
			name: target.name,
			baseMode: target.baseMode,
			tokens: target.tokens,
			backgroundMode,
			backgroundImageId: backgroundImageId !== undefined ? backgroundImageId : target.backgroundImageId,
			canvasScriptId: nextScriptId,
			canvasScriptParams: backgroundMode === "canvas" ? nextScriptParams : {},
			backgroundOpacity: target.backgroundOpacity,
			backgroundBlurPx: target.backgroundBlurPx,
			surfaceOpacity: target.surfaceOpacity,
			surfaceBlurPx: target.surfaceBlurPx
		};
		await this.client.updateTheme(target.id, payload);
		const active = await this.client.activateTheme(target.id);
		this.stopLivePreview(true);
		this.committedActiveTheme = active;
		this.hasDraftPreview = false;
		this.themes = this.themes.map((t) =>
			t.id === active.id ? { ...t, ...active, isActive: true } : { ...t, isActive: false }
		);
		if (this.themeDraft.editingThemeId === active.id) {
			this.syncEditingThemeFields(active);
		}
		applyTheme(active);
		await this.load({ preserveCommittedActive: true });
		return active;
	}

	protected async activateThemeById(id: string): Promise<void> {
		if (this.busy) {
			return;
		}
		this.busy = true;
		try {
			const active = await this.client.activateTheme(id);
			this.stopLivePreview(true);
			this.committedActiveTheme = active;
			this.hasDraftPreview = false;
			this.themes = this.themes.map((t) =>
				t.id === active.id ? { ...t, ...active, isActive: true } : { ...t, isActive: false }
			);
			applyTheme(active);
			await this.load({ preserveCommittedActive: true });
			this.selectTheme(active);
			this.showMsg(`Activated theme "${active.name}".`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to activate theme.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async deleteSelectedTheme(): Promise<void> {
		const id = this.themeDraft.editingThemeId;
		if (this.busy || !id || this.themeDraft.isSystem) {
			return;
		}
		if (typeof window !== "undefined" && typeof window.confirm === "function") {
			if (!window.confirm(`Delete theme "${this.themeDraft.name}"?`)) {
				return;
			}
		}
		this.busy = true;
		try {
			await this.client.deleteTheme(id);
			this.themeDraft = { ...this.themeDraft, editingThemeId: null };
			this.stopLivePreview(true);
			this.hasDraftPreview = false;
			const active = await this.client.getActiveTheme();
			this.committedActiveTheme = active;
			applyTheme(active);
			await this.load({ preserveCommittedActive: true });
			this.showMsg("Theme deleted.");
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete theme.", true);
		} finally {
			this.busy = false;
		}
	}

	protected handleThemeDraftChange(event: CustomEvent<{ field: keyof ThemeDraftState; value: unknown }>): void {
		const { field, value } = event.detail;
		const next = { ...this.themeDraft, [field]: value };
		if (field === "backgroundMode") {
			if (value === "canvas" && !next.canvasScriptId && this.scripts.length > 0) {
				next.canvasScriptId = this.getDefaultCanvasScript()?.id ?? null;
			}
			if (value === "image" && !next.backgroundImageId && this.backgrounds.length > 0) {
				next.backgroundImageId = this.backgrounds[0]?.id ?? null;
			}
		} else if (field === "canvasScriptId" && value !== this.themeDraft.canvasScriptId) {
			next.canvasScriptParams = {};
		}
		this.themeDraft = next;
		if (field !== "name") {
			this.previewDraftThemeLocally();
		}
	}

	protected handleThemeTokenChange(event: CustomEvent<{ key: string; value: string }>): void {
		const { key, value } = event.detail;
		this.themeDraft = {
			...this.themeDraft,
			tokens: { ...this.themeDraft.tokens, [key]: value }
		};
		this.previewDraftThemeLocally();
	}

	protected handleThemeCanvasParamsChange(event: CustomEvent<CanvasParamsChangeDetail>): void {
		this.themeDraft = {
			...this.themeDraft,
			canvasScriptParams: { ...event.detail.values }
		};
		this.previewDraftThemeLocally();
	}

	protected handleThemeClone(): void {
		this.themeDraft = {
			...this.themeDraft,
			editingThemeId: null,
			name: `${this.themeDraft.name || "Custom"} Copy`,
			isSystem: false
		};
		this.showMsg("Editing a new custom theme copy. Select Save to store it.");
	}

	protected async handleBackgroundUpload(event: CustomEvent<{ file: File }>): Promise<void> {
		const { file } = event.detail;
		if (file.size > this.maxBackgroundUploadBytes) {
			const maxLabel = formatByteLimit(this.maxBackgroundUploadBytes);
			this.showMsg(`Image "${file.name}" exceeds the ${maxLabel} upload limit.`, true);
			return;
		}
		this.busy = true;
		try {
			const uploaded = await this.client.uploadBackground(file);
			this.backgrounds = [uploaded, ...this.backgrounds];
			this.showMsg(`Uploaded "${uploaded.fileName}" (${formatBytes(uploaded.sizeBytes)}).`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to upload image.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async handleBackgroundUse(event: CustomEvent<{ id: string }>): Promise<void> {
		if (this.busy) {
			return;
		}
		this.busy = true;
		try {
			const active = await this.applyBackdropToActiveTheme("image", event.detail.id, undefined);
			this.showMsg(`Applied background image to "${active.name}".`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to apply background image.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async handleBackgroundDelete(event: CustomEvent<{ id: string }>): Promise<void> {
		if (this.busy) {
			return;
		}
		const asset = this.backgrounds.find((b) => b.id === event.detail.id);
		if (!asset) {
			return;
		}
		if (typeof window !== "undefined" && typeof window.confirm === "function") {
			if (!window.confirm(`Delete uploaded image "${asset.fileName}"?`)) {
				return;
			}
		}
		this.busy = true;
		try {
			await this.client.deleteBackground(asset.id);
			if (this.themeDraft.backgroundImageId === asset.id) {
				this.themeDraft = {
					...this.themeDraft,
					backgroundImageId: null,
					backgroundMode: this.themeDraft.backgroundMode === "image" ? "none" : this.themeDraft.backgroundMode
				};
			}
			this.stopLivePreview(true);
			this.hasDraftPreview = false;
			const active = await this.client.getActiveTheme();
			this.committedActiveTheme = active;
			applyTheme(active);
			await this.load({ preserveCommittedActive: true });
			this.showMsg(`Deleted "${asset.fileName}".`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete image.", true);
		} finally {
			this.busy = false;
		}
	}

	protected selectScript(script: CanvasScriptItem): void {
		this.canvasDraft = {
			editingScriptId: script.id,
			name: script.name,
			description: script.description,
			sourceTs: script.sourceTs,
			isSystem: script.isSystem
		};
		const validation = validateCanvasScript(script.sourceTs);
		this.syntaxDiagnostic = validation.ok ? null : validation;
		const extracted = this.getScriptParameters(script.sourceTs);
		this.extractedParams = extracted;
		const activeTheme = this.committedActiveTheme ?? this.themes.find((t) => t.isActive) ?? null;
		this.previewParams =
			activeTheme?.canvasScriptId === script.id
				? resolveCanvasParamValues(extracted, activeTheme.canvasScriptParams)
				: resolveCanvasParamValues(extracted, {});
		this.canvasError = null;
		if (this.livePreviewScript) {
			this.emitPreviewScript(script.sourceTs, false, undefined, this.previewParams);
		}
	}

	protected handleNewScript(): void {
		this.canvasDraft = {
			editingScriptId: null,
			name: "My Canvas Animation",
			description: "Custom TypeScript background script",
			sourceTs: STARTER_CANVAS_SCRIPT_TS,
			isSystem: false
		};
		this.syntaxDiagnostic = null;
		this.extractedParams = extractCanvasParameters(STARTER_CANVAS_SCRIPT_TS) ?? [];
		this.previewParams = resolveCanvasParamValues(this.extractedParams, {});
		this.canvasError = null;
		if (this.livePreviewScript) {
			this.emitPreviewScript(STARTER_CANVAS_SCRIPT_TS, false, undefined, this.previewParams);
		}
	}

	protected updateScriptSource(sourceTs: string): void {
		this.canvasDraft = { ...this.canvasDraft, sourceTs };
		const validation = validateCanvasScript(sourceTs);
		this.syntaxDiagnostic = validation.ok ? null : validation;
		if (validation.ok) {
			const extracted = extractCanvasParameters(sourceTs);
			if (extracted !== null) {
				this.extractedParams = extracted;
				this.previewParams = resolveCanvasParamValues(extracted, this.previewParams);
			}
		}
		if (this.livePreviewScript && validation.ok) {
			this.emitPreviewScript(sourceTs, false, undefined, this.previewParams);
		}
	}

	protected handleToggleLivePreview(): void {
		this.livePreviewScript = !this.livePreviewScript;
		if (this.livePreviewScript) {
			this.hasDraftPreview = false;
			this.emitPreviewScript(
				this.canvasDraft.sourceTs,
				false,
				this.committedActiveTheme ?? undefined,
				this.previewParams
			);
		} else {
			this.emitPreviewScript(null, false, this.committedActiveTheme ?? undefined);
		}
	}

	protected async saveScript(applyToActiveTheme: boolean): Promise<void> {
		if (this.busy) {
			return;
		}
		if (!this.canvasDraft.name.trim()) {
			this.showMsg("Enter a script name before saving.", true);
			return;
		}
		const validation = validateCanvasScript(this.canvasDraft.sourceTs);
		if (!validation.ok) {
			this.syntaxDiagnostic = validation;
			this.showMsg(`Fix TypeScript syntax error before saving: ${validation.message}`, true);
			return;
		}

		this.busy = true;
		try {
			let saved: CanvasScriptItem;
			if (this.canvasDraft.editingScriptId) {
				saved = await this.client.updateCanvasScript(this.canvasDraft.editingScriptId, {
					name: this.canvasDraft.name.trim(),
					description: this.canvasDraft.description.trim(),
					sourceTs: this.canvasDraft.sourceTs
				});
				this.scripts = this.scripts.map((s) => (s.id === saved.id ? saved : s));
			} else {
				saved = await this.client.createCanvasScript({
					name: this.canvasDraft.name.trim(),
					description: this.canvasDraft.description.trim(),
					sourceTs: this.canvasDraft.sourceTs
				});
				this.canvasDraft = { ...this.canvasDraft, editingScriptId: saved.id };
				this.scripts = [...this.scripts, saved];
			}

			if (applyToActiveTheme) {
				const resolvedParams = resolveCanvasParamValues(this.extractedParams, this.previewParams);
				const active = await this.applyBackdropToActiveTheme("canvas", undefined, saved.id, resolvedParams);
				this.showMsg(`Saved "${saved.name}" and set it as the backdrop on "${active.name}".`);
			} else {
				await this.load({ preserveCommittedActive: this.livePreviewScript });
				const active = await this.client.getActiveTheme();
				this.committedActiveTheme = active;
				if (this.livePreviewScript) {
					persistCachedTheme(active);
					this.emitPreviewScript(this.canvasDraft.sourceTs, false, active, this.previewParams);
				} else if (this.hasDraftPreview) {
					this.previewDraftThemeLocally();
				} else {
					applyTheme(active);
				}
				this.showMsg(`Saved TypeScript script "${saved.name}".`);
			}
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to save canvas script.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async handleScriptUpload(event: CustomEvent<{ file: File }>): Promise<void> {
		this.busy = true;
		try {
			const created = await this.client.uploadCanvasScriptFile(event.detail.file);
			await this.load();
			this.selectScript(created);
			this.showMsg(`Uploaded TypeScript script "${created.name}".`);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to upload script file.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async handleDeleteSelectedScript(): Promise<void> {
		const id = this.canvasDraft.editingScriptId;
		if (this.busy || !id || this.canvasDraft.isSystem) {
			return;
		}
		if (typeof window !== "undefined" && typeof window.confirm === "function") {
			if (!window.confirm(`Delete canvas script "${this.canvasDraft.name}"?`)) {
				return;
			}
		}
		this.busy = true;
		try {
			await this.client.deleteCanvasScript(id);
			this.canvasDraft = { ...this.canvasDraft, editingScriptId: null };
			if (this.themeDraft.canvasScriptId === id) {
				this.themeDraft = {
					...this.themeDraft,
					canvasScriptId: null,
					backgroundMode: this.themeDraft.backgroundMode === "canvas" ? "none" : this.themeDraft.backgroundMode
				};
			}
			this.stopLivePreview(true);
			this.hasDraftPreview = false;
			const active = await this.client.getActiveTheme();
			this.committedActiveTheme = active;
			applyTheme(active);
			await this.load({ preserveCommittedActive: true });
			this.showMsg("Canvas script deleted.");
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete script.", true);
		} finally {
			this.busy = false;
		}
	}

	protected async handleOpenExternalEditor(editor: CanvasExternalEditor): Promise<void> {
		const handler = this.externalEditorHandler;
		if (!handler) {
			await this.openScriptInLocalEditor(editor);
			return;
		}
		try {
			await handler({
				editor,
				scriptId: this.canvasDraft.editingScriptId,
				name: this.canvasDraft.name,
				description: this.canvasDraft.description,
				sourceTs: this.canvasDraft.sourceTs,
				isSystem: this.canvasDraft.isSystem
			});
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to open external editor.", true);
		}
	}

	protected async openScriptInLocalEditor(editor: CanvasExternalEditor): Promise<void> {
		const open = this.client.openCanvasScriptInEditor;
		const scriptId = this.canvasDraft.editingScriptId;
		if (!open || !scriptId) {
			this.showMsg("Save the script before you open it in an editor.", true);
			return;
		}
		try {
			const stored = this.scripts.find((script) => script.id === scriptId);
			if (!stored || stored.sourceTs !== this.canvasDraft.sourceTs) {
				await this.saveScript(false);
				if (this.scripts.find((script) => script.id === scriptId)?.sourceTs !== this.canvasDraft.sourceTs) {
					return;
				}
			}
			await open.call(this.client, scriptId, editor);
			this.showMsg(editor === "zed" ? "Opened in Zed. Saves in the editor update the backdrop live." : "Opened in VS Code. Saves in the editor update the backdrop live.");
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to open external editor.", true);
		}
	}

	protected handleTabClick(event: Event): void {
		const next = (event.currentTarget as HTMLElement).dataset.tab as ThemesStudioTab | undefined;
		if (!next) {
			return;
		}
		if (next !== "canvas" && this.livePreviewScript) {
			this.stopLivePreview(false);
		}
		this.tab = next;
		this.dispatchEvent(
			new CustomEvent<{ tab: ThemesStudioTab }>("tab-change", {
				detail: { tab: next },
				bubbles: true,
				composed: true
			})
		);
	}

	override render(): TemplateResult {
		const activeTheme = this.committedActiveTheme ?? this.themes.find((t) => t.isActive) ?? null;
		const activeCanvasScriptId = activeTheme?.backgroundMode === "canvas" ? activeTheme.canvasScriptId : null;
		const selectedThemeScript = this.scripts.find((s) => s.id === this.themeDraft.canvasScriptId);
		const selectedThemeScriptParams = selectedThemeScript ? this.getScriptParameters(selectedThemeScript.sourceTs) : [];

		return html`
			<main class="container">
				<div class="top-bar">
					<div class="title-group">
						<div class="overline">Appearance</div>
						<h1>Themes, Backgrounds &amp; Canvas</h1>
					</div>
					<div class="tabs" role="tablist" aria-label="Theme Studio sections">
						<button
							type="button"
							role="tab"
							aria-selected=${String(this.tab === "themes")}
							class=${classMap({ button: true, primary: this.tab === "themes" })}
							data-tab="themes"
							@click=${this.handleTabClick}
						>
							Design Tokens (${this.themes.length})
						</button>
						<button
							type="button"
							role="tab"
							aria-selected=${String(this.tab === "backgrounds")}
							class=${classMap({ button: true, primary: this.tab === "backgrounds" })}
							data-tab="backgrounds"
							@click=${this.handleTabClick}
						>
							Background Images (${this.backgrounds.length})
						</button>
						<button
							type="button"
							role="tab"
							aria-selected=${String(this.tab === "canvas")}
							class=${classMap({ button: true, primary: this.tab === "canvas" })}
							data-tab="canvas"
							@click=${this.handleTabClick}
						>
							Canvas TS Editor (${this.scripts.length})
						</button>
					</div>
				</div>

				${when(
					Boolean(this.feedback),
					() => html`
						<div class=${classMap({ feedback: true, error: this.isError })} role=${this.isError ? "alert" : "status"}>
							${this.feedback}
						</div>
					`
				)}

				${choose(this.tab, [
					[
						"themes",
						() => html`
							<theme-studio-themes-tab
								.themes=${this.themes}
								.backgrounds=${this.backgrounds}
								.scripts=${this.scripts}
								.draft=${this.themeDraft}
								.selectedScriptParams=${selectedThemeScriptParams}
								.hasDraftPreview=${this.hasDraftPreview}
								?busy=${this.busy}
								@theme-select=${(e: CustomEvent<{ id: string }>) => {
									const found = this.themes.find((t) => t.id === e.detail.id);
									if (found) this.selectTheme(found);
								}}
								@theme-activate=${(e: CustomEvent<{ id: string }>) => void this.activateThemeById(e.detail.id)}
								@theme-clone=${this.handleThemeClone}
								@theme-draft-change=${this.handleThemeDraftChange}
								@theme-token-change=${this.handleThemeTokenChange}
								@theme-canvas-params-change=${this.handleThemeCanvasParamsChange}
								@theme-save=${(e: CustomEvent<{ activate: boolean }>) => void this.saveTheme(e.detail.activate)}
								@theme-delete=${() => void this.deleteSelectedTheme()}
							></theme-studio-themes-tab>
						`
					],
					[
						"backgrounds",
						() => html`
							<theme-studio-backgrounds-tab
								.backgrounds=${this.backgrounds}
								.maxUploadBytes=${this.maxBackgroundUploadBytes}
								?busy=${this.busy}
								@background-upload=${this.handleBackgroundUpload}
								@background-use=${this.handleBackgroundUse}
								@background-delete=${this.handleBackgroundDelete}
							></theme-studio-backgrounds-tab>
						`
					],
					[
						"canvas",
						() => html`
							<theme-studio-canvas-tab
								.scripts=${this.scripts}
								.activeCanvasScriptId=${activeCanvasScriptId}
								.draft=${this.canvasDraft}
								.extractedParams=${this.extractedParams}
								.previewParams=${this.previewParams}
								.livePreviewScript=${this.livePreviewScript}
								.syntaxDiagnostic=${this.syntaxDiagnostic}
								.runtimeError=${this.canvasError}
								.showExternalEditor=${Boolean(this.externalEditorHandler) || this.localEditorSupported}
								.externalEditorLabel=${this.externalEditorLabel}
								?busy=${this.busy}
								@script-select=${(e: CustomEvent<{ id: string }>) => {
									const found = this.scripts.find((s) => s.id === e.detail.id);
									if (found) this.selectScript(found);
								}}
								@script-new=${this.handleNewScript}
								@script-upload=${this.handleScriptUpload}
								@script-draft-change=${(e: CustomEvent<{ field: "name" | "description"; value: string }>) => {
									this.canvasDraft = { ...this.canvasDraft, [e.detail.field]: e.detail.value };
								}}
								@script-source-change=${(e: CustomEvent<CodeEditorValueChangeDetail>) =>
									this.updateScriptSource(e.detail.value)}
								@script-preview-params-change=${(e: CustomEvent<CanvasParamsChangeDetail>) => {
									this.previewParams = { ...e.detail.values };
									if (this.livePreviewScript) {
										this.emitPreviewScript(this.canvasDraft.sourceTs, false, undefined, this.previewParams);
									}
								}}
								@script-toggle-preview=${this.handleToggleLivePreview}
								@script-save=${(e: CustomEvent<{ applyToActiveTheme: boolean }>) =>
									void this.saveScript(e.detail.applyToActiveTheme)}
								@script-delete=${() => void this.handleDeleteSelectedScript()}
								@script-open-external=${(e: CustomEvent<{ editor: CanvasExternalEditor }>) => void this.handleOpenExternalEditor(e.detail.editor)}
							>
								<slot name="canvas-editor-actions" slot="canvas-editor-actions"></slot>
							</theme-studio-canvas-tab>
						`
					]
				])}
			</main>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		css`
			:host {
				display: block;
				padding: 24px 20px 44px;
				color: var(--text-primary);
			}
			.container {
				max-width: 1220px;
				margin: 0 auto;
				display: flex;
				flex-direction: column;
				gap: 18px;
			}
			.top-bar {
				display: flex;
				align-items: flex-end;
				justify-content: space-between;
				gap: 16px;
				flex-wrap: wrap;
			}
			.overline {
				font-size: 11px;
				font-weight: 700;
				text-transform: uppercase;
				letter-spacing: 0.08em;
				color: var(--accent);
				margin-bottom: 4px;
			}
			.title-group h1 {
				font-size: 26px;
				line-height: 1.15;
				font-weight: 700;
			}
			.tabs {
				display: flex;
				gap: 8px;
				flex-wrap: wrap;
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-studio")) {
	customElements.define("theme-studio", ThemeStudio);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-studio": ThemeStudio;
	}
	interface HTMLElementEventMap {
		"tab-change": CustomEvent<{ tab: ThemesStudioTab }>;
		"preview-canvas-script": CustomEvent<PreviewCanvasScriptDetail>;
	}
}
