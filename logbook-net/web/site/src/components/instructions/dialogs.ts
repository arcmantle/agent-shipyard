import { html, type PropertyValues } from "lit";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import { diffLines } from "diff";
import { instructionText } from "@agent-logbook/core/instructions";
import type {
	InstructionDependencyInspection, InstructionManagedItem, InstructionResetInspection, InstructionSourceResult
} from "@agent-logbook/core/instructions";
import type { AgentLogbookStore, SiteInstructionResetAllInspection } from "../../services/agent-logbook-store.js";
import { renderIcon } from "../icons.js";
import "./save-error.js";
import { InstructionsPart, renderDiff } from "./part.js";

/** Base of the dialog parts: opens the modal `dialog` after each render. The workspace mounts a dialog part only while its dialog is needed. */
class InstructionsDialog extends InstructionsPart {
	protected override updated(_changed: PropertyValues) {
		const dialog = this.querySelector("dialog");
		if (dialog && !dialog.open) dialog.showModal();
	}
}

/** Restore dialog of a history revision. Events: `dialog-cancel`, `dialog-confirm`. */
export class InstructionsRestoreDialog extends InstructionsDialog {
	static properties = {
		store: { attribute: false }, source: { attribute: false }, revision: { attribute: false }, impact: { attribute: false },
		error: { type: String }, dirty: { type: Boolean }
	};
	public store!: AgentLogbookStore;
	public source: InstructionSourceResult | null = null;
	public revision: InstructionSourceResult | null = null;
	public impact: InstructionDependencyInspection | null = null;
	public error = "";
	public dirty = false;

	protected onCancel(event?: Event) {
		event?.preventDefault();
		this.emit("dialog-cancel");
	}

	override render() {
		const source = this.source;
		const revision = this.revision;
		const saving = this.store.instructionSaving.get();
		const changes = source && revision ? diffLines(instructionText(source), instructionText(revision)) : [];
		return html`
		<dialog class="restore-dialog" aria-labelledby="restore-dialog-title" @cancel=${this.onCancel}>
			<h2 id="restore-dialog-title">Restore revision ${revision?.source.revision}</h2>
			<p>${source?.key} / Expected revision ${source?.source.revision}</p>
			${when(this.dirty, () => html`<p>Unsaved changes will be discarded only if restore succeeds.</p>`)}
			<h3>Proposed source changes</h3>
			<p>Removed from saved source (-) / Added by restore (+)</p>
			<pre class="inline-diff" aria-label="Proposed source changes">${renderDiff(changes)}</pre>
			<h3>Affected instructions</h3>
			${when(this.impact, () => html`
				<ul>${map([...new Set([source!.key, ...this.impact!.affectedInstructions])], (key) => html`<li>${key}</li>`)}</ul>
			`, () => when(!this.error, () => html`<p role="status">Loading impact...</p>`))}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			<div class="navigation-actions">
				<button data-cancel-restore ?disabled=${saving} @click=${this.onCancel}>Cancel</button>
				<button data-confirm-restore ?disabled=${!this.impact || saving} @click=${() => this.emit("dialog-confirm")}>
					${renderIcon("restore")} Restore
				</button>
			</div>
		</dialog>
		`;
	}
}

/** Reset dialog (one instruction or Reset All). Events: `dialog-cancel`, `dialog-confirm`, `dialog-refresh`. */
export class InstructionsResetDialog extends InstructionsDialog {
	static properties = {
		store: { attribute: false }, inspection: { attribute: false }, allInspection: { attribute: false },
		all: { type: Boolean }, error: { type: String }, completed: { type: Boolean }, dirty: { type: Boolean }
	};
	public store!: AgentLogbookStore;
	public inspection: InstructionResetInspection | null = null;
	public allInspection: SiteInstructionResetAllInspection | null = null;
	public all = false;
	public error = "";
	public completed = false;
	public dirty = false;

	protected onCancel(event?: Event) {
		event?.preventDefault();
		this.emit("dialog-cancel");
	}

