import { LitElement, css, html, type PropertyValues, type TemplateResult } from "lit";
import { when } from "lit/directives/when.js";
import { defaultKeymap, history, historyKeymap, indentWithTab } from "@codemirror/commands";
import { javascript } from "@codemirror/lang-javascript";
import {
	HighlightStyle,
	bracketMatching,
	indentOnInput,
	syntaxHighlighting
} from "@codemirror/language";
import { Compartment, EditorState, RangeSetBuilder } from "@codemirror/state";
import {
	Decoration,
	type DecorationSet,
	EditorView,
	drawSelection,
	highlightActiveLine,
	highlightActiveLineGutter,
	highlightSpecialChars,
	keymap,
	lineNumbers
} from "@codemirror/view";
import { tags as t } from "@lezer/highlight";
import type { CanvasScriptDiagnostic } from "@arcmantle/theme-studio";
import { themeStudioBaseStyles } from "./studio-styles.js";

export interface CodeEditorValueChangeDetail {
	value: string;
}

const themeStudioHighlightStyle = HighlightStyle.define([
	{ tag: [t.keyword, t.modifier, t.operatorKeyword, t.controlKeyword, t.definitionKeyword], color: "var(--accent)" },
	{ tag: [t.string, t.special(t.string), t.regexp], color: "var(--success)" },
	{ tag: [t.number, t.bool, t.null, t.atom], color: "var(--warning)" },
	{ tag: [t.comment, t.lineComment, t.blockComment, t.docComment], color: "var(--text-muted)", fontStyle: "italic" },
	{ tag: [t.typeName, t.className, t.namespace, t.tagName], color: "color-mix(in srgb, var(--accent) 70%, var(--success))" },
	{ tag: [t.function(t.variableName), t.function(t.propertyName)], color: "color-mix(in srgb, var(--accent) 80%, var(--text-primary))" },
	{ tag: [t.propertyName, t.attributeName], color: "var(--text-primary)" },
	{ tag: [t.operator, t.punctuation, t.bracket], color: "var(--text-secondary)" },
	{ tag: [t.invalid], color: "var(--danger)", textDecoration: "underline wavy var(--danger)" }
]);

const themeStudioEditorTheme = EditorView.theme({
	"&": {
		height: "100%",
		backgroundColor: "var(--bg-canvas)",
		color: "var(--text-primary)",
		fontFamily: "var(--font-mono, ui-monospace, SFMono-Regular, Menlo, Consolas, monospace)",
		fontSize: "12.5px"
	},
	"&.cm-focused": {
		outline: "none"
	},
	".cm-scroller": {
		overflow: "auto",
		fontFamily: "inherit",
		lineHeight: "20px"
	},
	".cm-content": {
		padding: "12px 0",
		caretColor: "var(--accent)"
	},
	".cm-line": {
		padding: "0 14px"
	},
	".cm-gutters": {
		backgroundColor: "var(--bg-surface)",
		color: "var(--text-muted)",
		borderRight: "1px solid var(--border-subtle)",
		minWidth: "44px",
		userSelect: "none"
	},
	".cm-lineNumbers .cm-gutterElement": {
		padding: "0 8px 0 6px",
		fontVariantNumeric: "tabular-nums"
	},
	".cm-activeLine": {
		backgroundColor: "color-mix(in srgb, var(--bg-hover) 55%, transparent)"
	},
	".cm-activeLineGutter": {
		backgroundColor: "var(--bg-hover)",
		color: "var(--text-primary)"
	},
	".cm-selectionBackground, ::selection": {
		backgroundColor: "var(--accent-soft)"
	},
	"&.cm-focused .cm-selectionBackground": {
		backgroundColor: "var(--accent-soft)"
	},
	".cm-cursor, .cm-dropCursor": {
		borderLeftColor: "var(--accent)"
	},
	".cm-matchingBracket": {
		backgroundColor: "var(--accent-soft)",
		outline: "1px solid color-mix(in srgb, var(--accent) 45%, transparent)"
	},
	".cm-diagnostic-line": {
		backgroundColor: "color-mix(in srgb, var(--danger) 16%, transparent)"
	}
});

const diagnosticLineDecoration = Decoration.line({ class: "cm-diagnostic-line" });

