// Compares a candidate (.NET) implementation with the recorded TypeScript results.
// Usage (from logbook-net/tools):
//   bun src/parity.ts check [options] [case-id-glob ...]   candidate against the golden files; does not need the TypeScript implementation
//   bun src/parity.ts diff  [options] [case-id-glob ...]   candidate against a live TypeScript run (opt-in: needs AGENT_LOGBOOK_TS_PARITY=1)
// Options:
//   --candidate-cli <command>   command that starts the candidate CLI: a JSON array (safe for paths with spaces) or words split on spaces
//   --candidate-url <url>       base URL of the candidate API host; needed for rpc cases
//   --candidate-token <token>   bearer token for the candidate API host; omit it for no-auth mode
//   --candidate-tenant <id>     one tenant shared by all cases (data can carry over between cases); default is a new tenant for each case
//   --rules <file>              intended differences; default contract/intended-differences.json
//   --fail-on-unused            fail when an intended-difference rule changed no case
//   --update                    (check only) write the candidate answers as the new golden files; also remove golden files that have no case at all
//   --contract <dir>            contract folder (cases, golden, intended-differences.json); default logbook-net/contract
import { randomUUID } from "node:crypto";
import { existsSync, mkdirSync, readdirSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { userInfo } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { loadCases, type Case } from "./cases.ts";
import { filterMatch, formatReport, loadRules, readGolden, runParity } from "./differ.ts";
import { netInstructionRelease, netSiteInstructionRelease } from "./release-proxy.ts";
import { recordCli, recordMcp, recordRpc, RecordingError, type Observation } from "./recorder.ts";

const here = path.dirname(fileURLToPath(import.meta.url));
const netRoot = path.resolve(here, "../..");

const args = process.argv.slice(2);
const mode = args[0];
if (mode !== "check" && mode !== "diff") {
	console.error("usage: bun src/parity.ts <check|diff> [options] [case-id-glob ...]");
	process.exit(2);
}
const VALUE_OPTIONS = ["candidate-cli", "candidate-url", "candidate-token", "candidate-tenant", "rules", "contract"];
const options: Record<string, string> = {};
const globs: string[] = [];
let failOnUnused = false;
let update = false;
for (let index = 1; index < args.length; index++) {
	const arg = args[index];
	if (arg === "--fail-on-unused") failOnUnused = true;
	else if (arg === "--update") update = true;
	else if (arg.startsWith("--")) {
		const name = arg.slice(2);
		if (!VALUE_OPTIONS.includes(name)) {
			console.error(`unknown option ${arg}`);
			process.exit(2);
		}
		const value = args[++index];
		if (!value) {
			console.error(`option ${arg} needs a value`);
			process.exit(2);
		}
		options[name] = value;
	}
	else globs.push(arg);
}

if (update && mode !== "check") {
	console.error("--update works with check only");
	process.exit(2);
}
if (mode === "diff" && process.env.AGENT_LOGBOOK_TS_PARITY !== "1") {
	console.error("diff runs the TypeScript implementation, which is opt-in: set AGENT_LOGBOOK_TS_PARITY=1");
	process.exit(2);
}
const contractRoot = path.resolve(options.contract ?? path.join(netRoot, "contract"));
const goldenRoot = path.join(contractRoot, "golden");

const allCases = loadCases(path.join(contractRoot, "cases"));
const cases = allCases.filter((testCase) => globs.length === 0 || globs.some((glob) => filterMatch(glob, testCase.id)));
if (cases.length === 0) {
	console.error("no cases match");
	process.exit(2);
}
const rules = loadRules(path.resolve(options.rules ?? path.join(contractRoot, "intended-differences.json")));

const cliText = options["candidate-cli"];
const candidateCommand = cliText ? (cliText.trim().startsWith("[") ? (JSON.parse(cliText) as string[]) : cliText.trim().split(/\s+/)) : undefined;
const candidateUrl = options["candidate-url"];
const token = options["candidate-token"] ?? "";
// A host in no-auth mode has one tenant, and a request for another tenant ID is refused by tenant administration: use its tenant.
const noAuthTenant = candidateUrl
	? await fetch(`${candidateUrl}/.well-known/agent-logbook`).then((response) => response.json() as Promise<{ auth?: { provider?: string; tenant?: string } }>).then((body) => (body.auth?.provider === "none" ? body.auth.tenant : undefined)).catch(() => undefined)
	: undefined;
const candidateRelease = candidateCommand ? netInstructionRelease(candidateCommand) : undefined;
const candidateSiteRelease = candidateCommand ? netSiteInstructionRelease(candidateCommand, process.env.AGENT_LOGBOOK_LOCAL_PG_URL) : undefined;
const candidate = (testCase: Case): Promise<Observation> => {
	if (testCase.surface === "cli" || testCase.surface === "mcp") {
		if (!candidateCommand) throw new RecordingError("no --candidate-cli given");
		return testCase.surface === "cli" ? recordCli({ command: candidateCommand, savedLoginFormat: "net", instructionRelease: candidateRelease }, testCase) : recordMcp({ command: candidateCommand, instructionRelease: candidateRelease }, testCase);
	}
	if (!candidateUrl) throw new RecordingError("no --candidate-url given");
	return recordRpc({ url: candidateUrl, issueToken: async () => token, newTenantId: () => options["candidate-tenant"] ?? noAuthTenant ?? `parity-${randomUUID()}`, projectIdentityHeader: "x-agent-logbook-project-identity", actorSubject: userInfo().username, candidate: true, instructionRelease: candidateSiteRelease }, testCase);
};

let legacy: Awaited<ReturnType<typeof import("./legacy.ts").startLegacy>> | undefined;
const legacyModule = mode === "diff" ? await import("./legacy.ts") : undefined;
if (legacyModule && cases.some((testCase) => testCase.surface === "rpc" || testCase.surface === "site")) legacy = await legacyModule.startLegacy(legacyModule.legacyRoot(netRoot));
const legacyCliTarget = legacyModule?.legacyCli(legacyModule.legacyRoot(netRoot));

if (update) {
	// The .NET answers are the golden files. A failed run keeps the old golden file and fails the update.
	let failures = 0;
	let written = 0;
	for (const testCase of cases) {
		try {
			const observation = await candidate(testCase);
			const file = path.join(goldenRoot, `${testCase.id}.golden.json`);
			mkdirSync(path.dirname(file), { recursive: true });
			writeFileSync(`${file}.tmp`, `${JSON.stringify(observation, null, "\t")}\n`);
			renameSync(`${file}.tmp`, file);
			written++;
		} catch (error) {
			failures++;
			console.error(`FAILED ${testCase.id}: ${error instanceof RecordingError ? error.message : (error as Error).stack}`);
		}
	}
	// Remove a golden file only when its case is gone, whatever the case filter.
	let removed = 0;
	{
		const ids = new Set(allCases.map((testCase) => testCase.id));
		for (const surface of existsSync(goldenRoot) ? readdirSync(goldenRoot) : []) {
			for (const name of readdirSync(path.join(goldenRoot, surface)).filter((entry) => entry.endsWith(".golden.json"))) {
				if (ids.has(`${surface}/${name.slice(0, -".golden.json".length)}`)) continue;
				rmSync(path.join(goldenRoot, surface, name));
				removed++;
			}
		}
	}
	console.log(`updated ${written} golden files, removed ${removed} orphan golden files, ${failures} failed`);
	process.exit(failures ? 1 : 0);
}

let report;
try {
	report = await runParity({
		cases,
		rules,
		baseline: async (testCase) => (legacyCliTarget ? (testCase.surface === "cli" ? recordCli(legacyCliTarget, testCase) : testCase.surface === "mcp" ? recordMcp(legacyCliTarget, testCase) : recordRpc(legacy!.rpc, testCase)) : readGolden(goldenRoot, testCase.id)),
		candidate
	});
} finally {
	await legacy?.close();
}
// An errored case skips its rules, so unused rules are only reliable when every case ran and compared.
const complete = globs.length === 0 && report.results.every((result) => result.status !== "error");
console.log(formatReport(report, { includeUnused: complete }));
const failed = report.results.some((result) => result.status !== "pass") || (failOnUnused && complete && report.unusedRules.length > 0);
process.exit(failed ? 1 : 0);
