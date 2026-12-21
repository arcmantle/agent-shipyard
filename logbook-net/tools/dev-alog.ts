// Development entry point of the alog command for every operating system (the shim of install-dev-shim.ts runs it with Bun).
// It has the same split as the package: a program (AgentLogbook.Tool) and a host/ folder next to it (AgentLogbook.LocalHost).
// It is a normal managed (JIT) build, not native AOT. It builds again only when a source file is newer than the last build,
// so the command always runs the current code. Build text goes to stderr, so stdout stays clean for --mcp and --json.
//
// A build goes to a staging folder and replaces artifacts/dev only when it succeeds, handling Windows locked binaries safely.
// The lock names its owner PID and dead locks are reclaimed automatically.
// An MCP server start (--mcp) uses the last complete build when another process holds a live build lock.
// `start`, `stop`, and `status` also manage a Vite dev server for web/site, and stale Local API hosts from this checkout are restarted after rebuild.
import { copyFileSync, existsSync, mkdirSync, openSync, closeSync, readFileSync, readdirSync, renameSync, rmSync, statSync, utimesSync, writeFileSync } from "node:fs";
import path from "node:path";

const root = path.resolve(import.meta.dir, "..");
const out = path.join(root, "artifacts", "dev");
const stamp = path.join(out, ".built");
const lock = `${out}.lock`;
const program = path.join(out, process.platform === "win32" ? "AgentLogbook.Tool.exe" : "AgentLogbook.Tool");
const sourceExtensions = new Set([".cs", ".csproj", ".json", ".props", ".targets"]);

/** True when a source file is newer than the stamp of the last build. */
export function isStale(projectRoot: string, stampPath: string): boolean {
	if (!existsSync(stampPath)) {
		return true;
	}

	const built = statSync(stampPath).mtimeMs;
	const walk = (folder: string, extensions: Set<string>, pruneBuildDirs: boolean): boolean => {
		if (!existsSync(folder)) {
			return false;
		}

		for (const entry of readdirSync(folder, { withFileTypes: true })) {
			const entryPath = path.join(folder, entry.name);
			if (entry.isDirectory()) {
				if ((!pruneBuildDirs || (entry.name !== "bin" && entry.name !== "obj")) && walk(entryPath, extensions, pruneBuildDirs)) {
					return true;
				}
			} else if (extensions.has(path.extname(entry.name)) && statSync(entryPath).mtimeMs > built) {
				return true;
			}
		}

		return false;
	};

	const pluginExtensions = new Set([".md"]);
	const canvasExtensions = new Set([".ts"]);
	const siteAssetExtensions = new Set([".html", ".js", ".css"]);
	return (
		walk(path.join(projectRoot, "src"), sourceExtensions, true) ||
		walk(path.join(projectRoot, "src", "AgentLogbook.SiteAssets", "Site"), siteAssetExtensions, false) ||
		walk(path.join(projectRoot, "libs"), sourceExtensions, true) ||
		walk(path.join(projectRoot, "..", "theme-studio", "dotnet", "src"), sourceExtensions, true) ||
		walk(path.join(projectRoot, "..", "theme-studio", "animations"), canvasExtensions, false) ||
		walk(path.join(projectRoot, "plugin"), pluginExtensions, false)
	);
}

const ownerlessLockTtlMs = 2 * 60 * 1000;

