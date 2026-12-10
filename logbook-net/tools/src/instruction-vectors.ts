// Test vectors for the instruction sources: keys, links, include expansion, versions, and the bundle rules.
// The behaviors run the real TypeScript: the plugin build (`logbook/packages/cli/scripts/build-plugin.mjs`) and the
// instruction store (`logbook/packages/core/src/features/storage-driver/instruction-store.ts`).
//
// The plugin build reads links with `marked`, a package that this repository does not install for the tools. The
// build vectors need a TypeScript checkout with installed packages (`AGENT_LOGBOOK_TS_ROOT`, default `logbook`).
// Without it the stored build vectors are kept as they are and `buildVectorsAvailable` is false.
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

type Json = null | boolean | number | string | Json[] | { [key: string]: Json };
type Input = Record<string, any>;
type Vector = { name: string; behavior: string; input: Json; expected: { value: Json } | { error: string } };

const repoRoot = path.resolve(import.meta.dir, "../../..");
const buildPluginSource = path.join(repoRoot, "logbook/packages/cli/scripts/build-plugin.mjs");
const instructionStoreSource = path.join(repoRoot, "logbook/packages/core/src/features/storage-driver/instruction-store.ts");

// ---------------------------------------------------------------- the real sources

const store = await loadInstructionStore();

/** The instruction store imports `semver` for release comparison. The functions that the vectors run do not use it. */
async function loadInstructionStore(): Promise<Record<string, (...args: any[]) => any>> {
	const directory = mkdtempSync(path.join(tmpdir(), "logbook-instruction-store-"));
	process.on("exit", () => rmSync(directory, { recursive: true, force: true }));
	const semverShim = path.join(directory, "semver.ts");
	writeFileSync(semverShim, "export const compare = () => 0; export const gt = () => false; export const valid = () => null;\n");
	const original = readFileSync(instructionStoreSource, "utf8");
	const source = original.replace('from "semver"', `from ${JSON.stringify(semverShim)}`);
	if (source === original) throw new Error("instruction-store.ts no longer imports semver; update the instruction vector loader.");
	const target = path.join(directory, "instruction-store.ts");
	writeFileSync(target, source);
	return await import(target);
}

function resolveMarked(): string | undefined {
	const roots = [process.env.AGENT_LOGBOOK_TS_ROOT, path.join(repoRoot, "logbook")].filter((root): root is string => !!root);
	for (const root of roots) {
		try {
			return Bun.resolveSync("marked", path.join(root, "packages/cli"));
		} catch {
			// try the next checkout
		}
	}
	return undefined;
}

const markedEntry = resolveMarked();
export const buildVectorsAvailable = markedEntry !== undefined;

async function loadBuildPlugin(): Promise<(options: { sourceDir: string; targetDir: string; development: boolean }) => unknown> {
	const directory = mkdtempSync(path.join(tmpdir(), "logbook-build-plugin-"));
	process.on("exit", () => rmSync(directory, { recursive: true, force: true }));
	const original = readFileSync(buildPluginSource, "utf8");
	const source = original.replace('from "marked"', `from ${JSON.stringify(markedEntry)}`);
	if (source === original) throw new Error("build-plugin.mjs no longer imports marked; update the instruction vector loader.");
	const target = path.join(directory, "build-plugin.mjs");
	writeFileSync(target, source);
	return (await import(target)).buildPlugin;
}

const buildPlugin = markedEntry ? await loadBuildPlugin() : undefined;

// ---------------------------------------------------------------- behaviors

function runBuild(input: Input): Json {
	if (!buildPlugin) throw new Error("The plugin build needs the marked package. Set AGENT_LOGBOOK_TS_ROOT to a checkout with installed packages.");
	const parent = mkdtempSync(path.join(tmpdir(), "logbook-instruction-build-"));
	try {
		const source = path.join(parent, "source");
		const files: Record<string, string> = input.files;
		for (const [file, content] of Object.entries(files)) {
			// The TypeScript build reads the agents from `.github/agents` and the plugin README from `plugin`.
			const relative = file.startsWith("agents/") ? `.github/${file}` : file === "README.md" ? "plugin/README.md" : file;
			mkdirSync(path.dirname(path.join(source, relative)), { recursive: true });
			writeFileSync(path.join(source, relative), content);
		}
		writeFileSync(path.join(source, "package.json"), JSON.stringify({ version: input.version }));
		const target = path.join(parent, "target");
		buildPlugin({ sourceDir: source, targetDir: target, development: input.development });
		const defaults = JSON.parse(readFileSync(path.join(target, "instruction-defaults.json"), "utf8"));
		return { version: defaults.version, items: defaults.items.map((item: any) => ({ key: item.key, kind: item.kind, body: item.body })) };
	} finally {
		rmSync(parent, { recursive: true, force: true });
	}
}

