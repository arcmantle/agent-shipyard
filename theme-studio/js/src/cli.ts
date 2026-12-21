#!/usr/bin/env node
import { realpathSync } from "node:fs";
import { readFile, stat } from "node:fs/promises";
import { basename, dirname, extname, join, resolve } from "node:path";
import process from "node:process";
import { fileURLToPath, pathToFileURL } from "node:url";
import {
	BUILT_IN_ANIMATIONS,
	CANVAS_TYPES_DTS,
	getBuiltInAnimation
} from "./animations.js";
import { extractCanvasParameters } from "./canvas-parameters.js";
import { validateCanvasScript } from "./canvas-worker-source.js";
import { createHttpThemeApiClient } from "./theme-api.js";
import type {
	CanvasScriptItem,
	ThemeApiClient,
	UpsertCanvasScriptPayload,
	UpsertThemePayload
} from "./types.js";

export interface CliIo {
	stdout?: (text: string) => void;
	stderr?: (text: string) => void;
	cwd?: () => string;
	env?: Readonly<Record<string, string | undefined>>;
	fetch?: typeof fetch;
}

interface ThemeStudioConfigFile {
	url?: string;
	routePrefix?: string;
	headers?: Record<string, string>;
}

interface ParsedArgs {
	positionals: string[];
	flags: Map<string, string[]>;
	booleans: Set<string>;
}

const DEFAULT_ROUTE_PREFIX = "/api/themes";
const CONFIG_FILE_NAME = ".theme-studio.json";

const HELP_TEXT = `theme-studio — CLI for authoring Theme Studio canvas animations and themes

Usage:
  theme-studio <command> [options]

Commands:
  help                                    Show this help message
  types                                   Print canvas-types.d.ts to stdout
  examples [slug] [--json]                List built-in animations or print one script's TypeScript source
  validate <file.ts>                      Validate canvas script syntax and extract parameters as JSON

  scripts list [--include-source]         List canvas scripts from a Theme Studio host
  scripts get (--id <id> | --slug <slug>) [--source-only]
                                          Fetch one canvas script (JSON or raw TypeScript)
  scripts save --file <path.ts> [--id <id>] [--name <name>] [--description <desc>] [--skip-validate]
                                          Validate and create or update a canvas script
  scripts delete --id <id>                Delete a non-system canvas script

  themes list                             List themes from a Theme Studio host
  themes get [--id <id>]                  Get a theme by id, or the active theme when omitted
  themes save --file <theme.json> [--id <id>] [--activate]
                                          Create or update a theme from JSON (optionally activating it)
  themes activate --id <id>               Activate a theme by id
  themes delete --id <id>                 Delete a non-system theme

Connection Options (for scripts and themes commands):
  --url <baseUrl>                         Host base URL (overrides THEME_STUDIO_URL and .theme-studio.json)
  --route-prefix <prefix>                 API route prefix (default: /api/themes)
  --header "Key: Value"                   Extra HTTP header (repeatable; alias: -H)

Environment Variables:
  THEME_STUDIO_URL                        Default host base URL
  THEME_STUDIO_AUTH_HEADER                Default auth header ("Key: Value" or raw Authorization value)

Project Config (.theme-studio.json, searched upward from cwd):
  { "url": "http://localhost:5000", "routePrefix": "/api/themes", "headers": {} }`;

class CliError extends Error {
	constructor(message: string) {
		super(message);
		this.name = "CliError";
	}
}

const VALUE_FLAGS = new Set([
	"url",
	"route-prefix",
	"header",
	"id",
	"slug",
	"file",
	"name",
	"description"
]);

const BOOLEAN_FLAGS = new Set([
	"help",
	"json",
	"include-source",
	"source-only",
	"skip-validate",
	"activate"
]);

function normalizeFlagName(raw: string): string {
	if (raw === "h") return "help";
	if (raw === "H") return "header";
	return raw;
}

