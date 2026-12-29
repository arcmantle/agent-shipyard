import { describe, expect, it } from "vitest";
import { buildCanvasWorkerSource, extractCanvasParameters, resolveCanvasParamValues } from "@arcmantle/theme-studio";
import "./canvas-params-form.js";
import type { PlaygroundCanvasParamsForm } from "./canvas-params-form.js";
import { BUILT_IN_CANVASES, findCanvasBySlug } from "./catalog.js";

describe("built-in canvas animations catalog", () => {
	it("loads all eleven built-in canvas scripts with valid parameters and worker builds", () => {
		expect(BUILT_IN_CANVASES).toHaveLength(11);

		for (const item of BUILT_IN_CANVASES) {
			expect(item.sourceTs.trim().length, item.slug).toBeGreaterThan(100);
			const params = extractCanvasParameters(item.sourceTs);
			expect(params, `${item.slug} should export parameters`).not.toBeNull();
			expect(params!.length, `${item.slug} should have parameters`).toBeGreaterThan(0);

			const workerSource = buildCanvasWorkerSource(item.sourceTs);
			expect(workerSource, `${item.slug} worker build`).toContain("render");
		}
	});

	it("resolves known slugs and falls back to the default canvas", () => {
		expect(findCanvasBySlug("solar-system").slug).toBe("solar-system");
		expect(findCanvasBySlug("unknown-slug").slug).toBe("constellation-mesh");
	});

	it("exposes cameraMode with overview and tour options on solar-system", () => {
		const solar = findCanvasBySlug("solar-system");
		const params = extractCanvasParameters(solar.sourceTs);
		const cameraMode = params?.find((entry) => entry.key === "cameraMode");
		expect(cameraMode?.type).toBe("select");
		if (cameraMode?.type === "select") {
			expect(cameraMode.options.map((option) => option.value)).toEqual(["overview", "tour"]);
		}
		const mouseParallax = params?.find((entry) => entry.key === "mouseParallax");
		expect(mouseParallax?.type).toBe("boolean");
	});

	it("renders all supernova-clash parameter controls in theme-canvas-params-form", async () => {
		const supernova = findCanvasBySlug("supernova-clash");
		const params = extractCanvasParameters(supernova.sourceTs) ?? [];
		const form = document.createElement("theme-canvas-params-form") as PlaygroundCanvasParamsForm;
		document.body.appendChild(form);
		form.parameters = params;
		form.values = resolveCanvasParamValues(params, {});
		await form.updateComplete;

		const labels = Array.from(form.shadowRoot?.querySelectorAll(".param-label") ?? []).map(
			(el) => el.textContent?.trim()
		);
		expect(labels).toEqual([
			"Supernova Speed",
			"Supernova Variability",
			"Star Density",
			"Planet Density"
		]);
		form.remove();
	});
});
