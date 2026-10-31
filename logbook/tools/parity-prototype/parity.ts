// PROTOTYPE - throwaway parity oracle for the ticket "Parity tool prototype" (ISS_6AWDQ0E23299RVR1WRXARYR7DN).
// Run from logbook/: bun tools/parity-prototype/parity.ts record | diff | check
//   record: run every case against the TypeScript implementation and write normalized golden files.
//   diff:   dual-run every case against TypeScript and the fake candidate, then compare live outputs.
//   check:  run every case against the fake candidate only and compare with the golden files.
// Needs the local PostgreSQL on 127.0.0.1:5433 and built dist folders (pnpm -r build).
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import { fileURLToPath } from "node:url";

const here = path.dirname(fileURLToPath(import.meta.url));
const logbookRoot = path.resolve(here, "../..");
const api = await import(path.join(logbookRoot, "packages/api-pg/dist/index.js"));
const cleanup = await import(path.join(logbookRoot, "packages/api-pg/dist/db/test-tenant-cleanup.js"));

type CliCase = { id: string; surface: "cli"; workspace: { folder: string }; argv: string[]; stdout: "json" | "text" };
type RpcStep = { as?: string; method: string; params?: unknown };
type RpcCase = { id: string; surface: "rpc"; steps: RpcStep[] };
type Case = CliCase | RpcCase;
type Observation = Record<string, unknown>;
type IntendedDifference = {
	id: string;
	cases: string;
	path: string;
	action: "rewrite" | "remove-line";
	match: string;
	replace?: string;
	reason: string;
};

type Target = {
	name: string;
	cli: string[];
	rpcUrl: string;
};

// ---------- normalization ----------

const UUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi;
const REFERENCE = /\b[A-Z]+(?:_[A-Z]+)*_[0-9A-HJKMNP-TV-Z]{26}\b/g;
const SHORT_REFERENCE = /\b[A-Z]+(?:_[A-Z]+)*_[0-9A-HJKMNP-TV-Z]{6}\b/g;
const TIMESTAMP = /\b\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})\b/g;
// Content hashes are deterministic across runs, so they stay literal: a hash difference is a defect.

function createNormalizer(replacements: Record<string, string>) {
	const tables = new Map<string, Map<string, string>>();
	const token = (kind: string, value: string) => {
		const table = tables.get(kind) ?? new Map<string, string>();
		tables.set(kind, table);
		if (!table.has(value)) table.set(value, `<${kind}#${table.size + 1}>`);
		return table.get(value)!;
	};

	const normalizeString = (input: string) => {
		let value = input.replace(/\r\n/g, "\n");
		for (const [literal, placeholder] of Object.entries(replacements)) value = value.split(literal).join(placeholder);
		return value
			.replace(TIMESTAMP, "<timestamp>")
			.replace(UUID, (match) => token("uuid", match.toLowerCase()))
			.replace(REFERENCE, (match) => token("ref", match))
			.replace(SHORT_REFERENCE, (match) => token("sref", match));
	};

	const normalize = (value: unknown): unknown => {
		if (typeof value === "string") return normalizeString(value);
		if (Array.isArray(value)) return value.map(normalize);
		if (value && typeof value === "object") {
			const sorted: Record<string, unknown> = {};
			for (const key of Object.keys(value).sort()) sorted[key] = normalize((value as Record<string, unknown>)[key]);
			return sorted;
		}
		return value;
	};

	return normalize;
}

// ---------- runners ----------

async function runCli(target: Target, testCase: CliCase): Promise<Observation> {
	const root = mkdtempSync(path.join(tmpdir(), "parity-cli-"));
	const workspace = path.join(root, testCase.workspace.folder);
	mkdirSync(workspace);
	try {
		const child = Bun.spawn([...target.cli, ...testCase.argv], {
			cwd: workspace,
			env: { ...process.env, AGENT_ISSUES_NO_DAEMON: "1", NO_COLOR: "1" },
			stdout: "pipe",
			stderr: "pipe"
		});
		const [stdout, stderr, exitCode] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
		const normalize = createNormalizer({ [workspace]: "<workspace>", [root]: "<root>" });
		return normalize({
			exitCode,
			stdout: testCase.stdout === "json" && stdout.trim() ? JSON.parse(stdout) : stdout,
			stderr
		}) as Observation;
	} finally {
		rmSync(root, { recursive: true, force: true });
	}
}

