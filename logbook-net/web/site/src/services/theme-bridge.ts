import {
	formatSizeTokenValue,
	type SizeTokenMeta,
	type ThemeTokenBridgeContext
} from "@arcmantle/theme-studio";

export const LOGBOOK_SIZE_TOKENS: readonly SizeTokenMeta[] = [
	{ key: "--font-size-base", label: "Base Font Size", group: "Typography", kind: "size", min: 12, max: 20, step: 0.5, unit: "px", default: 16 },
	{ key: "--radius-sm", label: "Small Radius", group: "Sizing", kind: "size", min: 0, max: 16, step: 1, unit: "px", default: 6 },
	{ key: "--radius-md", label: "Medium Radius", group: "Sizing", kind: "size", min: 0, max: 24, step: 1, unit: "px", default: 10 },
	{ key: "--radius-lg", label: "Large Radius", group: "Sizing", kind: "size", min: 0, max: 32, step: 1, unit: "px", default: 14 },
	{ key: "--space-unit", label: "Spacing Unit", group: "Layout", kind: "size", min: 2, max: 8, step: 0.5, unit: "px", default: 4 },
	{ key: "--content-max-width", label: "Content Max Width", group: "Layout", kind: "size", min: 760, max: 1600, step: 20, unit: "px", default: 1120 }
];

export const LOGBOOK_DEFAULT_SIZE_TOKENS: Readonly<Record<string, string>> = Object.fromEntries(
	LOGBOOK_SIZE_TOKENS.map((meta) => [
		meta.key,
		typeof meta.default === "string"
			? meta.default
			: formatSizeTokenValue(meta.default ?? meta.min, meta)
	])
);

type ModeGraphPalette = {
	done: string;
	debt: string;
	issue: string;
	story: string;
	avatarText: string;
	shadow: string;
	overlayBackdrop: string;
};

const LIGHT_MODE_PALETTE: ModeGraphPalette = {
	done: "#4a7c2a",
	debt: "#bf3989",
	issue: "#0a7ea4",
	story: "#bf8700",
	avatarText: "#ffffff",
	shadow: "rgba(15, 28, 46, 0.16)",
	overlayBackdrop: "rgba(15, 28, 46, 0.35)"
};

const DARK_MODE_PALETTE: ModeGraphPalette = {
	done: "#9ccf7a",
	debt: "#f778ba",
	issue: "#39c5cf",
	story: "#e3b341",
	avatarText: "#ffffff",
	shadow: "rgba(0, 0, 0, 0.45)",
	overlayBackdrop: "rgba(0, 0, 0, 0.55)"
};

