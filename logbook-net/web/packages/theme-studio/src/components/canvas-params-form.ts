import { LitElement, css, html, type TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { live } from "lit/directives/live.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import {
	coerceCanvasParamValue,
	hasCustomCanvasParamValues,
	resolveCanvasParamValues,
	type CanvasBooleanParameterEntry,
	type CanvasColorParameterEntry,
	type CanvasNumberParameterEntry,
	type CanvasParameterEntry,
	type CanvasSelectParameterEntry,
	type CanvasStringParameterEntry
} from "../canvas-parameters.js";
import { themeStudioBaseStyles } from "../styles/studio-styles.js";
import { normalizeColorInput } from "../theme-engine.js";
import type { CanvasParamValue, CanvasParamValues } from "../types.js";

export interface CanvasParamsChangeDetail {
	values: CanvasParamValues;
}

export class ThemeCanvasParamsForm extends LitElement {
	static properties = {
		parameters: { attribute: false },
		values: { attribute: false },
		disabled: { type: Boolean },
		heading: { type: String }
	};

	public parameters: readonly CanvasParameterEntry[] = [];
	public values: CanvasParamValues = {};
	public disabled = false;
	public heading = "Animation Parameters";

	protected emitChange(nextValues: CanvasParamValues): void {
		this.dispatchEvent(
			new CustomEvent<CanvasParamsChangeDetail>("params-change", {
				detail: { values: nextValues },
				bubbles: true,
				composed: true
			})
		);
	}

	protected updateParam(key: string, value: CanvasParamValue): void {
		const resolved = resolveCanvasParamValues(this.parameters, this.values);
		const def = this.parameters.find((p) => p.key === key);
		if (!def) {
			return;
		}
		resolved[key] = coerceCanvasParamValue(def, value);
		this.values = resolved;
		this.emitChange(resolved);
	}