function substitute(value: unknown, bindings: Record<string, unknown>): unknown {
	if (typeof value === "string") {
		return value.replace(/\$\{([\w.]+)\}/g, (_, expression: string) => {
			const [name, ...fields] = expression.split(".");
			return String(fields.reduce<unknown>((current, field) => (current as Record<string, unknown>)[field], bindings[name]));
		});
	}
	if (Array.isArray(value)) return value.map((item) => substitute(item, bindings));
	if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, substitute(item, bindings)]));
	return value;
}

async function runRpc(target: Target, testCase: RpcCase, authProvider: { issueToken(input: object): Promise<string> }): Promise<Observation> {
	const tenantId = cleanup.createTestTenantId();
	const token = await authProvider.issueToken({ userId: "parity-user", tenantId });
	const bindings: Record<string, unknown> = {};
	const steps: unknown[] = [];
	for (const step of testCase.steps) {
		const response = await fetch(`${target.rpcUrl}/rpc`, {
			method: "POST",
			headers: { "content-type": "application/json", authorization: `Bearer ${token}` },
			body: JSON.stringify({ jsonrpc: "2.0", id: 1, method: step.method, params: substitute(step.params ?? {}, bindings) })
		});
		const body = (await response.json()) as { result?: unknown };
		if (step.as) bindings[step.as] = body.result;
		steps.push({ method: step.method, status: response.status, body });
	}
	const normalize = createNormalizer({ [tenantId]: "<tenant>" });
	return normalize({ steps }) as Observation;
}

// ---------- intended differences ----------

function globMatch(glob: string, value: string): boolean {
	return new RegExp(`^${glob.split("*").map((part) => part.replace(/[.+?^${}()|[\]\\]/g, "\\$&")).join(".*")}$`).test(value);
}

function getAt(root: unknown, pointer: string): unknown {
	return pointer.split("/").slice(1).reduce<unknown>((current, key) => (current as Record<string, unknown>)?.[key], root);
}

function setAt(root: unknown, pointer: string, value: unknown) {
	const keys = pointer.split("/").slice(1);
	const last = keys.pop()!;
	const parent = keys.reduce<unknown>((current, key) => (current as Record<string, unknown>)[key], root) as Record<string, unknown>;
	parent[last] = value;
}

// Applies approved differences to the legacy observation so it becomes the expected candidate observation.
function applyIntended(caseId: string, legacy: Observation, rules: IntendedDifference[], used: Set<string>): Observation {
	const expected = structuredClone(legacy);
	for (const rule of rules) {
		if (!globMatch(rule.cases, caseId)) continue;
		const current = getAt(expected, rule.path);
		if (typeof current !== "string") continue;
		const pattern = new RegExp(rule.match, "gm");
		if (!pattern.test(current)) continue;
		used.add(rule.id);
		const next = rule.action === "remove-line"
			? current.split("\n").filter((line) => !new RegExp(rule.match).test(line)).join("\n")
			: current.replace(new RegExp(rule.match, "g"), rule.replace ?? "");
		setAt(expected, rule.path, next);
	}
	return expected;
}

// ---------- structural diff ----------

function diff(expected: unknown, actual: unknown, at = ""): string[] {
	if (JSON.stringify(expected) === JSON.stringify(actual)) return [];
	if (typeof expected === "string" && typeof actual === "string" && (expected.includes("\n") || actual.includes("\n"))) {
		const left = expected.split("\n");
		const right = actual.split("\n");
		const lines: string[] = [];
		for (let index = 0; index < Math.max(left.length, right.length); index++) {
			if (left[index] !== right[index]) lines.push(`${at || "/"} line ${index + 1}: expected ${JSON.stringify(left[index])} actual ${JSON.stringify(right[index])}`);
		}
		return lines;
	}
	if (expected && actual && typeof expected === "object" && typeof actual === "object" && Array.isArray(expected) === Array.isArray(actual)) {
		const keys = new Set([...Object.keys(expected), ...Object.keys(actual)]);
		return [...keys].flatMap((key) => {
			const left = (expected as Record<string, unknown>)[key];
			const right = (actual as Record<string, unknown>)[key];
			if (!(key in (actual as object))) return [`${at}/${key}: missing in actual (expected ${JSON.stringify(left)})`];
			if (!(key in (expected as object))) return [`${at}/${key}: unexpected in actual (${JSON.stringify(right)})`];
			return diff(left, right, `${at}/${key}`);
		});
	}
	return [`${at || "/"}: expected ${JSON.stringify(expected)} (${typeof expected}) actual ${JSON.stringify(actual)} (${typeof actual})`];
}

