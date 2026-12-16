import { html } from "lit";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import type { InstructionKind } from "@agent-logbook/core/instructions";
import type { AgentLogbookStore } from "../../services/agent-logbook-store.js";
import { renderIcon } from "../icons.js";
import { onTablistKeyDown } from "../tablist-keyboard.js";
import { InstructionsPart, itemName, sourceLabel } from "./part.js";

const categories: Array<{ kind: InstructionKind; label: string }> = [
	{ kind: "agent", label: "Agent" }, { kind: "skill", label: "Skills" }, { kind: "fragment", label: "Fragments" }
];

/**
 * Catalog list: category tabs, search, and the list of instructions.
 * Events: `catalog-category` (`{ kind }`), `catalog-select` (`{ key }`), `catalog-create-fragment`, `catalog-remove-fragment` (`{ key }`).
 */
export class InstructionsCatalog extends InstructionsPart {
	static properties = { store: { attribute: false }, busy: { type: Boolean } };
	public store!: AgentLogbookStore;
	public busy = false;

	protected onSearch(event: Event) {
		this.store.instructionSearch.set((event.target as HTMLInputElement).value);
	}

	override render() {
		const store = this.store;
		const catalog = store.instructionCatalog.get();
		const items = store.filteredInstructions.get();
		const loading = store.instructionCatalogLoading.get();
		return html`
		<section class="catalog" aria-label="Instruction catalog">
			<div class="categories" role="tablist" aria-label="Instruction categories" @keydown=${onTablistKeyDown}>
				${repeat(categories, (category) => category.kind, (category) => html`
				<button
					aria-selected=${String(store.instructionCategory.get() === category.kind)}
					tabindex=${store.instructionCategory.get() === category.kind ? 0 : -1}
					data-category=${category.kind}
					role="tab"
					@click=${() => this.emit("catalog-category", { kind: category.kind })}
				>
					${category.label}
				</button>
				`)}
			</div>
			<input
				aria-label="Search instructions"
				placeholder="Search instructions"
				type="search"
				.value=${store.instructionSearch.get()}
				@input=${this.onSearch}
			>
			${when(store.instructionCategory.get() === "fragment", () => html`
			<button
				aria-label="Create fragment"
				title="Create fragment"
				?disabled=${store.instructionSaving.get() || loading || !catalog}
				@click=${() => this.emit("catalog-create-fragment")}
			>
				${renderIcon("plus", { size: 16 })} Create fragment
			</button>
			`)}
			<div class="items">
				${when(loading, () => html`<p role="status">Loading instructions...</p>`)}
				${repeat(items, (item) => item.key, (item) => html`
				<div class="item-row">
				<button
					aria-pressed=${String(store.selectedInstructionKey.get() === item.key)}
					class="item"
					data-instruction-key=${item.key}
					@click=${() => this.emit("catalog-select", { key: item.key })}
				>
					<span class="item-name">${itemName(item.key)}</span>
					<span class="metadata">${sourceLabel(item.source)}</span>
					${when(item.releaseChanges?.newerDefaultAvailable, () => html`<span class="update">Newer default</span>`)}
				</button>
				${when(item.kind === "fragment" && item.source.type === "personal", () => html`
				<button
					aria-label=${`Remove ${item.key}`}
					title=${`Remove ${item.key}`}
					data-remove-fragment=${item.key}
					?disabled=${this.busy || store.instructionSaving.get()}
					@click=${() => this.emit("catalog-remove-fragment", { key: item.key })}
				>
					${renderIcon("delete", { size: 16 })}
				</button>
				`)}
				</div>
				`)}
				${when(!loading && !!catalog && !items.length, () => html`<p>No instructions found.</p>`)}
			</div>
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-catalog", InstructionsCatalog);
