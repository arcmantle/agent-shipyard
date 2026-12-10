import { CLI_FIXTURE_RELEASE } from "./instruction-fixtures.ts";
import type { CliTarget } from "./recorder.ts";

/**
 * Makes the .NET tool read the fixture instruction release. The tool sends its own release (its tool version) in the `version` parameter of every
 * instruction call, and the host holds the fixture releases only (contract/instruction-fixtures). The proxy stands in front of the API host that
 * AGENT_LOGBOOK_API_URL names and sets `params.version` of each JSON-RPC request to the fixture release; it changes nothing else. The tool also writes its
 * own version in some output, so the release names of the target are the tool version (read with `--version`). This is test-only: no shipped command has
 * an override of its release.
 */
export function netInstructionRelease(command: string[]): NonNullable<CliTarget["instructionRelease"]> {
	let toolVersion: string | undefined;
	return async (_workspace, env) => {
		const upstream = env.AGENT_LOGBOOK_API_URL?.replace(/\/+$/, "");
		if (!upstream) throw new Error("AGENT_LOGBOOK_API_URL must name the API host so that the release of the tool can be rewritten");
		toolVersion ??= Bun.spawnSync([...command, "--version"]).stdout.toString().trim();
		if (!toolVersion) throw new Error("cannot read the tool version of the candidate");
		const server = Bun.serve({
			port: 0,
			hostname: "127.0.0.1",
			async fetch(request) {
				const url = new URL(request.url);
				const headers = new Headers(request.headers);
				headers.delete("host");
				let body: BodyInit | undefined;
				if (request.method !== "GET" && request.method !== "HEAD") {
					const text = await request.text();
					body = text;
					try {
						const message = JSON.parse(text) as { params?: Record<string, unknown> };
						if (typeof message.params?.version === "string") body = JSON.stringify({ ...message, params: { ...message.params, version: CLI_FIXTURE_RELEASE } });
					} catch {
						// A body that is not JSON goes through as it is.
					}
					headers.delete("content-length");
				}
				return fetch(`${upstream}${url.pathname}${url.search}`, { method: request.method, headers, body, redirect: "manual" });
			}
		});
		env.AGENT_LOGBOOK_API_URL = `http://127.0.0.1:${server.port}`;
		return { releaseNames: [toolVersion], dispose: () => void server.stop(true) };
	};
}
