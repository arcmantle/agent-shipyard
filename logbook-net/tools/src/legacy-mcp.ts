import { createHash } from "node:crypto";
import { copyFileSync, mkdirSync } from "node:fs";
import { createRequire } from "node:module";
import { tmpdir } from "node:os";
import path from "node:path";
import { CLI_FIXTURE_RELEASE, fixtureBundle } from "./instruction-fixtures.ts";

/** Builds a bundle of a checkout that runs on Node, because better-sqlite3 does not run on Bun. `define` replaces build-time constants of the TypeScript code. */
function buildLegacyBundle(logbookRoot: string, name: string, contents: string, define: Record<string, string> = {}): string {
	const cliRoot = path.join(logbookRoot, "packages/cli");
	const cliRequire = createRequire(path.join(cliRoot, "package.json"));
	const { buildSync } = cliRequire("esbuild") as typeof import("esbuild");
	const sqlite = createRequire(path.join(logbookRoot, "packages/api-local/package.json")).resolve("better-sqlite3");
	// The server reads its preview scripts from the folder of the bundle when that folder is named dist, as in the release build.
	const outfile = path.join(tmpdir(), "logbook-net-legacy-mcp", createHash("sha1").update(logbookRoot).update(contents).update(JSON.stringify(define)).digest("hex").slice(0, 12), "dist", name);
	mkdirSync(path.dirname(outfile), { recursive: true });
	for (const script of ["plan-preview.js", "issue-preview.js"]) copyFileSync(path.join(cliRoot, "dist", script), path.join(path.dirname(outfile), script));
	buildSync({
		stdin: { resolveDir: cliRoot, sourcefile: `${name}-entry.ts`, loader: "ts", contents },
		bundle: true,
		banner: { js: 'import { createRequire as __createRequire } from "node:module"; const require = __createRequire(import.meta.url);' },
		format: "esm",
		platform: "node",
		target: "node24",
		outfile,
		define,
		logLevel: "silent",
		// better-sqlite3 is a native module: the bundle loads the copy of the checkout.
		alias: { "better-sqlite3": sqlite },
		external: [sqlite]
	});
	return outfile;
}

/**
 * The TypeScript MCP server for the parity cases that need a store (`needsStore`).
 * The release server always routes through a background daemon, which keeps its token in the operating-system credential store, so a recorded
 * run cannot use it. This builds a small server of the checkout instead: the same tool code (`createMcpServer`) over the SQLite store that the
 * setup commands of the case filled, as the CLI opens it under AGENT_ISSUES_NO_DAEMON.
 * The bundle is built for the fixture release of the instruction cases (contract/instruction-fixtures): the build constant of the instruction
 * version is that release, and each opened store gets the defaults of that release. This is test-only; the shipped server asks for its own release.
 * Returns the command that starts it; the recorder adds `--mcp`.
 */
export function legacyStoreMcpCommand(logbookRoot: string, nodeBinary: string): string[] {
	const outfile = buildLegacyBundle(logbookRoot, "legacy-mcp.mjs", `
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { createMcpServer } from "./src/mcp-server/index.ts";
import { openStorageDriver } from "./src/runtime/open-storage-driver.ts";

const fixtureBundle = ${JSON.stringify(fixtureBundle(CLI_FIXTURE_RELEASE))};
const workspaceRoot = process.cwd();
const server = createMcpServer({
	fallbackWorkspaceRoot: workspaceRoot,
	openStore: async (scope) => {
		const { store } = await openStorageDriver({
			databaseOptions: { currentWorkingDirectory: scope?.workspaceRoot ?? workspaceRoot, ...(scope?.projectIdentity ? { projectIdentity: scope.projectIdentity } : {}) }
		});
		await store.importInstructionBundle(fixtureBundle);
		return store;
	}
});
await server.connect(new StdioServerTransport());
`, { __AGENT_ISSUES_INSTRUCTION_VERSION__: JSON.stringify(CLI_FIXTURE_RELEASE) });
	return [nodeBinary, outfile];
}

/**
 * The command that installs the fixture defaults into the SQLite store of the isolated home, under the release name that the built TypeScript CLI asks for
 * (that name carries a build hash, so the caller reads it from the CLI; see `legacyCli` in legacy.ts). Argument: the release name. The store is the one
 * that the CLI opens under AGENT_ISSUES_NO_DAEMON, so the command runs in the same HOME and workspace as the case.
 */
export function legacyInstallDefaultsCommand(logbookRoot: string, nodeBinary: string): string[] {
	const outfile = buildLegacyBundle(logbookRoot, "legacy-install-defaults.mjs", `
import { openSqliteStore } from "@agent-issues/api-local";
import { resolveProjectIdentity } from "./src/runtime/project-identity.ts";

const fixtureBundle = ${JSON.stringify(fixtureBundle(CLI_FIXTURE_RELEASE))};
const release = process.argv[2];
if (!release) throw new Error("the release name is missing");
// The same project identity as the CLI resolves, so the CLI finds the project that this store holds.
const { store } = await openSqliteStore(undefined, { currentWorkingDirectory: process.cwd(), projectIdentity: resolveProjectIdentity(process.cwd()).identity });
await store.importInstructionBundle({ ...fixtureBundle, version: release });
`);
	return [nodeBinary, outfile];
}
