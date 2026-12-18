import { spawn, type ChildProcess } from "node:child_process";
import { existsSync, mkdtempSync, rmSync } from "node:fs";
import { createServer } from "node:net";
import { tmpdir } from "node:os";
import path from "node:path";
import type { TestProject } from "vitest/node";

declare module "vitest" {
	interface ProvidedContext {
		apiUrl: string;
	}
}

const netRoot = path.resolve(import.meta.dirname, "../../../..");
const startTimeout = 90_000;

let host: ChildProcess | undefined;
let hostUrl: string | undefined;

/** An unused loopback port, so the test host never meets a host that the user runs on the default port. */
const freePort = () => new Promise<number>((resolve, reject) => {
	const probe = createServer();
	probe.once("error", reject);
	probe.listen(0, "127.0.0.1", () => {
		const { port } = probe.address() as { port: number };
		probe.close(() => resolve(port));
	});
});
let shipyardHome: string | undefined;

/**
 * Gives the tests the URL of a real Local API host.
 * - `LOGBOOK_WORKFLOW_API_URL` uses a host that already runs (the tests then write to its database).
 * - Otherwise this starts `AgentLogbook.LocalHost.dll start --foreground --port <free port>` from the build output (`LOGBOOK_WORKFLOW_CLI_DLL` or `src/AgentLogbook.LocalHost/bin/<configuration>/net11.0`)
 *   on the PostgreSQL database of `AGENT_LOGBOOK_LOCAL_PG_URL`, with a temporary shipyard home. It stops the host after the run.
 */
export default async function setup(project: TestProject): Promise<() => Promise<void>> {
	const existing = process.env.LOGBOOK_WORKFLOW_API_URL;
	if (existing) {
		project.provide("apiUrl", existing.replace(/\/$/, ""));
		return async () => {};
	}

	const postgres = process.env.AGENT_LOGBOOK_LOCAL_PG_URL;
	if (!postgres) {
		throw new Error("Set AGENT_LOGBOOK_LOCAL_PG_URL to an empty PostgreSQL database, or LOGBOOK_WORKFLOW_API_URL to a running Local API host.");
	}

	const dll = process.env.LOGBOOK_WORKFLOW_CLI_DLL
		?? ["Debug", "Release"].map((configuration) => path.join(netRoot, "src/AgentLogbook.LocalHost/bin", configuration, "net11.0/AgentLogbook.LocalHost.dll")).find(existsSync);
	if (!dll || !existsSync(dll)) {
		throw new Error("Build the host program first: dotnet build -nodeReuse:false logbook-net/src/AgentLogbook.LocalHost (or set LOGBOOK_WORKFLOW_CLI_DLL).");
	}

	shipyardHome = mkdtempSync(path.join(tmpdir(), "workflow-shipyard-"));
	const child = spawn(process.env.DOTNET_HOST_PATH ?? "dotnet", [dll, "start", "--foreground", "--port", String(await freePort())], {
		env: { ...process.env, AGENT_SHIPYARD_HOME: shipyardHome, AGENT_LOGBOOK_LOCAL_PG_URL: postgres },
		stdio: ["ignore", "pipe", "pipe"]
	});
	host = child;
	let output = "";
	let url: string;
	try {
	url = await new Promise<string>((resolve, reject) => {
		const timer = setTimeout(() => { child.kill("SIGKILL"); reject(new Error(`The Local API host was not ready within ${startTimeout} ms.\n${output}`)); }, startTimeout);
		const onData = (chunk: Buffer) => {
			output += chunk.toString();
			const found = /listening on (http:\/\/\S+) /.exec(output);
			if (found) {
				clearTimeout(timer);
				resolve(found[1]);
			}
		};
		child.stdout!.on("data", onData);
		child.stderr!.on("data", (chunk: Buffer) => { output += chunk.toString(); });
		child.once("exit", (code) => {
			clearTimeout(timer);
			reject(new Error(`The Local API host ended with exit code ${code}.\n${output}`));
		});
	});
	} catch (error) {
		await teardown();
		throw error;
	}
	hostUrl = url;
	project.provide("apiUrl", url);
	return teardown;
}

async function requestGracefulStop(url: string): Promise<boolean> {
	try {
		const response = await fetch(`${url}/local/host/stop`, {
			method: "POST",
			headers: { "Content-Type": "application/json" },
			body: "{}",
			signal: AbortSignal.timeout(3_000)
		});
		return response.ok;
	} catch {
		return false;
	}
}

async function teardown() {
	if (host && host.exitCode === null) {
		const running = host;
		const ended = new Promise<void>((resolve) => running.once("exit", () => resolve()));
		const timer = setTimeout(() => running.kill("SIGKILL"), 10_000);
		const stopped = hostUrl ? await requestGracefulStop(hostUrl) : false;
		if (!stopped && running.exitCode === null) {
			running.kill("SIGTERM");
		}
		await ended;
		clearTimeout(timer);
	}
	host = undefined;
	hostUrl = undefined;

	if (shipyardHome) {
		rmSync(shipyardHome, { recursive: true, force: true });
		shipyardHome = undefined;
	}
}
