import {
	existsSync,
	lstatSync,
	mkdirSync,
	realpathSync,
	renameSync,
	rmSync,
	symlinkSync,
	unlinkSync
} from "node:fs";
import { basename, dirname, join, resolve } from "node:path";
import { discoverLibraryPackages, readJsonFile, type PackageManifest } from "./discover.js";
import {
	inspectDotnetPackageStatus,
	isDotnetLibrary,
	linkDotnetApp,
	unlinkDotnetApp
} from "./dotnet.js";
import {
	getDefaultStatePath,
	readLinkState,
	removeLinkRecord,
	resolveAliasOrPath,
	upsertLinkRecord,
	type LinkKind,
	type LinkRecord
} from "./state.js";

export interface LinkOptions {
	packages?: string[];
	statePath?: string;
}

export interface UnlinkOptions {
	statePath?: string;
}

export interface PackageLinkStatus {
	packageName: string;
	libDir: string;
	targetDir: string | null;
	appDir: string;
	kind: LinkKind;
	status: "linked" | "overwritten" | "missing";
}

function safeLstat(filePath: string) {
	return lstatSync(filePath, { throwIfNoEntry: false });
}

function removeEntry(filePath: string): void {
	const entry = safeLstat(filePath);
	if (entry?.isSymbolicLink()) {
		unlinkSync(filePath);
	} else if (entry) {
		rmSync(filePath, { recursive: true, force: true });
	}
}

function pointsTo(link: string, target: string): boolean {
	return Boolean(
		safeLstat(link)?.isSymbolicLink() &&
		existsSync(link) &&
		existsSync(target) &&
		realpathSync(link) === realpathSync(target)
	);
}

function packageLinkPath(appDir: string, packageName: string): string {
	return join(appDir, "node_modules", ...packageName.split("/"));
}

function packageBackupPath(link: string): string {
	return join(dirname(link), `.published-${basename(link)}`);
}

function isWorkspaceRoot(dir: string): boolean {
	return existsSync(join(dir, "pnpm-workspace.yaml")) || existsSync(join(dir, ".git"));
}

function appAndRootDirs(appDir: string): string[] {
	const dirs = [appDir];
	for (let dir = appDir; !isWorkspaceRoot(dir); dirs.push(dir)) {
		const parent = dirname(dir);
		if (parent === dir) {
			return [appDir];
		}
		dir = parent;
	}
	return dirs;
}

function clearBundlerCaches(appDir: string): void {
	for (const dir of appAndRootDirs(appDir)) {
		for (const cache of [".vite", ".vitest-cache"]) {
			rmSync(join(dir, "node_modules", cache), { recursive: true, force: true });
		}
	}
}

function resolvePackagesToLink(
	libDir: string,
	appDir: string,
	requestedPackages?: string[]
): Array<[string, string]> {
	const manifestPath = join(appDir, "package.json");
	if (!existsSync(manifestPath)) {
		throw new Error(`No package.json in ${appDir}.`);
	}
	if (!existsSync(join(appDir, "node_modules"))) {
		throw new Error(`No node_modules in ${appDir}. Run package install in the app first.`);
	}

	const available = discoverLibraryPackages(libDir);

	if (requestedPackages && requestedPackages.length > 0) {
		const selected: Array<[string, string]> = [];
		for (const name of requestedPackages) {
			const target = available.get(name);
			if (!target) {
				throw new Error(
					`Package "${name}" not found in ${libDir}. Available: ${[...available.keys()].join(", ")}`
				);
			}
			selected.push([name, target]);
		}
		return selected;
	}

	const manifest = readJsonFile<PackageManifest>(manifestPath);
	const listed = {
		...manifest.dependencies,
		...manifest.devDependencies,
		...manifest.peerDependencies
	};
	const matched = [...available].filter(([name]) => name in listed);
	if (matched.length > 0) {
		return matched;
	}

	if (available.size === 1) {
		return [...available];
	}

	throw new Error(
		`App ${appDir} does not list any package from ${libDir}. Pass --pkg <name> to select one of: ${[...available.keys()].join(", ")}`
	);
}

function detectLibraryKind(libDir: string): LinkKind {
	if (existsSync(join(libDir, "pnpm-workspace.yaml")) || existsSync(join(libDir, "package.json"))) {
		try {
			discoverLibraryPackages(libDir);
			return "npm";
		} catch {
			// Fall through to .NET check if root package.json is private without JS workspaces.
		}
	}
	if (isDotnetLibrary(libDir)) {
		return "dotnet";
	}
	return "npm";
}

/**
 * Links local npm or .NET packages from `libDir` into `appDir` without
 * modifying Git-tracked files in `appDir`.
 */
