import { html } from "lit";
import { unsafeHTML } from "lit/directives/unsafe-html.js";
import { when } from "lit/directives/when.js";
import { instructionText } from "@agent-logbook/core/instructions";
import type { InstructionPreview } from "@agent-logbook/core/instructions";
import { renderIcon } from "../icons.js";
import { renderSanitizedMarkdown } from "../markdown-view.js";
import { InstructionsPart } from "./part.js";

/**
 * Preview tab: the assembled text of the pending source.
 * It uses the shared sanitizing Markdown renderer and the shared prose styles (`.markdown-prose`).
 * Event: `panel-refresh`.
 */
export class InstructionsPreviewPanel extends InstructionsPart {
	static properties = { preview: { attribute: false }, loading: { type: Boolean }, error: { type: String } };
	public preview: InstructionPreview | null = null;
	public loading = false;
	public error = "";

	override render() {
		return html`
		<section id="preview-panel" role="tabpanel" aria-labelledby="preview-tab">
			<div class="preview-toolbar">
				<span role="status">Pending</span>
				<button
					aria-label="Refresh preview"
					title="Refresh preview"
					?disabled=${this.loading}
					@click=${() => this.emit("panel-refresh")}
				>
					${renderIcon("sync")}
				</button>
			</div>
			${when(this.loading, () => html`<p role="status">Loading preview...</p>`)}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			${when(this.preview, () => html`
			<article class="markdown-prose" data-instruction-preview>
				${unsafeHTML(renderSanitizedMarkdown(this.preview!.body))}
			</article>
			<details>
				<summary>Assembled Text</summary>
				<pre data-assembled-text>${instructionText(this.preview!)}</pre>
			</details>
			`)}
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-preview-panel", InstructionsPreviewPanel);