const withSource = (items: Input[]) => items.map((item) => ({ key: item.key, kind: item.kind, body: item.body, source: { type: "default", revision: 1, contentHash: "h" } }));

export const instructionBehaviors: Record<string, (input: Input) => Json> = {
	"build-instruction-bundle": runBuild,
	"validate-instruction-graph": (i) => {
		store.validateInstructionGraph(withSource(i.items));
		return null;
	},
	"assemble-instruction": (i) => {
		const assembled = store.assembleInstruction({ version: i.version, key: i.key }, withSource(i.items));
		return { version: assembled.version, key: assembled.key, kind: assembled.kind, body: assembled.body, fragments: assembled.fragments.map((fragment: any) => fragment.key) };
	},
	"split-instruction-markdown": (i) => ({ ...store.splitInstructionMarkdown(i.markdown) }),
	"normalize-instruction-bundle": (i) => store.normalizeInstructionBundle(i.bundle)
};

// ---------------------------------------------------------------- inputs

const agent = (name: string) => `---\nname: ${name}\ndescription: ${name} agent.\n---\n\nAgent text.\n`;
const BASE: Record<string, string> = {
	"README.md": "# Plugin\n",
	"agents/agent-issues.agent.md": agent("agent-issues"),
	"agents/agent-issues.claude.md": agent("agent-issues-claude"),
	"skills/agent-issues-language.md": "Use simple words.\n",
	"skills/agent-issues-operating-contract.md": "Keep the contract.\n",
	"skills/recipes/README.md": "# Recipes\n\nSee [issue](./issue.md).\n",
	"skills/recipes/issue.md": "# Issue recipe\n",
	"skills/demo/SKILL.md": "---\nname: demo\ndescription: Demo skill.\n---\n\n<!-- include:fragment/agent-issues-language -->\n<!-- include:fragment/agent-issues-operating-contract -->\n\nDemo text.\n"
};
const fixture = (extra: Record<string, string>, removed: string[] = []) => {
	const files = { ...BASE, ...extra };
	for (const file of removed) delete files[file];
	return files;
};
const skill = (body: string) => `---\nname: other\ndescription: Other skill.\n---\n\n${body}`;

function buildCases(): [string, Json][] {
	const build = (files: Record<string, string>, version = "1.2.3", development = false): Json => ({ files, version, development });
	return [
		["release version", build(fixture({}))],
		["development version", build(fixture({}), "1.2.3", true)],
		["development version changes with the text", build(fixture({ "skills/demo/SKILL.md": `${BASE["skills/demo/SKILL.md"]}More text.\n` }), "1.2.3", true)],
		["development version of a prerelease", build(fixture({}), "2.0.0-beta.1", true)],
		["development version escapes control characters, quotes and unicode", build(fixture({
			"skills/escapes/SKILL.md": skill("Quote \" backslash \\ tab \t bell \u0007 unit \u001f del \u007f line sep <tag> & emoji \u{1F600} accent é\r\nnext\n")
		}), "1.0.0", true)],
		["skill and fragment keys", build(fixture({
			"skills/zeta/SKILL.md": skill("Zeta.\n"),
			"skills/alpha/SKILL.md": skill("Alpha.\n"),
			"skills/alpha/Deep-Guide.md": "Guide.\n",
			"skills/alpha/nested/Inner.Note.md": "Note.\n"
		}))],
		["a nested SKILL.md is a fragment", build(fixture({ "skills/alpha/SKILL.md": skill("Alpha.\n"), "skills/alpha/sub/SKILL.md": "Sub.\n" }))],
		["a folder without SKILL.md holds fragments", build(fixture({ "skills/shared/rules.md": "Rules.\n" }))],
		["a non-Markdown file is not an instruction", build(fixture({ "skills/demo/notes.txt": "Not Markdown.\n" }))],
		["relative links get a reference-key section", build(fixture({
			"skills/other/SKILL.md": skill("See [issue](../recipes/issue.md) and [again](../recipes/issue.md) and [dot](./SKILL.md).\n")
		}))],
		["a repeated href is listed once", build(fixture({
			"skills/other/SKILL.md": skill("[a](../recipes/issue.md) [b](../recipes/issue.md) [c](../recipes/README.md)\n\n\n")
		}))],
		["links with fragment, query, title and an encoded path", build(fixture({
			"skills/other/SKILL.md": skill("[a](../recipes/issue.md#top) [b](../recipes/issue.md?x=1) [c](../recipes/README.md \"title\") [d](../recipes/%69ssue.md)\n")
		}))],
		["links that are not instruction links", build(fixture({
			"skills/other/SKILL.md": skill("[web](https://example.com/a.md) [mail](mailto:a@example.com) [net](//example.com/a.md) [anchor](#top) [text](./notes.txt) [empty]() ![image](./image.md)\n")
		}))],
		["a link in a code block or code span is not a link", build(fixture({
			"skills/other/SKILL.md": skill("`[x](./missing.md)`\n\n```\n[y](./missing.md)\n```\n")
		}))],
		["a reference-style link", build(fixture({
			"skills/other/SKILL.md": skill("See [the issue recipe][r].\n\n[r]: ../recipes/issue.md\n")
		}))],
		["a link inside emphasis and a list", build(fixture({
			"skills/other/SKILL.md": skill("- **[issue](../recipes/issue.md)**\n- _[readme](../recipes/README.md)_\n")
		}))],
		["a link from a fragment", build(fixture({ "skills/recipes/epic.md": "See [issue](./issue.md) and [language](../agent-issues-language.md).\n" }))],
		["a missing link target", build(fixture({ "skills/other/SKILL.md": skill("See [x](./missing.md).\n") }))],
		["a link target outside the sources", build(fixture({ "skills/other/SKILL.md": skill("See [x](../../../outside.md).\n") }))],
		["an upper-case extension has no target", build(fixture({ "skills/other/SKILL.md": skill("See [x](../recipes/Issue.MD).\n") }))]
	];
}