function parseArgs(argv: readonly string[]): ParsedArgs {
	const positionals: string[] = [];
	const flags = new Map<string, string[]>();
	const booleans = new Set<string>();

	for (let i = 0; i < argv.length; i++) {
		const token = argv[i]!;
		if (token === "--") {
			positionals.push(...argv.slice(i + 1));
			break;
		}
		if (token.startsWith("--")) {
			const eqIdx = token.indexOf("=");
			const rawName = eqIdx === -1 ? token.slice(2) : token.slice(2, eqIdx);
			const name = normalizeFlagName(rawName);
			if (BOOLEAN_FLAGS.has(name)) {
				if (eqIdx !== -1) {
					const val = token.slice(eqIdx + 1).toLowerCase();
					if (val === "true" || val === "1") {
						booleans.add(name);
					} else if (val !== "false" && val !== "0") {
						throw new CliError(`Invalid boolean value for --${name}: "${val}".`);
					}
				} else {
					booleans.add(name);
				}
				continue;
			}
			if (VALUE_FLAGS.has(name)) {
				let value: string;
				if (eqIdx !== -1) {
					value = token.slice(eqIdx + 1);
				} else {
					const next = argv[i + 1];
					if (next === undefined) {
						throw new CliError(`Missing value for --${name}.`);
					}
					value = next;
					i++;
				}
				const existing = flags.get(name) ?? [];
				existing.push(value);
				flags.set(name, existing);
				continue;
			}
			throw new CliError(`Unknown option: --${rawName}`);
		}
		if (token.startsWith("-") && token.length === 2) {
			const short = token.slice(1);
			const name = normalizeFlagName(short);
			if (BOOLEAN_FLAGS.has(name)) {
				booleans.add(name);
				continue;
			}
			if (VALUE_FLAGS.has(name)) {
				const next = argv[i + 1];
				if (next === undefined) {
					throw new CliError(`Missing value for -${short}.`);
				}
				const existing = flags.get(name) ?? [];
				existing.push(next);
				flags.set(name, existing);
				i++;
				continue;
			}
			throw new CliError(`Unknown option: ${token}`);
		}
		positionals.push(token);
	}

	return { positionals, flags, booleans };
}

function getLastFlag(parsed: ParsedArgs, name: string): string | undefined {
	const values = parsed.flags.get(name);
	if (!values || values.length === 0) {
		return undefined;
	}
	return values[values.length - 1];
}

function assertAllowedFlags(
	parsed: ParsedArgs,
	allowedValues: readonly string[],
	allowedBooleans: readonly string[]
): void {
	const valueSet = new Set(allowedValues);
	const boolSet = new Set([...allowedBooleans, "help"]);
	for (const key of parsed.flags.keys()) {
		if (!valueSet.has(key)) {
			throw new CliError(`Option --${key} is not valid for this command.`);
		}
	}
	for (const key of parsed.booleans) {
		if (!boolSet.has(key)) {
			throw new CliError(`Option --${key} is not valid for this command.`);
		}
	}
}

const HTTP_HEADER_NAME_REGEX = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/;

function parseHeaderEntry(raw: string, allowBareAuthorization: boolean): [string, string] {
	const trimmed = raw.trim();
	const colonIdx = trimmed.indexOf(":");
	if (colonIdx === -1) {
		if (allowBareAuthorization && trimmed) {
			return ["Authorization", trimmed];
		}
		throw new CliError(`Invalid header "${raw}". Expected "Key: Value".`);
	}
	const key = trimmed.slice(0, colonIdx).trim();
	const value = trimmed.slice(colonIdx + 1).trim();
	if (!key || !HTTP_HEADER_NAME_REGEX.test(key)) {
		if (allowBareAuthorization && trimmed) {
			return ["Authorization", trimmed];
		}
		throw new CliError(`Invalid header "${raw}". Header name "${key}" is not valid.`);
	}
	return [key, value];
}

function setHeaderCaseInsensitive(target: Record<string, string>, key: string, value: string): void {
	const lower = key.toLowerCase();
	for (const existingKey of Object.keys(target)) {
		if (existingKey.toLowerCase() === lower) {
			delete target[existingKey];
		}
	}
	target[key] = value;
}

async function findConfigFile(startDir: string): Promise<ThemeStudioConfigFile | null> {
	let current = resolve(startDir);
	while (true) {
		const candidate = join(current, CONFIG_FILE_NAME);
		try {
			const info = await stat(candidate);
			if (info.isFile()) {
				const raw = await readFile(candidate, "utf8");
				let parsed: unknown;
				try {
					parsed = JSON.parse(raw);
				} catch (err) {
					const msg = err instanceof Error ? err.message : String(err);
					throw new CliError(`Invalid JSON in ${candidate}: ${msg}`);
				}
				if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
					throw new CliError(`Config file ${candidate} must contain a JSON object.`);
				}
				return parsed as ThemeStudioConfigFile;
			}
		} catch (err) {
			if (err instanceof CliError) {
				throw err;
			}
			// ENOENT or unreadable entry — continue walking upward.
		}
		const parent = dirname(current);
		if (parent === current) {
			return null;
		}
		current = parent;
	}
}

