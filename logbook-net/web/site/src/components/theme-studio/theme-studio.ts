import "./backgrounds-tab.js";
import "./canvas-tab.js";
import "./themes-tab.js";

import {
	DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES,
	ThemeStudioController,
	type CanvasExternalEditor,
	type ExternalEditorHandler,
	type ExternalEditorRequest,
	type PreviewCanvasScriptDetail,
	type ThemeApiClient,
	type ThemeDraftState,
	type ThemeStudioState,
	type ThemesStudioTab
} from "@arcmantle/theme-studio";
import { LitElement, css, html, type PropertyValues, type TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";
import type { CanvasParamsChangeDetail } from "./canvas-params-form.js";
import type { CodeEditorValueChangeDetail } from "./code-editor.js";
import { themeStudioBaseStyles } from "./studio-styles.js";

export {
	DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES,
	type ExternalEditorHandler,
	type ExternalEditorRequest,
	type PreviewCanvasScriptDetail,
	type ThemesStudioTab
};

export class ThemeStudio extends LitElement {
	static properties = {
		tab: { type: String },
		apiClient: { attribute: false },
		maxBackgroundUploadBytes: { type: Number },
		externalEditorHandler: { attribute: false },
		externalEditorLabel: { type: String }
	};

	constructor() {
		super();
		this.tab = "themes";
		this.apiClient = null;
		this.maxBackgroundUploadBytes = DEFAULT_MAX_BACKGROUND_UPLOAD_BYTES;
		this.externalEditorHandler = null;
		this.externalEditorLabel = "Open in";
		this.controller = new ThemeStudioController({
			initialTab: this.tab,
			maxBackgroundUploadBytes: this.maxBackgroundUploadBytes,
			onPreviewCanvasScript: (detail) => {
				this.dispatchEvent(
					new CustomEvent<PreviewCanvasScriptDetail>("preview-canvas-script", {
						detail,
						bubbles: true,
						composed: true
					})
				);
			},
			onTabChange: (tab) => {
				this.tab = tab;
				this.dispatchEvent(
					new CustomEvent<{ tab: ThemesStudioTab }>("tab-change", {
						detail: { tab },
						bubbles: true,
						composed: true
					})
				);
			},
			confirm: (message) => {
				if (typeof window !== "undefined" && typeof window.confirm === "function") {
					return window.confirm(message);
				}
				return true;
			}
		});
		this.state = this.controller.getState();
		this.unsubscribe = null;
	}

	public tab: ThemesStudioTab;
	public apiClient: ThemeApiClient | null;
	public maxBackgroundUploadBytes: number;
	public externalEditorHandler: ExternalEditorHandler | null;
	public externalEditorLabel: string;

	protected readonly controller: ThemeStudioController;
	protected state: ThemeStudioState;
	protected unsubscribe: (() => void) | null;

	override connectedCallback(): void {
		super.connectedCallback();
		this.syncControllerInputs();
		this.unsubscribe = this.controller.subscribe((nextState) => {
			this.state = nextState;
			this.requestUpdate();
		});
		this.controller.connect();
		this.state = this.controller.getState();
	}

	override disconnectedCallback(): void {
		super.disconnectedCallback();
		this.unsubscribe?.();
		this.unsubscribe = null;
		this.controller.disconnect();
	}

	protected override willUpdate(changedProperties: PropertyValues<this>): void {
		if (changedProperties.has("apiClient")) {
			this.controller.setApiClient(this.apiClient);
		}
		if (changedProperties.has("maxBackgroundUploadBytes")) {
			this.controller.setMaxBackgroundUploadBytes(this.maxBackgroundUploadBytes);
		}
		if (changedProperties.has("externalEditorHandler")) {
			this.controller.setExternalEditorHandler(this.externalEditorHandler);
		}
		if (changedProperties.has("tab") && this.tab !== this.controller.getState().tab) {
			this.controller.setTab(this.tab);
		}
		this.state = this.controller.getState();
	}

	protected syncControllerInputs(): void {
		this.controller.setApiClient(this.apiClient);
		this.controller.setMaxBackgroundUploadBytes(this.maxBackgroundUploadBytes);
		this.controller.setExternalEditorHandler(this.externalEditorHandler);
		if (this.tab !== this.controller.getState().tab) {
			this.controller.setTab(this.tab);
		}
	}

	public async reload(): Promise<void> {
		await this.controller.reload();
	}

	public applyExternalScriptUpdate(scriptId: string, sourceTs: string): void {
		this.controller.applyExternalScriptUpdate(scriptId, sourceTs);
	}

	protected handleTabClick(event: Event): void {
		const next = (event.currentTarget as HTMLElement).dataset.tab as ThemesStudioTab | undefined;
		if (!next) {
			return;
		}
		this.controller.setTab(next);
	}

	protected handleThemeSelect(event: CustomEvent<{ id: string }>): void {
		this.controller.selectTheme(event.detail.id);
	}

	protected handleThemeActivate(event: CustomEvent<{ id: string }>): void {
		void this.controller.activateTheme(event.detail.id);
	}

	protected handleThemeClone(): void {
		this.controller.cloneThemeDraft();
	}

	protected handleThemeDraftChange(event: CustomEvent<{ field: keyof ThemeDraftState; value: unknown }>): void {
		const { field, value } = event.detail;
		this.controller.updateThemeDraftField(field, value as ThemeDraftState[typeof field]);
	}

	protected handleThemeTokenChange(event: CustomEvent<{ key: string; value: string }>): void {
		this.controller.updateThemeToken(event.detail.key, event.detail.value);
	}

	protected handleThemeCanvasParamsChange(event: CustomEvent<CanvasParamsChangeDetail>): void {
		this.controller.updateThemeCanvasParams(event.detail.values);
	}

	protected handleThemeSave(event: CustomEvent<{ activate: boolean }>): void {
		void this.controller.saveTheme(event.detail.activate);
	}

	protected handleThemeDelete(): void {
		void this.controller.deleteSelectedTheme();
	}

	protected handleBackgroundUpload(event: CustomEvent<{ file: File }>): void {
		void this.controller.uploadBackground(event.detail.file);
	}

	protected handleBackgroundUse(event: CustomEvent<{ id: string }>): void {
		void this.controller.useBackground(event.detail.id);
	}

	protected handleBackgroundDelete(event: CustomEvent<{ id: string }>): void {
		void this.controller.deleteBackground(event.detail.id);
	}

	protected handleScriptSelect(event: CustomEvent<{ id: string }>): void {
		this.controller.selectScript(event.detail.id);
	}

	protected handleNewScript(): void {
		this.controller.newScript();
	}

	protected handleScriptUpload(event: CustomEvent<{ file: File }>): void {
		void this.controller.uploadScriptFile(event.detail.file);
	}

	protected handleScriptDraftChange(event: CustomEvent<{ field: "name" | "description"; value: string }>): void {
		this.controller.updateScriptDraftField(event.detail.field, event.detail.value);
	}

	protected handleScriptSourceChange(event: CustomEvent<CodeEditorValueChangeDetail>): void {
		this.controller.updateScriptSource(event.detail.value);
	}

	protected handleScriptPreviewParamsChange(event: CustomEvent<CanvasParamsChangeDetail>): void {
		this.controller.updateScriptPreviewParams(event.detail.values);
	}

	protected handleToggleLivePreview(): void {
		this.controller.toggleLivePreview();
	}

	protected handleScriptSave(event: CustomEvent<{ applyToActiveTheme: boolean }>): void {
		void this.controller.saveScript(event.detail.applyToActiveTheme);
	}

	protected handleDeleteSelectedScript(): void {
		void this.controller.deleteSelectedScript();
	}

	protected handleOpenExternalEditor(event: CustomEvent<{ editor: CanvasExternalEditor }>): void {
		void this.controller.openExternalEditor(event.detail.editor);
	}

	override render(): TemplateResult {
		const state = this.state;

		return html`
		<main class="container">
			<div class="top-bar">
				<div class="title-group">
					<div class="overline">Appearance</div>
					<h1>Themes, Backgrounds &amp; Canvas</h1>
				</div>
				<div
					aria-label="Theme Studio sections"
					class="tabs"
					role="tablist"
				>
					<button
						aria-selected=${String(state.tab === "themes")}
						class=${classMap({ button: true, primary: state.tab === "themes" })}
						data-tab="themes"
						role="tab"
						type="button"
						@click=${this.handleTabClick}
					>
						Design Tokens (${state.themes.length})
					</button>
					<button
						aria-selected=${String(state.tab === "backgrounds")}
						class=${classMap({ button: true, primary: state.tab === "backgrounds" })}
						data-tab="backgrounds"
						role="tab"
						type="button"
						@click=${this.handleTabClick}
					>
						Background Images (${state.backgrounds.length})
					</button>
					<button
						aria-selected=${String(state.tab === "canvas")}
						class=${classMap({ button: true, primary: state.tab === "canvas" })}
						data-tab="canvas"
						role="tab"
						type="button"
						@click=${this.handleTabClick}
					>
						Canvas TS Editor (${state.scripts.length})
					</button>
				</div>
			</div>

			${when(
				Boolean(state.feedback),
				() => html`
				<div
					class=${classMap({ feedback: true, error: state.isError })}
					role=${state.isError ? "alert" : "status"}
				>
					${state.feedback}
				</div>
				`
			)}

			${choose(state.tab, [
				[
					"themes",
					() => html`
					<theme-studio-themes-tab
						?busy=${state.busy}
						.backgrounds=${state.backgrounds}
						.draft=${state.themeDraft}
						.hasDraftPreview=${state.hasDraftPreview}
						.scripts=${state.scripts}
						.selectedScriptParams=${state.selectedThemeScriptParams}
						.themes=${state.themes}
						@theme-activate=${this.handleThemeActivate}
						@theme-canvas-params-change=${this.handleThemeCanvasParamsChange}
						@theme-clone=${this.handleThemeClone}
						@theme-delete=${this.handleThemeDelete}
						@theme-draft-change=${this.handleThemeDraftChange}
						@theme-save=${this.handleThemeSave}
						@theme-select=${this.handleThemeSelect}
						@theme-token-change=${this.handleThemeTokenChange}
					></theme-studio-themes-tab>
					`
				],
				[
					"backgrounds",
					() => html`
					<theme-studio-backgrounds-tab
						?busy=${state.busy}
						.backgrounds=${state.backgrounds}
						.maxUploadBytes=${state.maxBackgroundUploadBytes}
						@background-delete=${this.handleBackgroundDelete}
						@background-upload=${this.handleBackgroundUpload}
						@background-use=${this.handleBackgroundUse}
					></theme-studio-backgrounds-tab>
					`
				],
				[
					"canvas",
					() => html`
					<theme-studio-canvas-tab
						?busy=${state.busy}
						.activeCanvasScriptId=${state.activeCanvasScriptId}
						.draft=${state.canvasDraft}
						.externalEditorLabel=${this.externalEditorLabel}
						.extractedParams=${state.extractedParams}
						.livePreviewScript=${state.livePreviewScript}
						.previewParams=${state.previewParams}
						.runtimeError=${state.canvasError}
						.scripts=${state.scripts}
						.showExternalEditor=${Boolean(this.externalEditorHandler) || state.localEditorSupported}
						.syntaxDiagnostic=${state.syntaxDiagnostic}
						@script-delete=${this.handleDeleteSelectedScript}
						@script-draft-change=${this.handleScriptDraftChange}
						@script-new=${this.handleNewScript}
						@script-open-external=${this.handleOpenExternalEditor}
						@script-preview-params-change=${this.handleScriptPreviewParamsChange}
						@script-save=${this.handleScriptSave}
						@script-select=${this.handleScriptSelect}
						@script-source-change=${this.handleScriptSourceChange}
						@script-toggle-preview=${this.handleToggleLivePreview}
						@script-upload=${this.handleScriptUpload}
					>
						<slot
							name="canvas-editor-actions"
							slot="canvas-editor-actions"
						></slot>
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
