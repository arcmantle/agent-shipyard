import { afterEach, describe, expect, it } from "vitest";
import type { CanvasParameterEntry } from "@arcmantle/theme-studio";
import type { CanvasParamsChangeDetail, LogbookSelect, ThemeCanvasParamsForm } from "./index.js";
import "./index.js";

describe("theme-canvas-params-form", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("renders inputs for all parameter types, emits params-change on edit, and resets defaults", async () => {
		const parameters: CanvasParameterEntry[] = [
			{ key: "glow", type: "boolean", label: "Glow", default: false },
			{ key: "waves", type: "number", label: "Waves", default: 4, min: 1, max: 10, step: 1 },
			{ key: "seed", type: "number", label: "Seed", default: 10, min: 1 },
			{
				key: "style",
				type: "select",
				label: "Style",
				default: "soft",
				options: [
					{ value: "soft", label: "Soft" },
					{ value: "sharp", label: "Sharp" }
				]
			},
			{ key: "tint", type: "color", label: "Tint", default: "#2e70e5" },
			{ key: "label", type: "string", label: "Label", default: "Hello" }
		];

		const form = document.createElement("theme-canvas-params-form") as ThemeCanvasParamsForm;
		form.parameters = parameters;
		form.values = {};
		document.body.append(form);
		await form.updateComplete;

		const changes: CanvasParamsChangeDetail[] = [];
		form.addEventListener("params-change", (e) => {
			changes.push((e as CustomEvent<CanvasParamsChangeDetail>).detail);
		});

		const checkbox = form.shadowRoot?.querySelector<HTMLInputElement>('input[type="checkbox"][data-param-key="glow"]');
		expect(checkbox).not.toBeNull();
		checkbox!.checked = true;
		checkbox!.dispatchEvent(new Event("change"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.glow).toBe(true);

		const range = form.shadowRoot?.querySelector<HTMLInputElement>('input[type="range"][data-param-key="waves"]');
		expect(range).not.toBeNull();
		range!.value = "7";
		range!.dispatchEvent(new Event("input"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.waves).toBe(7);

		// Unbounded number clamps out-of-range value on commit.
		const numInput = form.shadowRoot?.querySelector<HTMLInputElement>('input[type="number"][data-param-key="seed"]');
		expect(numInput).not.toBeNull();
		numInput!.value = "-5";
		numInput!.dispatchEvent(new Event("change"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.seed).toBe(1);

		const select = form.shadowRoot?.querySelector<LogbookSelect>('logbook-select[data-param-key="style"]');
		expect(select).not.toBeNull();
		select!.value = "sharp";
		select!.dispatchEvent(new Event("change"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.style).toBe("sharp");

		const colorText = form.shadowRoot?.querySelector<HTMLInputElement>('input[type="text"][data-param-key="tint"]');
		expect(colorText).not.toBeNull();
		colorText!.value = "#ff00aa";
		colorText!.dispatchEvent(new Event("input"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.tint).toBe("#ff00aa");

		const stringInput = form.shadowRoot?.querySelector<HTMLInputElement>('input[type="text"][data-param-key="label"]');
		expect(stringInput).not.toBeNull();
		stringInput!.value = "Aurora";
		stringInput!.dispatchEvent(new Event("input"));
		await form.updateComplete;
		expect(changes.at(-1)?.values.label).toBe("Aurora");

		const resetBtn = form.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="reset-canvas-params"]');
		expect(resetBtn).not.toBeNull();
		resetBtn!.click();
		await form.updateComplete;

		expect(changes.at(-1)?.values).toEqual({
			glow: false,
			waves: 4,
			seed: 10,
			style: "soft",
			tint: "#2e70e5",
			label: "Hello"
		});
	});
});
