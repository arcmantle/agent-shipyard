import { spawnSync } from "node:child_process";
import { readFileSync } from "node:fs";
import path from "node:path";
import { validateSliceFile, type StorageClaim } from "../src/coverage.ts";

const netRoot = path.resolve(import.meta.dir, "../..");
const here = import.meta.dir;
const authenticated = process.argv.includes("--authenticated");
const apiUrl = (process.argv.slice(2).find((argument) => !argument.startsWith("--")) ?? process.env.AGENT_LOGBOOK_API_URL)?.replace(/\/+$/, "");
if (!apiUrl) {
	console.error("usage: bun tools/storage-driver-contract/run.ts <api-url> [--authenticated]");
	console.error("  without the option: a Local API host with a fresh database; with it: the authenticated test host (tests/AgentLogbook.Api.TestHost)");
	process.exit(2);
}

// The TypeScript checkout with built packages. AGENT_LOGBOOK_TS_ROOT points to another checkout (for example a worktree without a build).
const tsRoot = path.resolve(process.env.AGENT_LOGBOOK_TS_ROOT ?? path.join(netRoot, "../logbook"));
const contractSource = readFileSync(path.join(tsRoot, "packages/core/src/features/storage-driver/storage-driver-contract.ts"), "utf8");
// The claimed slices of contract/slices.json select what applies: whole groups, or the listed tests of a group. A claim runs on the Local API host
// or on the authenticated test host: its `authenticated` tests run on the test host only.
const claims = validateSliceFile(JSON.parse(readFileSync(path.join(netRoot, "contract/slices.json"), "utf8"))).slices.filter((slice) => slice.claimed).flatMap((slice) => slice.storage);
const authenticatedTitles = (claim: StorageClaim) => (Array.isArray(claim.authenticated) ? claim.authenticated : []);
const missing = claims.flatMap((claim) => [...(claim.tests === "all" ? [] : claim.tests), ...authenticatedTitles(claim)]).filter((title) => !contractSource.includes(`it(${JSON.stringify(title)}`));
if (missing.length > 0) {
	console.error(`these tests are not in the storage-driver contract any more:\n${missing.join("\n")}`);
	process.exit(2);
}

const escape = (title: string) => title.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
const groupStart = (group: string) => `storage-driver seam: ${escape(group)} \\(`;
const patterns = claims.flatMap((claim): string[] => {
	const onTestHost = authenticatedTitles(claim);
	if (authenticated) {
		if (claim.authenticated === "all") return [groupStart(claim.group)];
		return onTestHost.length > 0 ? [`${groupStart(claim.group)}.*(?:${onTestHost.map(escape).join("|")})$`] : [];
	}
	if (claim.authenticated === "all") return [];
	if (claim.tests === "all") return [onTestHost.length > 0 ? `${groupStart(claim.group)}(?!.*(?:${onTestHost.map(escape).join("|")})$)` : groupStart(claim.group)];
	const titles = claim.tests.filter((title) => !onTestHost.includes(title));
	return titles.length > 0 ? [`(${titles.map(escape).join("|")})$`] : [];
});
if (patterns.length === 0) {
	console.error("no claimed storage-driver test applies to this host");
	process.exit(2);
}
const result = spawnSync(
	"pnpm",
	["--dir", tsRoot, "exec", "vitest", "run", "--config", path.join(here, "vitest.config.mjs"), "--root", here, "-t", patterns.join("|"), "--reporter", "verbose"],
	{ stdio: "inherit", env: { ...process.env, AGENT_LOGBOOK_API_URL: apiUrl, AGENT_LOGBOOK_API_AUTHENTICATED: authenticated ? "1" : "" } }
);
process.exit(result.status ?? 1);
