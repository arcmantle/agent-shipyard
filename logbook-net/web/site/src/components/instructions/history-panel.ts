import { html } from "lit";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import { instructionText } from "@agent-logbook/core/instructions";
import type { InstructionHistory, InstructionSourceResult } from "@agent-logbook/core/instructions";
import { renderIcon } from "../icons.js";
import { InstructionsPart } from "./part.js";

/** History tab: saved revisions and the selected revision. Events: `panel-refresh`, `history-revision` (`{ revision }`), `history-restore`. */
export class InstructionsHistoryPanel extends InstructionsPart {
	static properties = {
		history: { attribute: false }, selected: { attribute: false }, loading: { type: Boolean }, error: { type: String }, busy: { type: Boolean }
	};
	public history: InstructionHistory | null = null;
	public selected: InstructionSourceResult | null = null;
	public loading = false;
	public error = "";
	public busy = false;

	override render() {
		return html`
		<section id="history-panel" role="tabpanel" aria-labelledby="history-tab">
			<div class="preview-toolbar">
				<span>Saved revisions</span>
				<button
					aria-label="Refresh history"
					title="Refresh history"
					?disabled=${this.loading}
					@click=${() => this.emit("panel-refresh")}
				>
					${renderIcon("sync")}
				</button>
			</div>
			${when(this.loading, () => html`<p role="status">Loading history...</p>`)}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			${when(this.history, () => html`
				<ul class="history-list">
					${repeat(this.history!.revisions, (revision) => revision.source.revision, (revision) => html`
					<li>
						<button
							data-history-revision=${revision.source.revision}
							aria-pressed=${String(this.selected?.source.revision === revision.source.revision)}
							?disabled=${this.loading}
							@click=${() => this.emit("history-revision", { revision: revision.source.revision })}
						>
							Revision ${revision.source.revision}
						</button>
					</li>
					`)}
				</ul>
				${when(!this.history!.revisions.length, () => html`<p>No saved revisions.</p>`)}
			`)}
			${when(this.selected, () => html`
				<section aria-label="Selected revision">
					<p>Revision ${this.selected!.source.revision} / Default version ${this.selected!.version}</p>
					<pre data-history-source>${instructionText(this.selected!)}</pre>
					<button
						data-restore-revision
						?disabled=${this.busy}
						@click=${() => this.emit("history-restore")}
					>
						${renderIcon("restore")} Restore
					</button>
				</section>
			`)}
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-history-panel", InstructionsHistoryPanel);
