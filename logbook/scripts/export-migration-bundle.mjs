#!/usr/bin/env node
// Writes the migration bundle of a local SQLite database to a JSON file. `agent-logbook import-legacy <file>` imports that file
// into the .NET tool. The script works on a temporary copy of the database, because opening a database with the old store can
// upgrade its schema and write backup files next to it. The original file is only read.
//
// Usage: node scripts/export-migration-bundle.mjs <database> <bundle-file>
// Build first (pnpm build), because the script reads the built packages.
import { copyFileSync, existsSync, mkdtempSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const [databaseArgument, outputArgument] = process.argv.slice(2);
if (!databaseArgument || !outputArgument) {
	console.error("Usage: node scripts/export-migration-bundle.mjs <database> <bundle-file>");
	process.exit(2);
}

const databasePath = path.resolve(databaseArgument);
const outputPath = path.resolve(outputArgument);
if (!existsSync(databasePath)) {
	console.error(`The database ${databasePath} does not exist.`);
	process.exit(2);
}

const packages = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "packages");
const { openSqliteStore, querySqlite } = await import(pathToFileURL(path.join(packages, "api-local", "dist", "index.js")).href);
const { encodeMigrationBundle } = await import(pathToFileURL(path.join(packages, "core", "dist", "index.js")).href);

const scratch = mkdtempSync(path.join(tmpdir(), "logbook-export-"));
try {
	const copy = path.join(scratch, "copy.db");
	for (const suffix of ["", "-wal", "-shm"]) {
		if (existsSync(databasePath + suffix)) {
			copyFileSync(databasePath + suffix, copy + suffix);
		}
	}

	// The bundle holds the whole tenant. The store only needs one project to open when the tenant has several.
	const [project] = querySqlite(copy, "SELECT id FROM entities WHERE kind = 'project' AND tombstone = 0 ORDER BY id LIMIT 1");
	const { store } = await openSqliteStore(copy, { currentWorkingDirectory: scratch, projectIdentity: project?.id });
	const bundle = await store.exportMigrationBundle();
	const counts = await store.countMigrationRecords();
	writeFileSync(outputPath, JSON.stringify(encodeMigrationBundle(bundle)));
	console.log(`Wrote ${outputPath} (${(statSync(outputPath).size / 1024 / 1024).toFixed(1)} MB).`);
	console.log(JSON.stringify(counts));
	await store.close?.();
} finally {
	rmSync(scratch, { recursive: true, force: true });
}
process.exit(0);
