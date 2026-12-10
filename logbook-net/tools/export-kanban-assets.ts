// Copies the Kanban build output into the Kanban asset package, so `dotnet build` and `dotnet pack` need no Bun or pnpm.
// Run with Bun:
//   bun logbook-net/tools/export-kanban-assets.ts          replace the committed copy with the build output
//   bun logbook-net/tools/export-kanban-assets.ts --check  fail when the committed copy differs from the build output
//
// Build the web client first (cd logbook-net/web && pnpm install --frozen-lockfile && pnpm --filter @agent-logbook/kanban build).
// The package is src/AgentLogbook.Kanban.Assets. Only the Kanban server of the CLI references it; the API host does not.
import { cpSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync } from "node:fs";
import path from "node:path";

const netRoot = path.resolve(import.meta.dir, "..");
const source = path.join(netRoot, "web/kanban/dist");
const target = path.join(netRoot, "src/AgentLogbook.Kanban.Assets/Assets");

function listFiles(root: string, prefix = ""): string[] {
	return readdirSync(path.join(root, prefix), { withFileTypes: true })
		.flatMap((entry) => (entry.isDirectory() ? listFiles(root, `${prefix}${entry.name}/`) : [`${prefix}${entry.name}`]))
		.sort();
}

if (!existsSync(path.join(source, "index.html"))) {
	console.error(`${source}/index.html does not exist. Build the Kanban web client first.`);
	process.exit(1);
}

if (process.argv.includes("--check")) {
	const built = listFiles(source);
	const committed = existsSync(target) ? listFiles(target) : [];
	const same =
		built.length === committed.length &&
		built.every((file, index) => file === committed[index] && readFileSync(path.join(source, file)).equals(readFileSync(path.join(target, file))));
	if (!same) {
		console.error("The Kanban asset package differs from the Kanban build output. Run bun logbook-net/tools/export-kanban-assets.ts.");
		process.exit(1);
	}

	console.log("the Kanban assets are current");
} else {
	rmSync(target, { recursive: true, force: true });
	mkdirSync(target, { recursive: true });
	cpSync(source, target, { recursive: true });
	console.log(`copied ${listFiles(target).length} files`);
}
