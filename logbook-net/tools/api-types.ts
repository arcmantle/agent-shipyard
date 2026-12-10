// Generates the TypeScript types of the Logbook API from its OpenAPI document.
// Run with Bun:
//   bun logbook-net/tools/api-types.ts --write  write web/core/src/generated/api.ts
//   bun logbook-net/tools/api-types.ts --check  fail when the committed file differs from a fresh generation
//
// Step 1: `dotnet build` of src/AgentLogbook.OpenApi, then the built tool writes the OpenAPI document. The tool maps the routes of
//         the API host without starting a server and without a database.
// Step 2: the pinned `openapi-typescript` of the web workspace (installed with `pnpm install --frozen-lockfile` in logbook-net/web)
//         turns the document into types.
// Only this script uses Bun and pnpm. `dotnet build` and `dotnet pack` of the solution do not.
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

const netRoot = path.resolve(import.meta.dir, "..");
const webRoot = path.join(netRoot, "web");
export const typesFile = path.join(webRoot, "core/src/generated/api.ts");

function run(command: string[], cwd: string): string {
	const result = Bun.spawnSync(command, { cwd, stdout: "pipe", stderr: "pipe" });
	if (result.exitCode !== 0) {
		throw new Error(`${command.join(" ")} failed with exit code ${result.exitCode}.\n${result.stdout.toString()}${result.stderr.toString()}`);
	}

	return result.stdout.toString();
}

export function generateTypes(): string {
	const work = mkdtempSync(path.join(tmpdir(), "logbook-openapi-"));
	try {
		const output = path.join(work, "tool");
		const document = path.join(work, "openapi.json");
		const types = path.join(work, "api.ts");
		run(["dotnet", "build", path.join(netRoot, "src/AgentLogbook.OpenApi"), "-nodeReuse:false", "--nologo", "-v", "quiet", "-o", output], netRoot);
		run(["dotnet", path.join(output, "AgentLogbook.OpenApi.dll"), document], netRoot);
		run(["pnpm", "exec", "openapi-typescript", document, "--output", types], webRoot);
		return readFileSync(types, "utf8");
	} finally {
		rmSync(work, { recursive: true, force: true });
	}
}

if (import.meta.main) {
	const mode = process.argv.includes("--write") ? "write" : process.argv.includes("--check") ? "check" : null;
	if (mode === null) {
		console.error("Use --write or --check.");
		process.exit(2);
	}

	const text = generateTypes();
	if (mode === "write") {
		writeFileSync(typesFile, text);
		console.log(`Wrote ${path.relative(process.cwd(), typesFile)}.`);
	} else if (!existsSync(typesFile) || readFileSync(typesFile, "utf8") !== text) {
		console.error("The committed API types differ from a fresh generation. Run `bun logbook-net/tools/api-types.ts --write` and commit the result.");
		process.exit(1);
	} else {
		console.log("The committed API types match a fresh generation.");
	}
}