export function linkApp(libDir: string, appDir: string, options: LinkOptions = {}): string[] {
	const resolvedLib = resolve(libDir);
	const resolvedApp = resolve(appDir);
	const statePath = options.statePath ?? getDefaultStatePath();
	const kind = detectLibraryKind(resolvedLib);

	if (kind === "dotnet") {
		const { linkedPackages } = linkDotnetApp(resolvedLib, resolvedApp, options.packages);
		upsertLinkRecord(
			{
				libDir: resolvedLib,
				appDir: resolvedApp,
				packages: linkedPackages,
				kind: "dotnet"
			},
			statePath
		);
		return linkedPackages;
	}

	const selected = resolvePackagesToLink(resolvedLib, resolvedApp, options.packages);
	const linkedNames: string[] = [];

	for (const [name, target] of selected) {
		linkedNames.push(name);
		const link = packageLinkPath(resolvedApp, name);
		if (pointsTo(link, target)) {
			continue;
		}

		mkdirSync(dirname(link), { recursive: true });
		if (safeLstat(link)) {
			removeEntry(packageBackupPath(link));
			renameSync(link, packageBackupPath(link));
		}

		symlinkSync(target, link, process.platform === "win32" ? "junction" : "dir");
		clearBundlerCaches(resolvedApp);
	}

	upsertLinkRecord(
		{
			libDir: resolvedLib,
			appDir: resolvedApp,
			packages: linkedNames,
			kind: "npm"
		},
		statePath
	);

	return linkedNames;
}

/**
 * Removes local links from `appDir` and restores published npm or NuGet packages.
 */
export function unlinkApp(libDir: string, appDir: string, options: UnlinkOptions = {}): string[] {
	const resolvedLib = resolve(libDir);
	const resolvedApp = resolve(appDir);
	const statePath = options.statePath ?? getDefaultStatePath();
	const existingRecord = readLinkState(statePath).links.find(
		(entry) => resolve(entry.libDir) === resolvedLib && resolve(entry.appDir) === resolvedApp
	);
	const kind: LinkKind = existingRecord?.kind ?? detectLibraryKind(resolvedLib);

	if (kind === "dotnet") {
		const restored = unlinkDotnetApp(resolvedLib, resolvedApp, existingRecord?.packages);
		removeLinkRecord(resolvedLib, resolvedApp, statePath);
		return restored;
	}

	const available = existsSync(resolvedLib) ? discoverLibraryPackages(resolvedLib) : new Map<string, string>();
	const restoredNames: string[] = [];

	for (const [name, target] of available) {
		const link = packageLinkPath(resolvedApp, name);
		const backup = packageBackupPath(link);
		if (pointsTo(link, target)) {
			unlinkSync(link);
			if (safeLstat(backup)) {
				renameSync(backup, link);
			}
			restoredNames.push(name);
			clearBundlerCaches(resolvedApp);
		} else {
			removeEntry(backup);
		}
	}

	removeLinkRecord(resolvedLib, resolvedApp, statePath);
	return restoredNames;
}

export function unlinkAll(options: { libDir?: string; statePath?: string } = {}): Array<{
	libDir: string;
	appDir: string;
	restored: string[];
}> {
	const statePath = options.statePath ?? getDefaultStatePath();
	const filterLib = options.libDir ? resolve(options.libDir) : null;
	const state = readLinkState(statePath);
	const results: Array<{ libDir: string; appDir: string; restored: string[] }> = [];

	for (const record of state.links) {
		if (filterLib && resolve(record.libDir) !== filterLib) {
			continue;
		}
		const restored = unlinkApp(record.libDir, record.appDir, { statePath });
		results.push({ libDir: record.libDir, appDir: record.appDir, restored });
	}

	return results;
}

/**
 * Unlinks remembered entries matching a 1-based status index, a package name,
 * or an app directory path (without requiring `--from`).
 */
