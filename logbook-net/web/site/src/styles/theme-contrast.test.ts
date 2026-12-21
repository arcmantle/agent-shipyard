import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";
import { DEFAULT_DARK_TOKENS, DEFAULT_LIGHT_TOKENS, computeFrostedSurfaceMetrics, type ThemeItem } from "@arcmantle/theme-studio";

import { PROJECT_GROUP_COLORS } from "../models.js";
import { buildLogbookBridgeTokens } from "../services/theme-bridge.js";

type Rgb = [number, number, number];
type Palette = Record<string, string>;

const css = readFileSync(resolve(process.cwd(), "src/styles/base.css"), "utf8");

function block(selector: string): Palette {
	const start = css.indexOf(`${selector} {`);
	const end = css.indexOf("\n}", start);
	const palette: Palette = {};
	for (const match of css.slice(start, end).matchAll(/(--[a-z0-9-]+):\s*([^;]+);/g)) {
		palette[match[1]!] = match[2]!.trim();
	}
	return palette;
}

const LIGHT = block(":root");
const DARK = { ...LIGHT, ...block('html[data-theme="dark"]') };

function parse(value: string, palette: Palette): Rgb {
	const reference = /^var\((--[a-z0-9-]+)\)$/.exec(value);
	if (reference) return parse(palette[reference[1]!]!, palette);
	const mix = /^color-mix\(in srgb, (.+?) (\d+)%, (.+)\)$/.exec(value);
	if (mix) {
		const share = Number(mix[2]) / 100;
		const first = parse(mix[1]!, palette);
		const second = parse(mix[3]!, palette);
		return first.map((channel, index) => channel * share + second[index]! * (1 - share)) as Rgb;
	}
	const hex = /^#([0-9a-f]{6})$/i.exec(value);
	if (!hex) throw new Error(`Unsupported color: ${value}`);
	const number = Number.parseInt(hex[1]!, 16);
	return [(number >> 16) & 255, (number >> 8) & 255, number & 255];
}