type Item = { key: string; kind: string; body: string };
const item = (key: string, body: string, kind = key.split("/")[0]): Item => ({ key, kind, body });

function graphCases(): { validate: [string, Json][]; assemble: [string, Json][] } {
	const skillOf = (body: string) => item("skill/main", body);
	const fragments = [item("fragment/a", "A text.\n"), item("fragment/b", "B text; <!-- include:fragment/a -->\n"), item("fragment/c", "C text.")];
	const valid: [string, Item[]][] = [
		["no includes", [skillOf("Plain.\n")]],
		["an include", [skillOf("Before\n<!-- include:fragment/a -->\nAfter\n"), ...fragments]],
		["a nested include", [skillOf("<!-- include:fragment/b -->"), ...fragments]],
		["a repeated include", [skillOf("<!-- include:fragment/a -->|<!-- include:fragment/a -->|<!-- include:fragment/c -->"), ...fragments]],
		["include spacing", [skillOf("<!--include:fragment/a--> <!--   include:fragment/c   -->"), ...fragments]],
		["a diamond", [skillOf("<!-- include:fragment/b --><!-- include:fragment/c -->"), item("fragment/c", "C <!-- include:fragment/a -->"), item("fragment/a", "A"), item("fragment/b", "B <!-- include:fragment/a -->")]],
		["an include inside an agent", [item("agent/helper", "Agent <!-- include:fragment/a -->"), ...fragments]],
		["an include marker that is not an include", [skillOf("<!-- note:fragment/a --> <!-- include: fragment/a -->"), ...fragments]],
		["multi-line text around markers", [skillOf("line1\r\n<!-- include:fragment/a -->\r\nline3\n\n"), ...fragments]]
	];
	const invalid: [string, Item[]][] = [
		["an include of a missing fragment", [skillOf("<!-- include:fragment/missing -->"), ...fragments]],
		["an include of a skill", [skillOf("<!-- include:skill/other -->"), item("skill/other", "Other.")]],
		["an include of an agent key", [skillOf("<!-- include:agent/helper -->"), item("agent/helper", "Helper.")]],
		["an include whose item is not a fragment", [skillOf("<!-- include:fragment/odd -->"), item("fragment/odd", "Odd.", "skill")]],
		["a self cycle", [skillOf("<!-- include:fragment/loop -->"), item("fragment/loop", "<!-- include:fragment/loop -->")]],
		["a two-fragment cycle", [skillOf("<!-- include:fragment/x -->"), item("fragment/x", "<!-- include:fragment/y -->"), item("fragment/y", "<!-- include:fragment/x -->")]],
		["a cycle that no skill reaches", [item("fragment/p", "<!-- include:fragment/q -->"), item("fragment/q", "<!-- include:fragment/r -->"), item("fragment/r", "<!-- include:fragment/p -->")]],
		["an invalid include in another item", [skillOf("Plain."), item("skill/broken", "<!-- include:fragment/nope -->")]]
	];
	const toInput = (items: Item[]): Json => ({ items });
	return {
		validate: [...valid, ...invalid].map(([name, items]) => [name, toInput(items)]),
		assemble: [
			...valid.map(([name, items]): [string, Json] => [name, { version: "1.0.0", key: items.find((candidate) => candidate.key === "skill/main" || candidate.key === "agent/helper")!.key, items }]),
			...invalid.map(([name, items]): [string, Json] => [name, { version: "1.0.0", key: items[0]!.key, items }]),
			["an item that does not exist", { version: "1.0.0", key: "skill/absent", items: [skillOf("Plain.")] }],
			["a fragment as the retrieved item", { version: "1.0.0", key: "fragment/b", items: fragments }],
			["a deep chain", { version: "9.9.9", key: "fragment/n0", items: Array.from({ length: 40 }, (_, index) => item(`fragment/n${index}`, index < 39 ? `n${index} <!-- include:fragment/n${index + 1} -->;` : "end")) }]
		]
	};
}

