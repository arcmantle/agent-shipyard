import { describe, expect, it } from "vitest";
import { normalizeBackgroundImageCrop } from "./backgrounds.js";

describe("normalizeBackgroundImageCrop", () => {
	it("keeps the crop inside the image and drops a crop that hides nothing", () => {
		expect(normalizeBackgroundImageCrop({ x: 0.9, y: -1, width: 0.5, height: 0.01 })).toEqual({
			x: 0.5,
			y: 0,
			width: 0.5,
			height: 0.05
		});
		expect(normalizeBackgroundImageCrop({ x: 0.2, y: 0.2, width: 3, height: 1 })).toBeNull();
		expect(normalizeBackgroundImageCrop({ x: 0, y: 0, width: Number.NaN, height: 1 })).toBeNull();
	});
});
