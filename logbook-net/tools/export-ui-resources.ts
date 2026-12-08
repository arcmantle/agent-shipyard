// Copies the two MCP UI bundles (the Plan preview and the issue preview pages) from the built TypeScript release.
// Run with Bun:
//   bun logbook-net/tools/export-ui-resources.ts          copy the bundles into the MCP project
//   bun logbook-net/tools/export-ui-resources.ts --check  fail when a copy differs from the built TypeScript bundle
//
// Build the TypeScript packages first (pnpm --filter agent-issues build). The server wraps each bundle in the same page that the TypeScript
// server sends; the page text is in src/AgentLogbook.Mcp/UiResources/UiResources.cs.
import { copyFileSync, existsSync, readFileSync } from "node:fs";
import path from "node:path";

const netRoot = path.resolve(import.meta.dir, "..");
const sourceRoot = process.env.AGENT_LOGBOOK_TS_ROOT ?? path.resolve(netRoot, "../logbook");
const bundles = ["plan-preview.js", "issue-preview.js"];

let failed = false;
for (const bundle of bundles) {
	const source = path.join(sourceRoot, "packages/cli/dist", bundle);
	const target = path.join(netRoot, "src/AgentLogbook.Mcp/UiResources", bundle);
	if (!existsSync(source)) {
		console.error(`${source} does not exist. Build the TypeScript packages first.`);
		process.exit(1);
	}

	if (process.argv.includes("--check")) {
		if (!existsSync(target) || !readFileSync(source).equals(readFileSync(target))) {
			console.error(`${bundle} differs from the built TypeScript bundle. Run bun logbook-net/tools/export-ui-resources.ts.`);
			failed = true;
		}
	} else {
		copyFileSync(source, target);
		console.log(`copied ${bundle}`);
	}
}

if (failed) process.exit(1);
if (process.argv.includes("--check")) console.log("the UI bundles are current");
