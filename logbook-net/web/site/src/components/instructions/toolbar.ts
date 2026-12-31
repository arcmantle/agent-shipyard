import { html } from "lit";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import "../theme-studio/popover.js";
import { instructionText } from "@agent-logbook/core/instructions";
import type { InstructionSourceResult } from "@agent-logbook/core/instructions";
import type { AgentLogbookStore } from "../../services/agent-logbook-store.js";
import { getHostedSession } from "../../services/hosted-session.js";
import { renderIcon } from "../icons.js";
import { InstructionsPart } from "./part.js";

/**
 * Page header of the Instructions workspace: title, Edit Together entry, owner, default version and the set actions.
 * Events: `toolbar-edit-together`, `toolbar-reset-all`.
 */
export class InstructionsToolbar extends InstructionsPart {
	static properties = { store: { attribute: false }, editTogether: { type: Boolean }, busy: { type: Boolean } };
	public store!: AgentLogbookStore;
	public editTogether = false;
	public busy = false;

	protected formatOwnerLabel(owner: { type: "local" } | { type: "cloud"; tenantId: string; userId: string }): string {
		if (owner.type !== "cloud") return "Local profile";
		const accessibleTenant = this.store.accessibleTenants.get()?.tenants.find((candidate) => candidate.id === owner.tenantId);
		const configTenant = this.store.tenantById.get().get(owner.tenantId);
		const account = getHostedSession()?.account;
		const userLabel = account?.name || account?.username || this.store.activeDevUser.get() || owner.userId;
		const tenantLabel = accessibleTenant?.kind === "personal"
			? "Personal"
			: accessibleTenant?.displayName || configTenant?.displayName || accessibleTenant?.slug || owner.tenantId;
		return tenantLabel === userLabel ? userLabel : `${tenantLabel} / ${userLabel}`;
	}

	override render() {
		const store = this.store;
		const catalog = store.instructionCatalog.get();
		const owner = catalog?.owner;
		const ownerLabel = owner ? this.formatOwnerLabel(owner) : "";
		return html`
		<header class="page-header">
			<h1>Instructions</h1>
			${when(!this.editTogether, () => html`
			<button
				data-edit-together
				?disabled=${!catalog || this.busy || store.instructionSaving.get()}
				@click=${() => this.emit("toolbar-edit-together")}
			>
				${renderIcon("plus")} Edit Together
			</button>
			`)}
			${when(owner, () => html`
			<p>${ownerLabel}</p>
			<p>Default version ${catalog?.version}</p>
			`)}
			${when(catalog, () => html`
			<logbook-popover
				class="set-actions"
				placement="bottom-end"
			>
				<button
					aria-label="Instruction-set actions"
					class="actions-trigger"
					slot="trigger"
					title="Instruction-set actions"
					type="button"
				>
					${renderIcon("more")}
				</button>
				<div class="actions-menu">
					<button
						data-popover-close
						data-reset-all
						?disabled=${this.busy || store.instructionSaving.get() || store.instructionCatalogLoading.get()}
						type="button"
						@click=${() => this.emit("toolbar-reset-all")}
					>
						${renderIcon("restore")} Reset All
					</button>
				</div>
			</logbook-popover>
			`)}
		</header>
		`;
	}
}

/**
 * Edit Together staging bar: the pending items and the Inspect, Exit and Save All controls.
 * Events: `staging-inspect`, `staging-exit`, `staging-save-all`, `staging-open` (`{ key }`).
 */
export class InstructionsStagingBar extends InstructionsPart {
	static properties = {
		store: { attribute: false }, stagedItems: { attribute: false }, busy: { type: Boolean }, hasPending: { type: Boolean }
	};
	public store!: AgentLogbookStore;
	public stagedItems = new Map<string, { source: InstructionSourceResult; body: string }>();
	public busy = false;
	public hasPending = false;

	override render() {
		const disabled = this.busy || this.store.instructionSaving.get();
		return html`
		<section class="pending-changes" data-pending-changes aria-label="Pending changes">
			<div class="pending-toolbar">
			<h2>Edit Together</h2>
			<button
				aria-label="Inspect pending changes"
				title="Inspect pending changes"
				?disabled=${disabled}
				@click=${() => this.emit("staging-inspect")}
			>
				${renderIcon("sync")}
			</button>
			<button
				data-exit-together
				?disabled=${disabled}
				@click=${() => this.emit("staging-exit")}
			>
				${renderIcon("back")} Exit Edit Together
			</button>
			<button
				data-save-all
				?disabled=${!this.hasPending || disabled}
				@click=${() => this.emit("staging-save-all")}
			>
				${renderIcon("save")} Save All
			</button>
			</div>
			${map([...this.stagedItems], ([key, item]) => html`
			<details>
				<summary>${key} ${when(item.body !== item.source.body, () => html`Pending`)}</summary>
				<pre>${instructionText({ frontmatter: item.source.frontmatter, body: item.body })}</pre>
				<button
					data-pending-item=${key}
					@click=${() => this.emit("staging-open", { key })}
				>
					${renderIcon("openExternal")} Open
				</button>
			</details>
			`)}
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-toolbar", InstructionsToolbar);
customElements.define("agent-logbook-instructions-staging-bar", InstructionsStagingBar);
