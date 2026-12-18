import { afterEach, describe, expect, test } from "bun:test";
import { existsSync, mkdirSync, readFileSync, rmSync, utimesSync, writeFileSync } from "node:fs";
import path from "node:path";
import {
	acquireLock,
	commandMatchesPath,
	createDotnetBuildCommand,
	getStaleHostRestartPlan,
	getViteBinaryPath,
	isLockDead,
	isStale,
	parseWindowsNetstatListeningPids,
	releaseLock,
	shouldUseMcpFastPath,
	swapStagingToOut,
} from "./dev-alog.ts";
import { isFolderOnPath } from "./install-dev-shim.ts";

const tempDirs: string[] = [];

function createTempDir(prefix: string): string {
	const dir = path.join(import.meta.dir, `.test-tmp-${prefix}-${process.pid}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`);
	mkdirSync(dir, { recursive: true });
	tempDirs.push(dir);
	return dir;
}

afterEach(() => {
	while (tempDirs.length > 0) {
		const dir = tempDirs.pop()!;
		rmSync(dir, { recursive: true, force: true });
	}
});

describe("install-dev-shim isFolderOnPath", () => {
	test("matches PATH entries case-insensitively on Windows, case-sensitively on POSIX, and ignores empty entries", () => {
		expect(isFolderOnPath("C:\\Users\\Alice\\.dotnet\\tools", "C:\\Windows;c:\\users\\alice\\.dotnet\\tools\\", "win32")).toBe(true);
		expect(isFolderOnPath("C:\\Users\\Alice\\.dotnet\\tools", "\"c:/users/alice/.dotnet/tools\";C:\\Windows", "win32")).toBe(true);
		expect(isFolderOnPath("C:\\Users\\Alice\\.dotnet\\tools", "C:\\Users\\Bob\\.dotnet\\tools;", "win32")).toBe(false);
		expect(isFolderOnPath("/Users/Alice/.dotnet/tools", "/usr/bin:/Users/Alice/.dotnet/tools", "darwin")).toBe(true);
		expect(isFolderOnPath("/Users/Alice/.dotnet/tools", "/usr/bin:/users/alice/.dotnet/tools", "darwin")).toBe(false);
		expect(isFolderOnPath(process.cwd(), "", "win32")).toBe(false);
		expect(isFolderOnPath(process.cwd(), ";;", "win32")).toBe(false);
		expect(isFolderOnPath(process.cwd(), "::", "darwin")).toBe(false);
	});
});

describe("dev-alog isStale", () => {
	test("detects missing stamp and newer files in src, libs, and plugin markdown while ignoring bin/obj", () => {
		const root = createTempDir("stale");
		const stamp = path.join(root, "artifacts", "dev", ".built");
		mkdirSync(path.join(root, "src", "App", "bin"), { recursive: true });
		mkdirSync(path.join(root, "libs", "Lib", "obj"), { recursive: true });
		mkdirSync(path.join(root, "plugin", "skills", "tdd"), { recursive: true });

		expect(isStale(root, stamp)).toBe(true);

		mkdirSync(path.dirname(stamp), { recursive: true });
		const t0 = new Date(Date.now() - 20_000);
		const tStamp = new Date(Date.now() - 10_000);
		const tNewer = new Date(Date.now() - 1_000);

		const srcFile = path.join(root, "src", "App", "Program.cs");
		const binFile = path.join(root, "src", "App", "bin", "Generated.cs");
		const libFile = path.join(root, "libs", "Lib", "Helper.cs");
		const objFile = path.join(root, "libs", "Lib", "obj", "Temp.cs");
		const pluginMd = path.join(root, "plugin", "skills", "tdd", "SKILL.md");
		const pluginTxt = path.join(root, "plugin", "skills", "tdd", "notes.txt");

		for (const file of [srcFile, libFile, pluginMd]) {
			writeFileSync(file, "v1");
			utimesSync(file, t0, t0);
		}
		writeFileSync(stamp, "");
		utimesSync(stamp, tStamp, tStamp);

		// Newer files in bin/, obj/, or non-.md under plugin/ do not make the build stale.
		for (const file of [binFile, objFile, pluginTxt]) {
			writeFileSync(file, "ignored");
			utimesSync(file, tNewer, tNewer);
		}
		expect(isStale(root, stamp)).toBe(false);

		// Newer file in libs/ triggers rebuild.
		utimesSync(libFile, tNewer, tNewer);
		expect(isStale(root, stamp)).toBe(true);
		utimesSync(libFile, t0, t0);
		expect(isStale(root, stamp)).toBe(false);

		// Newer markdown file in plugin/ triggers rebuild.
		utimesSync(pluginMd, tNewer, tNewer);
		expect(isStale(root, stamp)).toBe(true);
		utimesSync(pluginMd, t0, t0);
		expect(isStale(root, stamp)).toBe(false);

		// Newer file in src/ triggers rebuild.
		utimesSync(srcFile, tNewer, tNewer);
		expect(isStale(root, stamp)).toBe(true);
	});
});

