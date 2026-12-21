import {
	GENERATED_BUILT_IN_ANIMATIONS,
	GENERATED_CANVAS_TYPES_DTS,
	type GeneratedBuiltInAnimationSlug
} from "./animations.generated.js";

export type BuiltInAnimationSlug = GeneratedBuiltInAnimationSlug;
export type BuiltInAnimationContextType = "2d" | "webgl2" | "webgpu";

export interface BuiltInAnimationMeta {
	readonly slug: BuiltInAnimationSlug;
	readonly name: string;
	readonly description: string;
	readonly contextType: BuiltInAnimationContextType;
	readonly fileName: string;
}

export interface BuiltInAnimation extends BuiltInAnimationMeta {
	readonly sourceTs: string;
}

export const DEFAULT_ANIMATION_SLUG: BuiltInAnimationSlug = "constellation-mesh";

export const BUILT_IN_ANIMATIONS: readonly BuiltInAnimation[] = GENERATED_BUILT_IN_ANIMATIONS;

export const BUILT_IN_ANIMATIONS_BY_SLUG: Readonly<Record<BuiltInAnimationSlug, BuiltInAnimation>> =
	Object.freeze(
		Object.fromEntries(BUILT_IN_ANIMATIONS.map((animation) => [animation.slug, animation])) as Record<
			BuiltInAnimationSlug,
			BuiltInAnimation
		>
	);

export const CANVAS_TYPES_DTS: string = GENERATED_CANVAS_TYPES_DTS;

export function getBuiltInAnimation(slug: string): BuiltInAnimation | undefined {
	if (!Object.hasOwn(BUILT_IN_ANIMATIONS_BY_SLUG, slug)) {
		return undefined;
	}
	return BUILT_IN_ANIMATIONS_BY_SLUG[slug as BuiltInAnimationSlug];
}
