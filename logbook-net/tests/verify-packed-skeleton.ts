// Verifies the walking skeleton through the installed packed tool, in an isolated tool folder and Shipyard data folder.
//
// 1. Skeleton paths against real PostgreSQL (AGENT_LOGBOOK_LOCAL_PG_URL, required): the explicit `start`,
//    init, `tool resource_create`, `tool resource_show`, `tool resource_list`, capabilities, `start`, `status`, MCP stdio `resource_show`, and `stop`.
// 2. Cleanup: no Local API host process and no discovery file remain.
//
// Runs natively with Bun on Windows, macOS, and Linux without Bash, sed, mkfifo, or kill -0.
// The script fails on the first failed check.
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

function fail(message: string): never {
	console.error(`FAIL: ${message}`);
	process.exit(1);
}

function isProcessAlive(pid: number): boolean {
	if (!Number.isInteger(pid) || pid <= 0) {
		return false;
	}
	try {
		process.kill(pid, 0);
		return true;
	} catch (error) {
		const code = (error as NodeJS.ErrnoException | undefined)?.code;
		return code === "EPERM";
	}
}

function readHostPid(discoveryPath: string): number | null {
	if (!existsSync(discoveryPath)) {
		return null;
	}
	try {
		const parsed = JSON.parse(readFileSync(discoveryPath, "utf8")) as { processId?: unknown };
		return typeof parsed.processId === "number" && Number.isInteger(parsed.processId) && parsed.processId > 0
			? parsed.processId
			: null;
	} catch {
		return null;
	}
}

function runCommand(
	cmd: string[],
	options: { cwd?: string; env?: Record<string, string | undefined> } = {},
): { exitCode: number; stdout: string; stderr: string } {
	const result = Bun.spawnSync(cmd, {
		cwd: options.cwd,
		env: options.env,
		stdout: "pipe",
		stderr: "pipe",
	});
	return {
		exitCode: result.exitCode,
		stdout: result.stdout.toString().replace(/\r\n/g, "\n"),
		stderr: result.stderr.toString().replace(/\r\n/g, "\n"),
	};
}

function runChecked(
	cmd: string[],
	description: string,
	options: { cwd?: string; env?: Record<string, string | undefined> } = {},
): string {
	const result = runCommand(cmd, options);
	if (result.exitCode !== 0) {
		fail(`${description} (exit ${result.exitCode}): ${result.stderr.trim() || result.stdout.trim()}`);
	}
	return result.stdout;
}

const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

async function runMcpRequest(
	tool: string,
	cwd: string,
	env: Record<string, string | undefined>,
	messages: string[],
	waitForPattern: string,
	timeoutMs = 120_000,
): Promise<{ exitCode: number; stdout: string; stderr: string }> {
	const proc = Bun.spawn([tool, "--mcp", "--no-code-mode"], {
		cwd,
		env,
		stdin: "pipe",
		stdout: "pipe",
		stderr: "pipe",
	});

	for (const message of messages) {
		proc.stdin.write(`${message}\n`);
	}
	await proc.stdin.flush();

	const decoder = new TextDecoder();
	const reader = proc.stdout.getReader();
	let stdout = "";
	const deadline = Date.now() + timeoutMs;

	while (Date.now() < deadline && !stdout.includes(waitForPattern)) {
		const remaining = Math.max(1, deadline - Date.now());
		const chunk = await Promise.race([
			reader.read(),
			new Promise<{ done: true; value: undefined }>((resolve) => setTimeout(() => resolve({ done: true, value: undefined }), remaining)),
		]);
		if (chunk.done) {
			break;
		}
		if (chunk.value) {
			stdout += decoder.decode(chunk.value, { stream: true });
		}
	}

	proc.stdin.end();
	while (true) {
		const chunk = await reader.read();
		if (chunk.done) {
			break;
		}
		if (chunk.value) {
			stdout += decoder.decode(chunk.value, { stream: true });
		}
	}
	stdout += decoder.decode();
	const stderr = (await new Response(proc.stderr).text()).replace(/\r\n/g, "\n");
	const exitCode = await proc.exited;
	return { exitCode, stdout: stdout.replace(/\r\n/g, "\n"), stderr };
}

if (!process.env.AGENT_LOGBOOK_LOCAL_PG_URL) {
	fail("AGENT_LOGBOOK_LOCAL_PG_URL must name a PostgreSQL database that the skeleton run may use");
}

const root = path.resolve(import.meta.dir, "..");
const work = mkdtempSync(path.join(tmpdir(), "logbook-packed-skeleton-"));
const shipyardHome = path.join(work, "shipyard");
const discovery = path.join(shipyardHome, "logbook", "local-api.discovery.json");