function luminance(color: Rgb): number {
	const [r, g, b] = color.map((channel) => {
		const unit = channel / 255;
		return unit <= 0.03928 ? unit / 12.92 : ((unit + 0.055) / 1.055) ** 2.4;
	}) as Rgb;
	return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(foreground: Rgb, background: Rgb): number {
	const [light, dark] = [luminance(foreground), luminance(background)].sort((a, b) => b - a);
	return (light! + 0.05) / (dark! + 0.05);
}

const TEXT_PAIRS: Array<[string, string]> = [
	["--text-primary", "--bg-surface"],
	["--text-primary", "--bg-canvas"],
	["--text-primary", "--bg-elevated"],
	["--text-muted", "--bg-surface"],
	["--text-muted", "--bg-canvas"],
	["--text-muted", "--bg-elevated"],
	["--on-accent", "--accent"]
];

const BADGE_TONES = ["--success", "--warn", "--danger", "--done"] as const;

describe.each([["light", LIGHT], ["dark", DARK]] as const)("%s palette contrast", (_name, palette) => {
	for (const [foreground, background] of TEXT_PAIRS) {
		it(`${foreground} on ${background} meets WCAG AA`, () => {
			expect(contrast(parse(palette[foreground]!, palette), parse(palette[background]!, palette))).toBeGreaterThanOrEqual(4.5);
		});
	}

	for (const tone of BADGE_TONES) {
		it(`${tone} badge text on its badge background meets WCAG AA`, () => {
			const background = tone === "--warn" ? "--warn-bg" : `${tone}-bg`;
			const foreground = tone === "--done" ? palette["--done-text"]! : (palette[tone] ?? palette["--warning"]!);
			expect(contrast(parse(foreground, palette), parse(palette[background]!, palette))).toBeGreaterThanOrEqual(4.5);
		});
	}

	it("accent badge text on the accent-soft tint meets WCAG AA", () => {
		const soft = /rgba\((\d+), (\d+), (\d+), ([\d.]+)\)/.exec(palette["--accent-soft"]!)!;
		const alpha = Number(soft[4]);
		const surface = parse(palette["--bg-surface"]!, palette);
		const tint = [1, 2, 3].map((index) => Number(soft[index]) * alpha + surface[index - 1]! * (1 - alpha)) as Rgb;
		expect(contrast(parse(palette["--accent-text"]!, palette), tint)).toBeGreaterThanOrEqual(4.5);
	});

	for (const colorToken of PROJECT_GROUP_COLORS) {
		it(`project group panel tint --group-panel-bg-${colorToken} keeps primary and muted text WCAG AA legible`, () => {
			const panelBg = parse(palette[`--group-panel-bg-${colorToken}`]!, palette);
			expect(contrast(parse(palette["--text-primary"]!, palette), panelBg)).toBeGreaterThanOrEqual(4.5);
			expect(contrast(parse(palette["--text-muted"]!, palette), panelBg)).toBeGreaterThanOrEqual(4.5);
		});
	}
});

// Real bridge output for the built-in palettes, with and without a backdrop.

type Rgba = [number, number, number, number];

function makeBridgeTheme(mode: "light" | "dark", backdrop: boolean): ThemeItem {
	return {
		backgroundBlurPx: 0,
		backgroundImageId: null,
		backgroundImageUrl: backdrop ? "https://example.test/bg.png" : null,
		backgroundMode: backdrop ? "image" : "none",
		backgroundOpacity: 0.85,
		baseMode: mode,
		canvasScriptId: null,
		canvasScriptName: null,
		canvasScriptParams: {},
		canvasScriptSource: null,
		id: "t",
		isActive: true,
		isSystem: true,
		name: "t",
		slug: "t",
		surfaceBlurPx: 16,
		surfaceOpacity: 0.82,
		tokens: { ...(mode === "light" ? DEFAULT_LIGHT_TOKENS : DEFAULT_DARK_TOKENS) }
	} as ThemeItem;
}

function splitTopLevel(value: string): string[] {
	const parts: string[] = [];
	let depth = 0;
	let current = "";
	for (const char of value) {
		if (char === "(") depth += 1;
		if (char === ")") depth -= 1;
		if (char === "," && depth === 0) {
			parts.push(current.trim());
			current = "";
		} else current += char;
	}
	parts.push(current.trim());
	return parts;
}

function resolveRgba(value: string, vars: Record<string, string>): Rgba {
	const trimmed = value.trim();
	const reference = /^var\((--[a-z0-9-]+)\)$/.exec(trimmed);
	if (reference) return resolveRgba(vars[reference[1]!]!, vars);
	if (trimmed === "transparent") return [0, 0, 0, 0];
	const mix = /^color-mix\((.*)\)$/.exec(trimmed);
	if (mix) {
		const [, first, second] = splitTopLevel(mix[1]!);
		const [firstColor, firstPct] = /^(.*) (\d+)%$/.exec(first!)!.slice(1);
		const share = Number(firstPct) / 100;
		const a = resolveRgba(firstColor!, vars);
		const b = resolveRgba(second!, vars);
		const alpha = a[3] * share + b[3] * (1 - share);
		if (alpha === 0) return [0, 0, 0, 0];
		const channel = (index: number) => (a[index]! * a[3] * share + b[index]! * b[3] * (1 - share)) / alpha;
		return [channel(0), channel(1), channel(2), alpha];
	}
	const rgba = /^rgba?\((\d+),\s*(\d+),\s*(\d+)(?:,\s*([\d.]+))?\)$/.exec(trimmed);
	if (rgba) return [Number(rgba[1]), Number(rgba[2]), Number(rgba[3]), rgba[4] === undefined ? 1 : Number(rgba[4])];
	const hex = /^#([0-9a-f]{6})$/i.exec(trimmed);
	if (!hex) throw new Error(`Unsupported color: ${value}`);
	const number = Number.parseInt(hex[1]!, 16);
	return [(number >> 16) & 255, (number >> 8) & 255, number & 255, 1];
}

function composite(color: Rgba, under: Rgb): Rgb {
	return [0, 1, 2].map((index) => color[index]! * color[3] + under[index]! * (1 - color[3])) as Rgb;
}

describe.each([
	["light", false],
	["light", true],
	["dark", false],
	["dark", true]
] as const)("theme bridge output (%s, backdrop=%s)", (mode, backdrop) => {
	const theme = makeBridgeTheme(mode, backdrop);
	const surfaces = computeFrostedSurfaceMetrics(theme, theme.tokens);
	const output = buildLogbookBridgeTokens({ hasBackdrop: backdrop, mode, surfaces, theme, tokens: theme.tokens });
	const vars: Record<string, string> = { ...theme.tokens, ...output };
	const page = resolveRgba(theme.tokens["--bg-canvas"]!, vars).slice(0, 3) as Rgb;
	const color = (name: string, under: Rgb = page) => composite(resolveRgba(vars[name]!, vars), under);

	it("defines accent-text and done-text", () => {
		expect(output["--accent-text"]).toBeTruthy();
		expect(output["--done-text"]).toBeTruthy();
	});

	for (const text of ["--text", "--muted"]) {
		for (const surface of ["--page-bg", "--surface", "--surface-muted"]) {
			it(`${text} on ${surface} meets WCAG AA`, () => {
				const background = color(surface);
				expect(contrast(composite(resolveRgba(vars[text]!, vars), background), background)).toBeGreaterThanOrEqual(4.5);
			});
		}
	}

	for (const [foreground, background] of [
		["--success", "--success-bg"],
		["--warn", "--warn-bg"],
		["--danger", "--danger-bg"],
		["--done-text", "--done-bg"]
	] as const) {
		it(`${foreground} on ${background} meets WCAG AA`, () => {
			const backgroundColor = color(background);
			expect(contrast(composite(resolveRgba(vars[foreground]!, vars), backgroundColor), backgroundColor)).toBeGreaterThanOrEqual(4.5);
		});
	}

	it("--accent-text on an accent tint meets WCAG AA", () => {
		const tint = composite(resolveRgba(`color-mix(in srgb, ${vars["--accent"]} 16%, transparent)`, vars), color("--surface"));
		expect(contrast(color("--accent-text"), tint)).toBeGreaterThanOrEqual(4.5);
	});
});