describe("dev-alog build lock and --mcp fast path", () => {
	test("writes PID marker, reclaims dead locks, and releases only own lock", async () => {
		const root = createTempDir("lock");
		const lockDir = path.join(root, "artifacts", "dev.lock");
		mkdirSync(lockDir, { recursive: true });
		writeFileSync(path.join(lockDir, "pid"), "999999");

		const alive = new Set<number>([process.pid]);
		const checkAlive = (pid: number) => alive.has(pid);

		expect(isLockDead(lockDir, Date.now(), checkAlive)).toBe(true);

		await acquireLock(lockDir, { isAlive: checkAlive, pollMs: 1 });
		expect(readFileSync(path.join(lockDir, "pid"), "utf8").trim()).toBe(String(process.pid));
		expect(isLockDead(lockDir, Date.now(), checkAlive)).toBe(false);

		// Releasing with a different owner PID does not remove the lock.
		releaseLock(lockDir, process.pid + 1);
		expect(existsSync(lockDir)).toBe(true);

		// Releasing with the owning PID removes the lock.
		releaseLock(lockDir, process.pid);
		expect(existsSync(lockDir)).toBe(false);
	});

	test("treats ownerless lock as dead only after 2 minutes", () => {
		const root = createTempDir("ownerless-lock");
		const lockDir = path.join(root, "dev.lock");
		mkdirSync(lockDir, { recursive: true });

		const now = Date.now();
		utimesSync(lockDir, new Date(now - 30_000), new Date(now - 30_000));
		expect(isLockDead(lockDir, now)).toBe(false);

		utimesSync(lockDir, new Date(now - 130_000), new Date(now - 130_000));
		expect(isLockDead(lockDir, now)).toBe(true);
	});

	test("uses --mcp fast path only when program exists and a live build lock is held", () => {
		const root = createTempDir("mcp-fast");
		const program = path.join(root, "AgentLogbook.Tool.exe");
		const lockDir = path.join(root, "dev.lock");

		expect(shouldUseMcpFastPath(["--mcp"], program, lockDir)).toBe(false);

		writeFileSync(program, "");
		expect(shouldUseMcpFastPath(["--mcp"], program, lockDir)).toBe(false);

		mkdirSync(lockDir, { recursive: true });
		writeFileSync(path.join(lockDir, "pid"), "12345");
		expect(shouldUseMcpFastPath(["--mcp"], program, lockDir, () => true)).toBe(true);
		expect(shouldUseMcpFastPath(["status"], program, lockDir, () => true)).toBe(false);
		expect(shouldUseMcpFastPath(["--mcp"], program, lockDir, () => false)).toBe(false);
	});
});

