import { html } from "lit";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import type { InstructionDependencyInspection, InstructionSourceResult } from "@agent-logbook/core/instructions";
import { renderIcon } from "../icons.js";
import { InstructionsPart, sourceLabel } from "./part.js";

/** Dependencies tab: included fragments and affected instructions. Events: `panel-refresh`, `open-instruction` (`{ key }`). */
export class InstructionsDependenciesPanel extends InstructionsPart {
	static properties = {
		inspection: { attribute: false }, source: { attribute: false }, loading: { type: Boolean }, error: { type: String }
	};
	public inspection: InstructionDependencyInspection | null = null;
	public source: InstructionSourceResult | null = null;
	public loading = false;
	public error = "";

	protected open(key: string) {
		this.emit("open-instruction", { key });
	}

	override render() {
		const inspection = this.inspection;
		const releaseChanges = this.source?.releaseChanges?.dependencies;
		return html`
		<section id="dependencies-panel" role="tabpanel" aria-labelledby="dependencies-tab">
			<div class="preview-toolbar">
				<span>Saved source</span>
				<button
					aria-label="Refresh dependencies"
					title="Refresh dependencies"
					?disabled=${this.loading}
					@click=${() => this.emit("panel-refresh")}
				>
					${renderIcon("sync")}
				</button>
			</div>
			${when(this.loading, () => html`<p role="status">Loading dependencies...</p>`)}
			${when(this.error, () => html`<p role="alert">${this.error}</p>`)}
			${when(inspection, () => html`
			<section data-instruction-dependencies>
				<p>Default version ${inspection!.version}</p>
				${when(releaseChanges && Object.values(releaseChanges).some((keys) => keys.length), () => html`
				<section aria-label="Release dependency changes">
					<h3>Release dependency changes</h3>
					${map(["added", "removed", "changed"] as const, (change) => when(releaseChanges![change].length, () => html`
						<p>${change[0].toUpperCase() + change.slice(1)}: ${releaseChanges![change].join(", ")}</p>
					`))}
				</section>
				`)}
				<h3>Included fragments</h3>
				${when(inspection!.dependencies.some((dependency) => !dependency.source), () => html`
					<p role="alert">Unresolved references</p>
				`)}
				<ul>
					${map(inspection!.dependencies, (dependency) => html`
					<li>
						<button
							data-open-instruction=${dependency.key}
							title=${`Open ${dependency.key}`}
							?disabled=${!dependency.source}
							@click=${() => this.open(dependency.key)}
						>
							${dependency.key} ${renderIcon("openExternal")}
						</button>
						<span>${when(dependency.direct, () => html`Direct`, () => html`Nested`)}</span>
						${when(!dependency.source, () => html`
							<span>${when(dependency.reason === "not-fragment", () => html`Not a fragment`, () => html`Missing fragment`)}</span>
						`)}
						${when(dependency.source, () => html`
							<span>${sourceLabel(dependency.source!)} / Revision ${dependency.source!.revision}</span>
						`)}
						${when(inspection!.modifiedFragments.includes(dependency.key), () => html`
							<span data-modified-fragment>Modified fragment</span>
						`)}
					</li>
					`)}
				</ul>
				${when(!inspection!.dependencies.length, () => html`<p>No included fragments.</p>`)}
				<h3>Affected instructions</h3>
				<ul>
					${map(inspection!.affectedInstructions, (key) => html`
					<li data-affected-instruction=${key}>
						<button
							data-open-instruction=${key}
							title=${`Open ${key}`}
							@click=${() => this.open(key)}
						>
							${key} ${renderIcon("openExternal")}
						</button>
					</li>
					`)}
				</ul>
				${when(!inspection!.affectedInstructions.length, () => html`<p>No affected instructions.</p>`)}
			</section>
			`)}
		</section>
		`;
	}
}

customElements.define("agent-logbook-instructions-dependencies-panel", InstructionsDependenciesPanel);
