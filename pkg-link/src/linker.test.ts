import assert from "node:assert/strict";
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
import { join } from "node:path";
import { afterEach, describe, it } from "node:test";
import { discoverLibraryPackages } from "./discover.js";
import { inspectLinks, linkApp, relinkApps, unlinkAll, unlinkApp } from "./linker.js";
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
	});
});
