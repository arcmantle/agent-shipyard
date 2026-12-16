import { html } from "lit";
import type { InstructionManagedItem, InstructionSourceResult } from "@agent-logbook/core/instructions";
import "../instruction-editor.js";
import { InstructionsPart } from "./part.js";

/**
 * Edit tab panel. It hosts the BlockNote editor (`agent-logbook-instruction-editor`), which keeps its own Theme Studio token styling.
 * The editor events `instruction-editor-change` and `instruction-fragment-open` bubble through this element.
 */
export class InstructionsEditorHost extends InstructionsPart {
	static properties = {
		source: { attribute: false }, fragments: { attribute: false }, busy: { type: Boolean }, active: { type: Boolean }
	};
	public source: InstructionSourceResult | null = null;
	public fragments: InstructionManagedItem[] = [];
	public busy = false;
	public active = true;

	override render() {
		return html`
		<div
			id="edit-panel"
			role="tabpanel"
			aria-labelledby="edit-tab"
			?hidden=${!this.active}
		>
			<agent-logbook-instruction-editor
				.source=${this.source}
				.fragments=${this.fragments}
				.busy=${this.busy}
			></agent-logbook-instruction-editor>
		</div>
		`;
	}
}

customElements.define("agent-logbook-instructions-editor-host", InstructionsEditorHost);