export function unlinkBySelector(
	selector: string,
	options: { libDir?: string; cwd?: string; statePath?: string } = {}
): Array<{ libDir: string; appDir: string; restored: string[] }> {
	const statePath = options.statePath ?? getDefaultStatePath();
	const filterLib = options.libDir ? resolve(options.libDir) : null;
	const state = readLinkState(statePath);
	const scoped = filterLib
		? state.links.filter((record) => resolve(record.libDir) === filterLib)
		: state.links;

	// 1. 1-based index from `pkg-link status` (e.g. `1` or `#1`)
	const indexMatch = /^#?(\d+)$/.exec(selector.trim());
	if (indexMatch) {
		const idx = Number(indexMatch[1]) - 1;
		const record = scoped[idx];
		if (!record) {
			throw new Error(
				scoped.length === 0
					? "No active links recorded."
					: `Invalid link index "${selector}". Run "pkg-link status" (valid range: 1-${scoped.length}).`
			);
		}
		const restored = unlinkApp(record.libDir, record.appDir, { statePath });
		return [{ libDir: record.libDir, appDir: record.appDir, restored }];
	}

	// 2. Package name match (e.g. `@arcmantle/theme-studio`)
	const byPackage = scoped.filter((record) => record.packages.includes(selector));
	if (byPackage.length > 0) {
		return byPackage.map((record) => ({
			libDir: record.libDir,
			appDir: record.appDir,
			restored: unlinkApp(record.libDir, record.appDir, { statePath })
		}));
	}

	// 3. Alias or directory match (matches either appDir or libDir without needing `--from`)
	const resolvedTarget = resolveAliasOrPath(selector, options.cwd ?? process.cwd(), statePath);
	const byApp = scoped.filter((record) => resolve(record.appDir) === resolvedTarget);
	if (byApp.length > 0) {
		return byApp.map((record) => ({
			libDir: record.libDir,
			appDir: record.appDir,
			restored: unlinkApp(record.libDir, record.appDir, { statePath })
		}));
	}

	const byLib = scoped.filter((record) => resolve(record.libDir) === resolvedTarget);
	if (byLib.length > 0) {
		return byLib.map((record) => ({
			libDir: record.libDir,
			appDir: record.appDir,
			restored: unlinkApp(record.libDir, record.appDir, { statePath })
		}));
	}

	// 4. Fallback to explicit `(libDir, appDir)` unlink if `--from` was supplied
	if (filterLib) {
		const restored = unlinkApp(filterLib, resolvedTarget, { statePath });
		return [{ libDir: filterLib, appDir: resolvedTarget, restored }];
	}

	return [];
}

export function relinkApps(options: { libDir?: string; statePath?: string } = {}): Array<{
	libDir: string;
	appDir: string;
	linked: string[];
	error?: string;
}> {
	const statePath = options.statePath ?? getDefaultStatePath();
	const filterLib = options.libDir ? resolve(options.libDir) : null;
	const state = readLinkState(statePath);
	const results: Array<{ libDir: string; appDir: string; linked: string[]; error?: string }> = [];

	for (const record of state.links) {
		if (filterLib && resolve(record.libDir) !== filterLib) {
			continue;
		}
		try {
			const linked = linkApp(record.libDir, record.appDir, {
				packages: record.packages,
				statePath
			});
			results.push({ libDir: record.libDir, appDir: record.appDir, linked });
		} catch (error) {
			results.push({
				libDir: record.libDir,
				appDir: record.appDir,
				linked: [],
				error: error instanceof Error ? error.message : String(error)
			});
		}
	}

	return results;
}

export function inspectLinks(options: { libDir?: string; statePath?: string } = {}): PackageLinkStatus[] {
	const statePath = options.statePath ?? getDefaultStatePath();
	const filterLib = options.libDir ? resolve(options.libDir) : null;
	const state = readLinkState(statePath);
	const statuses: PackageLinkStatus[] = [];

	const packageCache = new Map<string, Map<string, string>>();
	const getPackages = (libDir: string) => {
		let found = packageCache.get(libDir);
		if (!found) {
			found = existsSync(libDir) ? discoverLibraryPackages(libDir) : new Map<string, string>();
			packageCache.set(libDir, found);
		}
		return found;
	};

	for (const record of state.links as LinkRecord[]) {
		if (filterLib && resolve(record.libDir) !== filterLib) {
			continue;
		}
		const kind: LinkKind = record.kind ?? "npm";
		if (kind === "dotnet") {
			for (const packageName of record.packages) {
				const { targetDir, status } = inspectDotnetPackageStatus(
					record.libDir,
					record.appDir,
					packageName
				);
				statuses.push({
					packageName,
					libDir: record.libDir,
					targetDir,
					appDir: record.appDir,
					kind: "dotnet",
					status
				});
			}
			continue;
		}

		const available = getPackages(record.libDir);
		for (const packageName of record.packages) {
			const targetDir = available.get(packageName) ?? null;
			const link = packageLinkPath(record.appDir, packageName);
			let status: PackageLinkStatus["status"];
			if (targetDir && pointsTo(link, targetDir)) {
				status = "linked";
			} else if (safeLstat(link)) {
				status = "overwritten";
			} else {
				status = "missing";
			}
			statuses.push({
				packageName,
				libDir: record.libDir,
				targetDir,
				appDir: record.appDir,
				kind: "npm",
				status
			});
		}
	}

	return statuses;
}