	override render() {
		const inspection = this.inspection;
		const allInspection = this.allInspection;
		const ready = !!inspection || !!allInspection;
		const saving = this.store.instructionSaving.get();
		const changes = inspection ? diffLines(instructionText(inspection.currentSource), instructionText(inspection.proposedSource)) : [];
		return html`
		<dialog class="reset-dialog" aria-labelledby="reset-dialog-title" @cancel=${this.onCancel}>
			<h2 id="reset-dialog-title">${when(this.all, () => html`Reset All`, () => html`Reset to Default`)}</h2>
			${when(!this.all, () => html`<p>Fragment overrides remain unchanged.</p>`)}
			${when(this.dirty, () => html`<p>Unsaved changes will be discarded only if reset succeeds.</p>`)}
			${when(inspection, () => html`
				<p>${inspection!.key} / Default version ${inspection!.version} / Expected revision ${inspection!.currentSource.source.revision}</p>
				<h3>Proposed source changes</h3>
				<pre class="inline-diff">${renderDiff(changes)}</pre>
				<h3>Retained modified fragments</h3>
				<ul>${map(inspection!.modifiedFragments, (key) => html`<li>${key}</li>`)}</ul>
				<h3>Affected instructions</h3>
				<ul>${map(inspection!.affectedInstructions, (key) => html`<li>${key}</li>`)}</ul>
			`)}
			${when(allInspection, () => html`
				<p>Default version ${allInspection!.version}. Official defaults and other owners remain unchanged.</p>
				<h3>Overrides to reset</h3>
				${map(allInspection!.overrides, (item) => html`
					<h4>${item.currentSource.key}</h4>
					<p>Expected revision ${item.currentSource.source.revision}</p>
					<pre>${instructionText(item.currentSource)}</pre>
					<p>Replacement</p>
					${when(item.proposedSource, () => html`<pre>${instructionText(item.proposedSource!)}</pre>`, () => html`<p>Remove override; no default in this release.</p>`)}
				`)}
				<h3>Personal fragments to remove</h3>
				<ul>${map(allInspection!.personalFragments, (item) => html`<li>${item.key} / Expected revision ${item.source.revision}</li>`)}</ul>
				<h3>Affected instructions</h3>
				<ul>${map(allInspection!.affectedInstructions, (key) => html`<li>${key}</li>`)}</ul>
			`)}
			${when(!ready && !this.error, () => html`<p role="status">Loading impact...</p>`)}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			<div class="navigation-actions">
				${when(this.error, () => html`
				<button data-refresh-reset ?disabled=${saving} @click=${() => this.emit("dialog-refresh")}>
					${renderIcon("sync")} ${when(this.completed, () => html`Refresh instructions`, () => html`Refresh impact`)}
				</button>
				`)}
				<button data-cancel-reset ?disabled=${saving} @click=${this.onCancel}>Cancel</button>
				<button data-confirm-reset ?disabled=${!ready || !!this.error || saving} @click=${() => this.emit("dialog-confirm")}>
					${renderIcon("restore")} ${when(this.all, () => html`Reset All`, () => html`Reset to Default`)}
				</button>
			</div>
		</dialog>
		`;
	}
}

/** Create or remove dialog of a fragment. Events: `dialog-cancel`, `dialog-key` (`{ key }`), `dialog-create`, `dialog-confirm`. */
export class InstructionsFragmentDialog extends InstructionsDialog {
	static properties = {
		store: { attribute: false }, creating: { type: Boolean }, removing: { attribute: false }, fragmentKey: { type: String },
		error: { type: String }, conflict: { attribute: false }, references: { attribute: false }, dirty: { type: Boolean }
	};
	public store!: AgentLogbookStore;
	public creating = false;
	public removing: InstructionManagedItem | null = null;
	public fragmentKey = "fragment/";
	public error = "";
	public conflict: InstructionSourceResult | null = null;
	public references: string[] = [];
	public dirty = false;

	protected onCancel(event?: Event) {
		event?.preventDefault();
		this.emit("dialog-cancel");
	}

	protected onSubmit(event: Event) {
		event.preventDefault();
		this.emit("dialog-create");
	}