function buildApiBaseUrl(rawUrl: string, rawPrefix: string): string {
	const cleanUrl = rawUrl.trim().replace(/\/+$/, "");
	const trimmedPrefix = rawPrefix.trim();
	if (!trimmedPrefix || trimmedPrefix === "/") {
		return cleanUrl;
	}
	const normalizedPrefix = `/${trimmedPrefix.replace(/^\/+/, "").replace(/\/+$/, "")}`;
	if (cleanUrl.endsWith(normalizedPrefix)) {
		return cleanUrl;
	}
	return `${cleanUrl}${normalizedPrefix}`;
}

async function createClientFromArgs(
	parsed: ParsedArgs,
	cwd: string,
	env: Readonly<Record<string, string | undefined>>,
	fetchImpl?: typeof fetch
): Promise<ThemeApiClient> {
	const config = await findConfigFile(cwd);

	const rawUrl =
		getLastFlag(parsed, "url")?.trim() ||
		env.THEME_STUDIO_URL?.trim() ||
		(typeof config?.url === "string" ? config.url.trim() : "");

	if (!rawUrl) {
		throw new CliError(
			"No Theme Studio host URL configured. Pass --url <baseUrl>, set THEME_STUDIO_URL, or add .theme-studio.json."
		);
	}

	const rawPrefix =
		getLastFlag(parsed, "route-prefix")?.trim() ||
		(typeof config?.routePrefix === "string" && config.routePrefix.trim()
			? config.routePrefix.trim()
			: DEFAULT_ROUTE_PREFIX);

	const headers: Record<string, string> = {};
	if (config?.headers && typeof config.headers === "object" && !Array.isArray(config.headers)) {
		for (const [k, v] of Object.entries(config.headers)) {
			if (typeof v === "string" && k.trim()) {
				setHeaderCaseInsensitive(headers, k.trim(), v);
			}
		}
	}

	const envAuth = env.THEME_STUDIO_AUTH_HEADER?.trim();
	if (envAuth) {
		const [k, v] = parseHeaderEntry(envAuth, true);
		setHeaderCaseInsensitive(headers, k, v);
	}

	for (const rawHeader of parsed.flags.get("header") ?? []) {
		const [k, v] = parseHeaderEntry(rawHeader, false);
		setHeaderCaseInsensitive(headers, k, v);
	}

	const baseUrl = buildApiBaseUrl(rawUrl, rawPrefix);
	return createHttpThemeApiClient({
		baseUrl,
		...(fetchImpl ? { fetch: fetchImpl } : {}),
		getHeaders: () => ({ ...headers })
	});
}

function deriveScriptNameFromPath(filePath: string): string {
	const stem = basename(filePath, extname(filePath));
	const words = stem
		.replace(/[-_]+/g, " ")
		.trim()
		.split(/\s+/)
		.filter(Boolean);
	if (words.length === 0) {
		return "Custom Animation";
	}
	return words.map((w) => w[0]!.toUpperCase() + w.slice(1)).join(" ");
}

function stripScriptSource(item: CanvasScriptItem): Omit<CanvasScriptItem, "sourceTs"> {
	const { sourceTs: _sourceTs, ...meta } = item;
	return meta;
}

const CONNECTION_VALUE_FLAGS = ["url", "route-prefix", "header"] as const;

