import {
	BUILT_IN_ANIMATIONS,
	DEFAULT_ANIMATION_SLUG,
	getBuiltInAnimation,
	type BuiltInAnimation
} from "@arcmantle/theme-studio/animations";

export type BuiltInCanvasItem = BuiltInAnimation;

export const DEFAULT_CANVAS_SLUG = DEFAULT_ANIMATION_SLUG;

export const BUILT_IN_CANVASES: readonly BuiltInCanvasItem[] = BUILT_IN_ANIMATIONS;

export function findCanvasBySlug(slug: string | null | undefined): BuiltInCanvasItem {
	const normalized = slug?.trim().toLowerCase();
	return (normalized ? getBuiltInAnimation(normalized) : undefined)
		?? getBuiltInAnimation(DEFAULT_CANVAS_SLUG)
		?? BUILT_IN_CANVASES[0]!;
}