	override render() {
		const saving = this.store.instructionSaving.get();
		return html`
		<dialog class="fragment-dialog" aria-labelledby="fragment-dialog-title" @cancel=${this.onCancel}>
			<form @submit=${this.onSubmit}>
				<h2 id="fragment-dialog-title">${when(this.creating, () => html`Create fragment`, () => html`Remove fragment`)}</h2>
				${when(this.creating, () => html`
				<label>
					Fragment key
					<input
						aria-label="Fragment key"
						required
						pattern="fragment/.+"
						.value=${this.fragmentKey}
						?disabled=${saving}
						@input=${(event: Event) => this.emit("dialog-key", { key: (event.target as HTMLInputElement).value })}
					>
				</label>
				`, () => html`
				<p>Remove ${this.removing?.key}?</p>
				${when(this.dirty && this.removing?.key === this.store.selectedInstructionKey.get(), () => html`
					<p>Unsaved changes will be discarded only if removal succeeds.</p>
				`)}
				`)}
				${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
				${when(this.references.length, () => html`
					<h3>Affected instructions</h3>
					<ul>${map(this.references, (key) => html`<li>${key}</li>`)}</ul>
				`)}
				${when(this.conflict, () => html`
					<p>Requested revision ${this.removing?.source.revision}. Saved revision ${this.conflict?.source.revision}.</p>
					<pre>${this.conflict ? instructionText(this.conflict) : ""}</pre>
				`)}
				<div class="navigation-actions">
					<button type="button" data-cancel-fragment ?disabled=${saving} @click=${this.onCancel}>Cancel</button>
					${when(this.creating, () => html`
					<button type="submit" data-confirm-create-fragment ?disabled=${saving}>Create</button>
					`, () => html`
					<button type="button" data-confirm-remove-fragment ?disabled=${saving} @click=${() => this.emit("dialog-confirm")}>
						${renderIcon("delete")} Remove
					</button>
					`)}
				</div>
			</form>
		</dialog>
		`;
	}
}

/** Unsaved-changes dialog. Events: `dialog-cancel`, `dialog-discard`, `dialog-save`, and the save error events. */
export class InstructionsNavigationDialog extends InstructionsDialog {
	static properties = { store: { attribute: false }, busy: { type: Boolean }, editTogether: { type: Boolean } };
	public store!: AgentLogbookStore;
	public busy = false;
	public editTogether = false;

	protected onCancel(event?: Event) {
		event?.preventDefault();
		this.emit("dialog-cancel");
	}

	protected onKeyDown(event: KeyboardEvent) {
		if (event.key !== "Escape") return;
		event.preventDefault();
		event.stopPropagation();
		this.emit("dialog-cancel");
	}

	override render() {
		const disabled = this.busy || this.store.instructionSaving.get();
		return html`
		<dialog
			class="navigation-dialog"
			role="dialog"
			aria-modal="true"
			aria-labelledby="unsaved-title"
			@cancel=${this.onCancel}
			@keydown=${this.onKeyDown}
		>
			<h2 id="unsaved-title">Unsaved changes</h2>
			<agent-logbook-instructions-save-error .store=${this.store} .busy=${this.busy}></agent-logbook-instructions-save-error>
			<div class="navigation-actions">
				<button autofocus data-cancel-navigation ?disabled=${disabled} @click=${this.onCancel}>Cancel</button>
				<button data-discard-navigation ?disabled=${disabled} @click=${() => this.emit("dialog-discard")}>
					${when(this.editTogether, () => html`Discard All`, () => html`Discard`)}
				</button>
				<button data-save-navigation ?disabled=${disabled} @click=${() => this.emit("dialog-save")}>
					${renderIcon("save")} ${when(this.editTogether, () => html`Save All`, () => html`Save`)}
				</button>
			</div>
		</dialog>
		`;
	}
}

customElements.define("agent-logbook-instructions-restore-dialog", InstructionsRestoreDialog);
customElements.define("agent-logbook-instructions-reset-dialog", InstructionsResetDialog);
customElements.define("agent-logbook-instructions-fragment-dialog", InstructionsFragmentDialog);
customElements.define("agent-logbook-instructions-navigation-dialog", InstructionsNavigationDialog);