describe("dev-alog build command and staging swap", () => {
	test("creates dotnet build commands with cwd set to root", () => {
		const root = path.resolve("fake-root");
		const staging = path.join(root, "artifacts", "dev.next.123");
		const hostCmd = createDotnetBuildCommand(root, "AgentLogbook.LocalHost", path.join(staging, "host"), ["-p:UseAppHost=false"]);
		expect(hostCmd.cwd).toBe(root);
		expect(hostCmd.args).toEqual([
			"dotnet",
			"build",
			path.join(root, "src", "AgentLogbook.LocalHost"),
			"-o",
			path.join(staging, "host"),
			"-p:UseAppHost=false",
			"--nologo",
			"-v",
			"q",
		]);
	});

	test("replaces artifacts/dev atomically from staging when unlocked", async () => {
		const root = createTempDir("swap-clean");
		const out = path.join(root, "artifacts", "dev");
		const staging = path.join(root, "artifacts", "dev.next.1");
		mkdirSync(path.join(out, "host"), { recursive: true });
		mkdirSync(path.join(staging, "host"), { recursive: true });
		writeFileSync(path.join(out, "AgentLogbook.Tool.exe"), "old-tool");
		writeFileSync(path.join(out, "host", "AgentLogbook.LocalHost.dll"), "old-host");
		writeFileSync(path.join(staging, "AgentLogbook.Tool.exe"), "new-tool");
		writeFileSync(path.join(staging, "host", "AgentLogbook.LocalHost.dll"), "new-host");
		writeFileSync(path.join(staging, ".built"), "");

		await swapStagingToOut(staging, out);

		expect(readFileSync(path.join(out, "AgentLogbook.Tool.exe"), "utf8")).toBe("new-tool");
		expect(readFileSync(path.join(out, "host", "AgentLogbook.LocalHost.dll"), "utf8")).toBe("new-host");
		expect(existsSync(path.join(out, ".built"))).toBe(true);
		expect(existsSync(staging)).toBe(false);
		expect(existsSync(`${out}.prev`)).toBe(false);
	});

	test("falls back to per-file replacement and optional host stop when directory rename hits a Windows lock error", async () => {
		const root = createTempDir("swap-locked");
		const out = path.join(root, "artifacts", "dev");
		const staging = path.join(root, "artifacts", "dev.next.2");
		mkdirSync(path.join(out, "host"), { recursive: true });
		mkdirSync(path.join(staging, "host"), { recursive: true });

		const outTool = path.join(out, "AgentLogbook.Tool.exe");
		const outHostDll = path.join(out, "host", "AgentLogbook.LocalHost.dll");
		writeFileSync(outTool, "old-tool");
		writeFileSync(outHostDll, "old-host");
		writeFileSync(path.join(staging, "AgentLogbook.Tool.exe"), "new-tool");
		writeFileSync(path.join(staging, "host", "AgentLogbook.LocalHost.dll"), "new-host");
		writeFileSync(path.join(staging, ".built"), "");

		let hostStopped = false;
		const makeBusyError = () => Object.assign(new Error("EBUSY"), { code: "EBUSY" });

		await swapStagingToOut(staging, out, {
			renameDir: () => {
				throw makeBusyError();
			},
			copyFile: (src, dest) => {
				// Simulate locked tool exe (overwrite fails, but rename out of the way succeeds)
				// and locked host dll (fails until hostStopped is true).
				if (dest === outTool && existsSync(dest)) {
					throw makeBusyError();
				}
				if (dest === outHostDll && !hostStopped) {
					throw makeBusyError();
				}
				writeFileSync(dest, readFileSync(src));
			},
			renameFile: (src, dest) => {
				if (src === outHostDll && !hostStopped) {
					throw makeBusyError();
				}
				writeFileSync(dest, readFileSync(src));
				rmSync(src, { force: true });
			},
			onLockedFiles: async () => {
				hostStopped = true;
				return true;
			},
		});

		expect(hostStopped).toBe(true);
		expect(readFileSync(outTool, "utf8")).toBe("new-tool");
		expect(readFileSync(outHostDll, "utf8")).toBe("new-host");
		expect(existsSync(path.join(out, ".built"))).toBe(true);
		expect(existsSync(staging)).toBe(false);
	});
});

