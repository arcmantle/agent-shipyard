import { describe, expect, it } from "vitest";
import { buildCanvasWorkerSource, extractCanvasParameters } from "@arcmantle/theme-studio";
import { BUILT_IN_CANVASES, findCanvasBySlug } from "./catalog.js";

describe("built-in canvas animations catalog", () => {
	it("loads all five built-in canvas scripts with valid parameters and worker builds", () => {
		expect(BUILT_IN_CANVASES).toHaveLength(5);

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
});