	protected handleBooleanChange(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key) {
			return;
		}
		this.updateParam(key, input.checked);
	}

	protected handleNumberInput(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key) {
			return;
		}
		const raw = input.value.trim();
		if (!raw) {
			return;
		}
		const num = Number(raw);
		if (!Number.isFinite(num)) {
			return;
		}
		const def = this.parameters.find((p) => p.key === key);
		if (!def || def.type !== "number") {
			return;
		}
		if (input.type === "number") {
			if ((def.min !== undefined && num < def.min) || (def.max !== undefined && num > def.max)) {
				return;
			}
		}
		this.updateParam(key, num);
	}

	protected handleNumberCommit(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key) {
			return;
		}
		const def = this.parameters.find((p) => p.key === key);
		if (!def || def.type !== "number") {
			return;
		}
		const raw = input.value.trim();
		const coerced = coerceCanvasParamValue(def, raw === "" ? undefined : Number(raw));
		input.value = String(coerced);
		this.updateParam(key, coerced);
	}

	protected handleSelectChange(event: Event): void {
		const select = event.target as HTMLSelectElement;
		const key = select.dataset.paramKey;
		if (!key) {
			return;
		}
		this.updateParam(key, select.value);
	}

	protected handleStringInput(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key) {
			return;
		}
		this.updateParam(key, input.value);
	}

	protected handleColorTextInput(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key || !input.value.trim()) {
			return;
		}
		this.updateParam(key, input.value.trim());
	}

	protected handleColorTextCommit(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.paramKey;
		if (!key) {
			return;
		}
		const def = this.parameters.find((p) => p.key === key);
		if (!def || def.type !== "color") {
			return;
		}
		const coerced = coerceCanvasParamValue(def, input.value);
		input.value = String(coerced);
		this.updateParam(key, coerced);
	}

	protected handleResetDefaults(): void {
		const defaults = resolveCanvasParamValues(this.parameters, {});
		this.values = defaults;
		this.emitChange(defaults);
	}

	protected formatNumberDisplay(def: CanvasNumberParameterEntry, value: number): string {
		if (def.step !== undefined && !Number.isInteger(def.step)) {
			const decimals = String(def.step).split(".")[1]?.length ?? 2;
			return value.toFixed(Math.min(4, decimals));
		}
		return String(value);
	}

	protected renderBooleanField(def: CanvasBooleanParameterEntry, value: boolean): TemplateResult {
		return html`
			<div class="param-field param-toggle-field">
				<label class="checkbox-label">
					<input
						type="checkbox"
						data-param-key=${def.key}
						?disabled=${this.disabled}
						.checked=${live(value)}
						@change=${this.handleBooleanChange}
					/>
					<span>${def.label}</span>
				</label>
				${when(Boolean(def.description), () => html`<div class="param-desc">${def.description}</div>`)}
			</div>
		`;
	}

	protected renderNumberField(def: CanvasNumberParameterEntry, value: number): TemplateResult {
		const hasSliderBounds = def.min !== undefined && def.max !== undefined && def.max > def.min;
		const inputId = `canvas-param-${def.key}`;

		return html`
			<div class="param-field">
				<label class="field-label" for=${inputId}>
					${def.label}${when(hasSliderBounds, () => html` (${this.formatNumberDisplay(def, value)})`)}
				</label>
				${when(
					hasSliderBounds,
					() => html`
						<input
							id=${inputId}
							type="range"
							data-param-key=${def.key}
							min=${String(def.min)}
							max=${String(def.max)}
							step=${String(def.step ?? "any")}
							?disabled=${this.disabled}
							.value=${live(String(value))}
							@input=${this.handleNumberInput}
						/>
					`,
					() => html`
						<input
							id=${inputId}
							type="number"
							class="text-input"
							data-param-key=${def.key}
							min=${def.min !== undefined ? String(def.min) : ""}
							max=${def.max !== undefined ? String(def.max) : ""}
							step=${def.step !== undefined ? String(def.step) : "any"}
							?disabled=${this.disabled}
							.value=${String(value)}
							@input=${this.handleNumberInput}
							@change=${this.handleNumberCommit}
						/>
					`
				)}
				${when(Boolean(def.description), () => html`<div class="param-desc">${def.description}</div>`)}
			</div>
		`;
	}

	protected renderSelectField(def: CanvasSelectParameterEntry, value: string): TemplateResult {
		const inputId = `canvas-param-${def.key}`;
		return html`
			<div class="param-field">
				<label class="field-label" for=${inputId}>${def.label}</label>
				<select
					id=${inputId}
					class="select-input"
					aria-label=${def.label}
					data-param-key=${def.key}
					?disabled=${this.disabled}
					.value=${live(value)}
					@change=${this.handleSelectChange}
				>
					${map(
						def.options,
						(option) => html`
							<option value=${option.value} ?selected=${option.value === value}>${option.label}</option>
						`
					)}
				</select>
				${when(Boolean(def.description), () => html`<div class="param-desc">${def.description}</div>`)}
			</div>
		`;
	}

	protected renderColorField(def: CanvasColorParameterEntry, value: string): TemplateResult {
		return html`
			<div class="param-field">
				<label class="field-label">${def.label}</label>
				<div class="color-row">
					<input
						type="color"
						aria-label=${`${def.label} color`}
						data-param-key=${def.key}
						?disabled=${this.disabled}
						.value=${normalizeColorInput(value, normalizeColorInput(def.default))}
						@input=${this.handleStringInput}
					/>
					<input
						type="text"
						class="text-input"
						aria-label=${def.label}
						data-param-key=${def.key}
						?disabled=${this.disabled}
						.value=${value}
						@input=${this.handleColorTextInput}
						@change=${this.handleColorTextCommit}
					/>
				</div>
				${when(Boolean(def.description), () => html`<div class="param-desc">${def.description}</div>`)}
			</div>
		`;
	}

	protected renderStringField(def: CanvasStringParameterEntry, value: string): TemplateResult {
		const inputId = `canvas-param-${def.key}`;
		return html`
			<div class="param-field">
				<label class="field-label" for=${inputId}>${def.label}</label>
				<input
					id=${inputId}
					type="text"
					class="text-input"
					data-param-key=${def.key}
					placeholder=${def.placeholder ?? ""}
					?disabled=${this.disabled}
					.value=${live(value)}
					@input=${this.handleStringInput}
				/>
				${when(Boolean(def.description), () => html`<div class="param-desc">${def.description}</div>`)}
			</div>
		`;
	}

	override render(): TemplateResult {
		const resolved = resolveCanvasParamValues(this.parameters, this.values);
		const isCustomized = hasCustomCanvasParamValues(this.parameters, resolved);

		return html`
			${when(
				this.parameters.length > 0,
				() => html`
					<div class="params-shell">
						<div class="params-head">
							<span class="params-title">${this.heading}</span>
							${when(
								isCustomized,
								() => html`
									<button
										type="button"
										class="button tiny-btn"
										data-action="reset-canvas-params"
										?disabled=${this.disabled}
										@click=${this.handleResetDefaults}
									>
										Reset defaults
									</button>
								`
							)}
						</div>
						<div class="params-grid">
							${map(this.parameters, (def) =>
								choose(def.type, [
									[
										"boolean",
										() => this.renderBooleanField(def as CanvasBooleanParameterEntry, Boolean(resolved[def.key]))
									],
									[
										"number",
										() => this.renderNumberField(def as CanvasNumberParameterEntry, Number(resolved[def.key]))
									],
									[
										"select",
										() => this.renderSelectField(def as CanvasSelectParameterEntry, String(resolved[def.key]))
									],
									[
										"color",
										() => this.renderColorField(def as CanvasColorParameterEntry, String(resolved[def.key]))
									],
									[
										"string",
										() => this.renderStringField(def as CanvasStringParameterEntry, String(resolved[def.key]))
									]
								])
							)}
						</div>
					</div>
				`
			)}
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		css`
			:host {
				display: block;
			}
			.params-shell {
				margin-top: 14px;
				padding-top: 12px;
				border-top: 1px solid var(--border-subtle);
			}
			.params-head {
				display: flex;
				align-items: center;
				justify-content: space-between;
				gap: 10px;
				margin-bottom: 10px;
			}
			.params-title {
				font-size: 12px;
				font-weight: 700;
				text-transform: uppercase;
				letter-spacing: 0.06em;
				color: var(--text-muted);
			}
			.params-grid {
				display: grid;
				grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
				gap: 12px;
			}
			.param-field {
				display: flex;
				flex-direction: column;
				gap: 4px;
			}
			.param-toggle-field {
				justify-content: center;
			}
			.param-desc {
				font-size: 11px;
				color: var(--text-muted);
			}
			.color-row {
				display: flex;
				align-items: center;
				gap: 8px;
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-canvas-params-form")) {
	customElements.define("theme-canvas-params-form", ThemeCanvasParamsForm);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-canvas-params-form": ThemeCanvasParamsForm;
	}
	interface HTMLElementEventMap {
		"params-change": CustomEvent<CanvasParamsChangeDetail>;
	}
}
