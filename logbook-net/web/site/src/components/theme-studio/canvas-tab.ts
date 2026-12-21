import "./canvas-params-form.js";
import "./code-editor.js";

import { LitElement, css, html, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import type {
	CanvasDraftState,
	CanvasExternalEditor,
	CanvasParamValues,
	CanvasParameterEntry,
	CanvasScriptDiagnostic,
	CanvasScriptItem
} from "@arcmantle/theme-studio";
import { themeStudioBaseStyles, themeStudioLayoutStyles } from "./studio-styles.js";
import type { CanvasParamsChangeDetail } from "./canvas-params-form.js";
import type { CodeEditorValueChangeDetail } from "./code-editor.js";

export type { CanvasDraftState };

export class ThemeStudioCanvasTab extends LitElement {
	static properties = {
		scripts: { attribute: false },
		activeCanvasScriptId: { type: String },
		draft: { attribute: false },
		extractedParams: { attribute: false },
		previewParams: { attribute: false },
		livePreviewScript: { type: Boolean },
		syntaxDiagnostic: { attribute: false },
		runtimeError: { type: String },
		showExternalEditor: { type: Boolean },
		externalEditorLabel: { type: String },
		busy: { type: Boolean }
	};

	public scripts: readonly CanvasScriptItem[] = [];
	public activeCanvasScriptId: string | null = null;
	public draft: CanvasDraftState | null = null;
	public extractedParams: readonly CanvasParameterEntry[] = [];
	public previewParams: CanvasParamValues = {};
	public livePreviewScript = false;
	public syntaxDiagnostic: CanvasScriptDiagnostic | null = null;
	public runtimeError: string | null = null;
	public showExternalEditor = false;
	public externalEditorLabel = "Open in";
	public busy = false;

	protected emit<T>(name: string, detail?: T): void {
		this.dispatchEvent(
			new CustomEvent<T>(name, {
				detail,
				bubbles: true,
				composed: true
			})
		);
	}

	protected emitOpenExternal(editor: CanvasExternalEditor): void {
		this.emit("script-open-external", { editor });
	}

	protected handleScriptFileUpload(event: Event): void {
		const input = event.target as HTMLInputElement;
		const file = input.files?.[0];
		if (!file) {
			return;
		}
		this.emit("script-upload", { file });
		input.value = "";
	}

	override render(): TemplateResult {
		const draft = this.draft;
		if (!draft) {
			return html``;
		}

		return html`
			<div class="split">
				<aside class="card">
					<div class="item-head list-header">
						<h2>TS Scripts</h2>
						<button
							type="button"
							class="button primary compact-btn"
							data-action="new-script"
							@click=${() => this.emit("script-new")}
						>
							+ New
						</button>
					</div>
					<p class="sub">Edit TypeScript below or upload <code>.ts</code> files directly.</p>

					<label class="button compact-btn upload-label upload-script-btn">
						Upload .ts File
						<input
							type="file"
							accept=".ts,.js,text/plain,text/typescript"
							class="hidden-file"
							?disabled=${this.busy}
							@change=${this.handleScriptFileUpload}
						/>
					</label>

					${map(
						this.scripts,
						(script) => html`
							<div
								class=${classMap({ "list-item": true, selected: draft.editingScriptId === script.id })}
								data-script-id=${script.id}
								@click=${() => this.emit("script-select", { id: script.id })}
							>
								<div class="item-head">
									<strong class="item-title">${script.name}</strong>
									<div class="pill-group">
										${when(
											this.activeCanvasScriptId === script.id,
											() => html`<span class="pill active-pill">Active</span>`
										)}
										${when(script.isSystem, () => html`<span class="pill">Built-in</span>`)}
									</div>
								</div>
								<div class="item-meta">${script.description || script.slug}</div>
							</div>
						`
					)}
				</aside>

				<section class="card">
					<div class="editor-head">
						<div>
							<h2>TypeScript Canvas Editor</h2>
							<p class="sub">
								Export <code>parameters</code>, <code>setup(api)</code>, optional <code>resize(api)</code>,
								optional <code>saveState()</code>, and <code>render(frame)</code>.
							</p>
						</div>
						<div class="external-actions">
							${when(
								this.showExternalEditor && !draft.isSystem,
								() => html`
									<button
										type="button"
										class="button compact-btn"
										data-action="open-external-editor"
										data-editor="zed"
										?disabled=${this.busy}
										@click=${() => this.emitOpenExternal("zed")}
									>
										${this.externalEditorLabel} (Zed)
									</button>
									<button
										type="button"
										class="button compact-btn"
										data-action="open-external-editor"
										data-editor="vscode"
										?disabled=${this.busy}
										@click=${() => this.emitOpenExternal("vscode")}
									>
										${this.externalEditorLabel} (VS Code)
									</button>
								`
							)}
							<slot name="canvas-editor-actions"></slot>
						</div>
					</div>

					<div class="grid">
						<div>
							<label class="field-label" for="script-name">Script Name</label>
							<input
								id="script-name"
								type="text"
								class="text-input"
								?readonly=${draft.isSystem}
								.value=${live(draft.name)}
								@input=${(e: Event) =>
									this.emit("script-draft-change", { field: "name", value: (e.target as HTMLInputElement).value })}
							/>
						</div>
						<div>
							<label class="field-label" for="script-desc">Description</label>
							<input
								id="script-desc"
								type="text"
								class="text-input"
								?readonly=${draft.isSystem}
								.value=${live(draft.description)}
								@input=${(e: Event) =>
									this.emit("script-draft-change", {
										field: "description",
										value: (e.target as HTMLInputElement).value
									})}
							/>
						</div>
					</div>

					${when(
						Boolean(this.runtimeError),
						() => html`
							<div class="feedback error canvas-err" role="alert">
								Canvas Runtime Error: ${this.runtimeError}
							</div>
						`
					)}

					<div class="editor-shell">
						<theme-code-editor
							label="Canvas TypeScript script editor"
							?readOnly=${draft.isSystem}
							.value=${draft.sourceTs}
							.diagnostic=${this.syntaxDiagnostic}
							@value-change=${(e: CustomEvent<CodeEditorValueChangeDetail>) =>
								this.emit("script-source-change", e.detail)}
							@save-request=${() => {
								if (!draft.isSystem) {
									this.emit("script-save", { applyToActiveTheme: false });
								}
							}}
						></theme-code-editor>
					</div>

					<theme-canvas-params-form
						heading="Animation Parameters (Live Preview)"
						.parameters=${this.extractedParams}
						.values=${this.previewParams}
						?disabled=${this.busy}
						@params-change=${(e: CustomEvent<CanvasParamsChangeDetail>) =>
							this.emit("script-preview-params-change", e.detail)}
					></theme-canvas-params-form>

					<div class="btn-row">
						<button
							type="button"
							class=${classMap({ button: true, primary: this.livePreviewScript })}
							data-action="toggle-live-preview"
							@click=${() => this.emit("script-toggle-preview")}
						>
							${this.livePreviewScript ? "Stop Live Preview" : "Live Preview on Backdrop"}
						</button>
						<button
							type="button"
							class="button primary"
							data-action="save-set-backdrop"
							?disabled=${this.busy || draft.isSystem || Boolean(this.syntaxDiagnostic)}
							@click=${() => this.emit("script-save", { applyToActiveTheme: true })}
						>
							Save &amp; Set as Backdrop
						</button>
						<button
							type="button"
							class="button"
							data-action="save-script"
							?disabled=${this.busy || draft.isSystem || Boolean(this.syntaxDiagnostic)}
							@click=${() => this.emit("script-save", { applyToActiveTheme: false })}
						>
							Save Script
						</button>
						${when(
							Boolean(draft.editingScriptId) && !draft.isSystem,
							() => html`
								<button
									type="button"
									class="button danger"
									data-action="delete-script"
									?disabled=${this.busy}
									@click=${() => this.emit("script-delete")}
								>
									Delete Script
								</button>
							`
						)}
					</div>
				</section>
			</div>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		themeStudioLayoutStyles,
		css`
			:host {
				display: block;
			}
			code {
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, monospace);
				font-size: 0.9em;
			}
			.editor-head {
				display: flex;
				align-items: flex-start;
				justify-content: space-between;
				gap: 12px;
				flex-wrap: wrap;
			}
			.external-actions {
				display: flex;
				align-items: center;
				gap: 8px;
				flex-wrap: wrap;
			}
			.pill-group {
				display: flex;
				align-items: center;
				gap: 4px;
				flex-shrink: 0;
			}
			.upload-script-btn {
				margin-bottom: 10px;
			}
			.canvas-err {
				margin-top: 10px;
			}
			.editor-shell {
				height: 400px;
				margin-top: 12px;
				border: 1px solid var(--border-strong);
				border-radius: var(--radius-md, 8px);
				overflow: hidden;
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-studio-canvas-tab")) {
	customElements.define("theme-studio-canvas-tab", ThemeStudioCanvasTab);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-studio-canvas-tab": ThemeStudioCanvasTab;
	}
}
