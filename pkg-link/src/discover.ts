import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import { join, resolve } from "node:path";

export interface PackageManifest {
	name?: string;
	private?: boolean;
	dependencies?: Record<string, string>;
	devDependencies?: Record<string, string>;
	peerDependencies?: Record<string, string>;
	workspaces?: string[] | { packages?: string[] };
}

export function readJsonFile<T>(filePath: string): T {
	return JSON.parse(readFileSync(filePath, "utf8")) as T;
}

function parsePnpmWorkspacePatterns(yamlText: string): string[] {
	const patterns: string[] = [];
	const lines = yamlText.split(/\r?\n/);
	let inPackages = false;

	for (const rawLine of lines) {
		const withoutComment = rawLine.replace(/#.*$/, "");
		const trimmed = withoutComment.trim();
		if (!trimmed) {
			continue;
		}
		if (!inPackages) {
			if (/^packages\s*:/.test(trimmed)) {
				inPackages = true;
			}
			continue;
		}
		if (!rawLine.startsWith(" ") && !rawLine.startsWith("\t") && !trimmed.startsWith("-")) {
			break;
		}
		const match = /^-\s*(.+)$/.exec(trimmed);
		if (match) {
			const value = match[1]!.trim().replace(/^["']|["']$/g, "");
			if (value) {
				patterns.push(value);
			}
		}
	}

	return patterns;
}

function expandPattern(rootDir: string, pattern: string): string[] {
	const normalized = pattern.replace(/^\.\//, "").replace(/\/+$/, "");
	if (!normalized) {
		return [];
	}

	const segments = normalized.split("/");
	let candidates = [rootDir];

	for (const segment of segments) {
		const next: string[] = [];
		for (const current of candidates) {
			if (segment === "*") {
				if (!existsSync(current)) {
					continue;
				}
				for (const entry of readdirSync(current, { withFileTypes: true })) {
					if (entry.isDirectory() && !entry.name.startsWith(".") && entry.name !== "node_modules") {
						next.push(join(current, entry.name));
					}
				}
			} else if (segment === "**") {
				const walk = (dir: string) => {
					next.push(dir);
					if (!existsSync(dir)) {
						return;
					}
					for (const entry of readdirSync(dir, { withFileTypes: true })) {
						if (entry.isDirectory() && !entry.name.startsWith(".") && entry.name !== "node_modules") {
							walk(join(dir, entry.name));
						}
					}
				};
				walk(current);
			} else {
				const target = join(current, segment);
				if (existsSync(target) && statSync(target).isDirectory()) {
					next.push(target);
				}
			}
		}
		candidates = next;
	}

	return candidates;
}

function getWorkspacePatterns(libDir: string): string[] | null {
	const pnpmWorkspacePath = join(libDir, "pnpm-workspace.yaml");
	if (existsSync(pnpmWorkspacePath)) {
		const patterns = parsePnpmWorkspacePatterns(readFileSync(pnpmWorkspacePath, "utf8"));
		if (patterns.length > 0) {
			return patterns;
		}
	}

	const rootManifestPath = join(libDir, "package.json");
	if (existsSync(rootManifestPath)) {
		const manifest = readJsonFile<PackageManifest>(rootManifestPath);
		if (Array.isArray(manifest.workspaces)) {
			return manifest.workspaces;
		}
		if (manifest.workspaces && Array.isArray(manifest.workspaces.packages)) {
			return manifest.workspaces.packages;
		}
	}

	return null;
}

/**
 * Discovers publishable (non-private) npm packages in `libDir`.
 * Supports both pnpm/npm workspaces and single-package repositories.
 */
export function discoverLibraryPackages(libDir: string): Map<string, string> {
	const resolvedRoot = resolve(libDir);
	const packages = new Map<string, string>();
	const patterns = getWorkspacePatterns(resolvedRoot);

	if (patterns) {
		const included = new Set<string>();
		const excluded = new Set<string>();

		for (const pattern of patterns) {
			if (pattern.startsWith("!")) {
				for (const dir of expandPattern(resolvedRoot, pattern.slice(1))) {
					excluded.add(resolve(dir));
				}
			} else {
				for (const dir of expandPattern(resolvedRoot, pattern)) {
					included.add(resolve(dir));
				}
			}
		}

		for (const dir of included) {
			if (excluded.has(dir)) {
				continue;
			}
			const manifestPath = join(dir, "package.json");
			if (!existsSync(manifestPath)) {
				continue;
			}
			const manifest = readJsonFile<PackageManifest>(manifestPath);
			if (manifest.name && !manifest.private) {
				packages.set(manifest.name, dir);
			}
		}
	}

	if (packages.size === 0) {
		const rootManifestPath = join(resolvedRoot, "package.json");
		if (existsSync(rootManifestPath)) {
			const manifest = readJsonFile<PackageManifest>(rootManifestPath);
			if (manifest.name && !manifest.private) {
				packages.set(manifest.name, resolvedRoot);
			}
		}
	}

	if (packages.size === 0) {
		throw new Error(`No publishable (non-private) packages found in ${resolvedRoot}.`);
	}

	return packages;
}
