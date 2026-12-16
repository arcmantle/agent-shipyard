import { LitElement, css, html, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import type { CanvasScriptDiagnostic } from "../canvas-worker-source.js";
import { themeStudioBaseStyles } from "../styles/studio-styles.js";

export interface CodeEditorValueChangeDetail {
	value: string;
}

export class ThemeCodeEditor extends LitElement {
	static properties = {
		value: { type: String },
		label: { type: String },
		readOnly: { type: Boolean, attribute: "read-only" },
		diagnostic: { attribute: false }
	};

	public value = "";
	public label = "Canvas TypeScript script editor";
	public readOnly = false;
	public diagnostic: CanvasScriptDiagnostic | null = null;

	protected emitValueChange(nextValue: string): void {
		this.value = nextValue;
		this.dispatchEvent(
			new CustomEvent<CodeEditorValueChangeDetail>("value-change", {
				detail: { value: nextValue },
				bubbles: true,
				composed: true
			})
		);
	}

	protected handleInput(event: Event): void {
		const textarea = event.target as HTMLTextAreaElement;
		this.emitValueChange(textarea.value);
	}

	protected handleScroll(event: Event): void {
		const textarea = event.target as HTMLTextAreaElement;
		const gutter = this.renderRoot.querySelector<HTMLElement>(".gutter");
		if (gutter) {
			gutter.scrollTop = textarea.scrollTop;
		}
	}

	protected handleKeyDown(event: KeyboardEvent): void {
		const textarea = event.target as HTMLTextAreaElement;
		if ((event.metaKey || event.ctrlKey) && event.key.toLowerCase() === "s") {
			event.preventDefault();
			this.dispatchEvent(
				new CustomEvent("save-request", {
					bubbles: true,
					composed: true
				})
			);
			return;
		}

		if (event.key === "Tab" && !this.readOnly) {
			event.preventDefault();
			const start = textarea.selectionStart;
			const end = textarea.selectionEnd;
			const current = textarea.value;
			if (event.shiftKey) {
				const lineStart = start === 0 ? 0 : current.lastIndexOf("\n", start - 1) + 1;
				if (current.slice(lineStart, lineStart + 2) === "  ") {
					const next = current.slice(0, lineStart) + current.slice(lineStart + 2);
					textarea.value = next;
					textarea.selectionStart = Math.max(lineStart, start - 2);
					textarea.selectionEnd = Math.max(lineStart, end - 2);
					this.emitValueChange(next);
				}
			} else {
				const next = `${current.slice(0, start)}  ${current.slice(end)}`;
				textarea.value = next;
				textarea.selectionStart = start + 2;
				textarea.selectionEnd = start + 2;
				this.emitValueChange(next);
			}
		}
	}

	override render(): TemplateResult {
		const lineCount = Math.max(1, this.value.split("\n").length);
		const lineNumbers = Array.from({ length: lineCount }, (_, index) => index + 1);
		const errorLine = this.diagnostic?.line;

		return html`
			<div class="editor-root">
				<div class="editor-surface">
					<div class="gutter" aria-hidden="true">
						${map(
							lineNumbers,
							(lineNum) => html`
								<div class=${classMap({ "line-num": true, "has-error": errorLine === lineNum })}>
									${lineNum}
								</div>
							`
						)}
					</div>
					<textarea
						class="code-area"
						aria-label=${this.label}
						spellcheck="false"
						autocomplete="off"
						autocapitalize="off"
						?readonly=${this.readOnly}
						.value=${live(this.value)}
						@input=${this.handleInput}
						@scroll=${this.handleScroll}
						@keydown=${this.handleKeyDown}
					></textarea>
				</div>
				${when(
					Boolean(this.diagnostic),
					() => html`
						<div class="diagnostic-bar" role="alert">
							${when(
								this.diagnostic?.line !== undefined,
								() => html`
									<span class="diag-loc">
										Line ${this.diagnostic!.line}${this.diagnostic!.column !== undefined ? `:${this.diagnostic!.column}` : ""}
									</span>
								`
							)}
							<span class="diag-msg">${this.diagnostic?.message}</span>
						</div>
					`
				)}
			</div>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		css`
			:host {
				display: block;
				height: 100%;
			}
			.editor-root {
				display: flex;
				flex-direction: column;
				height: 100%;
				background: var(--bg-canvas);
				color: var(--text-primary);
			}
			.editor-surface {
				display: grid;
				grid-template-columns: 44px minmax(0, 1fr);
				flex: 1 1 auto;
				min-height: 0;
				overflow: hidden;
			}
			.gutter {
				padding: 12px 6px 12px 0;
				background: var(--bg-surface);
				border-right: 1px solid var(--border-subtle);
				color: var(--text-muted);
				text-align: right;
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace);
				font-size: 12.5px;
				line-height: 20px;
				overflow: hidden;
				user-select: none;
				font-variant-numeric: tabular-nums;
			}
			.line-num {
				padding-right: 6px;
			}
			.line-num.has-error {
				color: var(--danger);
				background: color-mix(in srgb, var(--danger) 16%, transparent);
				font-weight: 700;
			}
			.code-area {
				width: 100%;
				height: 100%;
				margin: 0;
				padding: 12px 14px;
				border: 0;
				resize: none;
				outline: none;
				background: transparent;
				color: var(--text-primary);
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace);
				font-size: 12.5px;
				line-height: 20px;
				white-space: pre;
				overflow: auto;
				tab-size: 2;
			}
			.diagnostic-bar {
				display: flex;
				align-items: center;
				gap: 8px;
				padding: 8px 12px;
				border-top: 1px solid color-mix(in srgb, var(--danger) 40%, transparent);
				background: color-mix(in srgb, var(--danger) 14%, transparent);
				color: var(--danger);
				font-size: 12px;
			}
			.diag-loc {
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, monospace);
				font-weight: 700;
				flex-shrink: 0;
			}
			.diag-msg {
				overflow-wrap: anywhere;
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-code-editor")) {
	customElements.define("theme-code-editor", ThemeCodeEditor);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-code-editor": ThemeCodeEditor;
	}
	interface HTMLElementEventMap {
		"value-change": CustomEvent<CodeEditorValueChangeDetail>;
		"save-request": CustomEvent<void>;
	}
}