export function buildLogbookBridgeTokens(context: Omit<ThemeTokenBridgeContext, "root" | "isPreview" | "fromCache">): Record<string, string> {
	const { theme, mode, hasBackdrop, tokens, surfaces } = context;
	const palette = mode === "dark" ? DARK_MODE_PALETTE : LIGHT_MODE_PALETTE;
	const statusTintPct = mode === "dark" ? "18%" : "14%";
	const doneTintPct = mode === "dark" ? "20%" : "14%";
	const focusRingPct = mode === "dark" ? "55%" : "35%";
	const glowPct = mode === "dark" ? "18%" : "10%";

	const bgCanvas = tokens["--bg-canvas"];
	const bgSurface = tokens["--bg-surface"];
	const bgElevated = tokens["--bg-elevated"];
	const bgHover = tokens["--bg-hover"];
	const textPrimary = tokens["--text-primary"];
	const textMuted = tokens["--text-muted"];
	const accent = tokens["--accent"];
	const accentHover = tokens["--accent-hover"];
	const success = tokens["--success"];
	const warning = tokens["--warning"];
	const danger = tokens["--danger"];
	const borderSubtle = tokens["--border-subtle"];
	const borderStrong = tokens["--border-strong"];

	const railBg = hasBackdrop
		? `color-mix(in srgb, ${bgSurface} ${surfaces.chromePct}%, transparent)`
		: bgCanvas;
	const surfaceStrong = hasBackdrop
		? `color-mix(in srgb, ${bgHover} ${surfaces.elevatedPct}%, transparent)`
		: bgHover;
	const surfaceChrome = hasBackdrop
		? `color-mix(in srgb, ${bgSurface} ${surfaces.chromePct}%, transparent)`
		: bgSurface;
	const surfaceSubtle = hasBackdrop
		? `color-mix(in srgb, ${bgElevated} ${surfaces.subtlePct}%, transparent)`
		: bgElevated;
	const surfaceInput = hasBackdrop
		? `color-mix(in srgb, ${bgElevated} ${surfaces.inputPct}%, transparent)`
		: bgElevated;

	return {
		// Frosted surface & backdrop metrics
		"--surface-blur-px": `${hasBackdrop ? (theme.surfaceBlurPx ?? 0) : 0}px`,
		"--surface-opacity": String(theme.surfaceOpacity ?? 0.86),
		"--background-opacity": String(theme.backgroundOpacity ?? 0.85),
		"--background-blur-px": `${theme.backgroundBlurPx ?? 0}px`,
		"--surface-chrome": surfaceChrome,
		"--surface-subtle": surfaceSubtle,
		"--surface-input": surfaceInput,
		"--entity-surface": hasBackdrop ? surfaces.effectiveSurface : "transparent",
		"--entity-gutter": hasBackdrop ? "16px" : "0px",

		// Logbook semantic tokens
		"--page-bg": surfaces.effectiveCanvas,
		"--surface": surfaces.effectiveSurface,
		"--surface-muted": surfaces.effectiveElevated,
		"--surface-strong": surfaceStrong,
		"--rail-bg": railBg,
		"--border": borderStrong,
		"--border-muted": borderSubtle,
		"--text": textPrimary,
		"--muted": `color-mix(in srgb, ${textMuted} 80%, ${textPrimary})`,
		"--accent-strong": accentHover,
		"--accent-text": `color-mix(in srgb, ${accent} 55%, ${textPrimary})`,
		"--done-text": `color-mix(in srgb, ${palette.done} 55%, ${textPrimary})`,
		"--on-accent": mode === "light" ? bgSurface : bgCanvas,
		"--success-bg": `color-mix(in srgb, ${success} ${statusTintPct}, ${bgSurface})`,
		"--warn": warning,
		"--warn-bg": `color-mix(in srgb, ${warning} ${statusTintPct}, ${bgSurface})`,
		"--warning-soft": `color-mix(in srgb, ${warning} ${statusTintPct}, transparent)`,
		"--danger-bg": `color-mix(in srgb, ${danger} ${statusTintPct}, ${bgSurface})`,
		"--done": palette.done,
		"--done-bg": `color-mix(in srgb, ${palette.done} ${doneTintPct}, ${bgSurface})`,
		"--focus-ring": `color-mix(in srgb, ${accent} ${focusRingPct}, transparent)`,
		"--avatar-start": accent,
		"--avatar-end": palette.done,
		"--avatar-text": palette.avatarText,
		"--shadow": palette.shadow,
		"--overlay-backdrop": palette.overlayBackdrop,

		// Logbook graph tokens
		"--graph-adr": palette.done,
		"--graph-debt": palette.debt,
		"--graph-epic": warning,
		"--graph-initiative": accent,
		"--graph-issue": palette.issue,
		"--graph-project": textPrimary,
		"--graph-story": palette.story,
		"--graph-edge": borderStrong,
		"--graph-edge-direct": accent,
		"--graph-edge-muted": `color-mix(in srgb, ${textMuted} 50%, transparent)`,
		"--graph-edge-label-bg": `color-mix(in srgb, ${bgSurface} 92%, transparent)`,
		"--graph-canvas-grid": `color-mix(in srgb, ${textPrimary} 8%, transparent)`,
		"--graph-canvas-glow": `color-mix(in srgb, ${accent} ${glowPct}, transparent)`,
		"--graph-overlay": `color-mix(in srgb, ${bgCanvas} 86%, transparent)`
	};
}

/**
 * Bridges Quartermaster's 16 DESIGN_TOKENS and frosted surface metrics onto Logbook's semantic and graph CSS variables.
 */
export function applyLogbookTokenBridge(context: ThemeTokenBridgeContext): readonly string[] {
	const mapped = buildLogbookBridgeTokens(context);
	const keys = Object.keys(mapped);
	for (const key of keys) {
		context.root.style.setProperty(key, mapped[key]!);
	}
	context.root.dataset.hasBackdrop = context.hasBackdrop ? "true" : "false";
	const doc = context.root.ownerDocument;
	if (doc) {
		const themeColor = context.tokens["--bg-surface"];
		for (const meta of doc.querySelectorAll('meta[name="theme-color"]')) {
			meta.setAttribute("content", themeColor);
		}
	}
	return keys;
}