function createDiagnosticExtension(diagnostic: CanvasScriptDiagnostic | null) {
	const targetLine = diagnostic?.line;
	if (!targetLine || targetLine < 1) {
		return [];
	}

	return EditorView.decorations.compute(["doc"], (state): DecorationSet => {
		const builder = new RangeSetBuilder<Decoration>();
		if (targetLine <= state.doc.lines) {
			const line = state.doc.line(targetLine);
			builder.add(line.from, line.from, diagnosticLineDecoration);
		}
		return builder.finish();
	});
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

	protected editorView: EditorView | null = null;
	protected syncingExternalValue = false;
	protected readonly readOnlyCompartment = new Compartment();
	protected readonly labelCompartment = new Compartment();
	protected readonly diagnosticCompartment = new Compartment();

	override connectedCallback(): void {
		super.connectedCallback();
		if (this.hasUpdated && !this.editorView) {
			this.mountEditor();
		}
	}

	override firstUpdated(): void {
		this.mountEditor();
	}

	override updated(changed: PropertyValues<this>): void {
		const view = this.editorView;
		if (!view) {
			return;
		}

		if (changed.has("value")) {
			const currentDoc = view.state.doc.toString();
			if (currentDoc !== this.value) {
				this.syncingExternalValue = true;
				try {
					view.dispatch({
						changes: { from: 0, to: currentDoc.length, insert: this.value }
					});
				} finally {
					this.syncingExternalValue = false;
				}
			}
		}

		if (changed.has("readOnly")) {
			view.dispatch({
				effects: this.readOnlyCompartment.reconfigure([
					EditorState.readOnly.of(this.readOnly),
					EditorView.editable.of(!this.readOnly)
				])
			});
		}

		if (changed.has("label")) {
			view.dispatch({
				effects: this.labelCompartment.reconfigure(
					EditorView.contentAttributes.of({ "aria-label": this.label })
				)
			});
		}

		if (changed.has("diagnostic")) {
			view.dispatch({
				effects: this.diagnosticCompartment.reconfigure(
					createDiagnosticExtension(this.diagnostic)
				)
			});
		}
	}

	override disconnectedCallback(): void {
		this.editorView?.destroy();
		this.editorView = null;
		super.disconnectedCallback();
	}

	protected mountEditor(): void {
		const mount = this.renderRoot.querySelector<HTMLElement>(".editor-mount");
		if (!mount || this.editorView) {
			return;
		}

		const state = EditorState.create({
			doc: this.value,
			extensions: [
				lineNumbers(),
				highlightActiveLineGutter(),
				highlightSpecialChars(),
				history(),
				drawSelection(),
				indentOnInput(),
				bracketMatching(),
				highlightActiveLine(),
				EditorState.tabSize.of(2),
				javascript({ typescript: true }),
				syntaxHighlighting(themeStudioHighlightStyle),
				themeStudioEditorTheme,
				keymap.of([
					{
						key: "Mod-s",
						run: () => {
							this.emitSaveRequest();
							return true;
						}
					},
					indentWithTab,
					...defaultKeymap,
					...historyKeymap
				]),
				this.readOnlyCompartment.of([
					EditorState.readOnly.of(this.readOnly),
					EditorView.editable.of(!this.readOnly)
				]),
				this.labelCompartment.of(
					EditorView.contentAttributes.of({ "aria-label": this.label })
				),
				this.diagnosticCompartment.of(createDiagnosticExtension(this.diagnostic)),
				EditorView.updateListener.of((update) => {
					if (!update.docChanged || this.syncingExternalValue) {
						return;
					}
					this.emitValueChange(update.state.doc.toString());
				})
			]
		});

		this.editorView = new EditorView({
			state,
			parent: mount,
			root: this.shadowRoot ?? undefined
		});
	}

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

	protected emitSaveRequest(): void {
		this.dispatchEvent(
			new CustomEvent("save-request", {
				bubbles: true,
				composed: true
			})
		);
	}

	override render(): TemplateResult {
		return html`
			<div class="editor-root">
				<div class="editor-mount"></div>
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
			.editor-mount {
				flex: 1 1 auto;
				min-height: 0;
				overflow: hidden;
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
