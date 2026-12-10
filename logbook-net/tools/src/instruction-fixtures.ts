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

const hash = (text: string) => createHash("sha256").update(text).digest("hex");

/** Installs the fixture releases with the rules of `installInstructionBundle` of the TypeScript host (items by key, the hash of their JSON text). */
export async function installFixturesWithSql(database: { unsafe(sql: string, values?: unknown[]): PromiseLike<unknown> }): Promise<void> {
	for (const bundle of loadInstructionFixtures()) {
		const items = [...bundle.items].sort((first, second) => (first.key < second.key ? -1 : first.key > second.key ? 1 : 0)).map((item) => ({ key: item.key, kind: item.kind, body: item.body }));
		await database.unsafe("INSERT INTO instruction_bundles (version, content_hash) VALUES ($1, $2) ON CONFLICT DO NOTHING", [bundle.version, hash(JSON.stringify(items))]);
		for (const item of items) {
			await database.unsafe(
				"INSERT INTO instruction_defaults (version, item_key, kind, body, revision, content_hash) VALUES ($1, $2, $3, $4, 1, $5) ON CONFLICT DO NOTHING",
				[bundle.version, item.key, item.kind, item.body, hash(item.body)]
			);
		}
	}
}
