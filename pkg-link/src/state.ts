import { existsSync, mkdirSync, readFileSync, statSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";

export type LinkKind = "npm" | "dotnet";

export interface LinkRecord {
	libDir: string;
	appDir: string;
	packages: string[];
	kind?: LinkKind;
}

export interface LinkStateFile {
	version: 1;
	links: LinkRecord[];
	aliases?: Record<string, string>;
}

export interface WatchProcessInfo {
	pid: number;
	libDir: string | null;
	startedAt: string;
}

export function getWatchStatePath(statePath = getDefaultStatePath()): string {
	return join(dirname(statePath), "watch.json");
}

export function getWatchLogPath(statePath = getDefaultStatePath()): string {
	return join(dirname(statePath), "watch.log");
}

function isPidAlive(pid: number): boolean {
	if (!Number.isInteger(pid) || pid <= 0) {
		return false;
	}
	try {
		process.kill(pid, 0);
		return true;
	} catch (error) {
		return (error as NodeJS.ErrnoException).code === "EPERM";
	}
}

export function readActiveWatchers(statePath = getDefaultStatePath()): WatchProcessInfo[] {
	const watchPath = getWatchStatePath(statePath);
	if (!existsSync(watchPath)) {
		return [];
	}
	try {
		const parsed = JSON.parse(readFileSync(watchPath, "utf8")) as unknown;
		if (!Array.isArray(parsed)) {
			return [];
		}
		const valid = parsed.filter(
			(item): item is WatchProcessInfo =>
				Boolean(item) &&
				typeof (item as WatchProcessInfo).pid === "number" &&
				((item as WatchProcessInfo).libDir === null || typeof (item as WatchProcessInfo).libDir === "string") &&
				typeof (item as WatchProcessInfo).startedAt === "string"
		);
		const alive = valid.filter((item) => isPidAlive(item.pid));
		if (alive.length !== valid.length) {
			writeFileSync(watchPath, `${JSON.stringify(alive, null, "\t")}\n`, "utf8");
		}
		return alive;
	} catch {
		return [];
	}
}

export function registerWatcher(info: WatchProcessInfo, statePath = getDefaultStatePath()): void {
	const watchPath = getWatchStatePath(statePath);
	const existing = readActiveWatchers(statePath).filter(
		(entry) => entry.pid !== info.pid || entry.libDir !== info.libDir
	);
	existing.push(info);
	mkdirSync(dirname(watchPath), { recursive: true });
	writeFileSync(watchPath, `${JSON.stringify(existing, null, "\t")}\n`, "utf8");
}

export function unregisterWatcher(
	pid: number,
	libDir: string | null,
	statePath = getDefaultStatePath()
): void {
	const watchPath = getWatchStatePath(statePath);
	if (!existsSync(watchPath)) {
		return;
	}
	const remaining = readActiveWatchers(statePath).filter(
		(entry) => !(entry.pid === pid && entry.libDir === libDir)
	);
	writeFileSync(watchPath, `${JSON.stringify(remaining, null, "\t")}\n`, "utf8");
}

export function getDefaultStatePath(): string {
	const override = process.env["PKG_LINK_STATE"];
	if (override && override.trim().length > 0) {
		return resolve(override.trim());
	}
	const configHome = process.env["XDG_CONFIG_HOME"] || join(homedir(), ".config");
	return join(configHome, "pkg-link", "links.json");
}

export function readLinkState(statePath = getDefaultStatePath()): LinkStateFile {
	if (!existsSync(statePath)) {
		return { version: 1, links: [], aliases: {} };
	}
	try {
		const parsed = JSON.parse(readFileSync(statePath, "utf8")) as Partial<LinkStateFile>;
		if (parsed && Array.isArray(parsed.links)) {
			const aliases: Record<string, string> = {};
			if (parsed.aliases && typeof parsed.aliases === "object" && !Array.isArray(parsed.aliases)) {
				for (const [key, value] of Object.entries(parsed.aliases)) {
					if (typeof key === "string" && typeof value === "string") {
						aliases[key] = value;
					}
				}
			}
			return {
				version: 1,
				links: parsed.links.filter(
					(entry): entry is LinkRecord =>
						Boolean(entry) &&
						typeof entry.libDir === "string" &&
						typeof entry.appDir === "string" &&
						Array.isArray(entry.packages)
				),
				aliases
			};
		}
	} catch {
		// Treat corrupt state as empty.
	}
	return { version: 1, links: [], aliases: {} };
}

export function writeLinkState(state: LinkStateFile, statePath = getDefaultStatePath()): void {
	mkdirSync(dirname(statePath), { recursive: true });
	const normalized: LinkStateFile = {
		version: 1,
		links: state.links,
		...(state.aliases && Object.keys(state.aliases).length > 0 ? { aliases: state.aliases } : {})
	};
	writeFileSync(statePath, `${JSON.stringify(normalized, null, "\t")}\n`, "utf8");
}

export function upsertLinkRecord(
	record: LinkRecord,
	statePath = getDefaultStatePath()
): void {
	const state = readLinkState(statePath);
	const libDir = resolve(record.libDir);
	const appDir = resolve(record.appDir);
	const filtered = state.links.filter(
		(entry) => resolve(entry.libDir) !== libDir || resolve(entry.appDir) !== appDir
	);
	filtered.push({
		libDir,
		appDir,
		packages: [...new Set(record.packages)].sort(),
		...(record.kind ? { kind: record.kind } : {})
	});
	writeLinkState({ version: 1, links: filtered, aliases: state.aliases }, statePath);
}

export function removeLinkRecord(
	libDir: string,
	appDir: string,
	statePath = getDefaultStatePath()
): void {
	const state = readLinkState(statePath);
	const resolvedLib = resolve(libDir);
	const resolvedApp = resolve(appDir);
	const filtered = state.links.filter(
		(entry) => resolve(entry.libDir) !== resolvedLib || resolve(entry.appDir) !== resolvedApp
	);
	if (filtered.length !== state.links.length) {
		writeLinkState({ version: 1, links: filtered, aliases: state.aliases }, statePath);
	}
}

const VALID_ALIAS_REGEX = /^[A-Za-z0-9][A-Za-z0-9._-]*$/;

export function registerAlias(
	name: string,
	targetDir: string,
	statePath = getDefaultStatePath()
): string {
	const trimmed = name.trim();
	if (!VALID_ALIAS_REGEX.test(trimmed)) {
		throw new Error(
			`Invalid alias name "${name}". Use letters, numbers, '.', '_', or '-' starting with a letter or number.`
		);
	}
	const resolvedTarget = resolve(targetDir);
	if (!existsSync(resolvedTarget) || !statSync(resolvedTarget).isDirectory()) {
		throw new Error(`Directory does not exist: ${resolvedTarget}`);
	}
	const state = readLinkState(statePath);
	const aliases = { ...(state.aliases ?? {}), [trimmed]: resolvedTarget };
	writeLinkState({ version: 1, links: state.links, aliases }, statePath);
	return resolvedTarget;
}

export function unregisterAlias(name: string, statePath = getDefaultStatePath()): boolean {
	const state = readLinkState(statePath);
	const aliases = { ...(state.aliases ?? {}) };
	if (!(name in aliases)) {
		return false;
	}
	delete aliases[name];
	writeLinkState({ version: 1, links: state.links, aliases }, statePath);
	return true;
}

export function listAliases(statePath = getDefaultStatePath()): Record<string, string> {
	return { ...(readLinkState(statePath).aliases ?? {}) };
}

export function resolveAliasOrPath(
	input: string,
	cwd = process.cwd(),
	statePath = getDefaultStatePath()
): string {
	const aliases = readLinkState(statePath).aliases ?? {};
	if (Object.prototype.hasOwnProperty.call(aliases, input)) {
		return aliases[input]!;
	}
	return resolve(cwd, input);
}
