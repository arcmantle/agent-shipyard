import { transform } from "sucrase";
import type { CanvasParamValue, CanvasParamValues, CanvasSelectOption } from "./types.js";

export interface CanvasBooleanParameterEntry {
	key: string;
	type: "boolean";
	label: string;
	description?: string;
	default: boolean;
}

export interface CanvasNumberParameterEntry {
	key: string;
	type: "number";
	label: string;
	description?: string;
	default: number;
	min?: number;
	max?: number;
	step?: number;
}

export interface CanvasSelectParameterEntry {
	key: string;
	type: "select";
	label: string;
	description?: string;
	default: string;
	options: readonly CanvasSelectOption[];
}

export interface CanvasColorParameterEntry {
	key: string;
	type: "color";
	label: string;
	description?: string;
	default: string;
}

export interface CanvasStringParameterEntry {
	key: string;
	type: "string";
	label: string;
	description?: string;
	default: string;
	placeholder?: string;
}

export type CanvasParameterEntry =
	| CanvasBooleanParameterEntry
	| CanvasNumberParameterEntry
	| CanvasSelectParameterEntry
	| CanvasColorParameterEntry
	| CanvasStringParameterEntry;

export const STARTER_CANVAS_SCRIPT_TS = `// Custom Canvas Animation (TypeScript)
// Export optional \`parameters\` for UI controls, setup(api) for startup,
// optional resize(api), optional saveState(), and render(frame) for each frame.

export const parameters: QuartermasterCanvasParameters = {
  waves: { type: 'number', label: 'Wave Count', default: 4, min: 1, max: 10, step: 1 },
  speed: { type: 'number', label: 'Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
  showFill: { type: 'boolean', label: 'Soft Glow', default: false },
};

export function setup(api: QuartermasterCanvasSetupApi): void {
  // Runs once on startup; api.savedState holds the last value returned by saveState()
  void api;
}

export function resize(api: QuartermasterCanvasResizeApi): void {
  // Optional: rescale or clamp existing positions when the viewport changes
  void api;
}

export function render(frame: QuartermasterCanvasFrame): void {
  const { ctx, width, height, time, theme, params } = frame;
  ctx.clearRect(0, 0, width, height);

  const waves = Number(params.waves ?? 4);
  const speed = Number(params.speed ?? 1);
  const showFill = Boolean(params.showFill);

  for (let w = 0; w < waves; w++) {
    ctx.beginPath();
    const baseY = height * (0.28 + (w / Math.max(1, waves)) * 0.52);
    for (let x = 0; x <= width; x += 24) {
      const y = baseY + Math.sin(x * 0.004 + time * speed * (0.7 + w * 0.2) + w) * 34;
      if (x === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = theme.accent;
    ctx.globalAlpha = Math.max(0.05, 0.2 - w * 0.02);
    ctx.lineWidth = showFill ? 4 : 2;
    ctx.stroke();
  }
  ctx.globalAlpha = 1;
}
`;

const MAX_PARAMETERS = 64;
const EXPORT_PARAMETERS_REGEX = /\bexport\s+(?:const|let|var)\s+parameters\s*=/;

class LiteralParser {
	protected source: string;
	protected index: number;

	constructor(source: string, index: number) {
		this.source = source;
		this.index = index;
	}

	parseValue(): unknown {
		this.skipWhitespaceAndComments();
		if (this.index >= this.source.length) {
			throw new Error("Unexpected end of input.");
		}

		const ch = this.source[this.index]!;
		if (ch === "{") {
			return this.parseObject();
		}
		if (ch === "[") {
			return this.parseArray();
		}
		if (ch === '"' || ch === "'" || ch === "`") {
			return this.parseString(ch);
		}
		if (ch === "-" || ch === "+" || (ch >= "0" && ch <= "9") || ch === ".") {
			return this.parseNumber();
		}
		if (this.matchKeyword("true")) {
			return true;
		}
		if (this.matchKeyword("false")) {
			return false;
		}
		if (this.matchKeyword("null")) {
			return null;
		}
		if (this.matchKeyword("undefined")) {
			return undefined;
		}

		throw new Error(`Unsupported literal token at index ${this.index}.`);
	}

