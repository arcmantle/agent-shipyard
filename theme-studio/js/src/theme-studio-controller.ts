import { backgroundModeUsesCanvas, backgroundModeUsesImage, normalizeBackgroundImageFit } from "./backgrounds.js";
import { CANVAS_ERROR_EVENT, CANVAS_PARAMETERS_EVENT } from "./canvas-backdrop-controller.js";
import {
	STARTER_CANVAS_SCRIPT_TS,
	extractCanvasParameters,
	resolveCanvasParamValues,
	type CanvasParameterEntry
} from "./canvas-parameters.js";
import { validateCanvasScript, type CanvasScriptDiagnostic } from "./canvas-worker-source.js";
import { formatByteLimit, formatBytes } from "./theme-api.js";
import {
	CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT,
	THEME_COMMITTED_EVENT,
	applyTheme,
	getCurrentTheme,
	getThemeApiClient,
	hasCommittedTheme,
	persistCachedTheme,
	type CanvasScriptExternalUpdateDetail
} from "./theme-engine.js";
import type {
	BackgroundAssetItem,
	CanvasExternalEditor,
	CanvasParamValues,
	CanvasScriptItem,
	ThemeApiClient,
	ThemeBackgroundImageCrop,
	ThemeBackgroundImageFit,
	ThemeBackgroundMode,
	ThemeBaseMode,
	ThemeItem,
	UpsertThemePayload
} from "./types.js";

export type ThemesStudioTab = "themes" | "backgrounds" | "canvas";

export interface ThemeDraftState {
	editingThemeId: string | null;
	name: string;
	baseMode: ThemeBaseMode;
	tokens: Record<string, string>;
	backgroundMode: ThemeBackgroundMode;
	backgroundImageId: string | null;
	backgroundImageFit: ThemeBackgroundImageFit;
	backgroundImageCrop: ThemeBackgroundImageCrop | null;
	canvasScriptId: string | null;
	canvasScriptParams: CanvasParamValues;
	backgroundOpacity: number;
	backgroundBlurPx: number;
	surfaceOpacity: number;
	surfaceBlurPx: number;
	isSystem: boolean;
}

export interface CanvasDraftState {
	editingScriptId: string | null;
	name: string;
	description: string;
	sourceTs: string;
	isSystem: boolean;
}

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

export interface ThemeStudioState {
	readonly tab: ThemesStudioTab;
	readonly themes: readonly ThemeItem[];
	readonly backgrounds: readonly BackgroundAssetItem[];
	readonly scripts: readonly CanvasScriptItem[];
	readonly themeDraft: ThemeDraftState;
	readonly canvasDraft: CanvasDraftState;
	readonly selectedThemeScriptParams: readonly CanvasParameterEntry[];
	readonly extractedParams: readonly CanvasParameterEntry[];
	readonly previewParams: CanvasParamValues;
	readonly livePreviewScript: boolean;
	readonly syntaxDiagnostic: CanvasScriptDiagnostic | null;
	readonly canvasError: string | null;
	readonly busy: boolean;
	readonly feedback: string;
	readonly isError: boolean;
	readonly committedActiveTheme: ThemeItem | null;
	readonly activeCanvasScriptId: string | null;
	readonly hasDraftPreview: boolean;
	readonly localEditorSupported: boolean;
	readonly showExternalEditor: boolean;
	readonly maxBackgroundUploadBytes: number;
}

export type ThemeStudioListener = (state: ThemeStudioState) => void;

export interface ThemeStudioControllerOptions {
	apiClient?: ThemeApiClient | null;
	initialTab?: ThemesStudioTab;
	maxBackgroundUploadBytes?: number;
	externalEditorHandler?: ExternalEditorHandler | null;
	onPreviewCanvasScript?: (detail: PreviewCanvasScriptDetail) => void;
	onTabChange?: (tab: ThemesStudioTab) => void;
	confirm?: (message: string) => boolean | Promise<boolean>;
}

const DEFAULT_CANVAS_SCRIPT_SLUG = "constellation-mesh";
export const DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES = 5 * 1024 * 1024;

function createInitialThemeDraft(): ThemeDraftState {
	return {
		editingThemeId: null,
		name: "",
		baseMode: "dark",
		tokens: {},
		backgroundMode: "none",
		backgroundImageId: null,
		backgroundImageFit: "cover",
		backgroundImageCrop: null,
		canvasScriptId: null,
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14,
		isSystem: false
	};
}

