import { html } from "lit";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import "../theme-studio/popover.js";
import type { InstructionSourceResult } from "@agent-logbook/core/instructions";
import type { AgentLogbookStore } from "../../services/agent-logbook-store.js";
import { renderIcon } from "../icons.js";
import { onTablistKeyDown } from "../tablist-keyboard.js";
import { InstructionsPart, itemName, sourceLabel } from "./part.js";

export type InstructionView = "edit" | "preview" | "compare" | "dependencies" | "history";

const views: Array<{ id: InstructionView; label: string }> = [
	{ id: "edit", label: "Edit" }, { id: "preview", label: "Preview" }, { id: "compare", label: "Compare" },
	{ id: "dependencies", label: "Dependencies" }, { id: "history", label: "History" }
];

/**
 * Header of the open instruction: back button, name, metadata, Save and the item actions.
 * Events: `item-back`, `item-save`, `item-reset`.
 */
export class InstructionsItemHeader extends InstructionsPart {
	static properties = {
		store: { attribute: false }, source: { attribute: false }, dirty: { type: Boolean }, editTogether: { type: Boolean },
		busy: { type: Boolean }, saveDisabled: { type: Boolean }
	};
	public store!: AgentLogbookStore;
	public source: InstructionSourceResult | null = null;
	public dirty = false;
	public editTogether = false;
	public busy = false;
	public saveDisabled = false;

	override render() {
		const store = this.store;
		const key = store.selectedInstructionKey.get();
		const source = this.source;
		if (!key) return html`<p class="empty">Select an instruction</p>`;
		return html`
		<header class="item-header">
			<button
				aria-label="Back to instructions"
				class="back"
				title="Back to instructions"
				@click=${() => this.emit("item-back")}
			>
				${renderIcon("back", { size: 18 })}
			</button>
			<h2>${itemName(key)}</h2>
			${when(source, () => html`
			<div class="item-metadata">
				<span class="metadata">${source ? sourceLabel(source.source) : ""}</span>
				<span class="metadata">Default version ${source?.version}</span>
				<span class="metadata">${when(this.dirty, () => html`Unsaved changes`)}</span>
			</div>
			<button
				data-save-instruction
				?disabled=${this.saveDisabled}
				@click=${() => this.emit("item-save")}
			>
				${renderIcon("save")} ${when(this.editTogether, () => html`Save All`, () => html`Save`)}
			</button>
			${when(source?.source.type !== "personal", () => html`
			<logbook-popover
				class="item-actions"
				placement="bottom-end"
			>
				<button
					aria-label="Instruction actions"
					class="actions-trigger"
					slot="trigger"
					title="Instruction actions"
					type="button"
				>
					${renderIcon("more")}
				</button>
				<div class="actions-menu">
					<button
						data-popover-close
						data-reset-instruction
						?disabled=${this.busy || store.instructionSaving.get()}
						type="button"
						@click=${() => this.emit("item-reset")}
					>
						${renderIcon("restore")} Reset to Default
					</button>
				</div>
			</logbook-popover>
			`)}
			`)}
		</header>
		`;
	}
}

/** Tab list of the instruction views. Event: `view-select` (`{ view }`). */
export class InstructionsViewTabs extends InstructionsPart {
	static properties = { activeView: { attribute: false } };
	public activeView: InstructionView = "edit";

	override render() {
		return html`
		<div class="item-views" role="tablist" aria-label="Instruction views" @keydown=${onTablistKeyDown}>
			${repeat(views, (view) => view.id, (view) => html`
			<button
				id=${`${view.id}-tab`}
				role="tab"
				aria-controls=${`${view.id}-panel`}
				aria-selected=${String(this.activeView === view.id)}
				tabindex=${this.activeView === view.id ? 0 : -1}
				data-instruction-view=${view.id}
				@click=${() => this.emit("view-select", { view: view.id })}
			>
				${view.label}
			</button>
			`)}
		</div>
		`;
	}
}

customElements.define("agent-logbook-instructions-item-header", InstructionsItemHeader);
customElements.define("agent-logbook-instructions-view-tabs", InstructionsViewTabs);
