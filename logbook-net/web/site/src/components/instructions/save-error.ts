import { html } from "lit";
import { when } from "lit/directives/when.js";
import { instructionText } from "@agent-logbook/core/instructions";
import type { AgentLogbookStore } from "../../services/agent-logbook-store.js";
import { renderIcon } from "../icons.js";
import { InstructionsPart } from "./part.js";

/**
 * Save error and revision conflict of the open instruction.
 * Events: `save-error-retry`, `save-error-retry-save`.
 */
export class InstructionsSaveError extends InstructionsPart {
	static properties = { store: { attribute: false }, busy: { type: Boolean } };
	public store!: AgentLogbookStore;
	public busy = false;

	override render() {
		const store = this.store;
		const conflict = store.instructionConflict.get();
		const disabled = this.busy || store.instructionSaving.get();
		return html`
		${when(store.instructionError.get(), () => html`
		<div class="error" role="alert">
			<span>${store.instructionError.get()}</span>
			<button ?disabled=${disabled} @click=${() => this.emit("save-error-retry")}>
				Retry
			</button>
		</div>
		`)}
		${when(conflict, () => html`
		<section class="conflict" aria-label="Revision comparison">
			<p>Editing revision ${store.instructionSource.get()?.source.revision}</p>
			<p>Saved revision ${conflict?.source.revision}</p>
			<pre data-current-instruction>${conflict ? instructionText(conflict) : ""}</pre>
			<button
				data-retry-instruction-save
				?disabled=${disabled}
				@click=${() => this.emit("save-error-retry-save")}
			>
				${renderIcon("save")} Save Against Revision ${conflict?.source.revision}
			</button>
		</section>
		`)}
		`;
	}
}

customElements.define("agent-logbook-instructions-save-error", InstructionsSaveError);