function createInitialCanvasDraft(): CanvasDraftState {
	return {
		editingScriptId: null,
		name: "",
		description: "",
		sourceTs: STARTER_CANVAS_SCRIPT_TS,
		isSystem: false
	};
}

export class ThemeStudioController {
	protected apiClient: ThemeApiClient | null;
	protected tab: ThemesStudioTab;
	protected maxBackgroundUploadBytes: number;
	protected externalEditorHandler: ExternalEditorHandler | null;
	protected readonly onPreviewCanvasScript?: (detail: PreviewCanvasScriptDetail) => void;
	protected readonly onTabChange?: (tab: ThemesStudioTab) => void;
	protected readonly confirmAction: (message: string) => boolean | Promise<boolean>;

	protected localEditorSupported = false;
	protected themes: ThemeItem[] = [];
	protected backgrounds: BackgroundAssetItem[] = [];
	protected scripts: CanvasScriptItem[] = [];
	protected themeDraft: ThemeDraftState = createInitialThemeDraft();
	protected canvasDraft: CanvasDraftState = createInitialCanvasDraft();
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
	protected connected = false;
	protected scriptParamsCache = new Map<string, CanvasParameterEntry[]>();
	protected readonly pendingScriptLoads = new Map<string, Promise<CanvasScriptItem | null>>();
	protected readonly listeners = new Set<ThemeStudioListener>();
	protected snapshot: ThemeStudioState;

	constructor(options: ThemeStudioControllerOptions = {}) {
		this.apiClient = options.apiClient ?? null;
		this.tab = options.initialTab ?? "themes";
		this.maxBackgroundUploadBytes = options.maxBackgroundUploadBytes ?? DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES;
		this.externalEditorHandler = options.externalEditorHandler ?? null;
		this.onPreviewCanvasScript = options.onPreviewCanvasScript;
		this.onTabChange = options.onTabChange;
		this.confirmAction = options.confirm ?? (() => true);
		this.snapshot = this.buildSnapshot();
	}

	protected get client(): ThemeApiClient {
		return this.apiClient ?? getThemeApiClient();
	}

	public getState(): ThemeStudioState {
		return this.snapshot;
	}

	public subscribe(listener: ThemeStudioListener): () => void {
		this.listeners.add(listener);
		return () => {
			this.listeners.delete(listener);
		};
	}

	protected notify(): void {
		this.snapshot = this.buildSnapshot();
		for (const listener of this.listeners) {
			listener(this.snapshot);
		}
	}

	protected buildSnapshot(): ThemeStudioState {
		const activeTheme = this.committedActiveTheme ?? this.themes.find((t) => t.isActive) ?? null;
		const activeCanvasScriptId = backgroundModeUsesCanvas(activeTheme?.backgroundMode)
			? (activeTheme?.canvasScriptId ?? null)
			: null;
		const selectedThemeScript = this.scripts.find((s) => s.id === this.themeDraft.canvasScriptId);
		const selectedThemeScriptParams = selectedThemeScript ? this.getScriptParameters(selectedThemeScript.sourceTs) : [];

		return {
			tab: this.tab,
			themes: this.themes,
			backgrounds: this.backgrounds,
			scripts: this.scripts,
			themeDraft: this.themeDraft,
			canvasDraft: this.canvasDraft,
			selectedThemeScriptParams,
			extractedParams: this.extractedParams,
			previewParams: this.previewParams,
			livePreviewScript: this.livePreviewScript,
			syntaxDiagnostic: this.syntaxDiagnostic,
			canvasError: this.canvasError,
			busy: this.busy,
			feedback: this.feedback,
			isError: this.isError,
			committedActiveTheme: this.committedActiveTheme,
			activeCanvasScriptId,
			hasDraftPreview: this.hasDraftPreview,
			localEditorSupported: this.localEditorSupported,
			showExternalEditor:
				Boolean(this.externalEditorHandler) ||
				(this.localEditorSupported && Boolean(this.canvasDraft.editingScriptId)),
			maxBackgroundUploadBytes: this.maxBackgroundUploadBytes
		};
	}

	public setApiClient(client: ThemeApiClient | null): void {
		this.apiClient = client;
	}

	public setExternalEditorHandler(handler: ExternalEditorHandler | null): void {
		if (this.externalEditorHandler === handler) {
			return;
		}
		this.externalEditorHandler = handler;
		this.notify();
	}

