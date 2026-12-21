import {
	coerceCanvasParamValue,
	hasCustomCanvasParamValues,
	normalizeColorInput,
	resolveCanvasParamValues,
	type CanvasBooleanParameterEntry,
	type CanvasColorParameterEntry,
	type CanvasNumberParameterEntry,
	type CanvasParamValue,
	type CanvasParamValues,
	type CanvasParameterEntry,
	type CanvasSelectParameterEntry,
	type CanvasStringParameterEntry
} from "@arcmantle/theme-studio";
import { LitElement, css, html, type TemplateResult } from "lit";
import { choose } from "lit/directives/choose.js";
import { live } from "lit/directives/live.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";

export interface CanvasParamsChangeDetail {
	values: CanvasParamValues;
}

export class PlaygroundCanvasParamsForm extends LitElement {
	public static override properties = {
		parameters: { attribute: false },
		values: { attribute: false },
		disabled: { type: Boolean },
		heading: { type: String }
	};

	public constructor() {
		super();
		this.parameters = [];
		this.values = {};
		this.disabled = false;
		this.heading = "Parameters";
	}

	public declare parameters: readonly CanvasParameterEntry[];
	public declare values: CanvasParamValues;
	public declare disabled: boolean;
	public declare heading: string;

	protected emitChange(nextValues: CanvasParamValues): void {
		this.dispatchEvent(
			new CustomEvent<CanvasParamsChangeDetail>("params-change", {
				detail: { values: nextValues },
				bubbles: true,
				composed: true
			})
		);
	}

	protected updateValue(entry: CanvasParameterEntry, raw: CanvasParamValue): void {
		const resolved = resolveCanvasParamValues(this.parameters, this.values);
		const coerced = coerceCanvasParamValue(entry, raw);
		this.emitChange({
			...resolved,
			[entry.key]: coerced
		});
	}

	protected handleReset(): void {
		this.emitChange(resolveCanvasParamValues(this.parameters, {}));
	}

	protected handleNumberInput(event: Event): void {
		const input = event.currentTarget as HTMLInputElement;
		const key = input.dataset.paramKey;
		const entry = this.parameters.find((item) => item.key === key);
		if (!entry) {
			return;
		}
		this.updateValue(entry, Number(input.value));
	}

	protected handleCheckboxChange(event: Event): void {
		const input = event.currentTarget as HTMLInputElement;
		const key = input.dataset.paramKey;
		const entry = this.parameters.find((item) => item.key === key);
		if (!entry) {
			return;
		}
		this.updateValue(entry, input.checked);
	}

	protected handleTextInput(event: Event): void {
		const input = event.currentTarget as HTMLInputElement;
		const key = input.dataset.paramKey;
		const entry = this.parameters.find((item) => item.key === key);
		if (!entry) {
			return;
		}
		this.updateValue(entry, input.value);
	}

	protected handleSelectChange(event: Event): void {
		const select = event.currentTarget as HTMLSelectElement;
		const key = select.dataset.paramKey;
		const entry = this.parameters.find((item) => item.key === key);
		if (!entry) {
			return;
		}
		this.updateValue(entry, select.value);
	}

	protected renderNumberField(entry: CanvasNumberParameterEntry, value: number): TemplateResult {
		const hasRange = entry.min !== undefined && entry.max !== undefined && entry.max > entry.min;
		const step = entry.step ?? (hasRange && entry.max! - entry.min! <= 5 ? 0.05 : 1);

		return html`
		<div class="param-row">
			<div class="param-head">
				<span class="param-label">${entry.label}</span>
				<span class="param-value">${value}</span>
			</div>
			${when(
				hasRange,
				() => html`
				<input
					?disabled=${this.disabled}
					class="range-input"
					data-param-key=${entry.key}
					max=${String(entry.max)}
					min=${String(entry.min)}
					step=${String(step)}
					type="range"
					.value=${live(String(value))}
					@input=${this.handleNumberInput}
				/>
				`,
				() => html`
				<input
					?disabled=${this.disabled}
					class="text-input"
					data-param-key=${entry.key}
					max=${entry.max !== undefined ? String(entry.max) : ""}
					min=${entry.min !== undefined ? String(entry.min) : ""}
					step=${String(step)}
					type="number"
					.value=${live(String(value))}
					@input=${this.handleNumberInput}
				/>
				`
			)}
		</div>
		`;
	}

	protected renderBooleanField(entry: CanvasBooleanParameterEntry, value: boolean): TemplateResult {
		return html`
		<label class="param-row toggle-row">
			<span class="param-label">${entry.label}</span>
			<input
				?checked=${live(value)}
				?disabled=${this.disabled}
				data-param-key=${entry.key}
				type="checkbox"
				@change=${this.handleCheckboxChange}
			/>
		</label>
		`;
	}

