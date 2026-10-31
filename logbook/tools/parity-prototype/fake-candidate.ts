// PROTOTYPE - a fake ".NET candidate" that wraps the TypeScript implementation and injects
// typical port differences, so the differ has something to find. Not a model of the real port.
//   CLI:  bun fake-candidate.ts cli <args...>
//   RPC:  startFakeCandidate(legacyUrl) starts an HTTP proxy in front of the TypeScript API host.
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const legacyCli = path.resolve(here, "../../packages/cli/dist/cli.js");

function reorderKeys(value: unknown): unknown {
	if (Array.isArray(value)) return value.map(reorderKeys);
	if (value && typeof value === "object") {
		return Object.fromEntries(Object.keys(value).reverse().map((key) => [key, reorderKeys((value as Record<string, unknown>)[key])]));
	}
	return value;
}

// Simulates System.Text.Json with DefaultIgnoreCondition = WhenWritingNull.
function dropNulls(value: unknown): unknown {
	if (Array.isArray(value)) return value.map(dropNulls);
	if (value && typeof value === "object") {
		return Object.fromEntries(Object.entries(value).filter(([, item]) => item !== null).map(([key, item]) => [key, dropNulls(item)]));
	}
	return value;
}

export function startFakeCandidate(legacyUrl: string) {
	const server = Bun.serve({
		port: 0,
		async fetch(request) {
			const body = await request.text();
			const response = await fetch(`${legacyUrl}${new URL(request.url).pathname}`, { method: request.method, headers: request.headers, body });
			const json = (await response.json()) as { result?: unknown };
			const method = (JSON.parse(body) as { method: string }).method;
			const result = method === "getEntityDetails" ? dropNulls(json.result) : json.result;
			return Response.json(reorderKeys({ ...json, result }), { status: response.status });
		}
	});
	return { url: `http://127.0.0.1:${server.port}`, stop: () => server.stop(true) };
}

if (import.meta.main && process.argv[2] === "cli") {
	const args = process.argv.slice(3);
	const child = Bun.spawn(["node", legacyCli, ...args], { stdout: "pipe", stderr: "pipe", env: process.env });
	const [stdout, stderr, exitCode] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
	let output = stdout;
	if (args.includes("--help")) {
		output = output
			.replace(/agent-issues(?= )/g, "agent-logbook")
			.split("\n")
			.filter((line) => !line.includes("SQLite"))
			.join("\n");
	} else if (args.includes("--json")) {
		output = `${JSON.stringify(reorderKeys(JSON.parse(stdout)))}\n`;
	}
	process.stdout.write(output);
	process.stderr.write(stderr);
	process.exit(exitCode);
}
