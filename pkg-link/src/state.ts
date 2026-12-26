import { existsSync, mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, join, resolve } from "node:path";

export interface LinkRecord {
	libDir: string;
	appDir: string;
	packages: string[];
}

export interface LinkStateFile {
	version: 1;
	links: LinkRecord[];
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
		return { version: 1, links: [] };
	}
	try {
		const parsed = JSON.parse(readFileSync(statePath, "utf8")) as Partial<LinkStateFile>;
		if (parsed && Array.isArray(parsed.links)) {
			return {
				version: 1,
				links: parsed.links.filter(
					(entry): entry is LinkRecord =>
						Boolean(entry) &&
						typeof entry.libDir === "string" &&
						typeof entry.appDir === "string" &&
						Array.isArray(entry.packages)
				)
			};
		}
	} catch {
		// Treat corrupt state as empty.
	}
	return { version: 1, links: [] };
}

export function writeLinkState(state: LinkStateFile, statePath = getDefaultStatePath()): void {
	mkdirSync(dirname(statePath), { recursive: true });
	writeFileSync(statePath, `${JSON.stringify(state, null, "\t")}\n`, "utf8");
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
		packages: [...new Set(record.packages)].sort()
	});
	writeLinkState({ version: 1, links: filtered }, statePath);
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
		writeLinkState({ version: 1, links: filtered }, statePath);
	}
}