// ---------- main ----------

const casesRoot = path.join(here, "cases");
const goldenRoot = path.join(here, "golden");
const cases: Case[] = readdirSync(casesRoot, { recursive: true })
	.map(String)
	.filter((file) => file.endsWith(".case.json"))
	.sort()
	.map((file) => JSON.parse(readFileSync(path.join(casesRoot, file), "utf8")));
const intended: IntendedDifference[] = JSON.parse(readFileSync(path.join(here, "intended-differences.json"), "utf8"));

const ADMIN_URL = process.env.AGENT_ISSUES_TEST_PG_URL ?? "postgres://agent_issues:agent_issues_dev_only@127.0.0.1:5433/agent_issues";
const APP_URL = process.env.AGENT_ISSUES_TEST_PG_APP_URL ?? "postgres://agent_issues_app:agent_issues_app_dev_only@127.0.0.1:5433/agent_issues";

const adminPool = api.createPgPool({ connectionString: ADMIN_URL });
await api.migratePgDatabase(adminPool);
const appPool = api.createPgPool({ connectionString: APP_URL });
const authProvider = new api.LocalAuthProvider({ secret: "parity-prototype-only-secret" });
const legacyServer = api.createApiServer({
	authMetadata: { provider: "entra", tenantId: "tenant-a", clientId: "client-a" },
	authProvider,
	pool: appPool,
	port: 4591
});
await new Promise<void>((resolve) => legacyServer.server.once("listening", resolve));

const { startFakeCandidate } = await import("./fake-candidate.ts");
const candidateRpc = startFakeCandidate(legacyServer.url);

const legacy: Target = { name: "typescript", cli: ["node", path.join(logbookRoot, "packages/cli/dist/cli.js")], rpcUrl: legacyServer.url };
const candidate: Target = { name: "fake-dotnet", cli: ["bun", path.join(here, "fake-candidate.ts"), "cli"], rpcUrl: candidateRpc.url };

const observe = (target: Target, testCase: Case) =>
	testCase.surface === "cli" ? runCli(target, testCase) : runRpc(target, testCase, authProvider);

const mode = process.argv[2] ?? "diff";
let failures = 0;
const used = new Set<string>();
try {
	for (const testCase of cases) {
		if (mode === "record") {
			const observation = await observe(legacy, testCase);
			const file = path.join(goldenRoot, `${testCase.id}.golden.json`);
			mkdirSync(path.dirname(file), { recursive: true });
			writeFileSync(file, `${JSON.stringify(observation, null, "\t")}\n`);
			console.log(`recorded ${testCase.id}`);
			continue;
		}
		const baseline = mode === "check"
			? JSON.parse(readFileSync(path.join(goldenRoot, `${testCase.id}.golden.json`), "utf8"))
			: await observe(legacy, testCase);
		const expected = applyIntended(testCase.id, baseline, intended, used);
		const actual = await observe(candidate, testCase);
		const differences = diff(expected, actual);
		failures += differences.length ? 1 : 0;
		console.log(`${differences.length ? "FAIL" : "PASS"} ${testCase.id}`);
		for (const line of differences) console.log(`  ${line}`);
	}
	if (mode !== "record") {
		for (const rule of intended) if (!used.has(rule.id)) console.log(`UNUSED intended difference ${rule.id}`);
		console.log(`\n${cases.length - failures}/${cases.length} cases match; intended differences used: ${[...used].join(", ") || "none"}`);
	}
} finally {
	candidateRpc.stop();
	legacyServer.server.close();
	await cleanup.cleanupTestTenants(adminPool);
	await adminPool.end();
	await appPool.end();
}
process.exit(failures ? 1 : 0);
