import { execFileSync } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { resolve } from "node:path";
import { beforeAll, describe, expect, it } from "vitest";

const pkgRoot = resolve(import.meta.dirname, "..");
const animationsDir = resolve(pkgRoot, "../animations");

interface PackageJsonShape {
	name: string;
	exports: Record<string, string | Record<string, string>>;
	dependencies?: Record<string, string>;
	peerDependencies?: Record<string, string>;
	optionalDependencies?: Record<string, string>;
}

interface PackEntry {
	path: string;
	size: number;
}

describe("npm pack verification", () => {
	let pkg: PackageJsonShape;
	let packedPaths: Set<string>;

	beforeAll(() => {
		pkg = JSON.parse(readFileSync(resolve(pkgRoot, "package.json"), "utf8")) as PackageJsonShape;

		const keyArtifacts = [
			"dist/index.js",
			"dist/cli.js",
			"dist/element.js",
			"dist/bootstrap.js",
			"dist/bootstrap.iife.js",
			"dist/animations.js",
			"dist/animations/canvas-types.d.ts",
			"dist/vendor/three.iife.min.js"
		];
		if (keyArtifacts.some((rel) => !existsSync(resolve(pkgRoot, rel)))) {
			execFileSync("pnpm", ["run", "build"], { cwd: pkgRoot, stdio: "pipe" });
		}

		const raw = execFileSync("npm", ["pack", "--dry-run", "--json"], {
			cwd: pkgRoot,
			encoding: "utf8"
		});
		const parsed = JSON.parse(raw) as Array<{ files: PackEntry[] }>;
		packedPaths = new Set((parsed[0]?.files ?? []).map((file) => file.path));
	});

	it("packs dist/vendor/three.iife.min.js, dist/animations/canvas-types.d.ts, dist/cli.js, and all declared subpath JS and .d.ts files", () => {
		expect(packedPaths.has("dist/vendor/three.iife.min.js")).toBe(true);
		expect(packedPaths.has("dist/animations/canvas-types.d.ts")).toBe(true);
		expect(packedPaths.has("dist/bootstrap.iife.js")).toBe(true);
		expect(packedPaths.has("dist/cli.js")).toBe(true);

		expect(Object.keys(pkg.exports)).toEqual(
			expect.arrayContaining([".", "./element", "./bootstrap", "./animations"])
		);

		for (const target of Object.values(pkg.exports)) {
			if (typeof target === "string") {
				expect(packedPaths.has(target.replace(/^\.\//, ""))).toBe(true);
			} else {
				for (const subPath of Object.values(target)) {
					expect(packedPaths.has(subPath.replace(/^\.\//, ""))).toBe(true);
				}
			}
		}
	});

	it("keeps dist/animations/canvas-types.d.ts identical to theme-studio/animations/canvas-types.d.ts", () => {
		const sourceDts = readFileSync(resolve(animationsDir, "canvas-types.d.ts"), "utf8");
		const distDts = readFileSync(resolve(pkgRoot, "dist/animations/canvas-types.d.ts"), "utf8");
		expect(distDts).toBe(sourceDts);
	});

	it("emits a working standalone dist/bootstrap.iife.js script asset", () => {
		window.localStorage.clear();
		window.localStorage.setItem("pack.mode.key", "dark");
		(window as unknown as Record<string, unknown>).__THEME_STUDIO_BOOTSTRAP__ = {
			modeStorageKey: "pack.mode.key"
		};

		const scriptSource = readFileSync(resolve(pkgRoot, "dist/bootstrap.iife.js"), "utf8");
		new Function(scriptSource)();

		expect(document.documentElement.dataset.theme).toBe("dark");
		expect(document.documentElement.dataset.themePreference).toBe("dark");

		delete (window as unknown as Record<string, unknown>).__THEME_STUDIO_BOOTSTRAP__;
	});

	it("declares zero Lit dependency", () => {
		expect(pkg.dependencies?.lit).toBeUndefined();
		expect(pkg.peerDependencies?.lit).toBeUndefined();
		expect(pkg.optionalDependencies?.lit).toBeUndefined();
	});
});
