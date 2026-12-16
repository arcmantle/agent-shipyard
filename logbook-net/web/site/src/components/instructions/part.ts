import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, html, type TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { ifDefined } from "lit/directives/if-defined.js";
import { map } from "lit/directives/map.js";
import type { InstructionSource } from "@agent-logbook/core/instructions";
import type { diffLines } from "diff";

/**
 * Base class of the Instructions sub-components.
 * A part renders into the light DOM of its parent, so the Instructions workspace keeps one style scope
 * and one set of DOM selectors, and the parts stay small and free of workspace state.
 */
export class InstructionsPart extends SignalWatcher(LitElement) {
	protected override createRenderRoot() {
		return this;
	}

	override connectedCallback() {
		super.connectedCallback();
		this.dataset.part = "";
	}

	/** Dispatches an event that the Instructions workspace handles. */
	protected emit<T>(name: string, detail?: T) {
		this.dispatchEvent(new CustomEvent(name, { detail, bubbles: true }));
	}
}

export function itemName(key: string) {
	return key.slice(key.indexOf("/") + 1);
}

export function sourceLabel(source: InstructionSource) {
	return source.type === "default" ? "Default" : "Personal edits";
}

/** Renders the added and removed lines of a line diff. `labels` sets the ARIA labels when it is given. */
export function renderDiff(changes: ReturnType<typeof diffLines>, labels?: { added: string; removed: string }): TemplateResult {
	return html`${map(changes, (change) => choose(change.added ? "added" : change.removed ? "removed" : "unchanged", [
		["added", () => html`<ins aria-label=${ifDefined(labels?.added)}>${change.value}</ins>`],
		["removed", () => html`<del aria-label=${ifDefined(labels?.removed)}>${change.value}</del>`]
	], () => html`<span>${change.value}</span>`))}`;
}
