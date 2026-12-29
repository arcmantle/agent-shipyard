import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";
import {
	BUILT_IN_ANIMATIONS,
	BUILT_IN_ANIMATIONS_BY_SLUG,
	CANVAS_TYPES_DTS,
	DEFAULT_ANIMATION_SLUG,
	getBuiltInAnimation
} from "./animations.js";
import { extractCanvasParameters } from "./canvas-parameters.js";
import { buildCanvasWorkerSource } from "./canvas-worker-source.js";

const animationsDir = resolve(import.meta.dirname, "../../animations");

function readNormalized(fileName: string): string {
	return readFileSync(resolve(animationsDir, fileName), "utf8").replace(/\r\n/g, "\n").replace(/\n+$/, "");
}

describe("Built-in animations (./animations)", () => {
	it("exports all 11 built-in animations directly from theme-studio/animations/", () => {
		expect(BUILT_IN_ANIMATIONS).toHaveLength(11);
		expect(DEFAULT_ANIMATION_SLUG).toBe("constellation-mesh");

		const slugs = BUILT_IN_ANIMATIONS.map((item) => item.slug);
		expect(slugs).toEqual([
			"constellation-mesh",
			"milky-way-constellations",
			"topographic-contours",
			"slime-simulation",
			"solar-system",
			"supernova-clash",
			"fireflies",
			"matrix-rain",
			"snowfall",
			"gusts-of-wind",
			"arrakis-sandworm"
		]);

		for (const animation of BUILT_IN_ANIMATIONS) {
			expect(animation.name.length).toBeGreaterThan(0);
			expect(animation.description.length).toBeGreaterThan(0);
			expect(animation.fileName).toBe(`${animation.slug}.ts`);
			expect(animation.sourceTs).toBe(readNormalized(animation.fileName));
			expect(BUILT_IN_ANIMATIONS_BY_SLUG[animation.slug]).toBe(animation);
			expect(getBuiltInAnimation(animation.slug)).toBe(animation);
		}
	});

	it("reports accurate 2d, webgl2, and webgpu context types for each built-in animation", () => {
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["constellation-mesh"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["milky-way-constellations"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["topographic-contours"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["slime-simulation"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["solar-system"].contextType).toBe("2d");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["supernova-clash"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["fireflies"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["matrix-rain"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["snowfall"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["gusts-of-wind"].contextType).toBe("webgpu");
		expect(BUILT_IN_ANIMATIONS_BY_SLUG["arrakis-sandworm"].contextType).toBe("webgpu");
	});

	it("returns undefined for unknown animation slugs and Object.prototype keys", () => {
		expect(getBuiltInAnimation("unknown-script")).toBeUndefined();
		expect(getBuiltInAnimation("toString")).toBeUndefined();
		expect(getBuiltInAnimation("constructor")).toBeUndefined();
		expect(getBuiltInAnimation("__proto__")).toBeUndefined();
	});

	it("exports CANVAS_TYPES_DTS matching theme-studio/animations/canvas-types.d.ts", () => {
		expect(CANVAS_TYPES_DTS).toBe(readNormalized("canvas-types.d.ts"));
		expect(CANVAS_TYPES_DTS).toContain("interface CanvasBaseApi");
		expect(CANVAS_TYPES_DTS).toContain("type CanvasContextType");
	});

	it("produces valid animation sources whose parameters extract cleanly", () => {
		for (const animation of BUILT_IN_ANIMATIONS) {
			const params = extractCanvasParameters(animation.sourceTs);
			expect(params).not.toBeNull();
			expect(params!.length).toBeGreaterThan(0);
		}
	});

	it("exposes supernova-clash tuning parameters and builds a valid worker bundle", () => {
		const supernova = BUILT_IN_ANIMATIONS_BY_SLUG["supernova-clash"];
		const params = extractCanvasParameters(supernova.sourceTs);
		expect(params?.map((p) => p.key)).toEqual([
			"speed",
			"variability",
			"starDensity",
			"planetDensity"
		]);
		const workerSource = buildCanvasWorkerSource(supernova.sourceTs);
		expect(workerSource).toContain("SupernovaClashAnimation");
		expect(workerSource).toContain("resolveWaveCollisions");
	});

	it("exposes arrakis-sandworm WebGPU parameters and builds a valid worker bundle", () => {
		const arrakis = BUILT_IN_ANIMATIONS_BY_SLUG["arrakis-sandworm"];
		expect(arrakis.contextType).toBe("webgpu");
		const params = extractCanvasParameters(arrakis.sourceTs);
		expect(params?.map((p) => p.key)).toEqual([
			"mouseInteraction",
			"wormCount",
			"speed",
			"wormSize",
			"breachFrequency",
			"trailPersistence",
			"windDust",
			"resolutionScale"
		]);
		const workerSource = buildCanvasWorkerSource(arrakis.sourceTs);
		expect(workerSource).toContain("ArrakisSandwormAnimation");
		expect(workerSource).toContain("SAND_SIM_WGSL");
		expect(workerSource).toContain("PARTICLE_WGSL");
	});
});
