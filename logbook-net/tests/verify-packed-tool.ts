// Packs Arcmantle.AgentLogbook, installs it into an isolated tool directory,
// runs alog --version and tool project_identity, checks the installed commands, and uninstalls it.
// The package is a pointer package plus one native AOT package for each runtime identifier.
// The pack here builds only the identifier of this machine.
// Runs natively with Bun on Windows, macOS, and Linux without Bash, unzip, or sed.
import { existsSync, mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { inflateRawSync } from "node:zlib";
import { verifyInstallGuide } from "./verify-install-guide.ts";

interface ZipEntry {
	name: string;
	method: number;
	compressedSize: number;
	localHeaderOffset: number;
}

function fail(message: string): never {
	console.error(`FAIL: ${message}`);
	process.exit(1);
}

function readZipEntries(archivePath: string): { buffer: Buffer; entries: ZipEntry[] } {
	const buffer = readFileSync(archivePath);
	const minOffset = Math.max(0, buffer.length - 65557);
	let eocdOffset = -1;
	for (let offset = buffer.length - 22; offset >= minOffset; offset--) {
		if (buffer.readUInt32LE(offset) === 0x06054b50 && offset + 22 + buffer.readUInt16LE(offset + 20) === buffer.length) {
			eocdOffset = offset;
			break;
		}
	}
	if (eocdOffset < 0) {
		fail(`invalid zip archive: ${archivePath}`);
	}

	const cdSize = buffer.readUInt32LE(eocdOffset + 12);
	const cdOffset = buffer.readUInt32LE(eocdOffset + 16);
	const cdEnd = cdOffset + cdSize;
	const entries: ZipEntry[] = [];

	let pos = cdOffset;
	while (pos < cdEnd) {
		if (buffer.readUInt32LE(pos) !== 0x02014b50) {
			fail(`invalid central directory entry in ${archivePath}`);
		}
		const method = buffer.readUInt16LE(pos + 10);
		const compressedSize = buffer.readUInt32LE(pos + 20);
		const nameLen = buffer.readUInt16LE(pos + 28);
		const extraLen = buffer.readUInt16LE(pos + 30);
		const commentLen = buffer.readUInt16LE(pos + 32);
		const localHeaderOffset = buffer.readUInt32LE(pos + 42);
		const name = buffer.subarray(pos + 46, pos + 46 + nameLen).toString("utf8");
		entries.push({ name, method, compressedSize, localHeaderOffset });
		pos += 46 + nameLen + extraLen + commentLen;
	}

	return { buffer, entries };
}

function readZipText(buffer: Buffer, entries: ZipEntry[], entryName: string): string | null {
	const entry = entries.find((item) => item.name === entryName);
	if (!entry) {
		return null;
	}
	if (buffer.readUInt32LE(entry.localHeaderOffset) !== 0x04034b50) {
		fail(`invalid local header for ${entryName}`);
	}
	const localNameLen = buffer.readUInt16LE(entry.localHeaderOffset + 26);
	const localExtraLen = buffer.readUInt16LE(entry.localHeaderOffset + 28);
	const dataStart = entry.localHeaderOffset + 30 + localNameLen + localExtraLen;
	const compressed = buffer.subarray(dataStart, dataStart + entry.compressedSize);
	if (entry.method === 0) {
		return compressed.toString("utf8");
	}
	if (entry.method === 8) {
		return inflateRawSync(compressed).toString("utf8");
	}
	fail(`unsupported zip compression method ${entry.method} for ${entryName}`);
}

function runCommand(
	cmd: string[],
	options: { cwd?: string; env?: Record<string, string | undefined>; stdin?: Uint8Array } = {},
): { exitCode: number; stdout: string; stderr: string } {
	const result = Bun.spawnSync(cmd, {
		cwd: options.cwd,
		env: options.env,
		stdin: options.stdin,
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

async function runMcpSession(
	tool: string,
	mcpArgs: string[],
	cwd: string,
	env: Record<string, string | undefined>,
	messages: string[],
	expectedLines: number,
	timeoutMs = 30_000,
): Promise<{ exitCode: number; stdout: string; stderr: string }> {
	const proc = Bun.spawn([tool, "--mcp", ...mcpArgs], {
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

	while (Date.now() < deadline) {
		const lines = stdout.split(/\r?\n/).filter((line) => line.length > 0);
		if (lines.length >= expectedLines) {
			break;
		}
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

const root = path.resolve(import.meta.dir, "..");
const work = mkdtempSync(path.join(tmpdir(), "logbook-packed-tool-"));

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

	// The pointer package has a numeric version after the name. The package of a runtime identifier has the identifier first.
	const pointerFile = readdirSync(feed).find((name) => /^Arcmantle\.AgentLogbook\.\d.*\.nupkg$/.test(name));
	if (!pointerFile) {
		fail("no pointer package found in feed");
	}
	const version = pointerFile.slice("Arcmantle.AgentLogbook.".length, -".nupkg".length);
	const ridPackage = path.join(feed, `Arcmantle.AgentLogbook.${rid}.${version}.nupkg`);
	if (!existsSync(ridPackage)) {
		fail(`no package for ${rid}`);
	}

	// The package of this machine names the command, holds the native program, and holds the managed host program in a folder next to it. It has no managed command line.
	const { buffer, entries } = readZipEntries(ridPackage);
	const settings = readZipText(buffer, entries, `tools/any/${rid}/DotnetToolSettings.xml`);
	if (settings === null) {
		fail(`package of ${rid} has no DotnetToolSettings.xml`);
	}
	if (!settings.includes('Name="alog"')) {
		fail("tool command is not alog");
	}

	const names = entries.map((entry) => entry.name);
	if (!names.includes(`tools/any/${rid}/host/AgentLogbook.LocalHost.dll`)) {
		fail("package has no host program");
	}
	if (names.includes(`tools/any/${rid}/AgentLogbook.Cli.dll`)) {
		fail("package has a managed command line next to the native program");
	}
	if (names.some((name) => /\.(pdb|dbg|dwarf)$|\.dSYM\//.test(name))) {
		fail("package has debug symbol files");
	}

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

	const expectedCommand = process.platform === "win32" ? "alog.exe" : "alog";
	const commands = readdirSync(toolPath).filter((name) => name !== ".store");
	if (commands.length !== 1 || commands[0] !== expectedCommand) {
		fail(`unexpected commands: ${commands.join(", ")}`);
	}

	const tool = path.join(toolPath, expectedCommand);
	const versionOutput = runChecked([tool, "--version"], "--version failed").trim();
	if (versionOutput !== version) {
		fail(`--version printed '${versionOutput}', expected '${version}'`);
	}

	if (runCommand([tool, "--bogus"]).exitCode === 0) {
		fail("unknown argument exited 0");
	}

	// The metadata commands run from the packed tool: help, schema, and capabilities need no workspace, database, or API host.
	const helpOutput = runChecked([tool, "help", "status"], "help status failed");
	if (helpOutput.split("\n")[0] !== "status") {
		fail("help status did not print the command help");
	}
	const statusHelpOutput = runChecked([tool, "status", "--help"], "status --help failed");
	if (helpOutput !== statusHelpOutput) {
		fail("help <command> differs from <command> --help");
	}
	const schemaOutput = runChecked([tool, "schema", "--json"], "schema --json failed");
	if (!schemaOutput.includes('"entityKinds"')) {
		fail("schema --json has no entityKinds");
	}
	const capabilities = runChecked([tool, "capabilities", "--json"], "capabilities --json failed");
	if (!capabilities.includes('"help":') || !capabilities.includes('"schema":')) {
		fail("capabilities --json lacks help or schema");
	}
	for (const command of ["schema", "capabilities", "help"]) {
		const bogus = runCommand([tool, command, "--bogus"]);
		if (bogus.exitCode === 0) {
			fail(`${command} --bogus exited 0`);
		}
		if (bogus.stdout.length > 0) {
			fail(`${command} --bogus printed to stdout`);
		}
	}
	if (runCommand([tool, "help", "nosuch"]).exitCode === 0) {
		fail("help for an unknown command exited 0");
	}

	// The project_identity tool reads the project map only: no PostgreSQL and no Local API host run here.
	// The map is in a folder of this run, not in the home of the user.
	const shipyardHome = path.join(work, "shipyard");
	const workspace = path.join(work, "workspace", "My Project");
	const workspaceSrc = path.join(workspace, "src");
	mkdirSync(workspaceSrc, { recursive: true });
	writeFileSync(path.join(workspace, "pnpm-workspace.yaml"), "");
	writeFileSync(path.join(workspace, ".agent-shipyard.json"), '{"projectIdentity":"Old File"}\n');

	const baseEnv: Record<string, string | undefined> = {
		...process.env,
		AGENT_SHIPYARD_HOME: shipyardHome,
	};
	delete baseEnv.AGENT_SHIPYARD_PROJECT_IDENTITY;
	delete baseEnv.AGENT_ISSUES_PROJECT_IDENTITY;

	if (runCommand([tool, "tool", "project_identity", "{}"], { cwd: workspace, env: baseEnv }).exitCode === 0) {
		fail("project_identity gave a project for a folder that is not in the project map");
	}

	// project add makes the project on the server, and no host runs here, so the map file is written as the command writes it.
	mkdirSync(path.join(shipyardHome, "logbook"), { recursive: true });
	const canonicalWorkspace = realpathSync(workspace);
	writeFileSync(
		path.join(shipyardHome, "logbook", "projects.json"),
		JSON.stringify({ projects: { "My Project": { paths: [canonicalWorkspace] } } }),
	);

	const actual = runChecked([tool, "tool", "project_identity", "{}"], "project_identity failed", {
		cwd: workspaceSrc,
		env: baseEnv,
	});
	if (!actual.includes('"projectIdentity":"My Project"')) {
		fail(`project_identity printed '${actual.trim()}', expected My Project from the map`);
	}

	const fromEnv = runChecked([tool, "tool", "project_identity", "{}"], "project_identity with env failed", {
		cwd: workspace,
		env: { ...baseEnv, AGENT_SHIPYARD_PROJECT_IDENTITY: "From Env" },
	});
	if (!fromEnv.includes('"projectIdentity":"From Env"')) {
		fail("environment variable not applied");
	}

	// The installed command serves MCP over standard input and output. Standard output holds protocol messages only; no API host runs here.
	const mcpCodeMode = await runMcpSession(
		tool,
		[],
		workspace,
		baseEnv,
		[
			'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"1"}}}',
			'{"jsonrpc":"2.0","method":"notifications/initialized"}',
			'{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}',
			JSON.stringify({
				jsonrpc: "2.0",
				id: 3,
				method: "tools/call",
				params: {
					name: "run_code_read",
					arguments: { project: canonicalWorkspace, code: "return await logbook.entities.projectIdentity();" },
				},
			}),
		],
		3,
	);
	const mcpCodeModeLines = mcpCodeMode.stdout.split("\n").filter((line) => line.length > 0);
	if (mcpCodeModeLines.length !== 3) {
		fail(`--mcp printed an unexpected number of lines: ${mcpCodeMode.stdout}`);
	}
	if (!mcpCodeMode.stdout.includes(`"name":"agent-logbook","version":"${version}"`)) {
		fail("--mcp server info lacks the tool name and version");
	}
	if (!mcpCodeMode.stdout.includes('"name":"search_api"') || !mcpCodeMode.stdout.includes('"name":"run_code_read"')) {
		fail("--mcp did not list its Code Mode tools");
	}
	if (!mcpCodeMode.stdout.includes("My Project")) {
		fail("--mcp run_code_read did not resolve the workspace identity");
	}

	const mcpClassic = await runMcpSession(
		tool,
		["--no-code-mode"],
		workspace,
		baseEnv,
		[
			'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"verify","version":"1"}}}',
			'{"jsonrpc":"2.0","method":"notifications/initialized"}',
			'{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}',
			'{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"project_identity","arguments":{}}}',
		],
		3,
	);
	const mcpClassicLines = mcpClassic.stdout.split("\n").filter((line) => line.length > 0);
	if (mcpClassicLines.length !== 3) {
		fail(`--mcp --no-code-mode printed an unexpected number of lines: ${mcpClassic.stdout}`);
	}
	if (!mcpClassic.stdout.includes('"name":"project_identity"') || !mcpClassic.stdout.includes('"name":"resource_show"')) {
		fail("--mcp --no-code-mode did not list its classic tools");
	}
	if (!mcpClassic.stdout.includes('"projectIdentity":"My Project"')) {
		fail("--mcp --no-code-mode project_identity did not resolve the workspace identity");
	}
	if (runCommand([tool, "--mcp", "--bogus"], { stdin: new Uint8Array(0) }).exitCode === 0) {
		fail("--mcp with an unknown argument exited 0");
	}

	// The documented update flow: a newer local build replaces the installed tool. No public feed is used.
	const [major, minor, patch] = version.split("-")[0].split(".").map(Number);
	const updateVersion = `${major}.${minor}.${patch + 1}`;
	const updateFeed = path.join(work, "update-feed");
	mkdirSync(updateFeed, { recursive: true });
	runChecked(
		[
			"dotnet",
			"pack",
			toolProject,
			"-c",
			"Release",
			"-o",
			updateFeed,
			"--nologo",
			"-v",
			"quiet",
			`-p:ToolPackageRuntimeIdentifiers=${rid}`,
			`-p:RuntimeIdentifiers=${rid}`,
			`-p:Version=${updateVersion}`,
			`-p:InformationalVersion=${updateVersion}`,
		],
		"dotnet pack for update failed",
	);
	runChecked(
		[
			"dotnet",
			"tool",
			"update",
			"Arcmantle.AgentLogbook",
			"--tool-path",
			toolPath,
			"--add-source",
			updateFeed,
			"--version",
			updateVersion,
			"--ignore-failed-sources",
		],
		"dotnet tool update failed",
	);
	const updatedOutput = runChecked([tool, "--version"], "--version after update failed").trim();
	if (updatedOutput !== updateVersion) {
		fail(`after update --version printed '${updatedOutput}', expected '${updateVersion}'`);
	}

	verifyInstallGuide(root);

	runChecked(["dotnet", "tool", "uninstall", "Arcmantle.AgentLogbook", "--tool-path", toolPath], "dotnet tool uninstall failed");
	if (existsSync(tool)) {
		fail("uninstall left the command");
	}

	console.log(`OK: Arcmantle.AgentLogbook ${version} installed, ran, and uninstalled`);
} finally {
	rmSync(work, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}
