import { afterAll, expect, test } from "bun:test";
import { mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";
import type { CliCase, McpCase, RpcCase } from "./cases.ts";
import { CaseError, validateCase } from "./cases.ts";
import { recordCli, recordMcp, recordRpc, RecordingError, substitute } from "./recorder.ts";

const dir = mkdtempSync(path.join(tmpdir(), "recorder-test-"));
const script = path.join(dir, "fake-cli.mjs");
writeFileSync(script, `
const args = process.argv.slice(2);
if (args[0] === "fail") { console.error("boom"); process.exit(3); }
if (args[0] === "text") { process.stdout.write("not json"); process.exit(0); }
if (args[0] === "hang") { setTimeout(() => {}, 60000); }
else console.log(JSON.stringify({ cwd: process.cwd(), home: process.env.HOME, b: 1, a: [args.join(" ")] }));
`);
const cli = { command: [process.execPath, script], timeoutMs: 3000 };
const cliCase = (argv: string[], extra: Partial<CliCase> = {}): CliCase => ({ id: "cli/x", surface: "cli", workspace: { folder: "ws" }, argv, stdout: "json", ...extra });

let calls: { method: string; params: unknown }[] = [];
const server = Bun.serve({
	port: 0,
	async fetch(request) {
		const { method, params } = (await request.json()) as { method: string; params: Record<string, unknown> };
		calls.push({ method, params });
		if (method === "bad") return Response.json({ jsonrpc: "2.0", id: 1, error: { code: -1, message: "nope" } }, { status: 200 });
		if (method === "http500") return Response.json({}, { status: 500 });
		if (method === "text401") return new Response("unauthorized", { status: 401 });
		return Response.json({ jsonrpc: "2.0", id: 1, result: { id: "id-1", tenant: request.headers.get("authorization") } });
	}
});
afterAll(() => server.stop(true));
const rpc = { url: `http://127.0.0.1:${server.port}`, issueToken: async (t: string) => `token-${t}`, newTenantId: () => "tenant-abc", projectIdentityHeader: "x-project" };
const rpcCase = (steps: RpcCase["steps"]): RpcCase => ({ id: "rpc/x", surface: "rpc", steps });

test("the candidate API URL is a data store placeholder", async () => {
	process.env.AGENT_LOGBOOK_API_URL = "http://127.0.0.1:5999/";
	try {
		const seen = (await recordCli(cli, cliCase(["http://127.0.0.1:5999 and http://127.0.0.1:5999/x"]))).stdout as { a: string[] };
		expect(seen.a[0]).toBe("<data-store> and <data-store>/x");
	} finally {
		delete process.env.AGENT_LOGBOOK_API_URL;
	}
});

test("CLI recording is stable and hides temporary paths", async () => {
	const one = await recordCli(cli, cliCase(["a"]));
	const two = await recordCli(cli, cliCase(["a"]));
	expect(one).toEqual(two);
	expect(JSON.stringify(one)).toContain("<workspace>");
	expect(JSON.stringify(one)).not.toContain("parity-cli-");
});

test("CLI recorder fails on exit code, bad JSON, and timeout", async () => {
	await expect(recordCli(cli, cliCase(["fail"]))).rejects.toThrow(/exit code 3/);
	await expect(recordCli(cli, cliCase(["text"]))).rejects.toThrow(/not JSON/);
	await expect(recordCli({ ...cli, timeoutMs: 300 }, cliCase(["hang"]))).rejects.toThrow(/did not finish/);
	await expect(recordCli({ command: ["/no/such/binary"] }, cliCase(["a"]))).rejects.toThrow(RecordingError);
	expect(await recordCli(cli, cliCase(["fail"], { expectExitCode: 3, stdout: "text" }))).toMatchObject({ exitCode: 3, stderr: "boom\n" });
});

test("CLI setup steps bind JSON output for the observed command", async () => {
	const result = await recordCli(cli, cliCase(["use", "${first.b}"], { setup: [{ argv: ["one"], as: "first" }] })) as { stdout: { a: string[] } };
	expect(result.stdout.a).toEqual(["use 1"]);
	await expect(recordCli(cli, cliCase(["x"], { setup: [{ argv: ["fail"] }] }))).rejects.toThrow(/setup 1: exit code 3/);
	await expect(recordCli(cli, cliCase(["x"], { setup: [{ argv: ["text"] }] }))).rejects.toThrow(/setup 1: stdout is not JSON/);
	await expect(recordCli(cli, cliCase(["${nope.id}"]))).rejects.toThrow(/cli\/x: unknown step name/);
	expect(() => validateCase({ ...cliCase(["a"]), setup: [{ argv: "a" }] }, "x")).toThrow(CaseError);
});

test("RPC recording substitutes named steps and hides the tenant", async () => {
	calls = [];
	const result = await recordRpc(rpc, rpcCase([{ as: "a", method: "one" }, { method: "two", params: { ref: "${a.id}" } }]));
	expect(calls[1].params).toEqual({ ref: "id-1" });
	expect(JSON.stringify(result)).not.toContain("tenant-abc");
});

test("RPC recorder fails on a failed step and writes nothing usable", async () => {
	await expect(recordRpc(rpc, rpcCase([{ method: "bad" }]))).rejects.toThrow(/step 1 \(bad\): failed/);
	await expect(recordRpc(rpc, rpcCase([{ method: "http500" }]))).rejects.toThrow(/HTTP 500/);
	await expect(recordRpc(rpc, rpcCase([{ method: "one" }, { method: "bad" }]))).rejects.toThrow(/step 2/);
	await expect(recordRpc(rpc, rpcCase([{ method: "one", expectError: true }]))).rejects.toThrow(/expectError/);
	expect(await recordRpc(rpc, rpcCase([{ method: "bad", expectError: true }]))).toBeTruthy();
	await expect(recordRpc(rpc, rpcCase([{ method: "one", params: { x: "${missing.id}" } }]))).rejects.toThrow(/unknown step name/);
	await expect(recordRpc({ ...rpc, url: "http://127.0.0.1:1" }, rpcCase([{ method: "one" }]))).rejects.toThrow(RecordingError);
});

test("substitute rejects missing values and objects inside text, and passes a whole object", () => {
	expect(() => substitute("${a.b}", { a: {} })).toThrow(RecordingError);
	expect(() => substitute("x ${a}", { a: { b: 1 } })).toThrow(RecordingError);
	expect(substitute("${a}", { a: { b: 1 } })).toEqual({ b: 1 });
});

test("case validation rejects bad cases", () => {
	expect(() => validateCase({ id: "cli/x", surface: "rpc", steps: [{ method: "m" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ id: "cli/x", surface: "cli", workspace: { folder: "../x" }, argv: [], stdout: "json" }, "f")).toThrow(CaseError);
	expect(() => validateCase({ id: "rpc/x", surface: "rpc", steps: [] }, "f")).toThrow(CaseError);
});

test("RPC recorder records an expected non-JSON error", async () => {
	const result = (await recordRpc(rpc, rpcCase([{ method: "text401", expectError: true }]))) as { steps: { status: number; body: unknown }[] };
	expect(result.steps[0]).toMatchObject({ status: 401, body: "unauthorized" });
});

// A fake MCP server over standard input and output. `--noisy` writes a log line to standard output, as a defective server would.
const mcpScript = path.join(dir, "fake-mcp.mjs");
writeFileSync(mcpScript, `
import readline from "node:readline";
const noisy = process.argv.includes("--noisy");
if (!process.argv.includes("--mcp")) { console.error("missing --mcp"); process.exit(2); }
const lines = readline.createInterface({ input: process.stdin });
if (noisy) console.log("server started");
lines.on("line", (line) => {
	const message = JSON.parse(line);
	if (message.id === undefined) return;
	const result = message.method === "initialize"
		? { protocolVersion: "2025-06-18", serverInfo: { name: "fake", version: "9" }, capabilities: {} }
		: message.method === "tools/list"
			? { tools: [{ name: "a", execution: { x: 1 }, inputSchema: { type: "object", $schema: "s" } }, { name: "b" }] }
			: { cwd: process.cwd(), echo: message.params };
	console.log(JSON.stringify({ jsonrpc: "2.0", id: message.id, result }));
});
lines.on("close", () => process.exit(0));
`);
const mcp = (extra: string[] = []) => ({ command: [process.execPath, mcpScript, ...extra], timeoutMs: 5000 });
const init = { method: "initialize", params: { protocolVersion: "2025-06-18" } };
const mcpCase = (steps: McpCase["steps"], extra: Partial<McpCase> = {}): McpCase => ({ id: "mcp/x", surface: "mcp", workspace: { folder: "ws" }, steps, ...extra });

test("MCP recording selects tools, picks and omits fields, and records the exit after the input closes", async () => {
	const result = (await recordMcp(mcp(), mcpCase([
		{ ...init, pick: ["/serverInfo/name"] },
		{ method: "tools/list", tools: ["a"], omit: ["/tools/0/execution", "/tools/0/inputSchema/$schema", "/tools/0/missing"] },
		{ method: "tools/call", params: { name: "t" } }
	]))) as { exitCode: number; stderr: string; stdoutAfterClose: string[]; steps: { response: { result: Record<string, unknown> } }[] };
	expect(result.steps[0].response.result).toEqual({ serverInfo: { name: "fake" } });
	expect(result.steps[1].response.result).toEqual({ tools: [{ name: "a", inputSchema: { type: "object" } }] });
	expect(JSON.stringify(result.steps[2])).toContain("<workspace>");
	expect(result).toMatchObject({ exitCode: 0, stderr: "", stdoutAfterClose: [] });
});

test("MCP recording fails for a log line on standard output and for a tool that is not listed", async () => {
	await expect(recordMcp(mcp(["--noisy"]), mcpCase([init]))).rejects.toThrow("not JSON");
	await expect(recordMcp(mcp(), mcpCase([init, { method: "tools/list", tools: ["nosuch"] }]))).rejects.toThrow("does not list nosuch");
});

test("MCP cases need an initialize step first, and tools only apply to tools/list", () => {
	const base = { id: "mcp/x", surface: "mcp", workspace: { folder: "ws" } };
	expect(() => validateCase({ ...base, steps: [{ method: "tools/list" }] }, "f")).toThrow("first step must be initialize");
	expect(() => validateCase({ ...base, steps: [{ method: "initialize" }, { method: "tools/call", tools: ["a"] }] }, "f")).toThrow("tools/list only");
	expect(() => validateCase({ ...base, steps: [{ method: "initialize" }, { method: "tools/list", omit: "x" }] }, "f")).toThrow(CaseError);
	expect(validateCase({ ...base, steps: [{ method: "initialize" }] }, "f").surface).toBe("mcp");
});

test("a site case takes get steps under /api beside the RPC steps that prepare its data", () => {
	const ok = { id: "site/x", surface: "site", projectIdentity: "p", steps: [{ method: "createEntity", params: {} }, { get: "/api/project-adrs?project=p", expectStatus: 200 }] };
	expect(validateCase(ok, "f")).toBeDefined();
	expect(() => validateCase({ ...ok, steps: [{ get: "/rpc" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ get: "/api/x", expectStatus: "ok" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ path: "/api/x" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, id: "rpc/x" }, "f")).toThrow(CaseError);
});

test("a site case takes post steps under /api with a body", () => {
	const ok = { id: "site/x", surface: "site", projectIdentity: "p", steps: [{ post: "/api/project-mutation?project=p", body: { method: "updateEntity" }, expectStatus: 400 }] };
	expect(validateCase(ok, "f")).toBeDefined();
	expect(() => validateCase({ ...ok, steps: [{ post: "/rpc", body: {} }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ post: "/api/x" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ post: "/api/x", body: {}, expectStatus: "no" }] }, "f")).toThrow(CaseError);
});

test("needsStore applies to MCP cases and must be a boolean", () => {
	const mcp = { id: "mcp/x", surface: "mcp", workspace: { folder: "x" }, steps: [{ method: "initialize" }] };
	expect(validateCase({ ...mcp, needsStore: true }, "f")).toBeDefined();
	expect(() => validateCase({ ...mcp, needsStore: "yes" }, "f")).toThrow(CaseError);
	expect(() => validateCase({ id: "cli/x", surface: "cli", workspace: { folder: "x" }, argv: [], stdout: "json", needsStore: true }, "f")).toThrow(CaseError);
});

const credentialScript = path.join(dir, "credential-cli.mjs");
writeFileSync(credentialScript, `
import { spawnSync } from "node:child_process";
const run = (...args) => spawnSync("security", args, { encoding: "utf8" });
const before = run("find-generic-password", "-a", "account", "-s", "service", "-w");
run("add-generic-password", "-a", "account", "-s", "service", "-w", "secret", "-U");
const after = run("find-generic-password", "-a", "account", "-s", "service", "-w");
console.log(JSON.stringify({ before: before.status, after: after.stdout, path: process.env.PATH.split(":")[0] }));
`);

test("fakeCredentialStore routes the credential tools to a fake in the case folder", async () => {
	if (process.platform === "win32") return;
	const recorded = await recordCli({ command: [process.execPath, credentialScript], timeoutMs: 10000 }, cliCase([], { fakeCredentialStore: true }));
	const observed = recorded.stdout as { before: number; after: string; path: string };
	expect(observed.before).toBe(44);
	expect(observed.after).toBe("secret\n");
	expect(observed.path).toContain("fake-bin");
});

test("fakeCredentialStore applies to cli cases and must be a boolean", () => {
	const base = { id: "cli/x", surface: "cli", workspace: { folder: "x" }, argv: [], stdout: "json" };
	expect(validateCase({ ...base, fakeCredentialStore: true }, "f")).toBeDefined();
	expect(() => validateCase({ ...base, fakeCredentialStore: "yes" }, "f")).toThrow(CaseError);
	expect(() => validateCase({ id: "mcp/x", surface: "mcp", workspace: { folder: "x" }, steps: [{ method: "initialize" }], fakeCredentialStore: true }, "f")).toThrow(CaseError);
});

const seededLogin = { name: "work", serviceUrl: "https://logbook.example.test", tenantId: "t", userId: "u", accessToken: "fake", expiresAt: "2099-01-01T00:00:00.000Z" };

test("savedLogins are written in the format of the implementation that runs the case", async () => {
	if (process.platform === "win32") return;
	const reader = path.join(dir, "saved-login-cli.mjs");
	writeFileSync(reader, `
import { existsSync, readFileSync } from "node:fs";
import path from "node:path";
const store = JSON.parse(readFileSync(process.env.FAKE_CREDENTIAL_STORE, "utf8"));
const file = path.join(process.env.HOME, ".agent-shipyard", "logbook", "saved-logins.json");
console.log(JSON.stringify({ keys: Object.keys(store), file: existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : null }));
`);
	const seeded = cliCase([], { fakeCredentialStore: true, savedLogins: [seededLogin] });
	const legacy = (await recordCli({ command: [process.execPath, reader], timeoutMs: 10000 }, seeded)).stdout as { keys: string[]; file: unknown };
	expect(legacy.keys).toEqual(["agent-issues-auth:sessions"]);
	expect(legacy.file).toBeNull();
	const net = (await recordCli({ command: [process.execPath, reader], timeoutMs: 10000, savedLoginFormat: "net" }, seeded)).stdout as { keys: string[]; file: { activeName: string; logins: Record<string, unknown>[] } };
	expect(net.keys).toEqual(["agent-logbook-auth:login:work"]);
	expect(net.file.activeName).toBe("work");
	expect(JSON.stringify(net.file)).not.toContain("fake");
});

test("savedLogins need fakeCredentialStore, a cli case and complete logins", () => {
	const base = { id: "cli/x", surface: "cli", workspace: { folder: "x" }, argv: [], stdout: "json", fakeCredentialStore: true };
	expect(validateCase({ ...base, savedLogins: [seededLogin] }, "f")).toBeDefined();
	expect(() => validateCase({ ...base, savedLogins: [] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...base, savedLogins: [{ name: "work" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...base, fakeCredentialStore: undefined, savedLogins: [seededLogin] }, "f")).toThrow(CaseError);
});

test("a site case takes candidateStatus and instructionRelease, and an rpc case refuses instructionRelease", () => {
	const ok = { id: "site/x", surface: "site", instructionRelease: true, steps: [{ get: "/api/instructions/source?key=a", expectStatus: 500, candidateStatus: 422 }, { post: "/api/instructions/source", body: {}, expectStatus: 400, candidateStatus: 422 }] };
	expect(validateCase(ok, "f")).toBeDefined();
	expect(() => validateCase({ ...ok, instructionRelease: "yes" }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ get: "/api/x", candidateStatus: "no" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ ...ok, steps: [{ post: "/api/x", body: {}, candidateStatus: "no" }] }, "f")).toThrow(CaseError);
	expect(() => validateCase({ id: "rpc/x", surface: "rpc", instructionRelease: true, steps: [{ method: "m" }] }, "f")).toThrow(CaseError);
});

test("a site step expects candidateStatus on the .NET candidate and expectStatus on the TypeScript host, and the release names become the fixture release", async () => {
	const server = Bun.serve({ port: 0, hostname: "127.0.0.1", fetch: () => new Response(JSON.stringify({ version: "9.9.9-dev.abc" }), { status: 422 }) });
	try {
		const testCase = validateCase({ id: "site/x", surface: "site", instructionRelease: true, steps: [{ get: "/api/instructions/source?key=a", expectStatus: 500, candidateStatus: 422 }] }, "f") as any;
		const target = { url: `http://127.0.0.1:${server.port}`, issueToken: async () => "", newTenantId: () => "tenant-xyz-1", projectIdentityHeader: "h" };
		const released: string[] = [];
		const candidate = await recordRpc({ ...target, candidate: true, instructionRelease: async () => (released.push("net"), { releaseNames: ["9.9.9-dev.abc"] }) }, testCase);
		expect(released).toEqual(["net"]);
		expect((candidate as any).steps[0]).toEqual({ method: "GET", path: "/api/instructions/source?key=a", status: 422, body: { version: "2.0.0" } });
		await expect(recordRpc(target, testCase)).rejects.toThrow("HTTP 422, expected 500");
	} finally {
		server.stop(true);
	}
});
