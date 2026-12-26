#!/usr/bin/env node
import { spawn } from "node:child_process";
import { closeSync, mkdirSync, openSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { inspectLinks, linkApp, relinkApps, unlinkAll, unlinkBySelector } from "./linker.js";
import {
	getWatchLogPath,
	listAliases,
	readActiveWatchers,
	readLinkState,
	registerAlias,
	resolveAliasOrPath,
	unregisterAlias,
	unregisterWatcher
} from "./state.js";
import { watchLinks } from "./watch.js";

const HELP_TEXT = `pkg-link — Link local npm packages into consuming apps without Git diffs.

Usage:
  pkg-link register <name> [dir]
  pkg-link unregister <name>
  pkg-link aliases
  pkg-link link [--from <lib|name>] (--to <app|name> | <app|name>) [--pkg <name>...]
  pkg-link unlink <index | pkg-name | alias | app-dir> [--from <lib|name>]
  pkg-link unlink --to <app|name> [--from <lib|name>]
  pkg-link unlink --all [--from <lib|name>]
  pkg-link relink [--from <lib|name>] [--all]
  pkg-link watch [--from <lib|name>] [--interval <ms>] [--foreground]
  pkg-link watch stop [--from <lib|name>]
  pkg-link status [--from <lib|name>] [--all]

Options:
  --from <dir|name>  Library directory or registered name (defaults to cwd)
  --to <dir|name>    Target app directory or registered name
  --pkg <name>       Specific package name to link (repeatable)
  --interval <ms>    Poll interval for watch mode (default: 1500)
  -f, --foreground   Run watch in the foreground instead of detached background
  --all              Apply to all remembered libraries
  -h, --help         Show this help message
`;

interface ParsedArgs {
	command: string | undefined;
	positional: string[];
	fromDir?: string;
	toDir?: string;
	intervalMs?: number;
	packages: string[];
	foreground: boolean;
	all: boolean;
	help: boolean;
}

function parseArgs(argv: string[]): ParsedArgs {
	const parsed: ParsedArgs = {
		command: undefined,
		positional: [],
		packages: [],
		foreground: false,
		all: false,
		help: false
	};

	const readOptionValue = (
		flag: string,
		inlineValue: string | undefined,
		index: number
	): { value: string; nextIndex: number } => {
		if (inlineValue !== undefined) {
			if (!inlineValue) {
				throw new Error(`Missing value for ${flag}.`);
			}
			return { value: inlineValue, nextIndex: index };
		}
		const next = argv[index + 1];
		if (!next) {
			throw new Error(`Missing value for ${flag}.`);
		}
		return { value: next, nextIndex: index + 1 };
	};

	for (let i = 0; i < argv.length; i++) {
		const raw = argv[i]!;
		const eqIndex = raw.startsWith("--") ? raw.indexOf("=") : -1;
		const arg = eqIndex !== -1 ? raw.slice(0, eqIndex) : raw;
		const inlineValue = eqIndex !== -1 ? raw.slice(eqIndex + 1) : undefined;

		if (arg === "-h" || arg === "--help") {
			parsed.help = true;
		} else if (arg === "-f" || arg === "--foreground") {
			parsed.foreground = true;
		} else if (arg === "--all") {
			parsed.all = true;
		} else if (arg === "--from") {
			const result = readOptionValue("--from", inlineValue, i);
			parsed.fromDir = result.value;
			i = result.nextIndex;
		} else if (arg === "--to") {
			const result = readOptionValue("--to", inlineValue, i);
			parsed.toDir = result.value;
			i = result.nextIndex;
		} else if (arg === "--pkg") {
			const result = readOptionValue("--pkg", inlineValue, i);
			parsed.packages.push(result.value);
			i = result.nextIndex;
		} else if (arg === "--interval") {
			const result = readOptionValue("--interval", inlineValue, i);
			const value = Number(result.value);
			if (!Number.isFinite(value) || value < 100) {
				throw new Error("Invalid value for --interval (must be >= 100 ms).");
			}
			parsed.intervalMs = value;
			i = result.nextIndex;
		} else if (arg.startsWith("-")) {
			throw new Error(`Unknown option: ${arg}`);
		} else if (!parsed.command) {
			parsed.command = arg;
		} else {
			parsed.positional.push(raw);
		}
	}

	return parsed;
}

function resolveTargetAppArg(args: ParsedArgs, usage: string): string {
	if (args.toDir && args.positional[0]) {
		throw new Error("Specify either --to <app-dir> or a positional <app-dir>, not both.");
	}
	const targetArg = args.toDir ?? args.positional[0];
	if (!targetArg) {
		throw new Error(usage);
	}
	return targetArg;
}

function run(): void {
	const args = parseArgs(process.argv.slice(2));
	if (args.help || !args.command) {
		console.log(HELP_TEXT);
		return;
	}

	const invocationCwd = process.env["INIT_CWD"] || process.cwd();
	const libDir = args.fromDir ? resolveAliasOrPath(args.fromDir, invocationCwd) : resolve(invocationCwd);

	switch (args.command) {
		case "register": {
			const name = args.positional[0];
			if (!name) {
				const aliases = listAliases();
				const entries = Object.entries(aliases).sort(([a], [b]) => a.localeCompare(b));
				if (entries.length === 0) {
					console.log("No registered names. Use: pkg-link register <name> [dir]");
					return;
				}
				for (const [alias, dir] of entries) {
					console.log(`${alias} -> ${dir}`);
				}
				return;
			}
			const dirArg = args.positional[1] ?? ".";
			const resolved = registerAlias(name, resolve(invocationCwd, dirArg));
			console.log(`Registered "${name}" -> ${resolved}`);
			break;
		}
		case "unregister": {
			const name = args.positional[0];
			if (!name) {
				throw new Error("Usage: pkg-link unregister <name>");
			}
			const removed = unregisterAlias(name);
			console.log(removed ? `Unregistered "${name}"` : `Alias "${name}" is not registered.`);
			break;
		}
		case "aliases": {
			const aliases = listAliases();
			const entries = Object.entries(aliases).sort(([a], [b]) => a.localeCompare(b));
			if (entries.length === 0) {
				console.log("No registered names.");
				return;
			}
			for (const [alias, dir] of entries) {
				console.log(`${alias} -> ${dir}`);
			}
			break;
		}
		case "link": {
			const targetArg = resolveTargetAppArg(
				args,
				"Usage: pkg-link link [--from <lib|name>] (--to <app|name> | <app|name>) [--pkg <name>...]"
			);
			const appDir = resolveAliasOrPath(targetArg, invocationCwd);
			const linked = linkApp(libDir, appDir, {
				packages: args.packages.length > 0 ? args.packages : undefined
			});
			console.log(`Linked ${linked.join(", ")} into ${appDir}`);
			break;
		}
		case "unlink": {
			if (args.all) {
				const results = unlinkAll({ libDir: args.fromDir ? libDir : undefined });
				if (results.length === 0) {
					console.log("No remembered links to remove.");
					return;
				}
				for (const item of results) {
					console.log(
						item.restored.length > 0
							? `Restored ${item.restored.join(", ")} in ${item.appDir}`
							: `Cleaned link record for ${item.appDir}`
					);
				}
				return;
			}
			const selector = resolveTargetAppArg(
				args,
				"Usage: pkg-link unlink <index | pkg-name | app-dir> [--from <lib-dir>]  or  pkg-link unlink --all"
			);
			const results = unlinkBySelector(selector, {
				libDir: args.fromDir ? libDir : undefined,
				cwd: invocationCwd
			});
			if (results.length === 0) {
				console.log(`Nothing was linked matching "${selector}".`);
				return;
			}
			for (const item of results) {
				console.log(
					item.restored.length > 0
						? `Restored ${item.restored.join(", ")} in ${item.appDir}`
						: `Cleaned link record for ${item.appDir}`
				);
			}
			break;
		}
		case "relink": {
			const results = relinkApps({ libDir: args.all ? undefined : libDir });
			if (results.length === 0) {
				console.log("No remembered apps to relink.");
				return;
			}
			for (const item of results) {
				if (item.error) {
					console.warn(`Skipped ${item.appDir}: ${item.error}`);
				} else {
					console.log(`Linked ${item.linked.join(", ")} into ${item.appDir}`);
				}
			}
			break;
		}
		case "watch": {
			const filterLib = args.fromDir ? libDir : undefined;
			const subcommand = args.positional[0];

			if (subcommand === "stop") {
				const active = readActiveWatchers().filter(
					(watcher) => !filterLib || watcher.libDir === filterLib
				);
				if (active.length === 0) {
					console.log("Watch is not running.");
					return;
				}
				for (const watcher of active) {
					try {
						process.kill(watcher.pid, "SIGTERM");
					} catch {
						// Process already exited.
					}
					unregisterWatcher(watcher.pid, watcher.libDir);
					console.log(`Stopped pkg-link watch (PID ${watcher.pid}, scope: ${watcher.libDir ?? "all"})`);
				}
				return;
			}

			if (subcommand) {
				throw new Error(`Unknown watch subcommand: ${subcommand}. Use "pkg-link watch" or "pkg-link watch stop".`);
			}

			if (!args.foreground) {
				const desiredScope = filterLib ?? null;
				const existing = readActiveWatchers().find(
					(watcher) => watcher.libDir === desiredScope || watcher.libDir === null
				);
				if (existing) {
					console.log(
						`Watch is already running (PID ${existing.pid}, scope: ${existing.libDir ?? "all"}).`
					);
					return;
				}

				const cliPath = fileURLToPath(import.meta.url);
				const childArgs = [cliPath, "watch", "--foreground"];
				if (filterLib) {
					childArgs.push("--from", filterLib);
				}
				if (args.intervalMs !== undefined) {
					childArgs.push("--interval", String(args.intervalMs));
				}

				const logPath = getWatchLogPath();
				mkdirSync(dirname(logPath), { recursive: true });
				const logFd = openSync(logPath, "a");
				try {
					const child = spawn(process.execPath, childArgs, {
						detached: true,
						stdio: ["ignore", logFd, logFd],
						env: process.env
					});
					child.unref();
					console.log(
						`Started pkg-link watch in background (PID ${child.pid}, scope: ${desiredScope ?? "all"}, log: ${logPath})`
					);
				} finally {
					closeSync(logFd);
				}
				return;
			}

			console.log(
				filterLib
					? `[pkg-link] Watching linked apps for ${filterLib}...`
					: "[pkg-link] Watching all remembered links..."
			);
			const handle = watchLinks({
				libDir: filterLib,
				intervalMs: args.intervalMs,
				onRelink: ({ appDir, linked }) => {
					console.log(`[pkg-link] Relinked ${linked.join(", ")} into ${appDir}`);
				},
				onError: ({ appDir, error }) => {
					console.warn(`[pkg-link] Failed to relink ${appDir}: ${error}`);
				}
			});
			const shutdown = () => {
				handle.stop();
				process.exit(0);
			};
			process.on("SIGINT", shutdown);
			process.on("SIGTERM", shutdown);
			break;
		}
		case "status": {
			const filterLib = args.all ? undefined : (args.fromDir ? libDir : undefined);
			const watchers = readActiveWatchers();
			if (watchers.length === 0) {
				console.log("Watch: not running");
			} else {
				for (const watcher of watchers) {
					console.log(
						`Watch: running (PID ${watcher.pid}, scope: ${watcher.libDir ?? "all"})`
					);
				}
			}

			const state = readLinkState();
			const records = filterLib
				? state.links.filter((record) => resolve(record.libDir) === filterLib)
				: state.links;
			if (records.length === 0) {
				console.log("Links: none");
				return;
			}

			const statuses = inspectLinks({ libDir: filterLib });
			const statusMap = new Map<string, string>();
			for (const item of statuses) {
				statusMap.set(`${item.libDir}\0${item.appDir}\0${item.packageName}`, item.status);
			}

			const aliasesByPath = new Map<string, string>();
			for (const [name, dir] of Object.entries(state.aliases ?? {})) {
				aliasesByPath.set(resolve(dir), name);
			}
			const formatDir = (dir: string) => {
				const alias = aliasesByPath.get(resolve(dir));
				return alias ? `${alias} (${dir})` : dir;
			};

			console.log("Links:");
			for (let i = 0; i < records.length; i++) {
				const record = records[i]!;
				const pkgLabels = record.packages
					.map((pkg) => {
						const st = statusMap.get(`${record.libDir}\0${record.appDir}\0${pkg}`) ?? "missing";
						return `[${st}] ${pkg}`;
					})
					.join(", ");
				console.log(`  ${i + 1}. ${pkgLabels}`);
				console.log(`     from: ${formatDir(record.libDir)}`);
				console.log(`     to:   ${formatDir(record.appDir)}`);
			}
			break;
		}
		default:
			throw new Error(`Unknown command: ${args.command}. Run "pkg-link --help" for usage.`);
	}
}

try {
	run();
} catch (error) {
	console.error(error instanceof Error ? error.message : String(error));
	process.exitCode = 1;
}
