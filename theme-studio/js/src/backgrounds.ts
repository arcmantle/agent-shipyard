import type { ThemeBackgroundImageCrop, ThemeBackgroundImageFit, ThemeBackgroundMode } from "./types.js";

export const THEME_BACKGROUND_IMAGE_FITS: readonly ThemeBackgroundImageFit[] = [
	"cover",
	"contain",
	"stretch",
	"center",
	"tile"
];

export const MIN_BACKGROUND_CROP_SIZE = 0.05;

export function backgroundModeUsesImage(mode: ThemeBackgroundMode | undefined): boolean {
	return mode === "image" || mode === "image-canvas";
}

export function backgroundModeUsesCanvas(mode: ThemeBackgroundMode | undefined): boolean {
	return mode === "canvas" || mode === "image-canvas";
}

export function normalizeBackgroundImageFit(value: unknown): ThemeBackgroundImageFit {
	return THEME_BACKGROUND_IMAGE_FITS.includes(value as ThemeBackgroundImageFit)
		? (value as ThemeBackgroundImageFit)
		: "cover";
}

/**
 * Clamps a crop rectangle (fractions of the source image) into the image bounds.
 * Returns null when there is nothing to crop.
 */
export function normalizeBackgroundImageCrop(
	crop: ThemeBackgroundImageCrop | null | undefined
): ThemeBackgroundImageCrop | null {
	if (!crop || ![crop.x, crop.y, crop.width, crop.height].every(Number.isFinite)) {
		return null;
	}

	const round = (value: number): number => Math.round(value * 10_000) / 10_000;
	const clamp = (value: number, min: number, max: number): number => Math.min(max, Math.max(min, value));
	const width = round(clamp(crop.width, MIN_BACKGROUND_CROP_SIZE, 1));
	const height = round(clamp(crop.height, MIN_BACKGROUND_CROP_SIZE, 1));
	const x = round(clamp(crop.x, 0, 1 - width));
	const y = round(clamp(crop.y, 0, 1 - height));

	return width === 1 && height === 1 ? null : { x, y, width, height };
}
