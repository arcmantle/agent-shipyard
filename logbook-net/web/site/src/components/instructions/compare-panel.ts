import { html } from "lit";
import { when } from "lit/directives/when.js";
import { diffLines } from "diff";
import { instructionText } from "@agent-logbook/core/instructions";
import type { InstructionComparison } from "@agent-logbook/core/instructions";
import { renderIcon } from "../icons.js";
import { InstructionsPart, renderDiff } from "./part.js";

/** Compare tab: the saved source against the applicable default. Event: `panel-refresh`. */
export class InstructionsComparePanel extends InstructionsPart {
	static properties = { comparison: { attribute: false }, loading: { type: Boolean }, error: { type: String } };
	public comparison: InstructionComparison | null = null;
	public loading = false;
	public error = "";

	override render() {
		const comparison = this.comparison;
		const originalVersion = comparison?.currentSource.source.type === "override"
			? comparison.currentSource.source.defaultVersion : null;
		const changes = comparison?.defaultSource
			? diffLines(instructionText(comparison.defaultSource), instructionText(comparison.currentSource)) : [];
		return html`
		<section id="compare-panel" role="tabpanel" aria-labelledby="compare-tab">
			<div class="preview-toolbar">
				<span>Saved source</span>
				<button
					aria-label="Refresh comparison"
					title="Refresh comparison"
					?disabled=${this.loading}
					@click=${() => this.emit("panel-refresh")}
				>
					${renderIcon("sync")}
				</button>
			</div>
			${when(this.loading, () => html`<p role="status">Loading comparison...</p>`)}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			${when(comparison, () => html`
			<section data-instruction-comparison aria-label="Default comparison">
				<p>Applicable default version ${comparison!.version}</p>
				${when(originalVersion, () => html`<p>Original default version ${originalVersion}</p>`)}
				${when(comparison!.newerDefaultVersions.length, () => html`<p class="update">Newer defaults: ${comparison!.newerDefaultVersions.join(", ")}</p>`)}
				${when(comparison!.defaultSource, () => html`
					${when(!comparison!.different, () => html`<p>No personal differences.</p>`)}
					<p class="diff-legend">Removed from default (-) / Added in saved source (+)</p>
					<pre class="inline-diff" aria-label="Source differences">${renderDiff(changes, { added: "Added in saved source", removed: "Removed from default" })}</pre>
				`, () => html`
					<p>Personal fragment. No official default.</p>
					<pre>${instructionText(comparison!.currentSource)}</pre>
				`)}
			</section>
			`)}
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-compare-panel", InstructionsComparePanel);
