// The instruction defaults that the parity cases read. Both implementations install the same fixture releases, so a case compares the
// instruction reads of the TypeScript host and the .NET host over the same defaults, whatever the text of the shipped instructions is.
import { createHash } from "node:crypto";
import { readdirSync, readFileSync } from "node:fs";
import path from "node:path";

export type FixtureBundle = { version: string; items: { key: string; kind: string; body: string }[] };

/** The release tables hold no tenant data and are installed once, so a check that empties the tables between cases keeps them. */
export const FIXTURE_TABLES = ["instruction_bundles", "instruction_defaults"];

export const fixtureFolder = path.resolve(import.meta.dir, "../../contract/instruction-fixtures");

export function loadInstructionFixtures(folder = fixtureFolder): FixtureBundle[] {
	return readdirSync(folder)
		.filter((file) => file.endsWith(".json"))
		.sort()
		.map((file) => JSON.parse(readFileSync(path.join(folder, file), "utf8")) as FixtureBundle);
}

/**
 * The fixture release that the instruction CLI and MCP cases read. Both implementations are made to ask for it, so a case compares the same defaults:
 * the TypeScript MCP bundle is built for it (legacy-mcp.ts), the TypeScript CLI gets the same items under its own release name (legacy.ts), and the
 * recorder rewrites the `version` that the .NET tool sends to this release (recorder.ts). All of this is test-only.
 */
export const CLI_FIXTURE_RELEASE = "2.0.0";

export function fixtureBundle(version: string): FixtureBundle {
	const bundle = loadInstructionFixtures().find((item) => item.version === version);
	if (!bundle) throw new Error(`no instruction fixture for release ${version}`);
	return bundle;
}

const hash = (text: string) => createHash("sha256").update(text).digest("hex");

type SqlDatabase = { unsafe(sql: string, values?: unknown[]): PromiseLike<unknown> };

/** Installs the fixture releases with the rules of `installInstructionBundle` of the TypeScript host (items by key, the hash of their JSON text). */
export async function installFixturesWithSql(database: SqlDatabase): Promise<void> {
	for (const bundle of loadInstructionFixtures()) await installBundleWithSql(database, bundle);
}

/**
 * Makes the release `release` of a database hold the items of the fixture release, in place of the defaults that the host imported for it. The .NET site
 * routes read the release of the host (its tool version), so a site case reads the fixture items through this. Test-only: it replaces release rows that only the parity database holds.
 */
export async function replaceReleaseWithFixture(database: SqlDatabase, release: string, fixtureRelease = CLI_FIXTURE_RELEASE): Promise<void> {
	await database.unsafe("DELETE FROM instruction_defaults WHERE version = $1", [release]);
	await database.unsafe("DELETE FROM instruction_bundles WHERE version = $1", [release]);
	await installBundleWithSql(database, { ...fixtureBundle(fixtureRelease), version: release });
}

async function installBundleWithSql(database: SqlDatabase, bundle: FixtureBundle): Promise<void> {
	const items = [...bundle.items].sort((first, second) => (first.key < second.key ? -1 : first.key > second.key ? 1 : 0)).map((item) => ({ key: item.key, kind: item.kind, body: item.body }));
	await database.unsafe("INSERT INTO instruction_bundles (version, content_hash) VALUES ($1, $2) ON CONFLICT DO NOTHING", [bundle.version, hash(JSON.stringify(items))]);
	for (const item of items) {
		await database.unsafe(
			"INSERT INTO instruction_defaults (version, item_key, kind, body, revision, content_hash) VALUES ($1, $2, $3, $4, 1, $5) ON CONFLICT DO NOTHING",
			[bundle.version, item.key, item.kind, item.body, hash(item.body)]
		);
	}
}