	public setMaxBackgroundUploadBytes(bytes: number): void {
		if (this.maxBackgroundUploadBytes === bytes) {
			return;
		}
		this.maxBackgroundUploadBytes = bytes;
		this.notify();
	}

	public connect(): void {
		if (this.connected) {
			return;
		}
		this.connected = true;
		if (typeof window !== "undefined") {
			window.addEventListener(CANVAS_ERROR_EVENT, this.handleCanvasErrorEvent);
			window.addEventListener(CANVAS_PARAMETERS_EVENT, this.handleCanvasParametersEvent);
			window.addEventListener(THEME_COMMITTED_EVENT, this.handleThemeCommittedEvent);
			window.addEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, this.handleExternalScriptUpdateEvent);
		}
		void this.load();
		void this.detectLocalEditorSupport();
	}

	public disconnect(): void {
		if (this.connected) {
			this.connected = false;
			if (typeof window !== "undefined") {
				window.removeEventListener(CANVAS_ERROR_EVENT, this.handleCanvasErrorEvent);
				window.removeEventListener(CANVAS_PARAMETERS_EVENT, this.handleCanvasParametersEvent);
				window.removeEventListener(THEME_COMMITTED_EVENT, this.handleThemeCommittedEvent);
				window.removeEventListener(CANVAS_SCRIPT_EXTERNAL_UPDATE_EVENT, this.handleExternalScriptUpdateEvent);
			}
		}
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
		if (hadLivePreview || hadDraftPreview) {
			this.notify();
		}
	}

	public async detectLocalEditorSupport(): Promise<boolean> {
		try {
			this.localEditorSupported = (await this.client.getExternalEditorSupport?.()) === true;
		} catch {
			this.localEditorSupported = false;
		}
		this.notify();
		return this.localEditorSupported;
	}

	public clearFeedback(): void {
		if (!this.feedback && !this.isError) {
			return;
		}
		this.feedback = "";
		this.isError = false;
		this.notify();
	}

	public setTab(next: ThemesStudioTab): void {
		if (next !== "canvas" && this.livePreviewScript) {
			this.stopLivePreview(false);
		}
		const changed = this.tab !== next;
		this.tab = next;
		this.notify();
		if (changed) {
			this.onTabChange?.(next);
		}
	}

	public selectTheme(idOrTheme: string | ThemeItem): void {
		const theme =
			typeof idOrTheme === "string" ? this.themes.find((t) => t.id === idOrTheme) : idOrTheme;
		if (!theme) {
			return;
		}
		this.applySelectTheme(theme);
		this.notify();
	}

	public updateThemeDraftField<K extends keyof ThemeDraftState>(field: K, value: ThemeDraftState[K]): void {
		const next: ThemeDraftState = { ...this.themeDraft, [field]: value };
		if (field === "backgroundMode") {
			const mode = value as ThemeBackgroundMode;
			if (backgroundModeUsesCanvas(mode) && !next.canvasScriptId && this.scripts.length > 0) {
				next.canvasScriptId = this.getDefaultCanvasScript()?.id ?? null;
			}
			if (backgroundModeUsesImage(mode) && !next.backgroundImageId && this.backgrounds.length > 0) {
				next.backgroundImageId = this.backgrounds[0]?.id ?? null;
			}
		} else if (field === "canvasScriptId" && value !== this.themeDraft.canvasScriptId) {
			next.canvasScriptParams = {};
		} else if (field === "backgroundImageId" && value !== this.themeDraft.backgroundImageId) {
			next.backgroundImageCrop = null;
		}
		this.themeDraft = next;
		if (field !== "name") {
			this.previewDraftThemeLocally();
		}
		if (next.canvasScriptId) {
			void this.ensureScriptSourceLoaded(next.canvasScriptId);
		}
		this.notify();
	}

	public updateThemeToken(key: string, value: string): void {
		this.themeDraft = {
			...this.themeDraft,
			tokens: { ...this.themeDraft.tokens, [key]: value }
		};
		this.previewDraftThemeLocally();
		this.notify();
	}

	public updateThemeCanvasParams(values: CanvasParamValues): void {
		this.themeDraft = {
			...this.themeDraft,
			canvasScriptParams: { ...values }
		};
		this.previewDraftThemeLocally();
		this.notify();
	}

	public cloneThemeDraft(): void {
		this.themeDraft = {
			...this.themeDraft,
			editingThemeId: null,
			name: `${this.themeDraft.name || "Custom"} Copy`,
			isSystem: false
		};
		this.showMsg("Editing a new custom theme copy. Select Save to store it.");
	}

	public async saveTheme(activateAfter: boolean): Promise<ThemeItem | null> {
		if (this.busy) {
			return null;
		}
		this.setBusy(true);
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
			return saved;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to save theme.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async activateTheme(id: string): Promise<ThemeItem | null> {
		if (this.busy) {
			return null;
		}
		this.setBusy(true);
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
			this.applySelectTheme(active);
			this.showMsg(`Activated theme "${active.name}".`);
			return active;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to activate theme.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async deleteSelectedTheme(): Promise<boolean> {
		const id = this.themeDraft.editingThemeId;
		if (this.busy || !id || this.themeDraft.isSystem) {
			return false;
		}
		if (!(await this.confirmAction(`Delete theme "${this.themeDraft.name}"?`))) {
			return false;
		}
		if (this.busy) {
			return false;
		}
		this.setBusy(true);
		try {
			await this.client.deleteTheme(id);
			if (this.themeDraft.editingThemeId === id) {
				this.themeDraft = { ...this.themeDraft, editingThemeId: null };
			}
			await this.refreshActiveThemeAfterDelete();
			this.showMsg("Theme deleted.");
			return true;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete theme.", true);
			return false;
		} finally {
			this.setBusy(false);
		}
	}

	public async uploadBackground(file: File): Promise<BackgroundAssetItem | null> {
		if (file.size > this.maxBackgroundUploadBytes) {
			const maxLabel = formatByteLimit(this.maxBackgroundUploadBytes);
			this.showMsg(`Image "${file.name}" exceeds the ${maxLabel} upload limit.`, true);
			return null;
		}
		if (this.busy) {
			return null;
		}
		this.setBusy(true);
		try {
			const uploaded = await this.client.uploadBackground(file);
			this.backgrounds = [uploaded, ...this.backgrounds];
			this.showMsg(`Uploaded "${uploaded.fileName}" (${formatBytes(uploaded.sizeBytes)}).`);
			return uploaded;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to upload image.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async useBackground(id: string): Promise<ThemeItem | null> {
		if (this.busy) {
			return null;
		}
		this.setBusy(true);
		try {
			const active = await this.applyBackdropToActiveTheme("image", id, undefined);
			this.showMsg(`Applied background image to "${active.name}".`);
			return active;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to apply background image.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async deleteBackground(id: string): Promise<boolean> {
		if (this.busy) {
			return false;
		}
		const asset = this.backgrounds.find((b) => b.id === id);
		if (!asset) {
			return false;
		}
		if (!(await this.confirmAction(`Delete uploaded image "${asset.fileName}"?`))) {
			return false;
		}
		if (this.busy) {
			return false;
		}
		this.setBusy(true);
		try {
			await this.client.deleteBackground(asset.id);
			if (this.themeDraft.backgroundImageId === asset.id) {
				const mode = this.themeDraft.backgroundMode;
				this.themeDraft = {
					...this.themeDraft,
					backgroundImageId: null,
					backgroundImageCrop: null,
					backgroundMode: mode === "image" ? "none" : mode === "image-canvas" ? "canvas" : mode
				};
			}
			await this.refreshActiveThemeAfterDelete();
			this.showMsg(`Deleted "${asset.fileName}".`);
			return true;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete image.", true);
			return false;
		} finally {
			this.setBusy(false);
		}
	}

	public selectScript(idOrScript: string | CanvasScriptItem): void {
		const script =
			typeof idOrScript === "string" ? this.scripts.find((s) => s.id === idOrScript) : idOrScript;
		if (!script) {
			return;
		}
		this.applySelectScript(script);
		this.notify();
	}

	public newScript(): void {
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
		this.notify();
	}

	public updateScriptDraftField(field: "name" | "description", value: string): void {
		this.canvasDraft = { ...this.canvasDraft, [field]: value };
		this.notify();
	}

	public updateScriptSource(sourceTs: string): void {
		this.applyScriptSource(sourceTs);
		this.notify();
	}

	protected applyScriptSource(sourceTs: string): void {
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

	public updateScriptPreviewParams(values: CanvasParamValues): void {
		this.previewParams = { ...values };
		if (this.livePreviewScript) {
			this.emitPreviewScript(this.canvasDraft.sourceTs, false, undefined, this.previewParams);
		}
		this.notify();
	}

	public toggleLivePreview(): void {
		this.setLivePreview(!this.livePreviewScript);
	}

	public setLivePreview(enabled: boolean): void {
		if (this.livePreviewScript === enabled) {
			return;
		}
		this.livePreviewScript = enabled;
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
		this.notify();
	}

	public async saveScript(applyToActiveTheme: boolean): Promise<CanvasScriptItem | null> {
		if (this.busy) {
			return null;
		}
		if (!this.canvasDraft.name.trim()) {
			this.showMsg("Enter a script name before saving.", true);
			return null;
		}
		const validation = validateCanvasScript(this.canvasDraft.sourceTs);
		if (!validation.ok) {
			this.syntaxDiagnostic = validation;
			this.showMsg(`Fix TypeScript syntax error before saving: ${validation.message}`, true);
			return null;
		}

		this.setBusy(true);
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
			return saved;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to save canvas script.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async uploadScriptFile(file: File): Promise<CanvasScriptItem | null> {
		if (this.busy) {
			return null;
		}
		this.setBusy(true);
		try {
			const created = await this.client.uploadCanvasScriptFile(file);
			await this.load();
			this.applySelectScript(created);
			this.showMsg(`Uploaded TypeScript script "${created.name}".`);
			return created;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to upload script file.", true);
			return null;
		} finally {
			this.setBusy(false);
		}
	}

	public async deleteSelectedScript(): Promise<boolean> {
		const id = this.canvasDraft.editingScriptId;
		if (this.busy || !id || this.canvasDraft.isSystem) {
			return false;
		}
		if (!(await this.confirmAction(`Delete canvas script "${this.canvasDraft.name}"?`))) {
			return false;
		}
		if (this.busy) {
			return false;
		}
		this.setBusy(true);
		try {
			await this.client.deleteCanvasScript(id);
			if (this.canvasDraft.editingScriptId === id) {
				this.canvasDraft = { ...this.canvasDraft, editingScriptId: null };
			}
			if (this.themeDraft.canvasScriptId === id) {
				const mode = this.themeDraft.backgroundMode;
				this.themeDraft = {
					...this.themeDraft,
					canvasScriptId: null,
					backgroundMode: mode === "canvas" ? "none" : mode === "image-canvas" ? "image" : mode
				};
			}
			await this.refreshActiveThemeAfterDelete();
			this.showMsg("Canvas script deleted.");
			return true;
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to delete script.", true);
			return false;
		} finally {
			this.setBusy(false);
		}
	}

	public async openExternalEditor(editor: CanvasExternalEditor): Promise<void> {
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

	public applyExternalScriptUpdate(scriptId: string, sourceTs: string): void {
		this.scripts = this.scripts.map((s) => (s.id === scriptId ? { ...s, sourceTs } : s));
		if (this.canvasDraft.editingScriptId === scriptId) {
			this.applyScriptSource(sourceTs);
		}
		if (this.committedActiveTheme?.canvasScriptId === scriptId) {
			const updated = { ...this.committedActiveTheme, canvasScriptSource: sourceTs };
			this.committedActiveTheme = updated;
			if (!this.livePreviewScript && !this.hasDraftPreview) {
				applyTheme(updated);
			}
		}
		this.notify();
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
			this.showMsg(
				editor === "zed"
					? "Opened in Zed. Saves in the editor update the backdrop live."
					: "Opened in VS Code. Saves in the editor update the backdrop live."
			);
		} catch (error) {
			this.showMsg(error instanceof Error ? error.message : "Failed to open external editor.", true);
		}
	}

	public getScriptParameters(sourceTs: string): CanvasParameterEntry[] {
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

	public async reload(): Promise<void> {
		await this.load();
	}

	public async load(options?: { preserveCommittedActive?: boolean }): Promise<void> {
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
			const previousSources = new Map<string, string>();
			for (const prev of this.scripts) {
				if (prev.sourceTs) {
					previousSources.set(prev.id, prev.sourceTs);
				}
			}
			const currentActive = getCurrentTheme();
			if (currentActive?.canvasScriptId && currentActive.canvasScriptSource) {
				previousSources.set(currentActive.canvasScriptId, currentActive.canvasScriptSource);
			}
			if (committed?.canvasScriptId && committed.canvasScriptSource) {
				previousSources.set(committed.canvasScriptId, committed.canvasScriptSource);
			}

			const mergedScripts = scripts.map((script) =>
				script.sourceTs
					? script
					: { ...script, sourceTs: previousSources.get(script.id) ?? "" }
			);

			this.themes = committed
				? themes.map((t) =>
						t.id === committed.id ? { ...t, ...committed, isActive: true } : { ...t, isActive: false }
					)
				: themes;
			this.backgrounds = backgrounds;
			this.scripts = mergedScripts;

			const active = this.themes.find((t) => t.isActive) ?? this.themes[0] ?? null;
			const hydratedActive = active ? this.hydrateTheme(active, mergedScripts) : null;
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
				this.applySelectTheme(active);
			} else if (!this.hasDraftPreview && this.themeDraft.editingThemeId) {
				const refreshed = this.themes.find((t) => t.id === this.themeDraft.editingThemeId);
				if (refreshed) {
					this.syncEditingThemeFields(refreshed);
					if (refreshed.canvasScriptId) {
						void this.ensureScriptSourceLoaded(refreshed.canvasScriptId);
					}
				}
			}

			if (!this.canvasDraft.editingScriptId && mergedScripts.length > 0) {
				const activeScript = active?.canvasScriptId
					? mergedScripts.find((s) => s.id === active.canvasScriptId)
					: undefined;
				const initialScript = activeScript ?? this.getDefaultCanvasScript();
				if (initialScript) {
					this.applySelectScript(initialScript);
				}
			}

			this.notify();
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
		this.notify();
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
			backgroundImageFit: normalizeBackgroundImageFit(theme.backgroundImageFit),
			backgroundImageCrop: theme.backgroundImageCrop ?? null,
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
			current.backgroundImageFit !== next.backgroundImageFit ||
			JSON.stringify(current.backgroundImageCrop ?? null) !== JSON.stringify(next.backgroundImageCrop ?? null) ||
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
		this.onPreviewCanvasScript?.(detail);
	}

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
		const nextImageId = backgroundImageId !== undefined ? backgroundImageId : target.backgroundImageId;
		// A theme that already layers both keeps the other layer.
		const nextMode = target.backgroundMode === "image-canvas" ? target.backgroundMode : backgroundMode;
		const payload: UpsertThemePayload = {
			name: target.name,
			baseMode: target.baseMode,
			tokens: target.tokens,
			backgroundMode: nextMode,
			backgroundImageId: nextImageId,
			backgroundImageFit: normalizeBackgroundImageFit(target.backgroundImageFit),
			backgroundImageCrop: nextImageId === target.backgroundImageId ? (target.backgroundImageCrop ?? null) : null,
			canvasScriptId: nextScriptId,
			canvasScriptParams: backgroundModeUsesCanvas(nextMode) ? nextScriptParams : {},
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

	protected async refreshActiveThemeAfterDelete(): Promise<void> {
		this.stopLivePreview(true);
		this.hasDraftPreview = false;
		const active = await this.client.getActiveTheme();
		this.committedActiveTheme = active;
		applyTheme(active);
		await this.load({ preserveCommittedActive: true });
	}

	protected setBusy(value: boolean): void {
		if (this.busy === value) {
			return;
		}
		this.busy = value;
		this.notify();
	}

	protected buildThemePayload(): UpsertThemePayload {
		const d = this.themeDraft;
		return {
			name: d.name.trim() || "Custom Theme",
			baseMode: d.baseMode,
			tokens: d.tokens,
			backgroundMode: d.backgroundMode,
			backgroundImageId: d.backgroundImageId,
			backgroundImageFit: d.backgroundImageFit,
			backgroundImageCrop: d.backgroundImageCrop,
			canvasScriptId: d.canvasScriptId,
			canvasScriptParams: backgroundModeUsesCanvas(d.backgroundMode) ? { ...d.canvasScriptParams } : {},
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
				backgroundImageFit: d.backgroundImageFit,
				backgroundImageCrop: d.backgroundImageCrop,
				canvasScriptId: d.canvasScriptId,
				canvasScriptName: script?.name ?? null,
				canvasScriptSource: script?.sourceTs ?? null,
				canvasScriptParams: backgroundModeUsesCanvas(d.backgroundMode) ? { ...d.canvasScriptParams } : {},
				backgroundOpacity: d.backgroundOpacity,
				backgroundBlurPx: d.backgroundBlurPx,
				surfaceOpacity: d.surfaceOpacity,
				surfaceBlurPx: d.surfaceBlurPx
			},
			{ persistCache: false, isPreview: true }
		);
	}

	protected handleCanvasErrorEvent = (event: Event): void => {
		const detail = (event as CustomEvent<{ error: string | null }>).detail;
		this.canvasError = detail?.error ?? null;
		this.notify();
	};

	protected handleCanvasParametersEvent = (event: Event): void => {
		const detail = (event as CustomEvent<{ source: string; parameters: CanvasParameterEntry[] }>).detail;
		if (!detail?.source || !Array.isArray(detail.parameters)) {
			return;
		}
		this.scriptParamsCache.set(detail.source, detail.parameters);
		if (detail.source === this.canvasDraft.sourceTs) {
			this.extractedParams = detail.parameters;
		}
		this.notify();
	};

	protected handleThemeCommittedEvent = (event: Event): void => {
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
		if (active.canvasScriptId && active.canvasScriptSource) {
			this.scripts = this.scripts.map((s) =>
				s.id === active.canvasScriptId && !s.sourceTs ? { ...s, sourceTs: active.canvasScriptSource! } : s
			);
		}
		if (!this.hasDraftPreview && this.themeDraft.editingThemeId === active.id) {
			this.syncEditingThemeFields(active);
			if (active.canvasScriptId) {
				void this.ensureScriptSourceLoaded(active.canvasScriptId);
			}
		}
		this.notify();
	};

	protected handleExternalScriptUpdateEvent = (event: Event): void => {
		const detail = (event as CustomEvent<CanvasScriptExternalUpdateDetail>).detail;
		if (detail?.scriptId) {
			this.applyExternalScriptUpdate(detail.scriptId, detail.sourceTs);
		}
	};

	protected applySelectTheme(theme: ThemeItem): void {
		this.restoreCommittedActiveTheme();
		this.syncEditingThemeFields(theme);
		if (theme.canvasScriptId) {
			void this.ensureScriptSourceLoaded(theme.canvasScriptId);
		}
	}

	protected ensureScriptSourceLoaded(scriptId: string): Promise<CanvasScriptItem | null> {
		const cached = this.scripts.find((s) => s.id === scriptId);
		if (!cached) {
			return Promise.resolve(null);
		}
		if (cached.sourceTs) {
			return Promise.resolve(cached);
		}
		const inFlight = this.pendingScriptLoads.get(scriptId);
		if (inFlight) {
			return inFlight;
		}
		const promise = this.client
			.getCanvasScript(scriptId)
			.then((loaded) => {
				this.scripts = this.scripts.map((s) => (s.id === loaded.id ? loaded : s));
				this.scriptParamsCache.delete(loaded.id);
				let changed = false;
				if (this.canvasDraft.editingScriptId === loaded.id && !this.canvasDraft.sourceTs) {
					this.canvasDraft = {
						...this.canvasDraft,
						name: loaded.name,
						description: loaded.description,
						sourceTs: loaded.sourceTs,
						isSystem: loaded.isSystem
					};
					const validation = validateCanvasScript(loaded.sourceTs);
					this.syntaxDiagnostic = validation.ok ? null : validation;
					this.extractedParams = extractCanvasParameters(loaded.sourceTs) ?? [];
					this.previewParams = resolveCanvasParamValues(this.extractedParams, this.previewParams);
					if (this.livePreviewScript && validation.ok) {
						this.emitPreviewScript(loaded.sourceTs, false, undefined, this.previewParams);
					}
					changed = true;
				}
				if (this.themeDraft.canvasScriptId === loaded.id) {
					if (this.hasDraftPreview) {
						this.previewDraftThemeLocally();
					}
					changed = true;
				}
				if (changed) {
					this.notify();
				}
				return loaded;
			})
			.catch((error) => {
				this.showMsg(error instanceof Error ? error.message : "Failed to load canvas script source.", true);
				return null;
			})
			.finally(() => {
				this.pendingScriptLoads.delete(scriptId);
			});
		this.pendingScriptLoads.set(scriptId, promise);
		return promise;
	}

	protected applySelectScript(script: CanvasScriptItem): void {
		this.canvasDraft = {
			editingScriptId: script.id,
			name: script.name,
			description: script.description,
			sourceTs: script.sourceTs,
			isSystem: script.isSystem
		};
		if (!script.sourceTs) {
			void this.ensureScriptSourceLoaded(script.id);
		}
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
}