export function isProcessAlive(pid: number): boolean {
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

/** True when the lock has an owner that no longer runs, or an ownerless lock is older than 2 minutes. */
export function isLockDead(lockDir: string, nowMs: number = Date.now(), isAlive: (pid: number) => boolean = isProcessAlive): boolean {
	const pidFile = path.join(lockDir, "pid");
	try {
		const raw = readFileSync(pidFile, "utf8").trim();
		if (raw.length > 0) {
			const owner = Number(raw);
			if (Number.isInteger(owner) && owner > 0) {
				return !isAlive(owner);
			}
		}
	} catch {
		// No readable pid marker yet.
	}

	try {
		return nowMs - statSync(lockDir).mtimeMs > ownerlessLockTtlMs;
	} catch {
		return false;
	}
}

/** One build at a time: several agents can start the command together. The lock is a folder, which both Unix and Windows create atomically. */
export async function acquireLock(
	lockDir: string,
	options: { pid?: number; pollMs?: number; isAlive?: (pid: number) => boolean } = {},
): Promise<void> {
	const pid = options.pid ?? process.pid;
	const pollMs = options.pollMs ?? 200;
	const isAlive = options.isAlive ?? isProcessAlive;
	mkdirSync(path.dirname(lockDir), { recursive: true });
	while (true) {
		try {
			mkdirSync(lockDir);
			writeFileSync(path.join(lockDir, "pid"), `${pid}\n`);
			return;
		} catch {
			if (isLockDead(lockDir, Date.now(), isAlive)) {
				try {
					rmSync(lockDir, { recursive: true, force: true });
				} catch {
					// Another process may have already reclaimed the lock.
				}
			} else {
				await Bun.sleep(pollMs);
			}
		}
	}
}

export function releaseLock(lockDir: string, pid: number = process.pid): void {
	const pidFile = path.join(lockDir, "pid");
	try {
		if (readFileSync(pidFile, "utf8").trim() === String(pid)) {
			rmSync(lockDir, { recursive: true, force: true });
		}
	} catch {
		// Lock is already gone or owned by another process.
	}
}

/** An MCP server start must not wait for a build that runs now; it uses the last complete build. */
export function shouldUseMcpFastPath(
	args: readonly string[],
	programPath: string,
	lockDir: string,
	isAlive: (pid: number) => boolean = isProcessAlive,
): boolean {
	return args[0] === "--mcp" && existsSync(programPath) && existsSync(lockDir) && !isLockDead(lockDir, Date.now(), isAlive);
}

export interface DotnetBuildCommand {
	args: string[];
	cwd: string;
}

export function createDotnetBuildCommand(
	projectRoot: string,
	project: string,
	output: string,
	extra: readonly string[],
): DotnetBuildCommand {
	return {
		args: ["dotnet", "build", path.join(projectRoot, "src", project), "-o", output, ...extra, "--nologo", "-v", "q"],
		cwd: projectRoot,
	};
}

function isLockError(error: unknown): boolean {
	const code = (error as NodeJS.ErrnoException | undefined)?.code;
	return code === "EBUSY" || code === "EPERM" || code === "EACCES";
}

function tryRemoveQuietly(target: string): void {
	try {
		rmSync(target, { recursive: true, force: true });
	} catch {
		// Locked files on Windows will be removed on a later build once the old process exits.
	}
}

function cleanupOldPrevDirs(outDir: string): void {
	const parent = path.dirname(outDir);
	const prefix = `${path.basename(outDir)}.prev`;
	if (!existsSync(parent)) {
		return;
	}

	for (const entry of readdirSync(parent)) {
		if (entry === prefix || entry.startsWith(`${prefix}.`)) {
			tryRemoveQuietly(path.join(parent, entry));
		}
	}
}

function cleanupOldBackupFiles(folder: string): void {
	if (!existsSync(folder)) {
		return;
	}

	for (const entry of readdirSync(folder, { withFileTypes: true })) {
		const entryPath = path.join(folder, entry.name);
		if (entry.isDirectory()) {
			cleanupOldBackupFiles(entryPath);
		} else if (entry.name.includes(".old.")) {
			tryRemoveQuietly(entryPath);
		}
	}
}

function collectFiles(folder: string, baseDir: string = folder): string[] {
	const files: string[] = [];
	for (const entry of readdirSync(folder, { withFileTypes: true })) {
		const entryPath = path.join(folder, entry.name);
		if (entry.isDirectory()) {
			files.push(...collectFiles(entryPath, baseDir));
		} else {
			files.push(path.relative(baseDir, entryPath));
		}
	}

	return files;
}

export interface SwapOptions {
	renameDir?: (from: string, to: string) => void;
	renameFile?: (from: string, to: string) => void;
	copyFile?: (from: string, to: string) => void;
	onLockedFiles?: (lockedRelativePaths: string[]) => Promise<boolean>;
}

/**
 * Replaces `outDir` with `stagingDir`. Uses an atomic directory swap when unlocked;
 * falls back to per-file replacement (and optional host stop) when Windows holds locks on running binaries.
 */
export async function swapStagingToOut(stagingDir: string, outDir: string, options: SwapOptions = {}): Promise<void> {
	const doRenameDir = options.renameDir ?? renameSync;
	const doRenameFile = options.renameFile ?? renameSync;
	const doCopyFile = options.copyFile ?? copyFileSync;

	cleanupOldPrevDirs(outDir);

	const prevDir = existsSync(`${outDir}.prev`) ? `${outDir}.prev.${process.pid}.${Date.now()}` : `${outDir}.prev`;
	let swappedDir = false;
	if (!existsSync(outDir)) {
		doRenameDir(stagingDir, outDir);
		swappedDir = true;
	} else {
		try {
			doRenameDir(outDir, prevDir);
			try {
				doRenameDir(stagingDir, outDir);
				swappedDir = true;
			} catch (error) {
				// Restore the previous output folder if moving staging into place failed.
				try {
					doRenameDir(prevDir, outDir);
				} catch {
					// Best-effort restore.
				}
				throw error;
			}
			tryRemoveQuietly(prevDir);
		} catch (error) {
			if (!isLockError(error)) {
				throw error;
			}
		}
	}

	if (swappedDir) {
		return;
	}

	cleanupOldBackupFiles(outDir);

	const replaceFile = (relPath: string): boolean => {
		const srcFile = path.join(stagingDir, relPath);
		const destFile = path.join(outDir, relPath);
		mkdirSync(path.dirname(destFile), { recursive: true });
		try {
			doCopyFile(srcFile, destFile);
			return true;
		} catch (copyError) {
			if (!isLockError(copyError)) {
				throw copyError;
			}
		}

		// On Windows, running .exe/.dll files can often be renamed out of the way even when overwrite fails.
		const backupFile = `${destFile}.old.${process.pid}.${Date.now()}`;
		try {
			doRenameFile(destFile, backupFile);
			doCopyFile(srcFile, destFile);
			tryRemoveQuietly(backupFile);
			return true;
		} catch (renameError) {
			if (!isLockError(renameError)) {
				throw renameError;
			}
			return false;
		}
	};

	const allFiles = collectFiles(stagingDir);
	const stampRel = allFiles.find((rel) => rel === ".built");
	const payloadFiles = allFiles.filter((rel) => rel !== ".built");

	let locked: string[] = [];
	for (const rel of payloadFiles) {
		if (!replaceFile(rel)) {
			locked.push(rel);
		}
	}

	if (locked.length > 0 && options.onLockedFiles) {
		const released = await options.onLockedFiles(locked);
		if (released) {
			const stillLocked: string[] = [];
			for (const rel of locked) {
				if (!replaceFile(rel)) {
					stillLocked.push(rel);
				}
			}
			locked = stillLocked;
		}
	}

	if (locked.length > 0) {
		throw new Error(`Could not replace locked build files: ${locked.join(", ")}`);
	}

	if (stampRel) {
		const srcStamp = path.join(stagingDir, stampRel);
		const destStamp = path.join(outDir, stampRel);
		const srcStat = statSync(srcStamp);
		doCopyFile(srcStamp, destStamp);
		utimesSync(destStamp, srcStat.atime, srcStat.mtime);
	}

	tryRemoveQuietly(stagingDir);
}

async function build(staging: string, onLockedFiles?: (lockedRelativePaths: string[]) => Promise<boolean>): Promise<boolean> {
	const buildStartedAt = new Date();
	rmSync(staging, { recursive: true, force: true });

	const dotnet = (project: string, output: string, extra: string[]) => {
		const command = createDotnetBuildCommand(root, project, output, extra);
		return Bun.spawn(command.args, { cwd: command.cwd, stdout: "pipe", stderr: "pipe" });
	};
	const chunks: string[] = [];
	const run = async (child: ReturnType<typeof dotnet>) => {
		activeBuildChild = child;
		const [stdout, stderr, code] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
		activeBuildChild = undefined;
		chunks.push(stdout, stderr);
		return code;
	};

	const spinner = process.stderr.isTTY ? startSpinner() : undefined;
	try {
		// The two builds share the obj folders of the libraries, so they run one after the other.
		let code = await run(dotnet("AgentLogbook.LocalHost", path.join(staging, "host"), ["-p:UseAppHost=false"]));
		if (code === 0) {
			code = await run(dotnet("AgentLogbook.Tool", staging, ["-p:PublishAot=false"]));
		}

		if (code !== 0) {
			rmSync(staging, { recursive: true, force: true });
			process.stderr.write(chunks.join(""));
			return false;
		}
	} finally {
		spinner?.();
	}

	// Each build removes the library files of the other, so the host folder gets the libraries that the program folder has.
	for (const name of readdirSync(staging)) {
		const srcFile = path.join(staging, name);
		const target = path.join(staging, "host", name);
		if (name.startsWith("AgentLogbook.") && statSync(srcFile).isFile() && !existsSync(target)) {
			copyFileSync(srcFile, target);
		}
	}

	// The stamp has the time the build started, so a file that changes during the build makes the next call build again.
	const stagingStamp = path.join(staging, ".built");
	writeFileSync(stagingStamp, "");
	utimesSync(stagingStamp, buildStartedAt, buildStartedAt);

	await swapStagingToOut(staging, out, { onLockedFiles });
	return true;
}

let activeBuildChild: Bun.Subprocess | undefined;

function startSpinner(): () => void {
	const frames = ["|", "/", "-", "\\"];
	let index = 0;
	const timer = setInterval(() => process.stderr.write(`\r${frames[index++ % frames.length]} Building alog...`), 100);
	return () => {
		clearInterval(timer);
		process.stderr.write("\r\x1b[K");
	};
}

export interface HostStatus {
	state?: string;
	toolVersion?: string;
	processId?: number;
	port?: number;
	url?: string;
}

export interface StaleHostRestartPlan {
	runningVersion: string;
	currentVersion: string;
	pid: number;
	port: number;
}

export function commandMatchesPath(commandLine: string, targetPath: string, platform: NodeJS.Platform = process.platform): boolean {
	if (!commandLine || !targetPath) {
		return false;
	}

	const normalize = (value: string) => (platform === "win32" ? value.replace(/\\/g, "/").toLowerCase() : value);
	const normalizedCommand = normalize(commandLine);
	const normalizedTarget = normalize(targetPath).replace(/\/+$/, "");
	if (normalizedTarget.length === 0) {
		return false;
	}

	const index = normalizedCommand.indexOf(normalizedTarget);
	if (index === -1) {
		return false;
	}

	const nextChar = normalizedCommand[index + normalizedTarget.length];
	return nextChar === undefined || nextChar === "/" || nextChar === " " || nextChar === '"' || nextChar === "'";
}

export function getStaleHostRestartPlan(
	status: HostStatus | null,
	currentVersion: string | null,
	processCommandLine: string | null,
	checkoutHostDir: string,
	platform: NodeJS.Platform = process.platform,
): StaleHostRestartPlan | null {
	if (!status || status.state !== "running" || !status.toolVersion || !currentVersion) {
		return null;
	}
	if (status.toolVersion === currentVersion) {
		return null;
	}
	if (!status.processId || !status.port || !processCommandLine) {
		return null;
	}
	if (!commandMatchesPath(processCommandLine, checkoutHostDir, platform)) {
		return null;
	}

	return {
		runningVersion: status.toolVersion,
		currentVersion,
		pid: status.processId,
		port: status.port,
	};
}

export function parseWindowsNetstatListeningPids(netstatOutput: string, port: string): number[] {
	const pids = new Set<number>();
	const suffix = `:${port}`;
	for (const line of netstatOutput.split(/\r?\n/)) {
		const columns = line.trim().split(/\s+/);
		if (columns.length < 5) {
			continue;
		}
		const [proto, localAddress, , state, pidText] = columns;
		if (proto?.toUpperCase() !== "TCP" || state?.toUpperCase() !== "LISTENING") {
			continue;
		}
		if (!localAddress?.endsWith(suffix)) {
			continue;
		}
		const pid = Number(pidText);
		if (Number.isInteger(pid) && pid > 0) {
			pids.add(pid);
		}
	}

	return [...pids];
}

export function getViteBinaryPath(projectRoot: string, platform: NodeJS.Platform = process.platform): string {
	const pathImpl = platform === "win32" ? path.win32 : path.posix;
	const binary = platform === "win32" ? "vite.cmd" : "vite";
	return pathImpl.join(projectRoot, "web", "site", "node_modules", ".bin", binary);
}

async function runCapture(args: string[], cwd?: string): Promise<{ code: number; stdout: string; stderr: string }> {
	try {
		const child = Bun.spawn(args, { cwd, stdout: "pipe", stderr: "pipe" });
		const [stdout, stderr, code] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
		return { code, stdout, stderr };
	} catch {
		return { code: 1, stdout: "", stderr: "" };
	}
}

async function getProcessCommandLine(pid: number): Promise<string | null> {
	if (!Number.isInteger(pid) || pid <= 0) {
		return null;
	}

	if (process.platform === "win32") {
		const result = await runCapture([
			"powershell",
			"-NoProfile",
			"-Command",
			`(Get-CimInstance Win32_Process -Filter "ProcessId = ${pid}").CommandLine`,
		]);
		return result.code === 0 ? result.stdout.trim() || null : null;
	}

	const result = await runCapture(["ps", "-o", "command=", "-p", String(pid)]);
	return result.code === 0 ? result.stdout.trim() || null : null;
}

async function readHostStatus(toolPath: string): Promise<HostStatus | null> {
	if (!existsSync(toolPath)) {
		return null;
	}

	const result = await runCapture([toolPath, "status", "--json"]);
	if (result.code !== 0) {
		return null;
	}

	try {
		return JSON.parse(result.stdout) as HostStatus;
	} catch {
		return null;
	}
}

async function readToolVersion(toolPath: string): Promise<string | null> {
	const result = await runCapture([toolPath, "--version"]);
	return result.code === 0 ? result.stdout.trim() || null : null;
}

/** Restarts the running Local API host when it was started from this checkout and has another version than the new build. */
async function restartStaleHost(): Promise<void> {
	const status = await readHostStatus(program);
	if (!status || status.state !== "running" || !status.processId || !status.port) {
		return;
	}

	const [currentVersion, commandLine] = await Promise.all([readToolVersion(program), getProcessCommandLine(status.processId)]);
	const plan = getStaleHostRestartPlan(status, currentVersion, commandLine, path.join(out, "host"), process.platform);
	if (!plan) {
		return;
	}

	process.stderr.write(`Restarting the Local API host (${plan.runningVersion} -> ${plan.currentVersion})...\n`);
	const stopResult = await runCapture([program, "stop"]);
	if (stopResult.code !== 0) {
		return;
	}

	const startResult = await runCapture([program, "start", "--port", String(plan.port)]);
	if (startResult.code !== 0) {
		process.stderr.write(`The Local API host did not start again. Run: alog start --port ${plan.port}\n`);
	}
}

const devSitePort = process.env.ALOG_DEV_SITE_PORT || "48320";
const devSiteLog = path.join(root, "artifacts", "dev-site.log");

async function getDevSitePids(): Promise<number[]> {
	let candidatePids: number[];
	if (process.platform === "win32") {
		const netstat = await runCapture(["netstat", "-ano", "-p", "TCP"]);
		if (netstat.code !== 0) {
			return [];
		}
		candidatePids = parseWindowsNetstatListeningPids(netstat.stdout, devSitePort);
	} else {
		const lsof = await runCapture(["lsof", "-nP", `-tiTCP:${devSitePort}`, "-sTCP:LISTEN"]);
		if (lsof.code !== 0) {
			return [];
		}
		candidatePids = lsof.stdout
			.split(/\r?\n/)
			.map((line) => Number(line.trim()))
			.filter((pid) => Number.isInteger(pid) && pid > 0);
	}

	const webDir = path.join(root, "web");
	const matched: number[] = [];
	for (const pid of candidatePids) {
		const commandLine = await getProcessCommandLine(pid);
		if (commandLine && commandMatchesPath(commandLine, webDir, process.platform)) {
			matched.push(pid);
		}
	}

	return matched;
}

async function isDevSiteRunning(): Promise<boolean> {
	return (await getDevSitePids()).length > 0;
}

async function stopDevSite(): Promise<void> {
	const pids = await getDevSitePids();
	for (const pid of pids) {
		try {
			process.kill(pid);
		} catch {
			// Process may have already exited.
		}
	}
}

async function startDevSite(): Promise<boolean> {
	if (await isDevSiteRunning()) {
		return true;
	}
	const status = await readHostStatus(program);
	const apiUrl = status?.url;
	if (!apiUrl) {
		return false;
	}

	const viteBin = getViteBinaryPath(root, process.platform);
	if (!existsSync(viteBin)) {
		process.stderr.write(`Dev site not started: run 'pnpm install' in ${path.join(root, "web")} first.\n`);
		return false;
	}

	mkdirSync(path.join(root, "artifacts"), { recursive: true });
	const logFd = openSync(devSiteLog, "w");
	try {
		const spawnArgs = process.platform === "win32" ? ["cmd.exe", "/c", viteBin, "--host", "127.0.0.1"] : [viteBin, "--host", "127.0.0.1"];
		const child = Bun.spawn(spawnArgs, {
			cwd: path.join(root, "web", "site"),
			env: { ...process.env, AGENT_LOGBOOK_API_URL: apiUrl, PORT: devSitePort },
			stdin: "ignore",
			stdout: logFd,
			stderr: logFd,
			detached: true,
		});
		child.unref();
	} finally {
		closeSync(logFd);
	}

	for (let tries = 0; tries < 50; tries++) {
		try {
			const response = await fetch(`http://127.0.0.1:${devSitePort}/`, { signal: AbortSignal.timeout(500) });
			if (response.ok) {
				break;
			}
		} catch {
			// Vite is still starting.
		}
		await Bun.sleep(200);
	}

	if (!(await isDevSiteRunning())) {
		process.stderr.write(`The dev site did not start. See ${devSiteLog}\n`);
		return false;
	}
	return true;
}

async function waitForProgram(): Promise<void> {
	for (let tries = 0; tries < 50 && !existsSync(program); tries++) {
		await Bun.sleep(100);
	}
}

if (import.meta.main) {
	const args = process.argv.slice(2);
	const staging = `${out}.next.${process.pid}`;
	const cleanup = () => {
		if (activeBuildChild) {
			try {
				activeBuildChild.kill();
			} catch {
				// Child already exited.
			}
			activeBuildChild = undefined;
		}
		tryRemoveQuietly(staging);
		releaseLock(lock);
	};

	const onSignal = () => {
		cleanup();
		process.exit(1);
	};

	let backgroundRestart: Promise<void> | undefined;

	if (isStale(root, stamp) && !shouldUseMcpFastPath(args, program, lock)) {
		await acquireLock(lock);
		process.on("SIGINT", onSignal);
		process.on("SIGTERM", onSignal);
		if (process.platform !== "win32") {
			process.on("SIGHUP", onSignal);
		}

		let stoppedHostPort: number | undefined;
		let buildSucceeded = true;
		try {
			if (isStale(root, stamp)) {
				buildSucceeded = await build(staging, async () => {
					const status = await readHostStatus(program);
					if (!status || status.state !== "running" || !status.processId || !status.port) {
						return false;
					}
					const commandLine = await getProcessCommandLine(status.processId);
					if (!commandLine || !commandMatchesPath(commandLine, path.join(out, "host"), process.platform)) {
						return false;
					}
					const stopResult = await runCapture([program, "stop"]);
					if (stopResult.code !== 0) {
						return false;
					}
					stoppedHostPort = status.port;
					return true;
				});

				if (buildSucceeded) {
					if (stoppedHostPort !== undefined) {
						const restartPort = stoppedHostPort;
						const restart = async () => {
							const startResult = await runCapture([program, "start", "--port", String(restartPort)]);
							if (startResult.code !== 0) {
								process.stderr.write(`The Local API host did not start again. Run: alog start --port ${restartPort}\n`);
							}
						};
						if (args[0] === "--mcp") {
							backgroundRestart = restart().catch(() => {});
						} else {
							await restart();
						}
					} else if (args[0] === "--mcp") {
						backgroundRestart = restartStaleHost().catch(() => {});
					} else {
						await restartStaleHost();
					}
				}
			}
		} finally {
			cleanup();
			process.off("SIGINT", onSignal);
			process.off("SIGTERM", onSignal);
			if (process.platform !== "win32") {
				process.off("SIGHUP", onSignal);
			}
		}

		if (!buildSucceeded) {
			process.exit(1);
		}
	}

	await waitForProgram();

	const command = args[0];
	const isHelp = args.includes("--help") || args.includes("-h");
	if (!isHelp && (command === "start" || command === "stop" || command === "status")) {
		const isJson = args.includes("--json");
		if (command === "stop") {
			await stopDevSite();
			const child = Bun.spawn([program, ...args], { stdin: "inherit", stdout: "inherit", stderr: "inherit" });
			process.exit(await child.exited);
		}

		if (command === "start") {
			const child = Bun.spawn([program, ...args], { stdin: "inherit", stdout: "inherit", stderr: "inherit" });
			const code = await child.exited;
			if (code === 0 && (await startDevSite()) && !isJson) {
				console.log(`  Dev site http://127.0.0.1:${devSitePort} (live reload; use this URL in development)`);
			}
			process.exit(code);
		}

		const statusRun = await runCapture([program, ...args]);
		if (statusRun.stdout) {
			process.stdout.write(statusRun.stdout);
		}
		if (statusRun.stderr) {
			process.stderr.write(statusRun.stderr);
		}
		if (statusRun.code === 0) {
			const hostRunning = isJson
				? /"state"\s*:\s*"running"/.test(statusRun.stdout)
				: statusRun.stdout.includes("Local API host: running");
			if (!hostRunning) {
				await stopDevSite();
			} else if (!isJson && (await isDevSiteRunning())) {
				console.log(`  Dev site http://127.0.0.1:${devSitePort} (live reload; use this URL in development)`);
			}
		}

		process.exit(statusRun.code);
	}

	const child = Bun.spawn([program, ...args], { stdin: "inherit", stdout: "inherit", stderr: "inherit" });
	const code = await child.exited;
	if (backgroundRestart) {
		await backgroundRestart;
	}
	process.exit(code);
}