	protected skipWhitespaceAndComments(): void {
		while (this.index < this.source.length) {
			const ch = this.source[this.index];
			if (ch === " " || ch === "\t" || ch === "\n" || ch === "\r") {
				this.index++;
				continue;
			}
			if (ch === "/" && this.source[this.index + 1] === "/") {
				this.index += 2;
				while (this.index < this.source.length && this.source[this.index] !== "\n") {
					this.index++;
				}
				continue;
			}
			if (ch === "/" && this.source[this.index + 1] === "*") {
				this.index += 2;
				const end = this.source.indexOf("*/", this.index);
				if (end === -1) {
					throw new Error("Unterminated block comment.");
				}
				this.index = end + 2;
				continue;
			}
			break;
		}
	}

	protected matchKeyword(keyword: string): boolean {
		if (!this.source.startsWith(keyword, this.index)) {
			return false;
		}
		const next = this.source[this.index + keyword.length];
		if (next && /[A-Za-z0-9_$]/.test(next)) {
			return false;
		}
		this.index += keyword.length;
		return true;
	}

	protected parseObject(): Record<string, unknown> {
		this.index++; // skip '{'
		const result: Record<string, unknown> = {};
		while (true) {
			this.skipWhitespaceAndComments();
			if (this.index >= this.source.length) {
				throw new Error("Unterminated object literal.");
			}
			if (this.source[this.index] === "}") {
				this.index++;
				return result;
			}

			const key = this.parsePropertyKey();
			this.skipWhitespaceAndComments();
			if (this.source[this.index] !== ":") {
				throw new Error(`Expected ':' after key "${key}".`);
			}

			this.index++;
			result[key] = this.parseValue();

			this.skipWhitespaceAndComments();
			if (this.source[this.index] === ",") {
				this.index++;
				continue;
			}
			if (this.source[this.index] === "}") {
				this.index++;
				return result;
			}
			throw new Error("Expected ',' or '}' in object literal.");
		}
	}

	protected parsePropertyKey(): string {
		const ch = this.source[this.index];
		if (ch === '"' || ch === "'" || ch === "`") {
			return this.parseString(ch);
		}
		const start = this.index;
		while (this.index < this.source.length && /[A-Za-z0-9_$-]/.test(this.source[this.index]!)) {
			this.index++;
		}
		if (this.index === start) {
			throw new Error(`Expected property key at index ${this.index}.`);
		}
		return this.source.slice(start, this.index);
	}

	protected parseArray(): unknown[] {
		this.index++; // skip '['
		const result: unknown[] = [];
		while (true) {
			this.skipWhitespaceAndComments();
			if (this.index >= this.source.length) {
				throw new Error("Unterminated array literal.");
			}
			if (this.source[this.index] === "]") {
				this.index++;
				return result;
			}

			result.push(this.parseValue());
			this.skipWhitespaceAndComments();
			if (this.source[this.index] === ",") {
				this.index++;
				continue;
			}
			if (this.source[this.index] === "]") {
				this.index++;
				return result;
			}
			throw new Error("Expected ',' or ']' in array literal.");
		}
	}

	protected parseString(quote: string): string {
		this.index++; // skip opening quote
		let out = "";
		while (this.index < this.source.length) {
			const ch = this.source[this.index];
			if (ch === quote) {
				this.index++;
				return out;
			}
			if (quote === "`" && ch === "$" && this.source[this.index + 1] === "{") {
				throw new Error("Template interpolation is not supported in static parameter literals.");
			}
			if (ch === "\\") {
				this.index++;
				if (this.index >= this.source.length) {
					throw new Error("Unterminated escape sequence.");
				}
				const esc = this.source[this.index++];
				if (esc === "n") out += "\n";
				else if (esc === "r") out += "\r";
				else if (esc === "t") out += "\t";
				else if (esc === "\\") out += "\\";
				else if (esc === "'") out += "'";
				else if (esc === '"') out += '"';
				else if (esc === "`") out += "`";
				else out += esc;
				continue;
			}
			out += ch;
			this.index++;
		}
		throw new Error("Unterminated string literal.");
	}

