import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import {
	existsSync,
	lstatSync,
	mkdirSync,
	mkdtempSync,
	readFileSync,
	realpathSync,
	rmSync,
	writeFileSync
} from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { afterEach, describe, it } from "node:test";
import { fileURLToPath } from "node:url";
import { discoverLibraryPackages } from "./discover.js";
import { inspectLinks, linkApp, relinkApps, unlinkAll, unlinkApp, unlinkBySelector } from "./linker.js";
import { readActiveWatchers } from "./state.js";
import { watchLinks } from "./watch.js";

const tempDirs: string[] = [];

function makeTempDir(prefix: string): string {
	const dir = mkdtempSync(join(tmpdir(), prefix));
	tempDirs.push(dir);
	return dir;
}

function writeJson(filePath: string, value: unknown): void {
	mkdirSync(join(filePath, ".."), { recursive: true });
	writeFileSync(filePath, `${JSON.stringify(value, null, 2)}\n`, "utf8");
}

afterEach(() => {
	while (tempDirs.length > 0) {
		const dir = tempDirs.pop()!;
		rmSync(dir, { recursive: true, force: true });
	}
});

describe("pkg-link", () => {
	it("links, inspects, relinks after overwrite, and unlinks a single-package library", () => {
		const root = makeTempDir("pkg-link-single-");
		const statePath = join(root, "state", "links.json");
		const libDir = join(root, "theme-studio-js");
		const appDir = join(root, "app");

		writeJson(join(libDir, "package.json"), {
			name: "@arcmantle/theme-studio",
			version: "0.4.0"
		});
		writeFileSync(join(libDir, "marker.txt"), "local-copy", "utf8");

		writeJson(join(appDir, "package.json"), {
			name: "consumer-app",
			dependencies: { "@arcmantle/theme-studio": "^0.4.0" }
		});
		const publishedDir = join(appDir, "node_modules", "@arcmantle", "theme-studio");
		mkdirSync(publishedDir, { recursive: true });
		writeFileSync(join(publishedDir, "marker.txt"), "published-copy", "utf8");
		mkdirSync(join(appDir, "node_modules", ".vite"), { recursive: true });
		mkdirSync(join(appDir, "node_modules", ".vitest-cache"), { recursive: true });

		const linked = linkApp(libDir, appDir, { statePath });
		assert.deepEqual(linked, ["@arcmantle/theme-studio"]);
		assert.equal(lstatSync(publishedDir).isSymbolicLink(), true);
		assert.equal(realpathSync(publishedDir), realpathSync(libDir));
		assert.equal(readFileSync(join(publishedDir, "marker.txt"), "utf8"), "local-copy");
		assert.equal(existsSync(join(appDir, "node_modules", ".vite")), false);
		assert.equal(existsSync(join(appDir, "node_modules", ".vitest-cache")), false);

		assert.equal(inspectLinks({ statePath })[0]?.status, "linked");

		// Simulate `pnpm install` replacing the symlink with a fresh published copy.
		rmSync(publishedDir, { recursive: true, force: true });
		mkdirSync(publishedDir, { recursive: true });
		writeFileSync(join(publishedDir, "marker.txt"), "reinstalled-copy", "utf8");
		assert.equal(inspectLinks({ statePath })[0]?.status, "overwritten");

		const relinked = relinkApps({ libDir, statePath });
		assert.equal(relinked.length, 1);
		assert.deepEqual(relinked[0]?.linked, ["@arcmantle/theme-studio"]);
		assert.equal(inspectLinks({ statePath })[0]?.status, "linked");

		// Unlink restores the backed-up reinstalled copy.
		const restored = unlinkApp(libDir, appDir, { statePath });
		assert.deepEqual(restored, ["@arcmantle/theme-studio"]);
		assert.equal(lstatSync(publishedDir).isSymbolicLink(), false);
		assert.equal(readFileSync(join(publishedDir, "marker.txt"), "utf8"), "reinstalled-copy");
		assert.equal(inspectLinks({ statePath }).length, 0);
	});

	it("discovers non-private workspace packages and links only packages used by the app", () => {
		const root = makeTempDir("pkg-link-workspace-");
		const statePath = join(root, "links.json");
		const workspaceDir = join(root, "monorepo");
		const appDir = join(root, "app");

		mkdirSync(workspaceDir, { recursive: true });
		writeFileSync(
			join(workspaceDir, "pnpm-workspace.yaml"),
			"packages:\n  - 'packages/*'\n  - '!packages/ignored'\n",
			"utf8"
		);
		writeJson(join(workspaceDir, "packages", "ui", "package.json"), { name: "@acme/ui" });
		writeJson(join(workspaceDir, "packages", "icons", "package.json"), { name: "@acme/icons" });
		writeJson(join(workspaceDir, "packages", "docs", "package.json"), {
			name: "@acme/docs",
			private: true
		});
		writeJson(join(workspaceDir, "packages", "ignored", "package.json"), {
			name: "@acme/ignored"
		});

		const discovered = discoverLibraryPackages(workspaceDir);
		assert.deepEqual([...discovered.keys()].sort(), ["@acme/icons", "@acme/ui"]);

		writeJson(join(appDir, "package.json"), {
			name: "consumer-app",
			dependencies: { "@acme/ui": "^1.0.0" }
		});
		mkdirSync(join(appDir, "node_modules", "@acme", "ui"), { recursive: true });

		const linked = linkApp(workspaceDir, appDir, { statePath });
		assert.deepEqual(linked, ["@acme/ui"]);
		assert.equal(existsSync(join(appDir, "node_modules", "@acme", "icons")), false);

		const allUnlinked = unlinkAll({ statePath });
		assert.equal(allUnlinked.length, 1);
		assert.deepEqual(allUnlinked[0]?.restored, ["@acme/ui"]);
	});

	it("automatically relinks when watchLinks detects an overwritten package", async () => {
		const root = makeTempDir("pkg-link-watch-");
		const statePath = join(root, "links.json");
		const libDir = join(root, "lib");
		const appDir = join(root, "app");

		writeJson(join(libDir, "package.json"), { name: "@arcmantle/theme-studio" });
		writeFileSync(join(libDir, "marker.txt"), "local-watch", "utf8");

		writeJson(join(appDir, "package.json"), {
			name: "consumer-app",
			dependencies: { "@arcmantle/theme-studio": "^0.4.0" }
		});
		const pkgDir = join(appDir, "node_modules", "@arcmantle", "theme-studio");
		mkdirSync(pkgDir, { recursive: true });
		writeFileSync(join(pkgDir, "marker.txt"), "published", "utf8");

		linkApp(libDir, appDir, { statePath });

		const relinkedEvents: Array<{ appDir: string; linked: string[] }> = [];
		const watcher = watchLinks({
			statePath,
			intervalMs: 120,
			debounceMs: 30,
			onRelink: (event) => relinkedEvents.push({ appDir: event.appDir, linked: event.linked })
		});

		try {
			const activeWatchers = readActiveWatchers(statePath);
			assert.equal(activeWatchers.length, 1);
			assert.equal(activeWatchers[0]?.pid, process.pid);
			assert.equal(activeWatchers[0]?.libDir, null);

			// Simulate pnpm install overwriting the symlink.
			rmSync(pkgDir, { recursive: true, force: true });
			mkdirSync(pkgDir, { recursive: true });
			writeFileSync(join(pkgDir, "marker.txt"), "reinstalled", "utf8");

			const deadline = Date.now() + 2000;
			while (Date.now() < deadline && relinkedEvents.length === 0) {
				await new Promise((resolve) => setTimeout(resolve, 30));
			}

			assert.equal(relinkedEvents.length >= 1, true);
			assert.deepEqual(relinkedEvents[0]?.linked, ["@arcmantle/theme-studio"]);
			assert.equal(lstatSync(pkgDir).isSymbolicLink(), true);
			assert.equal(readFileSync(join(pkgDir, "marker.txt"), "utf8"), "local-watch");
		} finally {
			watcher.stop();
		}
		assert.equal(readActiveWatchers(statePath).length, 0);
	});

	it("supports unlinking by status index, package name, or app directory without --from", () => {
		const root = makeTempDir("pkg-link-selectors-");
		const statePath = join(root, "links.json");
		const libA = join(root, "lib-a");
		const libB = join(root, "lib-b");
		const appA = join(root, "app-a");
		const appB = join(root, "app-b");

		writeJson(join(libA, "package.json"), { name: "@acme/alpha" });
		writeJson(join(libB, "package.json"), { name: "@acme/beta" });
		writeJson(join(appA, "package.json"), { name: "app-a", dependencies: { "@acme/alpha": "1.0.0" } });
		writeJson(join(appB, "package.json"), { name: "app-b", dependencies: { "@acme/beta": "1.0.0" } });
		mkdirSync(join(appA, "node_modules", "@acme", "alpha"), { recursive: true });
		mkdirSync(join(appB, "node_modules", "@acme", "beta"), { recursive: true });

		linkApp(libA, appA, { statePath });
		linkApp(libB, appB, { statePath });

		// Unlink #1 by index
		const byIndex = unlinkBySelector("1", { statePath });
		assert.equal(byIndex.length, 1);
		assert.deepEqual(byIndex[0]?.restored, ["@acme/alpha"]);

		// Re-link A, then unlink B by package name
		linkApp(libA, appA, { statePath });
		const byPkg = unlinkBySelector("@acme/beta", { statePath });
		assert.equal(byPkg.length, 1);
		assert.deepEqual(byPkg[0]?.restored, ["@acme/beta"]);

		// Unlink A by app path alone (no --from)
		const byApp = unlinkBySelector(appA, { statePath });
		assert.equal(byApp.length, 1);
		assert.deepEqual(byApp[0]?.restored, ["@acme/alpha"]);
		assert.equal(inspectLinks({ statePath }).length, 0);
	});

	it("supports --from and --to in the CLI from any working directory", () => {
		const root = makeTempDir("pkg-link-cli-");
		const statePath = join(root, "links.json");
		const libDir = join(root, "lib");
		const appDir = join(root, "app");
		const unrelatedCwd = makeTempDir("pkg-link-cwd-");

		writeJson(join(libDir, "package.json"), { name: "@arcmantle/theme-studio" });
		writeFileSync(join(libDir, "marker.txt"), "cli-local", "utf8");

		writeJson(join(appDir, "package.json"), {
			name: "consumer-app",
			dependencies: { "@arcmantle/theme-studio": "^0.4.0" }
		});
		const pkgDir = join(appDir, "node_modules", "@arcmantle", "theme-studio");
		mkdirSync(pkgDir, { recursive: true });
		writeFileSync(join(pkgDir, "marker.txt"), "cli-published", "utf8");

		const cliPath = join(dirname(fileURLToPath(import.meta.url)), "cli.js");
		const env = { ...process.env, PKG_LINK_STATE: statePath };

		execFileSync(process.execPath, [cliPath, "link", "--from", libDir, "--to", appDir], {
			cwd: unrelatedCwd,
			env
		});
		assert.equal(lstatSync(pkgDir).isSymbolicLink(), true);
		assert.equal(readFileSync(join(pkgDir, "marker.txt"), "utf8"), "cli-local");

		execFileSync(process.execPath, [cliPath, "unlink", `--from=${libDir}`, `--to=${appDir}`], {
			cwd: unrelatedCwd,
			env
		});
		assert.equal(lstatSync(pkgDir).isSymbolicLink(), false);
		assert.equal(readFileSync(join(pkgDir, "marker.txt"), "utf8"), "cli-published");
	});

	it("starts watch detached in the background, reports it in status, and stops it via watch stop", async () => {
		const root = makeTempDir("pkg-link-daemon-");
		const statePath = join(root, "links.json");
		const cliPath = join(dirname(fileURLToPath(import.meta.url)), "cli.js");
		const env = { ...process.env, PKG_LINK_STATE: statePath };

		try {
			const startOut = execFileSync(process.execPath, [cliPath, "watch", "--interval", "120"], {
				env,
				encoding: "utf8"
			});
			assert.match(startOut, /Started pkg-link watch in background/);

			// Wait briefly for the detached child to register its PID in watch.json.
			let statusOut = "";
			const deadline = Date.now() + 2000;
			while (Date.now() < deadline) {
				statusOut = execFileSync(process.execPath, [cliPath, "status"], {
					env,
					encoding: "utf8"
				});
				if (statusOut.includes("Watch: running")) {
					break;
				}
				await new Promise((resolve) => setTimeout(resolve, 40));
			}
			assert.match(statusOut, /Watch: running \(PID \d+, scope: all\)/);

			const stopOut = execFileSync(process.execPath, [cliPath, "watch", "stop"], {
				env,
				encoding: "utf8"
			});
			assert.match(stopOut, /Stopped pkg-link watch/);

			const afterStop = execFileSync(process.execPath, [cliPath, "status"], {
				env,
				encoding: "utf8"
			});
			assert.match(afterStop, /Watch: not running/);
		} finally {
			// Ensure no stray background watcher survives if an assertion fails.
			try {
				execFileSync(process.execPath, [cliPath, "watch", "stop"], { env });
			} catch {
				// Ignore cleanup errors.
			}
		}
	});

	it("registers named aliases and links, inspects, and unlinks using those names", () => {
		const root = makeTempDir("pkg-link-aliases-");
		const statePath = join(root, "links.json");
		const libDir = join(root, "theme-studio-js");
		const appDir = join(root, "devops-client");
		const unrelatedCwd = makeTempDir("pkg-link-alias-cwd-");

		writeJson(join(libDir, "package.json"), { name: "@arcmantle/theme-studio" });
		writeFileSync(join(libDir, "marker.txt"), "alias-local", "utf8");

		writeJson(join(appDir, "package.json"), {
			name: "devops-client",
			dependencies: { "@arcmantle/theme-studio": "^0.4.0" }
		});
		const pkgDir = join(appDir, "node_modules", "@arcmantle", "theme-studio");
		mkdirSync(pkgDir, { recursive: true });
		writeFileSync(join(pkgDir, "marker.txt"), "alias-published", "utf8");

		const cliPath = join(dirname(fileURLToPath(import.meta.url)), "cli.js");
		const env = { ...process.env, PKG_LINK_STATE: statePath };

		execFileSync(process.execPath, [cliPath, "register", "theme-studio", libDir], { cwd: unrelatedCwd, env });
		execFileSync(process.execPath, [cliPath, "register", "devops", appDir], { cwd: unrelatedCwd, env });

		const aliasesOut = execFileSync(process.execPath, [cliPath, "aliases"], {
			cwd: unrelatedCwd,
			env,
			encoding: "utf8"
		});
		assert.match(aliasesOut, /theme-studio -> /);
		assert.match(aliasesOut, /devops -> /);

		execFileSync(process.execPath, [cliPath, "link", "--from", "theme-studio", "--to", "devops"], {
			cwd: unrelatedCwd,
			env
		});
		assert.equal(lstatSync(pkgDir).isSymbolicLink(), true);
		assert.equal(readFileSync(join(pkgDir, "marker.txt"), "utf8"), "alias-local");

		const statusOut = execFileSync(process.execPath, [cliPath, "status"], {
			cwd: unrelatedCwd,
			env,
			encoding: "utf8"
		});
		assert.match(statusOut, /from: theme-studio \(/);
		assert.match(statusOut, /to:\s+devops \(/);

		execFileSync(process.execPath, [cliPath, "unlink", "devops"], { cwd: unrelatedCwd, env });
		assert.equal(lstatSync(pkgDir).isSymbolicLink(), false);
		assert.equal(readFileSync(join(pkgDir, "marker.txt"), "utf8"), "alias-published");

		execFileSync(process.execPath, [cliPath, "unregister", "devops"], { cwd: unrelatedCwd, env });
		const afterUnregister = execFileSync(process.execPath, [cliPath, "aliases"], {
			cwd: unrelatedCwd,
			env,
			encoding: "utf8"
		});
		assert.doesNotMatch(afterUnregister, /devops -> /);
	});

	it("links a .NET library via MSBuild project extension targets, builds and runs with dotnet, and unlinks cleanly", (t) => {
		let targetFramework: string | null = null;
		try {
			const sdks = execFileSync("dotnet", ["--list-sdks"], { encoding: "utf8" });
			const majors = [...sdks.matchAll(/^(\d+)\./gm)].map((m) => Number(m[1]));
			if (majors.length > 0) {
				targetFramework = `net${Math.max(...majors)}.0`;
			}
		} catch {
			// dotnet SDK not installed in this environment.
		}
		if (!targetFramework) {
			t.skip("dotnet SDK is not installed.");
			return;
		}

		const root = makeTempDir("pkg-link-dotnet-");
		const statePath = join(root, "links.json");
		const libDir = join(root, "lib");
		const appDir = join(root, "app");

		mkdirSync(join(libDir, "src", "Demo.LocalLib"), { recursive: true });
		writeFileSync(
			join(libDir, "src", "Demo.LocalLib", "Demo.LocalLib.csproj"),
			`<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>${targetFramework}</TargetFramework>
    <PackageId>Demo.LocalLib</PackageId>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
`,
			"utf8"
		);
		writeFileSync(
			join(libDir, "src", "Demo.LocalLib", "Greeting.cs"),
			`namespace Demo.LocalLib;
public static class Greeting
{
    public static string Value => "from-local-source";
}
`,
			"utf8"
		);

		mkdirSync(appDir, { recursive: true });
		const appCsprojPath = join(appDir, "Demo.App.csproj");
		const originalAppCsproj = `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>${targetFramework}</TargetFramework>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Demo.LocalLib" Version="99.0.0-nonexistent" />
  </ItemGroup>
</Project>
`;
		writeFileSync(appCsprojPath, originalAppCsproj, "utf8");
		writeFileSync(
			join(appDir, "Program.cs"),
			`System.Console.WriteLine(Demo.LocalLib.Greeting.Value);\n`,
			"utf8"
		);

		const linked = linkApp(libDir, appDir, { statePath });
		assert.deepEqual(linked, ["Demo.LocalLib"]);
		assert.equal(readFileSync(appCsprojPath, "utf8"), originalAppCsproj);

		const statuses = inspectLinks({ statePath });
		assert.equal(statuses.length, 1);
		assert.equal(statuses[0]?.kind, "dotnet");
		assert.equal(statuses[0]?.status, "linked");

		execFileSync("dotnet", ["build", appCsprojPath, "-nologo"], {
			cwd: appDir,
			encoding: "utf8"
		});
		const runOutput = execFileSync("dotnet", [join(appDir, "bin", "Debug", targetFramework, "Demo.App.dll")], {
			cwd: appDir,
			encoding: "utf8"
		}).trim();
		assert.equal(runOutput, "from-local-source");

		const restored = unlinkApp(libDir, appDir, { statePath });
		assert.deepEqual(restored, ["Demo.LocalLib"]);
		assert.equal(existsSync(`${appCsprojPath}.user`), false);
		assert.equal(inspectLinks({ statePath }).length, 0);
	});
});
