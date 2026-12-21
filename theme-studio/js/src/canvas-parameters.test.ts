import { describe, expect, it } from "vitest";
import {
	STARTER_CANVAS_SCRIPT_TS,
	extractCanvasParameters,
	hasCustomCanvasParamValues,
	resolveCanvasParamValues
} from "./index.js";

describe("canvas-parameters", () => {
	it("extracts typed parameter definitions statically and clamps numeric defaults", () => {
		const sourceTs = `
			// Example: export const parameters = notValid()
			/* export const parameters = ignoredBlock */
			export const parameters: CanvasParameters = {
				enabled: { type: 'boolean', label: 'Enabled', default: true, description: 'Toggle glow' },
				density: { type: 'number', label: 'Density', default: 500, min: 10, max: 100, step: 5 },
				palette: {
					type: 'select',
					label: 'Palette',
					default: 'ocean',
					options: ['ocean', { value: 'ember', label: 'Warm Ember' }, 'ocean']
				},
				tint: { type: 'color', label: 'Tint', default: '#3366ff' },
				caption: { type: 'string', label: 'Caption', default: 'Drift', placeholder: 'Enter label' }
			};
			export function render() {}
		`;

		const defs = extractCanvasParameters(sourceTs);
		expect(defs).not.toBeNull();
		expect(defs).toEqual([
			{ key: "enabled", type: "boolean", label: "Enabled", description: "Toggle glow", default: true },
			{ key: "density", type: "number", label: "Density", default: 100, min: 10, max: 100, step: 5 },
			{
				key: "palette",
				type: "select",
				label: "Palette",
				default: "ocean",
				options: [
					{ value: "ocean", label: "ocean" },
					{ value: "ember", label: "Warm Ember" }
				]
			},
			{ key: "tint", type: "color", label: "Tint", default: "#3366ff" },
			{ key: "caption", type: "string", label: "Caption", default: "Drift", placeholder: "Enter label" }
		]);

		const resolved = resolveCanvasParamValues(defs!, {
			enabled: false,
			density: 2,
			palette: "unknown",
			tint: "   ",
			caption: "Wave"
		});
		expect(resolved).toEqual({
			enabled: false,
			density: 10,
			palette: "ocean",
			tint: "#3366ff",
			caption: "Wave"
		});
		expect(hasCustomCanvasParamValues(defs!, resolved)).toBe(true);
		expect(hasCustomCanvasParamValues(defs!, resolveCanvasParamValues(defs!, {}))).toBe(false);
	});

	it("returns null on syntax errors or dynamic expressions and empty array when no parameters export exists", () => {
		expect(extractCanvasParameters("export function render() {}")).toEqual([]);
		expect(extractCanvasParameters("export const parameters = { count: compute() };")).toBeNull();
		expect(extractCanvasParameters("export const parameters = { broken")).toBeNull();
	});

	it("provides a neutral starter script with Canvas* types and extractable parameters", () => {
		expect(STARTER_CANVAS_SCRIPT_TS).not.toContain("Quartermaster");
		expect(STARTER_CANVAS_SCRIPT_TS).toContain("CanvasParameters");
		const defs = extractCanvasParameters(STARTER_CANVAS_SCRIPT_TS);
		expect(defs).not.toBeNull();
		expect(defs?.map((d) => d.key)).toEqual(["waves", "speed", "showFill"]);
	});
});