export async function runCli(argv: readonly string[], io: CliIo = {}): Promise<number> {
	const writeOut = io.stdout ?? ((text: string) => process.stdout.write(text));
	const writeErr = io.stderr ?? ((text: string) => process.stderr.write(text));
	const getCwd = io.cwd ?? (() => process.cwd());
	const env = io.env ?? process.env;

	const println = (text: string) => writeOut(text.endsWith("\n") ? text : `${text}\n`);
	const printJson = (value: unknown) => println(JSON.stringify(value, null, 2));
	const printErr = (text: string) => writeErr(text.endsWith("\n") ? text : `${text}\n`);

	try {
		const parsed = parseArgs(argv);
		const command = parsed.positionals[0];

		if (!command || command === "help" || (parsed.booleans.has("help") && parsed.positionals.length <= 2)) {
			println(HELP_TEXT);
			return 0;
		}

		if (command === "types") {
			assertAllowedFlags(parsed, [], []);
			println(CANVAS_TYPES_DTS);
			return 0;
		}

		if (command === "examples") {
			assertAllowedFlags(parsed, [], ["json"]);
			const slug = parsed.positionals[1];
			if (!slug) {
				const list = BUILT_IN_ANIMATIONS.map((anim) => ({
					slug: anim.slug,
					name: anim.name,
					description: anim.description,
					context: anim.contextType
				}));
				printJson(list);
				return 0;
			}
			const animation = getBuiltInAnimation(slug);
			if (!animation) {
				const available = BUILT_IN_ANIMATIONS.map((a) => a.slug).join(", ");
				printErr(`Unknown built-in animation "${slug}". Available slugs: ${available}`);
				return 1;
			}
			if (parsed.booleans.has("json")) {
				printJson({
					slug: animation.slug,
					name: animation.name,
					description: animation.description,
					context: animation.contextType,
					sourceTs: animation.sourceTs
				});
			} else {
				println(animation.sourceTs);
			}
			return 0;
		}

		if (command === "validate") {
			assertAllowedFlags(parsed, [], []);
			const fileArg = parsed.positionals[1];
			if (!fileArg) {
				throw new CliError("Usage: theme-studio validate <file.ts>");
			}
			const filePath = resolve(getCwd(), fileArg);
			const sourceTs = await readFile(filePath, "utf8");
			const syntax = validateCanvasScript(sourceTs);
			if (!syntax.ok) {
				const diagnostic = {
					message: syntax.message,
					...(syntax.line !== undefined ? { line: syntax.line } : {}),
					...(syntax.column !== undefined ? { column: syntax.column } : {})
				};
				printJson({ ok: false, diagnostic, params: [] });
				return 1;
			}
			const params = extractCanvasParameters(sourceTs);
			if (params === null) {
				printJson({
					ok: false,
					diagnostic: { message: "Failed to parse static `export const parameters` literal." },
					params: []
				});
				return 1;
			}
			printJson({ ok: true, diagnostic: null, params });
			return 0;
		}

		if (command === "scripts") {
			const subcommand = parsed.positionals[1];
			if (!subcommand) {
				throw new CliError("Usage: theme-studio scripts <list|get|save|delete> [options]");
			}

			if (subcommand === "list") {
				assertAllowedFlags(parsed, CONNECTION_VALUE_FLAGS, ["include-source"]);
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				const scripts = await client.getCanvasScripts();
				const output = parsed.booleans.has("include-source")
					? await Promise.all(
							scripts.map((item) => (item.sourceTs ? item : client.getCanvasScript(item.id)))
						)
					: scripts.map(stripScriptSource);
				printJson(output);
				return 0;
			}

			if (subcommand === "get") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "id", "slug"], ["source-only"]);
				const id = getLastFlag(parsed, "id");
				const slug = getLastFlag(parsed, "slug");
				if (!id && !slug) {
					throw new CliError("scripts get requires either --id <id> or --slug <slug>.");
				}
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				let script: CanvasScriptItem;
				if (id) {
					script = await client.getCanvasScript(id);
				} else {
					const all = await client.getCanvasScripts();
					const found = all.find((item) => item.slug === slug);
					if (!found) {
						throw new CliError(`Canvas script with slug "${slug}" not found.`);
					}
					script = found.sourceTs ? found : await client.getCanvasScript(found.id);
				}
				if (parsed.booleans.has("source-only")) {
					println(script.sourceTs);
				} else {
					printJson(script);
				}
				return 0;
			}

			if (subcommand === "save") {
				assertAllowedFlags(
					parsed,
					[...CONNECTION_VALUE_FLAGS, "file", "id", "name", "description"],
					["skip-validate"]
				);
				const fileArg = getLastFlag(parsed, "file");
				if (!fileArg) {
					throw new CliError("scripts save requires --file <path.ts>.");
				}
				const filePath = resolve(getCwd(), fileArg);
				const sourceTs = await readFile(filePath, "utf8");

				if (!parsed.booleans.has("skip-validate")) {
					const syntax = validateCanvasScript(sourceTs);
					if (!syntax.ok) {
						const loc =
							syntax.line !== undefined
								? ` (line ${syntax.line}${syntax.column !== undefined ? `, col ${syntax.column}` : ""})`
								: "";
						printErr(`Canvas script syntax error${loc}: ${syntax.message}`);
						return 1;
					}
				}

				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				const id = getLastFlag(parsed, "id");
				let name = getLastFlag(parsed, "name")?.trim();
				let description = getLastFlag(parsed, "description");

				if (id && (!name || description === undefined)) {
					const existing = await client.getCanvasScript(id);
					if (!name) {
						name = existing.name;
					}
					if (description === undefined) {
						description = existing.description;
					}
				}
				if (!name) {
					name = deriveScriptNameFromPath(filePath);
				}

				const payload: UpsertCanvasScriptPayload = {
					name,
					sourceTs,
					...(description !== undefined ? { description } : {})
				};

				const saved = id
					? await client.updateCanvasScript(id, payload)
					: await client.createCanvasScript(payload);
				printJson(saved);
				return 0;
			}

			if (subcommand === "delete") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "id"], []);
				const id = getLastFlag(parsed, "id");
				if (!id) {
					throw new CliError("scripts delete requires --id <id>.");
				}
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				await client.deleteCanvasScript(id);
				printJson({ deleted: true, id });
				return 0;
			}

			throw new CliError(`Unknown scripts subcommand "${subcommand}". Expected list, get, save, or delete.`);
		}

		if (command === "themes") {
			const subcommand = parsed.positionals[1];
			if (!subcommand) {
				throw new CliError("Usage: theme-studio themes <list|get|save|activate|delete> [options]");
			}

			if (subcommand === "list") {
				assertAllowedFlags(parsed, CONNECTION_VALUE_FLAGS, []);
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				const themes = await client.getThemes();
				printJson(themes);
				return 0;
			}

			if (subcommand === "get") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "id"], []);
				const id = getLastFlag(parsed, "id");
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				if (!id) {
					const active = await client.getActiveTheme();
					printJson(active);
					return 0;
				}
				const themes = await client.getThemes();
				const found = themes.find((theme) => theme.id === id);
				if (!found) {
					throw new CliError(`Theme with id "${id}" not found.`);
				}
				printJson(found);
				return 0;
			}

			if (subcommand === "save") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "file", "id"], ["activate"]);
				const fileArg = getLastFlag(parsed, "file");
				if (!fileArg) {
					throw new CliError("themes save requires --file <theme.json>.");
				}
				const filePath = resolve(getCwd(), fileArg);
				const raw = await readFile(filePath, "utf8");
				let payload: unknown;
				try {
					payload = JSON.parse(raw);
				} catch (err) {
					const msg = err instanceof Error ? err.message : String(err);
					throw new CliError(`Invalid JSON in ${filePath}: ${msg}`);
				}
				if (!payload || typeof payload !== "object" || Array.isArray(payload)) {
					throw new CliError(`Theme file ${filePath} must contain a JSON object.`);
				}

				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				const id = getLastFlag(parsed, "id");
				let saved = id
					? await client.updateTheme(id, payload as UpsertThemePayload)
					: await client.createTheme(payload as UpsertThemePayload);

				if (parsed.booleans.has("activate")) {
					saved = await client.activateTheme(saved.id);
				}
				printJson(saved);
				return 0;
			}

			if (subcommand === "activate") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "id"], []);
				const id = getLastFlag(parsed, "id");
				if (!id) {
					throw new CliError("themes activate requires --id <id>.");
				}
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				const activated = await client.activateTheme(id);
				printJson(activated);
				return 0;
			}

			if (subcommand === "delete") {
				assertAllowedFlags(parsed, [...CONNECTION_VALUE_FLAGS, "id"], []);
				const id = getLastFlag(parsed, "id");
				if (!id) {
					throw new CliError("themes delete requires --id <id>.");
				}
				const client = await createClientFromArgs(parsed, getCwd(), env, io.fetch);
				await client.deleteTheme(id);
				printJson({ deleted: true, id });
				return 0;
			}

			throw new CliError(
				`Unknown themes subcommand "${subcommand}". Expected list, get, save, activate, or delete.`
			);
		}

		throw new CliError(`Unknown command "${command}". Run "theme-studio --help" for usage.`);
	} catch (err) {
		const message = err instanceof Error ? err.message : String(err);
		printErr(`Error: ${message}`);
		return 1;
	}
}

function isMainModule(): boolean {
	const entry = process.argv[1];
	if (!entry) {
		return false;
	}
	try {
		return realpathSync(fileURLToPath(import.meta.url)) === realpathSync(resolve(entry));
	} catch {
		return pathToFileURL(resolve(entry)).href === import.meta.url;
	}
}

if (isMainModule()) {
	const code = await runCli(process.argv.slice(2));
	if (code !== 0) {
		process.exitCode = code;
	}
}