function splitCases(): [string, Json][] {
	return ([
		["no frontmatter", "Body only.\n"],
		["empty text", ""],
		["frontmatter and body", "---\nname: x\n---\nBody\n"],
		["frontmatter closed with three dots", "---\nname: x\n...\nBody\n"],
		["frontmatter with CRLF", "---\r\nname: x\r\n---\r\nBody\r\n"],
		["frontmatter at the end of the text", "---\nname: x\n---"],
		["a byte order mark before the frontmatter", "﻿---\nname: x\n---\nBody\n"],
		["a blank line inside the frontmatter", "---\n\n---\nBody\n"],
		["closing line without a line break before it", "---\n---\nBody\n"],
		["a closing line with trailing text", "---\nname: x\n---x\nBody\n"],
		["the first closing line wins", "---\na: 1\n---\nBody\n---\nnot: frontmatter\n---\n"],
		["a leading blank line", "\n---\nname: x\n---\nBody\n"],
		["an unclosed frontmatter", "---\nname: x\nBody\n"]
	] as [string, string][]).map(([name, markdown]) => [name, { markdown }]);
}

function bundleCases(): [string, Json][] {
	const one = item("skill/a", "A.");
	const bundles: [string, Json][] = [
		["valid and sorted by key", { version: "1.0.0", items: [item("skill/z", "Z"), item("agent/b", "B"), item("fragment/a", "A"), item("skill/a", "A")] }],
		["the sort is ordinal", { version: "1.0.0", items: [item("fragment/a-b", "x"), item("fragment/a.b", "x"), item("fragment/a/b", "x"), item("fragment/a_b", "x"), item("fragment/a0", "x")] }],
		["a development version", { version: "1.0.0-dev.abc", items: [one] }],
		["an empty version", { version: "", items: [one] }],
		["a blank version", { version: "   ", items: [one] }],
		["no items", { version: "1.0.0", items: [] }],
		["a duplicate key", { version: "1.0.0", items: [one, item("skill/a", "again")] }],
		["a key of another kind", { version: "1.0.0", items: [item("skill/a", "A", "fragment")] }],
		["an unknown kind", { version: "1.0.0", items: [item("page/a", "A", "page")] }],
		["an upper-case key", { version: "1.0.0", items: [item("skill/Upper", "A")] }],
		["a key with a space", { version: "1.0.0", items: [item("skill/a b", "A")] }],
		["a key that starts with a dot", { version: "1.0.0", items: [item("skill/.hidden", "A")] }],
		["a key with a trailing line break", { version: "1.0.0", items: [item("skill/a\n", "A")] }],
		["a key with a path, dots and underscores", { version: "1.0.0", items: [item("fragment/domain-modeling/adr_format.v2", "A")] }],
		["a key without a name", { version: "1.0.0", items: [item("skill/", "A")] }],
	];
	return bundles.map(([name, bundle]) => [name, { bundle }]);
}

/** The groups of vectors. `make` computes each expected value with the real behavior. */
export function instructionVectors(make: (behavior: string, cases: [name: string, input: Json][]) => Vector[], stored: Vector[] | undefined): Vector[] {
	const graph = graphCases();
	return [
		...(buildVectorsAvailable ? make("build-instruction-bundle", buildCases()) : keepStored(stored)),
		...make("validate-instruction-graph", graph.validate),
		...make("assemble-instruction", graph.assemble),
		...make("split-instruction-markdown", splitCases()),
		...make("normalize-instruction-bundle", bundleCases())
	];
}

function keepStored(stored: Vector[] | undefined): Vector[] {
	const kept = (stored ?? []).filter((vector) => vector.behavior === "build-instruction-bundle");
	if (kept.length === 0) throw new Error("The instruction build vectors need the marked package. Set AGENT_LOGBOOK_TS_ROOT to a checkout with installed packages.");
	console.warn("instructions.json: marked is not installed, so the build-instruction-bundle vectors are not re-derived. Set AGENT_LOGBOOK_TS_ROOT to check them.");
	return kept;
}

/** Reads the stored vectors of the group, for the case that the build vectors cannot be derived. */
export function readStored(file: string): Vector[] | undefined {
	return existsSync(file) ? JSON.parse(readFileSync(file, "utf8")).vectors : undefined;
}
