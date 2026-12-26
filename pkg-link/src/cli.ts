#!/usr/bin/env node
import { resolve } from "node:path";
import { inspectLinks, linkApp, relinkApps, unlinkAll, unlinkApp } from "./linker.js";
import { watchLinks } from "./watch.js";

const HELP_TEXT = `pkg-link — Link local npm packages into consuming apps without Git diffs.

Usage:
  pkg-link link <app-dir> [--from <lib-dir>] [--pkg <name>...]
  pkg-link unlink <app-dir> [--from <lib-dir>]
  pkg-link unlink --all [--from <lib-dir>]
  pkg-link relink [--from <lib-dir>] [--all]
  pkg-link watch [--from <lib-dir>] [--interval <ms>]
  pkg-link status [--from <lib-dir>] [--all]

Options:
  --from <dir>       Library directory (defaults to current working directory)
  --pkg <name>       Specific package name to link (repeatable)
  --interval <ms>    Poll interval for watch mode (default: 1500)
  --all              Apply to all remembered libraries
  -h, --help         Show this help message
`;

interface ParsedArgs {
	command: string | undefined;
	positional: string[];
	fromDir?: string;
	intervalMs?: number;
	packages: string[];
	all: boolean;
	help: boolean;
}

function parseArgs(argv: string[]): ParsedArgs {
	const parsed: ParsedArgs = {
		command: undefined,
		positional: [],
		packages: [],
		all: false,
		help: false
	};

	for (let i = 0; i < argv.length; i++) {
		const arg = argv[i]!;
		if (arg === "-h" || arg === "--help") {
			parsed.help = true;
		} else if (arg === "--all") {
			parsed.all = true;
		} else if (arg === "--from") {
			const next = argv[++i];
			if (!next) {
				throw new Error("Missing value for --from.");
			}
			parsed.fromDir = next;
		} else if (arg === "--pkg") {
			const next = argv[++i];
			if (!next) {
				throw new Error("Missing value for --pkg.");
			}
			parsed.packages.push(next);
		} else if (arg === "--interval") {
			const next = argv[++i];
			const value = next ? Number(next) : Number.NaN;
			if (!Number.isFinite(value) || value < 100) {
				throw new Error("Invalid value for --interval (must be >= 100 ms).");
			}
			parsed.intervalMs = value;
		} else if (arg.startsWith("-")) {
			throw new Error(`Unknown option: ${arg}`);
		} else if (!parsed.command) {
			parsed.command = arg;
		} else {
			parsed.positional.push(arg);
		}
	}

	return parsed;
}

function run(): void {
	const args = parseArgs(process.argv.slice(2));
	if (args.help || !args.command) {
		console.log(HELP_TEXT);
		return;
	}

	const invocationCwd = process.env["INIT_CWD"] || process.cwd();
	const libDir = resolve(invocationCwd, args.fromDir ?? ".");

	switch (args.command) {
		case "link": {
			const targetArg = args.positional[0];
			if (!targetArg) {
				throw new Error("Usage: pkg-link link <app-dir> [--from <lib-dir>] [--pkg <name>...]");
			}
			const appDir = resolve(invocationCwd, targetArg);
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
			const targetArg = args.positional[0];
			if (!targetArg) {
				throw new Error("Usage: pkg-link unlink <app-dir> [--from <lib-dir>]  or  pkg-link unlink --all");
			}
			const appDir = resolve(invocationCwd, targetArg);
			const restored = unlinkApp(libDir, appDir);
			console.log(
				restored.length > 0
					? `Restored ${restored.join(", ")} in ${appDir}`
					: `Nothing was linked in ${appDir}`
			);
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
			console.log(
				filterLib
					? `Watching linked apps for ${filterLib} (Ctrl+C to stop)...`
					: "Watching all remembered links (Ctrl+C to stop)..."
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
			const statuses = inspectLinks({ libDir: args.all ? undefined : (args.fromDir ? libDir : undefined) });
			if (statuses.length === 0) {
				console.log("No active links recorded.");
				return;
			}
			for (const item of statuses) {
				console.log(`[${item.status}] ${item.packageName}  (${item.libDir} -> ${item.appDir})`);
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