	protected parseNumber(): number {
		const start = this.index;
		if (this.source[this.index] === "-" || this.source[this.index] === "+") {
			this.index++;
		}
		while (this.index < this.source.length && /[0-9._eE+-]/.test(this.source[this.index]!)) {
			const ch = this.source[this.index]!;
			if ((ch === "+" || ch === "-") && this.source[this.index - 1] !== "e" && this.source[this.index - 1] !== "E") {
				break;
			}
			this.index++;
		}
		const raw = this.source.slice(start, this.index).replace(/_/g, "");
		const num = Number(raw);
		if (!Number.isFinite(num)) {
			throw new Error(`Invalid number literal "${raw}".`);
		}
		return num;
	}
}

function normalizeSelectOptions(rawOptions: unknown): CanvasSelectOption[] {
	if (!Array.isArray(rawOptions)) {
		return [];
	}
	const seen = new Set<string>();
	const normalized: CanvasSelectOption[] = [];
	for (const item of rawOptions) {
		if (typeof item === "string") {
			if (!seen.has(item)) {
				seen.add(item);
				normalized.push({ value: item, label: item });
			}
		} else if (item && typeof item === "object") {
			const rec = item as Record<string, unknown>;
			if (typeof rec.value === "string" && !seen.has(rec.value)) {
				seen.add(rec.value);
				const label = typeof rec.label === "string" && rec.label.trim() ? rec.label.trim() : rec.value;
				normalized.push({ value: rec.value, label });
			}
		}
	}
	return normalized;
}

export function normalizeCanvasParameters(raw: unknown): CanvasParameterEntry[] {
	if (!raw || typeof raw !== "object" || Array.isArray(raw)) {
		return [];
	}

	const entries: CanvasParameterEntry[] = [];
	for (const [rawKey, rawDef] of Object.entries(raw as Record<string, unknown>)) {
		if (entries.length >= MAX_PARAMETERS) {
			break;
		}
		const key = rawKey.trim();
		if (!key || key.length > 64 || !rawDef || typeof rawDef !== "object" || Array.isArray(rawDef)) {
			continue;
		}

		const def = rawDef as Record<string, unknown>;
		const type = def.type;
		const label = typeof def.label === "string" && def.label.trim() ? def.label.trim() : key;
		const description =
			typeof def.description === "string" && def.description.trim() ? def.description.trim() : undefined;

		if (type === "boolean") {
			entries.push({
				key,
				type: "boolean",
				label,
				...(description ? { description } : {}),
				default: Boolean(def.default)
			});
		} else if (type === "number") {
			const min = typeof def.min === "number" && Number.isFinite(def.min) ? def.min : undefined;
			const max = typeof def.max === "number" && Number.isFinite(def.max) ? def.max : undefined;
			const step = typeof def.step === "number" && Number.isFinite(def.step) && def.step > 0 ? def.step : undefined;
			let defaultVal = typeof def.default === "number" && Number.isFinite(def.default) ? def.default : (min ?? 0);
			if (min !== undefined && defaultVal < min) {
				defaultVal = min;
			}
			if (max !== undefined && defaultVal > max) {
				defaultVal = max;
			}
			entries.push({
				key,
				type: "number",
				label,
				...(description ? { description } : {}),
				default: defaultVal,
				...(min !== undefined ? { min } : {}),
				...(max !== undefined ? { max } : {}),
				...(step !== undefined ? { step } : {})
			});
		} else if (type === "select") {
			const options = normalizeSelectOptions(def.options);
			const firstOption = options[0];
			if (!firstOption) {
				continue;
			}
			const rawDefault = typeof def.default === "string" ? def.default : firstOption.value;
			const validDefault = options.some((o) => o.value === rawDefault) ? rawDefault : firstOption.value;
			entries.push({
				key,
				type: "select",
				label,
				...(description ? { description } : {}),
				default: validDefault,
				options
			});
		} else if (type === "color") {
			const defaultVal = typeof def.default === "string" && def.default.trim() ? def.default.trim() : "#d6ad4f";
			entries.push({
				key,
				type: "color",
				label,
				...(description ? { description } : {}),
				default: defaultVal
			});
		} else if (type === "string") {
			const defaultVal = typeof def.default === "string" ? def.default : "";
			const placeholder =
				typeof def.placeholder === "string" && def.placeholder.trim() ? def.placeholder.trim() : undefined;
			entries.push({
				key,
				type: "string",
				label,
				...(description ? { description } : {}),
				default: defaultVal,
				...(placeholder ? { placeholder } : {})
			});
		}
	}

	return entries;
}

