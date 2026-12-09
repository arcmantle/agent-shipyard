import { createHash } from "node:crypto";
import { copyFileSync, mkdirSync } from "node:fs";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import path from "node:path";

/**
 * The TypeScript MCP server for the parity cases that need a store (`needsStore`).
 * The release server always routes through a background daemon, which keeps its token in the operating-system credential store, so a recorded
 * run cannot use it. This builds a small server of the checkout instead: the same tool code (`createMcpServer`) over the SQLite store that the
 * setup commands of the case filled, as the CLI opens it under AGENT_ISSUES_NO_DAEMON. The bundle runs on Node, because better-sqlite3 does not run on Bun.
 * Returns the command that starts it; the recorder adds `--mcp`.
 */
export function legacyStoreMcpCommand(logbookRoot: string, nodeBinary: string): string[] {
	const cliRoot = path.join(logbookRoot, "packages/cli");
	const cliRequire = createRequire(path.join(cliRoot, "package.json"));
	const { buildSync } = cliRequire("esbuild") as typeof import("esbuild");
	const sqlite = createRequire(path.join(logbookRoot, "packages/api-local/package.json")).resolve("better-sqlite3");
	// The server reads its preview scripts from the folder of the bundle when that folder is named dist, as in the release build.
	const outfile = path.join(tmpdir(), "logbook-net-legacy-mcp", createHash("sha1").update(logbookRoot).digest("hex").slice(0, 12), "dist", "legacy-mcp.mjs");
	mkdirSync(path.dirname(outfile), { recursive: true });
	for (const script of ["plan-preview.js", "issue-preview.js"]) copyFileSync(path.join(cliRoot, "dist", script), path.join(path.dirname(outfile), script));
	buildSync({
		stdin: {
			resolveDir: cliRoot,
			sourcefile: "legacy-mcp-entry.ts",
			loader: "ts",
			contents: `
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { createMcpServer } from "./src/mcp-server/index.ts";
import { openStorageDriver } from "./src/runtime/open-storage-driver.ts";

const workspaceRoot = process.cwd();
const server = createMcpServer({
	fallbackWorkspaceRoot: workspaceRoot,
	openStore: async (scope) => {
		const { store } = await openStorageDriver({
			databaseOptions: { currentWorkingDirectory: scope?.workspaceRoot ?? workspaceRoot, ...(scope?.projectIdentity ? { projectIdentity: scope.projectIdentity } : {}) }
		});
		return store;
	}
});
await server.connect(new StdioServerTransport());
`
		},
		bundle: true,
		banner: { js: 'import { createRequire as __createRequire } from "node:module"; const require = __createRequire(import.meta.url);' },
		format: "esm",
		platform: "node",
		target: "node24",
		outfile,
		logLevel: "silent",
		// better-sqlite3 is a native module: the bundle loads the copy of the checkout.
		alias: { "better-sqlite3": sqlite },
		external: [sqlite]
	});
	return [nodeBinary, outfile];
}