const baseEnv: Record<string, string | undefined> = {
	...process.env,
	AGENT_SHIPYARD_HOME: shipyardHome,
};
delete baseEnv.AGENT_SHIPYARD_PROJECT_IDENTITY;
delete baseEnv.AGENT_ISSUES_PROJECT_IDENTITY;
delete baseEnv.AGENT_LOGBOOK_API_URL;

let tool = "";
let cleanedUp = false;

function cleanup() {
	if (cleanedUp) {
		return;
	}
	cleanedUp = true;

	// Stop the host through the tool; fall back to its recorded process only for a host that this run started.
	if (tool && existsSync(tool) && existsSync(discovery)) {
		runCommand([tool, "stop"], { env: baseEnv });
	}
	const pid = readHostPid(discovery);
	if (pid !== null && isProcessAlive(pid)) {
		try {
			process.kill(pid);
		} catch {
			// Process already exited.
		}
	}
	rmSync(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}

process.on("SIGINT", () => {
	cleanup();
	process.exit(130);
});
process.on("SIGTERM", () => {
	cleanup();
	process.exit(143);
});

try {
	const feed = path.join(work, "feed");
	const toolPath = path.join(work, "tools");
	mkdirSync(feed, { recursive: true });

	const dotnetInfo = runChecked(["dotnet", "--info"], "dotnet --info failed");
	const rid = dotnetInfo.match(/^\s*RID:\s*(.+)$/m)?.[1]?.trim();
	if (!rid) {
		fail("could not determine RID from dotnet --info");
	}

	const toolProject = path.join(root, "src", "AgentLogbook.Tool", "AgentLogbook.Tool.csproj");
	runChecked(
		[
			"dotnet",
			"pack",
			toolProject,
			"-c",
			"Release",
			"-o",
			feed,
			"--nologo",
			"-v",
			"quiet",
			`-p:ToolPackageRuntimeIdentifiers=${rid}`,
			`-p:RuntimeIdentifiers=${rid}`,
		],
		"dotnet pack failed",
	);

	const pointerFile = readdirSync(feed).find((name) => /^Arcmantle\.AgentLogbook\.\d.*\.nupkg$/.test(name));
	if (!pointerFile) {
		fail("no pointer package found in feed");
	}
	const version = pointerFile.slice("Arcmantle.AgentLogbook.".length, -".nupkg".length);

	runChecked(
		[
			"dotnet",
			"tool",
			"install",
			"Arcmantle.AgentLogbook",
			"--tool-path",
			toolPath,
			"--add-source",
			feed,
			"--version",
			version,
			"--ignore-failed-sources",
		],
		"dotnet tool install failed",
	);
	tool = path.join(toolPath, process.platform === "win32" ? "alog.exe" : "alog");

	const workspace = path.join(work, "workspace", "Skeleton Project");
	mkdirSync(workspace, { recursive: true });
	const runTool = (...args: string[]) => runCommand([tool, ...args], { cwd: workspace, env: baseEnv });
	const runToolChecked = (description: string, ...args: string[]) =>
		runChecked([tool, ...args], description, { cwd: workspace, env: baseEnv });

	// A command needs a project, and the folder is in none yet. No host runs here, so the map file is written as project add writes it.
	mkdirSync(path.join(shipyardHome, "logbook"), { recursive: true });
	writeFileSync(
		path.join(shipyardHome, "logbook", "projects.json"),
		JSON.stringify({ projects: { skeleton: { paths: [realpathSync(workspace)] } } }),
	);

	// ---- 1. Skeleton paths --------------------------------------------------------------------------------------
	const stoppedStatus = runToolChecked("status --json failed", "status", "--json");
	if (stoppedStatus.match(/"state":"[a-z]*"/)?.[0] !== '"state":"stopped"') {
		fail("a Local API host runs before start");
	}

	const capabilities = runToolChecked("capabilities --json failed", "capabilities", "--json");
	if (!capabilities.includes('"help":') || !capabilities.includes('"schema":')) {
		fail("capabilities --json lacks help or schema");
	}
	if (existsSync(discovery)) {
		fail("capabilities started a Local API host");
	}

	// A store request does not start the host: without a host it fails and names `alog start`.
	const noHost = runTool("init", "--json");
	if (noHost.exitCode !== 1 || !noHost.stderr.includes("alog start")) {
		fail(`init without a host did not fail with the start message (exit ${noHost.exitCode}): ${noHost.stderr.trim()}`);
	}
	if (existsSync(discovery)) {
		fail("init started a Local API host");
	}

	// `start` starts the host. The port is a free one, so a host of the user on the default port does not clash.
	const startPort = String(40000 + Math.floor(Math.random() * 20000));
	const started = runToolChecked("start failed", "start", "--port", startPort, "--json");
	if (!started.includes('"started":true')) {
		fail(`start --json printed: ${started.trim()}`);
	}

	// The server has no project yet: project add makes it (the folder is already in the map, which is fine for the same project).
	runToolChecked("project add skeleton failed", "project", "add", "skeleton", workspace, "--json");

	const init = runToolChecked("init --json failed", "init", "--json");
	if (!init.includes('"command":"init"') || !init.includes('"status":"ok"')) {
		fail(`init --json printed: ${init.trim()}`);
	}
	if (!existsSync(discovery)) {
		fail("start did not write the discovery file");
	}
	const pid = readHostPid(discovery);
	if (pid === null || !isProcessAlive(pid)) {
		fail("the discovery file names no live process");
	}
	if (runToolChecked("repeated init --json failed", "init", "--json") !== init) {
		fail("a repeated init changed its result");
	}

	const created = runToolChecked(
		"tool resource_create failed",
		"tool",
		"resource_create",
		'{"request":{"resource":"entity","kind":"initiative","title":"Skeleton initiative"}}',
	);
	const reference = created.match(/"reference":\s*"([^"]*)"/)?.[1];
	if (!reference) {
		fail(`tool resource_create printed no reference: ${created.trim()}`);
	}

	const shown = runToolChecked(
		"tool resource_show failed",
		"tool",
		"resource_show",
		JSON.stringify({ request: { resource: "entity", reference } }),
	);
	if (!shown.includes(`"${reference}"`) || !shown.includes("Skeleton initiative")) {
		fail(`tool resource_show did not return the created entity: ${shown.trim()}`);
	}

	const listed = runToolChecked(
		"tool resource_list failed",
		"tool",
		"resource_list",
		'{"request":{"resource":"entity","kind":"initiative"}}',
	);
	if (!listed.includes(reference)) {
		fail(`tool resource_list did not return the created entity: ${listed.trim()}`);
	}

	// MCP stdio uses the running host and reads the same entity.
	// The input stays open until the answer to request 2 arrives (at most 120 seconds), so no fixed wait decides the result.
	const mcpResult = await runMcpRequest(
		tool,
		workspace,
		baseEnv,
		[
			'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"1"}}}',
			'{"jsonrpc":"2.0","method":"notifications/initialized"}',
			JSON.stringify({
				jsonrpc: "2.0",
				id: 2,
				method: "tools/call",
				params: { name: "resource_show", arguments: { request: { resource: "entity", reference } } },
			}),
		],
		'"id":2',
	);
	if (mcpResult.exitCode !== 0) {
		fail(`--mcp exited with ${mcpResult.exitCode}: ${mcpResult.stdout}`);
	}
	if (!mcpResult.stdout.includes(reference) || !mcpResult.stdout.includes("Skeleton initiative")) {
		fail(`MCP resource_show did not return the created entity: ${mcpResult.stdout}`);
	}
	if (readHostPid(discovery) !== pid) {
		fail("MCP started a second Local API host");
	}

	// A removed command (the daemon is replaced by the Local API host) is not a command of the tool and fails explicitly.
	const removed = runTool("daemon", "--json");
	if (removed.exitCode !== 1 || removed.stdout.length > 0 || !removed.stderr.includes("unknown command 'daemon'")) {
		fail(`a removed command was not rejected explicitly (exit ${removed.exitCode}): ${removed.stderr.trim()}`);
	}

	const runningStatus = runToolChecked("status --json failed", "status", "--json");
	if (runningStatus.match(/"state":"[a-z]*"/)?.[0] !== '"state":"running"') {
		fail("status is not running");
	}

	// ---- 2. Cleanup ---------------------------------------------------------------------------------------------
	runToolChecked("stop failed", "stop");
	if (existsSync(discovery)) {
		fail("stop left the discovery file");
	}
	for (let attempt = 0; attempt < 50; attempt++) {
		if (!isProcessAlive(pid)) {
			break;
		}
		await sleep(200);
	}
	if (isProcessAlive(pid)) {
		fail(`the Local API host process ${pid} still runs after stop`);
	}

	console.log(`OK: walking skeleton verified through the packed Arcmantle.AgentLogbook ${version}`);
} finally {
	cleanup();
}