	protected renderColorField(entry: CanvasColorParameterEntry, value: string): TemplateResult {
		return html`
		<div class="param-row">
			<span class="param-label">${entry.label}</span>
			<div class="color-row">
				<input
					?disabled=${this.disabled}
					class="color-picker"
					data-param-key=${entry.key}
					type="color"
					.value=${live(normalizeColorInput(value))}
					@input=${this.handleTextInput}
				/>
				<input
					?disabled=${this.disabled}
					class="text-input"
					data-param-key=${entry.key}
					type="text"
					.value=${live(value)}
					@input=${this.handleTextInput}
				/>
			</div>
		</div>
		`;
	}

	protected renderSelectField(entry: CanvasSelectParameterEntry, value: string): TemplateResult {
		return html`
		<div class="param-row">
			<span class="param-label">${entry.label}</span>
			<select
				?disabled=${this.disabled}
				class="select-input"
				data-param-key=${entry.key}
				.value=${live(value)}
				@change=${this.handleSelectChange}
			>
				${map(
					entry.options,
					(option) => html`
					<option
						?selected=${option.value === value}
						value=${option.value}
					>
						${option.label}
					</option>
					`
				)}
			</select>
		</div>
		`;
	}

	protected renderStringField(entry: CanvasStringParameterEntry, value: string): TemplateResult {
		return html`
		<div class="param-row">
			<span class="param-label">${entry.label}</span>
			<input
				?disabled=${this.disabled}
				class="text-input"
				data-param-key=${entry.key}
				type="text"
				.value=${live(value)}
				@input=${this.handleTextInput}
			/>
		</div>
		`;
	}

	protected renderField(entry: CanvasParameterEntry, value: CanvasParamValue): TemplateResult {
		return html`
		${choose(entry.type, [
			["number", () => this.renderNumberField(entry as CanvasNumberParameterEntry, Number(value))],
			["boolean", () => this.renderBooleanField(entry as CanvasBooleanParameterEntry, Boolean(value))],
			["color", () => this.renderColorField(entry as CanvasColorParameterEntry, String(value))],
			["select", () => this.renderSelectField(entry as CanvasSelectParameterEntry, String(value))],
			["string", () => this.renderStringField(entry as CanvasStringParameterEntry, String(value))]
		])}
		`;
	}

	override render(): TemplateResult {
		const resolved = resolveCanvasParamValues(this.parameters, this.values);
		const isCustomized = hasCustomCanvasParamValues(this.parameters, resolved);

		return html`
		<div class="params-container">
			<div class="params-header">
				<span class="params-title">${this.heading}</span>
				${when(
					isCustomized,
					() => html`
					<button
						?disabled=${this.disabled}
						class="reset-btn"
						type="button"
						@click=${this.handleReset}
					>
						Reset
					</button>
					`
				)}
			</div>
			<div class="params-list">
				${map(this.parameters, (entry) => this.renderField(entry, resolved[entry.key]))}
			</div>
		</div>
		`;
	}

	static override styles = css`
	:host {
		display: block;
	}
	.params-container {
		display: flex;
		flex-direction: column;
		gap: 10px;
	}
	.params-header {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 8px;
	}
	.params-title {
		font-size: 11px;
		font-weight: 600;
		text-transform: uppercase;
		letter-spacing: 0.04em;
		color: var(--text-muted);
	}
	.reset-btn {
		padding: 3px 8px;
		border: 1px solid var(--border-strong);
		border-radius: 6px;
		background: var(--bg-elevated);
		color: var(--text-primary);
		font: inherit;
		font-size: 11px;
		font-weight: 600;
		cursor: pointer;
	}
	.reset-btn:hover {
		background: var(--bg-hover);
	}
	.params-list {
		display: flex;
		flex-direction: column;
		gap: 10px;
	}
	.param-row {
		display: flex;
		flex-direction: column;
		gap: 5px;
	}
	.toggle-row {
		flex-direction: row;
		align-items: center;
		justify-content: space-between;
	}
	.param-head {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 8px;
	}
	.param-label {
		font-size: 12px;
		font-weight: 500;
		color: var(--text-secondary);
	}
	.param-value {
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
		font-size: 11px;
		color: var(--text-muted);
	}
	.range-input {
		width: 100%;
		accent-color: var(--accent);
	}
	.color-row {
		display: flex;
		align-items: center;
		gap: 8px;
	}
	.color-picker {
		width: 32px;
		height: 28px;
		padding: 0;
		border: 1px solid var(--border-strong);
		border-radius: 6px;
		background: transparent;
		cursor: pointer;
	}
	.text-input,
	.select-input {
		width: 100%;
		padding: 5px 8px;
		border: 1px solid var(--border-strong);
		border-radius: 6px;
		background: var(--bg-elevated);
		color: var(--text-primary);
		font: inherit;
		font-size: 12px;
	}
	`;
}

if (typeof customElements !== "undefined" && !customElements.get("theme-canvas-params-form")) {
	customElements.define("theme-canvas-params-form", PlaygroundCanvasParamsForm);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-canvas-params-form": PlaygroundCanvasParamsForm;
	}
}