function stripCommentsPreservingStrings(code: string): string {
	let out = "";
	let i = 0;
	while (i < code.length) {
		const ch = code[i]!;
		if (ch === '"' || ch === "'" || ch === "`") {
			const quote = ch;
			out += ch;
			i++;
			while (i < code.length) {
				const c = code[i]!;
				out += c;
				i++;
				if (c === "\\" && i < code.length) {
					out += code[i]!;
					i++;
					continue;
				}
				if (c === quote) {
					break;
				}
			}
			continue;
		}
		if (ch === "/" && code[i + 1] === "/") {
			i += 2;
			while (i < code.length && code[i] !== "\n") {
				i++;
			}
			continue;
		}
		if (ch === "/" && code[i + 1] === "*") {
			const end = code.indexOf("*/", i + 2);
			if (end === -1) {
				break;
			}
			i = end + 2;
			out += " ";
			continue;
		}
		out += ch;
		i++;
	}
	return out;
}

/**
 * Safely extracts `export const parameters = { ... }` from a canvas TypeScript script
 * without executing user code on the main thread.
 * Returns `null` if the script currently has a syntax/parse error.
 */
export function extractCanvasParameters(sourceTs: string): CanvasParameterEntry[] | null {
	if (!sourceTs || !sourceTs.trim()) {
		return [];
	}

	let jsCode: string;
	try {
		jsCode = transform(sourceTs, {
			transforms: ["typescript"],
			disableESTransforms: true
		}).code;
	} catch {
		return null;
	}

	const stripped = stripCommentsPreservingStrings(jsCode);
	const match = EXPORT_PARAMETERS_REGEX.exec(stripped);
	if (!match) {
		return [];
	}

	const valueStart = match.index + match[0].length;
	try {
		const parser = new LiteralParser(stripped, valueStart);
		const parsed = parser.parseValue();
		return normalizeCanvasParameters(parsed);
	} catch {
		return null;
	}
}

export function coerceCanvasParamValue(
	def: CanvasParameterEntry,
	override: CanvasParamValue | undefined
): CanvasParamValue {
	if (override === undefined) {
		return def.default;
	}

	if (def.type === "boolean") {
		return typeof override === "boolean" ? override : def.default;
	}

	if (def.type === "number") {
		const num =
			typeof override === "number"
				? override
				: typeof override === "string" && override.trim() !== ""
					? Number(override)
					: Number.NaN;
		if (!Number.isFinite(num)) {
			return def.default;
		}
		let clamped = num;
		if (def.min !== undefined && clamped < def.min) {
			clamped = def.min;
		}
		if (def.max !== undefined && clamped > def.max) {
			clamped = def.max;
		}
		return clamped;
	}

	if (def.type === "select") {
		if (typeof override === "string" && def.options.some((o) => o.value === override)) {
			return override;
		}
		return def.default;
	}

	if (def.type === "color") {
		return typeof override === "string" && override.trim() ? override.trim() : def.default;
	}

	return typeof override === "string" ? override : def.default;
}

export function resolveCanvasParamValues(
	defs: readonly CanvasParameterEntry[],
	overrides?: CanvasParamValues | null
): CanvasParamValues {
	const resolved: CanvasParamValues = {};
	for (const def of defs) {
		resolved[def.key] = coerceCanvasParamValue(def, overrides?.[def.key]);
	}
	return resolved;
}

export function hasCustomCanvasParamValues(
	defs: readonly CanvasParameterEntry[],
	values?: CanvasParamValues | null
): boolean {
	if (!values) {
		return false;
	}
	for (const def of defs) {
		if (coerceCanvasParamValue(def, values[def.key]) !== def.default) {
			return true;
		}
	}
	return false;
}
