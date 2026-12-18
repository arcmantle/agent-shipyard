// Installs the developer shim: a small `alog` command that runs the launcher of this checkout.
// The launcher builds the tool again when a source file changed, so `alog` always runs the current code.
//   bun tools/install-dev-shim.ts [folder]   folder: where the shim goes. Default: ~/.dotnet/tools (the .NET tool folder).
// macOS and Linux: `alog` runs dev-agent-logbook.sh. Windows: `alog.cmd` runs dev-alog.ts with Bun.
// It replaces an earlier shim of this tool. It stops and changes nothing when the file is a different program.
import { chmodSync, existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";

function unquotePathEntry(entry: string): string {
	return entry.trim().replace(/^"(.*)"$/, "$1");
}

function normalizePathEntry(entry: string, platform: NodeJS.Platform): string {
	const cleaned = unquotePathEntry(entry);
	if (platform === "win32") {
		return path.win32.resolve(cleaned).toLowerCase();
	}

	return path.posix.resolve(cleaned);
}

export function isFolderOnPath(folder: string, pathEnv: string | undefined, platform: NodeJS.Platform = process.platform): boolean {
	if (!pathEnv) {
		return false;
	}

	const delimiter = platform === "win32" ? ";" : ":";
	const target = normalizePathEntry(folder, platform);
	return pathEnv
		.split(delimiter)
		.map(unquotePathEntry)
		.filter((entry) => entry.length > 0)
		.some((entry) => normalizePathEntry(entry, platform) === target);
}

if (import.meta.main) {
	const tools = import.meta.dir;
	const windows = process.platform === "win32";
	const folder = path.resolve(process.argv[2] ?? path.join(os.homedir(), ".dotnet", "tools"));
	const shim = path.join(folder, windows ? "alog.cmd" : "alog");
	const launcher = windows ? path.join(tools, "dev-alog.ts") : path.join(tools, "dev-agent-logbook.sh");
	const marker = windows ? "dev-alog.ts" : "dev-agent-logbook.sh";

	if (existsSync(shim) && !readFileSync(shim, "utf8").includes(marker)) {
		console.error(`${shim} exists and is not a developer shim. Remove it first, or choose another folder.`);
		process.exit(1);
	}

	mkdirSync(folder, { recursive: true });
	writeFileSync(shim, windows ? `@echo off\r\n"${process.execPath}" "${launcher}" %*\r\n` : `#!/bin/sh\nexec "${launcher}" "$@"\n`);
	if (!windows) {
		chmodSync(shim, 0o755);
	}

	console.log(`Installed ${shim} -> ${launcher}`);
	if (!isFolderOnPath(folder, process.env.PATH, process.platform)) {
		console.error(`Note: ${folder} is not on your PATH. Add it to run 'alog' from any folder.`);
	}
}