describe("dev-alog stale host restart and Vite dev site helpers", () => {
	test("matches process command lines against checkout paths on Windows and POSIX", () => {
		expect(
			commandMatchesPath(
				'dotnet "c:\\dev\\logbook-net\\artifacts\\dev\\host\\AgentLogbook.LocalHost.dll"',
				"C:\\Dev\\logbook-net\\artifacts\\dev\\host",
				"win32",
			),
		).toBe(true);
		expect(
			commandMatchesPath(
				'dotnet "C:/Other/logbook-net/artifacts/dev/host/AgentLogbook.LocalHost.dll"',
				"C:\\Dev\\logbook-net\\artifacts\\dev\\host",
				"win32",
			),
		).toBe(false);
		expect(
			commandMatchesPath(
				"/usr/bin/dotnet /Users/alice/repo/artifacts/dev/host/AgentLogbook.LocalHost.dll",
				"/Users/alice/repo/artifacts/dev/host",
				"darwin",
			),
		).toBe(true);
		expect(
			commandMatchesPath(
				"/usr/bin/dotnet /users/alice/repo/artifacts/dev/host/AgentLogbook.LocalHost.dll",
				"/Users/alice/repo/artifacts/dev/host",
				"darwin",
			),
		).toBe(false);
	});

	test("plans stale Local API host restart only for a running older host from this checkout", () => {
		const hostDir = "C:\\Dev\\logbook-net\\artifacts\\dev\\host";
		const matchingCmd = 'dotnet "c:\\dev\\logbook-net\\artifacts\\dev\\host\\AgentLogbook.LocalHost.dll" --port 48319';

		expect(
			getStaleHostRestartPlan(
				{ state: "running", toolVersion: "1.0.0", processId: 4242, port: 48319 },
				"1.0.1",
				matchingCmd,
				hostDir,
				"win32",
			),
		).toEqual({
			runningVersion: "1.0.0",
			currentVersion: "1.0.1",
			pid: 4242,
			port: 48319,
		});

		// Same version -> no restart
		expect(
			getStaleHostRestartPlan(
				{ state: "running", toolVersion: "1.0.1", processId: 4242, port: 48319 },
				"1.0.1",
				matchingCmd,
				hostDir,
				"win32",
			),
		).toBeNull();

		// Stopped -> no restart
		expect(
			getStaleHostRestartPlan(
				{ state: "stopped", toolVersion: "1.0.0", processId: 4242, port: 48319 },
				"1.0.1",
				matchingCmd,
				hostDir,
				"win32",
			),
		).toBeNull();

		// Different checkout -> no restart
		expect(
			getStaleHostRestartPlan(
				{ state: "running", toolVersion: "1.0.0", processId: 4242, port: 48319 },
				"1.0.1",
				'dotnet "C:\\Other\\artifacts\\dev\\host\\AgentLogbook.LocalHost.dll"',
				hostDir,
				"win32",
			),
		).toBeNull();
	});

	test("parses Windows netstat output for exact listening port PIDs", () => {
		const netstatOutput = [
			"Active Connections",
			"  Proto  Local Address          Foreign Address        State           PID",
			"  TCP    127.0.0.1:48320        0.0.0.0:0              LISTENING       1111",
			"  TCP    [::1]:48320            [::]:0                 LISTENING       1111",
			"  TCP    0.0.0.0:48320          0.0.0.0:0              LISTENING       2222",
			"  TCP    127.0.0.1:483200       0.0.0.0:0              LISTENING       3333",
			"  TCP    127.0.0.1:48320        127.0.0.1:51234        ESTABLISHED     4444",
		].join("\r\n");

		expect(parseWindowsNetstatListeningPids(netstatOutput, "48320")).toEqual([1111, 2222]);
	});

	test("resolves platform-specific Vite binary path", () => {
		expect(getViteBinaryPath("C:\\repo", "win32")).toBe(path.win32.join("C:\\repo", "web", "site", "node_modules", ".bin", "vite.cmd"));
		expect(getViteBinaryPath("/repo", "darwin")).toBe(path.posix.join("/repo", "web", "site", "node_modules", ".bin", "vite"));
	});
});
