import { existsSync, watch, type FSWatcher } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { inspectLinks, linkApp } from "./linker.js";
import { getDefaultStatePath, readLinkState, registerWatcher, unregisterWatcher } from "./state.js";

export interface WatchLinksOptions {
	libDir?: string;
	statePath?: string;
	intervalMs?: number;
	debounceMs?: number;
	onRelink?: (event: { libDir: string; appDir: string; linked: string[] }) => void;
	onError?: (event: { libDir: string; appDir: string; error: string }) => void;
}

export interface LinkWatcherHandle {
	stop(): void;
}

/**
 * Watches remembered linked apps and automatically re-applies symlinks
 * whenever `pnpm install` / `pnpm add` overwrites them in `node_modules`.
 */
export function watchLinks(options: WatchLinksOptions = {}): LinkWatcherHandle {
	const statePath = options.statePath ?? getDefaultStatePath();
	const filterLib = options.libDir ? resolve(options.libDir) : undefined;
	const intervalMs =
		typeof options.intervalMs === "number" && Number.isFinite(options.intervalMs) && options.intervalMs >= 100
			? options.intervalMs
			: 1500;
	const debounceMs =
		typeof options.debounceMs === "number" && Number.isFinite(options.debounceMs) && options.debounceMs >= 0
			? options.debounceMs
			: 200;

	let stopped = false;
	let checking = false;
	let debounceTimer: ReturnType<typeof setTimeout> | null = null;
	const fsWatchers = new Map<string, FSWatcher>();

	const syncWatchers = () => {
		if (stopped) {
			return;
		}
		const desiredDirs = new Set<string>();
		const stateDir = dirname(statePath);
		if (existsSync(stateDir)) {
			desiredDirs.add(stateDir);
		}

		const state = readLinkState(statePath);
		for (const record of state.links) {
			if (filterLib && resolve(record.libDir) !== filterLib) {
				continue;
			}
			const nodeModulesDir = join(record.appDir, "node_modules");
			if (existsSync(nodeModulesDir)) {
				desiredDirs.add(nodeModulesDir);
			}
			for (const pkg of record.packages) {
				if (pkg.includes("/")) {
					const scopeDir = join(nodeModulesDir, pkg.split("/")[0]!);
					if (existsSync(scopeDir)) {
						desiredDirs.add(scopeDir);
					}
				}
			}
		}

		for (const [dir, watcher] of fsWatchers) {
			if (!desiredDirs.has(dir)) {
				watcher.close();
				fsWatchers.delete(dir);
			}
		}

		for (const dir of desiredDirs) {
			if (fsWatchers.has(dir)) {
				continue;
			}
			try {
				const watcher = watch(dir, () => {
					scheduleCheck();
				});
				watcher.on("error", () => {
					watcher.close();
					fsWatchers.delete(dir);
				});
				fsWatchers.set(dir, watcher);
			} catch {
				// Fallback polling still covers directories that cannot be watched.
			}
		}
	};

	const checkAndRelink = () => {
		if (stopped || checking) {
			return;
		}
		checking = true;
		try {
			const statuses = inspectLinks({ libDir: filterLib, statePath });
			const toRelink = new Map<string, { libDir: string; appDir: string; packages: string[] }>();

			for (const item of statuses) {
				if (item.status === "linked") {
					continue;
				}
				if (
					item.kind === "npm" &&
					item.status === "missing" &&
					!existsSync(join(item.appDir, "node_modules"))
				) {
					continue;
				}
				if (item.kind === "dotnet" && !existsSync(item.appDir)) {
					continue;
				}
				const key = `${item.libDir}\0${item.appDir}`;
				let group = toRelink.get(key);
				if (!group) {
					group = { libDir: item.libDir, appDir: item.appDir, packages: [] };
					toRelink.set(key, group);
				}
				group.packages.push(item.packageName);
			}

			for (const group of toRelink.values()) {
				try {
					const linked = linkApp(group.libDir, group.appDir, {
						packages: group.packages,
						statePath
					});
					options.onRelink?.({
						libDir: group.libDir,
						appDir: group.appDir,
						linked
					});
				} catch (error) {
					options.onError?.({
						libDir: group.libDir,
						appDir: group.appDir,
						error: error instanceof Error ? error.message : String(error)
					});
				}
			}

			syncWatchers();
		} finally {
			checking = false;
		}
	};

	const scheduleCheck = () => {
		if (stopped) {
			return;
		}
		if (debounceTimer !== null) {
			clearTimeout(debounceTimer);
		}
		debounceTimer = setTimeout(() => {
			debounceTimer = null;
			checkAndRelink();
		}, debounceMs);
	};

	const watcherLibDir = filterLib ?? null;
	registerWatcher(
		{
			pid: process.pid,
			libDir: watcherLibDir,
			startedAt: new Date().toISOString()
		},
		statePath
	);

	checkAndRelink();
	const pollTimer = setInterval(() => {
		checkAndRelink();
	}, intervalMs);

	return {
		stop() {
			if (stopped) {
				return;
			}
			stopped = true;
			clearInterval(pollTimer);
			if (debounceTimer !== null) {
				clearTimeout(debounceTimer);
				debounceTimer = null;
			}
			for (const watcher of fsWatchers.values()) {
				watcher.close();
			}
			fsWatchers.clear();
			unregisterWatcher(process.pid, watcherLibDir, statePath);
		}
	};
}
