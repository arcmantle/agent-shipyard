import { chmodSync, mkdirSync, mkdtempSync, realpathSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir, userInfo } from "node:os";
import path from "node:path";
import type { CliCase, McpCase, McpStep, RpcCase, SavedLoginSeed, SiteCase } from "./cases.ts";
import { CLI_FIXTURE_RELEASE } from "./instruction-fixtures.ts";
import { createNormalizer } from "./normalize.ts";

export type Observation = Record<string, unknown>;

/** A recording failed. The recorder must not write a golden file for it. */
export class RecordingError extends Error {}

/** `storeMcpCommand` starts an MCP server that works over the store of the case, for a case with `needsStore`: the TypeScript release server cannot (see legacy-mcp.ts). */
/** `savedLoginFormat` "net" seeds saved logins as the .NET tool keeps them (a file in the Shipyard data folder and one credential for each login); the default is the TypeScript credential. */
export type CliTarget = {
	command: string[];
	timeoutMs?: number;
	storeMcpCommand?: string[];
	savedLoginFormat?: "net";
	/**
	 * Makes the target read the fixture instruction release (CLI_FIXTURE_RELEASE) in a case with `instructionRelease`. It runs after the home and workspace exist and before the
	 * setup commands. It returns the names that the output of the target uses for the release, which the normalizer writes as the fixture release, and it may change `env`
	 * and give a `dispose` that runs when the case ends. This is test-only: no shipped command has an override of its release.
	 */
	instructionRelease?(workspace: string, env: Record<string, string>): Promise<{ releaseNames: string[]; dispose?(): void }>;
};
/** `projectIdentityHeader` is the name of the header that carries the project identity: the TypeScript release and the .NET host name it differently. */
export type RpcTarget = {
	url: string;
	/** The base URL of the website routes when they are not served at `url`: the TypeScript release has them in a host of their own. */
	siteUrl?: string;
	issueToken(tenantId: string): Promise<string>;
	newTenantId(): string;
	projectIdentityHeader: string;
	actorSubject?: string;
	/** The target is the .NET candidate: a site step reads `candidateStatus` before `expectStatus`. */
	candidate?: boolean;
	/**
	 * Makes the host read the fixture instruction release (CLI_FIXTURE_RELEASE) in a site case with `instructionRelease`. It returns the names that the output of the host
	 * uses for the release. A host that already reads the fixture release (the TypeScript site host) has none. This is test-only.
	 */
	instructionRelease?(): Promise<{ releaseNames: string[] }>;
};

// AGENT_LOGBOOK_API_URL points the .NET candidate at the API host that a parity check starts; the TypeScript CLI ignores it.
const PASSTHROUGH_ENV = ["PATH", "LANG", "TMPDIR", "SystemRoot", "AGENT_LOGBOOK_API_URL"];

const FAKE_CREDENTIAL_TOOL = path.join(import.meta.dir, "fake-credential-tool.ts");

type Prepared = { dispose: () => void; root: string; home: string; workspace: string; env: Record<string, string>; bindings: Record<string, unknown>; literals: Record<string, string> };

/**
 * Creates the isolated home and workspace of a CLI or MCP case and runs its setup commands. A clean environment: no user settings reach the recording.
 * The TypeScript CLI accepts AGENT_ISSUES_NO_DAEMON (a local store without the background daemon) only in a development build under VITEST=true;
 * commands that open a store need that build (`pnpm --filter agent-issues build:dev`).
 */
async function prepareCase(target: CliTarget, testCase: CliCase | McpCase): Promise<Prepared> {
	const root = mkdtempSync(path.join(tmpdir(), "parity-cli-"));
	const home = path.join(root, "home");
	const workspace = path.join(root, testCase.workspace.folder);
	mkdirSync(home);
	mkdirSync(workspace);
	let releaseNames: string[] = [];
	let disposeRelease: (() => void) | undefined;
	try {
		for (const [file, content] of Object.entries(testCase.workspace.files ?? {})) {
			const target = path.resolve(workspace, file);
			if (!target.startsWith(`${workspace}${path.sep}`)) throw new RecordingError(`${testCase.id}: workspace file ${file} is outside the workspace`);
			mkdirSync(path.dirname(target), { recursive: true });
			writeFileSync(target, content);
		}
		const env: Record<string, string> = { HOME: home, USERPROFILE: home, AGENT_ISSUES_NO_DAEMON: "1", NO_COLOR: "1", VITEST: "true" };
		for (const key of PASSTHROUGH_ENV) if (process.env[key] !== undefined) env[key] = process.env[key]!;
		if ("fakeCredentialStore" in testCase && testCase.fakeCredentialStore) installFakeCredentialTools(root, env, testCase.id);
		if ("savedLogins" in testCase && testCase.savedLogins) seedSavedLogins(target, testCase.savedLogins, home, env.FAKE_CREDENTIAL_STORE);

		// A TypeScript MCP case with a store runs a server that is built for the fixture release (legacy-mcp.ts).
		if (testCase.instructionRelease && !(testCase.surface === "mcp" && testCase.needsStore && target.storeMcpCommand)) {
			if (!target.instructionRelease) throw new RecordingError(`${testCase.id}: this target cannot read the fixture instruction release`);
			const prepared = await target.instructionRelease(workspace, env);
			releaseNames = prepared.releaseNames;
			disposeRelease = prepared.dispose;
		}

		// Setup commands run first in the same home and workspace. Their JSON output binds `${name.field}` for later arguments.
		const bindings: Record<string, unknown> = {};
		for (const [index, setup] of (testCase.setup ?? []).entries()) {
			const ran = await runCli(target, `${testCase.id} setup ${index + 1}`, substituteArgv(setup.argv, bindings, testCase.id), workspace, env);
			if (ran.exitCode !== 0) throw new RecordingError(`${testCase.id} setup ${index + 1}: exit code ${ran.exitCode}\nstderr: ${ran.stderr.trim()}`);
			let output: unknown;
			try {
				output = JSON.parse(ran.stdout);
			} catch {
				throw new RecordingError(`${testCase.id} setup ${index + 1}: stdout is not JSON: ${ran.stdout.slice(0, 200)}`);
			}
			if (setup.as) bindings[setup.as] = output;
		}

		const literals: Record<string, string> = {};
		for (const [literal, placeholder] of [[workspace, "<workspace>"], [home, "<home>"], [root, "<root>"]] as const) {
			literals[literal] = placeholder;
			literals[realpathSync(literal)] = placeholder;
		}
		// A stack trace of the TypeScript CLI names the checkout by its absolute path, which holds the OS user name of whoever made the recording.
		for (const argument of target.command) {
			const suffix = path.join("packages", "cli", "dist", "cli.js");
			if (!argument.endsWith(path.sep + suffix)) continue;
			const checkout = argument.slice(0, -(suffix.length + 1));
			for (const form of new Set([checkout, realpathSync(checkout)])) literals[form] = "<ts-root>";
		}
		// Where the data lives has no behavior to compare: the SQLite file of the TypeScript CLI, or the API host that a candidate reached (a free port).
		for (const homeFolder of new Set([home, realpathSync(home)])) literals[path.join(homeFolder, ".agent-issues", "agent-issues.db")] = "<data-store>";
		// The well-known local tenant is named after the OS user, so a recording does not depend on who made it.
		const user = userInfo().username.trim().toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "") || "user";
		literals[`local-${user}`] = "<local-tenant>";
		literals[`Local ${user.split("-").map((word) => word.charAt(0).toUpperCase() + word.slice(1)).join(" ")}`] = "<local-tenant-name>";
		if (env.AGENT_LOGBOOK_API_URL) literals[env.AGENT_LOGBOOK_API_URL.replace(/\/+$/, "")] = "<data-store>";
		// The release has one name in the golden files, whatever name the implementation uses for it.
		for (const name of releaseNames) literals[name] = CLI_FIXTURE_RELEASE;
		// The .NET host names the login (the OS user) as the owner of an instruction inspection, where the TypeScript store has none. The login is masked in a text output; a JSON value is masked in recordCli.
		if (testCase.instructionRelease) for (const quote of ["\"", "\\\""]) literals[`${quote}userId${quote}: ${quote}${userInfo().username}${quote}`] = `${quote}userId${quote}: ${quote}<actor>${quote}`;
		return { dispose: () => disposeRelease?.(), root, home, workspace, env, bindings, literals };
	} catch (error) {
		disposeRelease?.();
		rmSync(root, { recursive: true, force: true });
		throw error;
	}
}

/**
 * Puts fake `security` and `secret-tool` programs first in PATH, backed by a file in the case folder, so a command that writes the saved login
 * cannot reach the real operating-system credential store. The recording fails when PATH does not resolve to the fake.
 */
function installFakeCredentialTools(root: string, env: Record<string, string>, caseId: string): void {
	if (process.platform === "win32") throw new RecordingError(`${caseId}: fakeCredentialStore has no fake for Windows`);
	const binFolder = path.join(root, "fake-bin");
	mkdirSync(binFolder);
	for (const name of ["security", "secret-tool"]) {
		const wrapper = path.join(binFolder, name);
		writeFileSync(wrapper, `#!/bin/sh\nexec "${process.execPath}" "${FAKE_CREDENTIAL_TOOL}" "$0" "$@"\n`);
		chmodSync(wrapper, 0o755);
	}
	env.PATH = `${binFolder}${path.delimiter}${env.PATH ?? ""}`;
	// The .NET tool runs the credential tool from a fixed system path, so it reads the fake folder from this variable.
	env.AGENT_LOGBOOK_CREDENTIAL_TOOL_FOLDER = binFolder;
	env.FAKE_CREDENTIAL_STORE = path.join(root, "fake-credentials.json");
	for (const name of ["security", "secret-tool"]) {
		if (Bun.which(name, { PATH: env.PATH }) !== path.join(binFolder, name)) throw new RecordingError(`${caseId}: PATH does not resolve ${name} to the fake credential tool`);
	}
}

/** Writes the saved logins of a case where the implementation reads them. The last login is the active one. */
function seedSavedLogins(target: CliTarget, logins: SavedLoginSeed[], home: string, credentialFile: string): void {
	const activeName = logins[logins.length - 1].name;
	if (target.savedLoginFormat === "net") {
		const folder = path.join(home, ".agent-shipyard", "logbook");
		mkdirSync(folder, { recursive: true });
		writeFileSync(path.join(folder, "saved-logins.json"), JSON.stringify({ version: 1, activeName, logins: logins.map(({ accessToken: _token, ...row }) => row) }));
		writeFileSync(credentialFile, JSON.stringify(Object.fromEntries(logins.map((login) => [`agent-logbook-auth:login:${login.name}`, JSON.stringify({ accessToken: login.accessToken })]))));
		return;
	}
	const session = { version: 1, activeName, remoteLogins: logins.map((login) => ({ ...login, kind: "remote" })) };
	writeFileSync(credentialFile, JSON.stringify({ "agent-issues-auth:sessions": JSON.stringify(session) }));
}

export async function recordCli(target: CliTarget, testCase: CliCase): Promise<Observation> {
	const { dispose, root, workspace, env, bindings, literals } = await prepareCase(target, testCase);
	try {
		const { stdout, stderr, exitCode } = await runCli(target, testCase.id, substituteArgv(testCase.argv, bindings, testCase.id), workspace, env);
		const expected = testCase.expectExitCode ?? 0;
		if (exitCode !== expected) {
			throw new RecordingError(`${testCase.id}: exit code ${exitCode}, expected ${expected}\nstderr: ${stderr.trim()}`);
		}
		let parsed: unknown = stdout;
		if (testCase.stdout === "json") {
			try {
				parsed = JSON.parse(stdout);
			} catch {
				throw new RecordingError(`${testCase.id}: stdout is not JSON: ${stdout.slice(0, 200)}`);
			}
		}
		return createNormalizer(literals)({ exitCode, stdout: testCase.instructionRelease ? maskActor(parsed, userInfo().username) : parsed, stderr }) as Observation;
	} finally {
		dispose();
		rmSync(root, { recursive: true, force: true });
	}
}

/** Runs the CLI with `--mcp` and records the response of each step, then closes the input and records the exit code and standard error. */
export async function recordMcp(target: CliTarget, testCase: McpCase): Promise<Observation> {
	const { dispose, root, workspace, env, bindings, literals } = await prepareCase(target, testCase);
	try {
		const timeoutMs = target.timeoutMs ?? 60_000;
		let child: ReturnType<typeof Bun.spawn>;
		try {
			child = Bun.spawn([...(testCase.needsStore && target.storeMcpCommand ? target.storeMcpCommand : target.command), "--mcp"], { cwd: workspace, env, stdin: "pipe", stdout: "pipe", stderr: "pipe" });
		} catch (error) {
			throw new RecordingError(`${testCase.id}: cannot start ${target.command.join(" ")} --mcp: ${(error as Error).message}`);
		}
		let timedOut = false;
		const timer = setTimeout(() => {
			timedOut = true;
			child.kill();
		}, timeoutMs);
		const stderrText = new Response(child.stderr as ReadableStream).text();
		const lines = readLines(child.stdout as ReadableStream<Uint8Array>);
		const send = (message: unknown) => {
			(child.stdin as import("bun").FileSink).write(`${JSON.stringify(message)}\n`);
			(child.stdin as import("bun").FileSink).flush();
		};
		try {
			const steps: unknown[] = [];
			for (const [index, step] of testCase.steps.entries()) {
				const label = `${testCase.id} step ${index + 1} (${step.method})`;
				const id = index + 1;
				try {
					send({ jsonrpc: "2.0", id, method: step.method, params: substitute(step.params ?? {}, bindings) });
				} catch (error) {
					if (error instanceof RecordingError) throw new RecordingError(`${label}: ${error.message}`);
					throw error;
				}
				const response = await nextResponse(lines, id, label);
				if (index === 0) send({ jsonrpc: "2.0", method: "notifications/initialized" });
				const result = (response as { result?: unknown }).result;
				if (step.as) bindings[step.as] = result;
				steps.push({ method: step.method, response: selectResponse(testCase.instructionRelease ? parseJsonText(response) : response, step, label) });
			}
			(child.stdin as import("bun").FileSink).end();
			const exitCode = await child.exited;
			const stdoutRest = [];
			for await (const line of lines) stdoutRest.push(line);
			if (timedOut) throw new RecordingError(`${testCase.id}: process did not finish within ${timeoutMs} ms`);
			return createNormalizer(literals)({ steps: testCase.instructionRelease ? maskActor(steps, userInfo().username) : steps, exitCode, stdoutAfterClose: stdoutRest, stderr: await stderrText }) as Observation;
		} finally {
			clearTimeout(timer);
			child.kill();
		}
	} finally {
		dispose();
		rmSync(root, { recursive: true, force: true });
	}
}

async function* readLines(stream: ReadableStream<Uint8Array>): AsyncGenerator<string> {
	const decoder = new TextDecoder();
	let pending = "";
	for await (const chunk of stream as unknown as AsyncIterable<Uint8Array>) {
		pending += decoder.decode(chunk, { stream: true });
		let newline: number;
		while ((newline = pending.indexOf("\n")) >= 0) {
			const line = pending.slice(0, newline).replace(/\r$/, "");
			pending = pending.slice(newline + 1);
			if (line !== "") yield line;
		}
	}
	if (pending.trim() !== "") yield pending;
}

/** Reads standard output until the response with `id`. Every line must be a JSON-RPC message: protocol output must not be corrupted. */
async function nextResponse(lines: AsyncGenerator<string>, id: number, label: string): Promise<unknown> {
	for (;;) {
		const next = await lines.next();
		if (next.done) throw new RecordingError(`${label}: the server closed standard output before it answered`);
		let message: { jsonrpc?: unknown; id?: unknown; method?: unknown };
		try {
			message = JSON.parse(next.value);
		} catch {
			throw new RecordingError(`${label}: standard output has a line that is not JSON: ${next.value.slice(0, 200)}`);
		}
		if (message.jsonrpc !== "2.0") throw new RecordingError(`${label}: standard output has a line that is not a JSON-RPC message: ${next.value.slice(0, 200)}`);
		if (message.method === undefined && message.id === id) return message;
	}
}

/**
 * The text block of a tool result holds the JSON text of the result. The key order of that text is not behavior, and the intended differences of the .NET host change
 * fields of the result, so a case with `instructionRelease` compares the parsed JSON: a text block that is a JSON object or array becomes that value.
 * `selectResponse` then applies `omit` and `pick` to the parsed value.
 */
function parseJsonText(response: unknown): unknown {
	const copy = structuredClone(response) as { result?: { content?: { type?: string; text?: unknown }[] } };
	for (const block of copy.result?.content ?? []) {
		if (block.type !== "text" || typeof block.text !== "string" || !/^[{\[]/.test(block.text)) continue;
		try {
			block.text = JSON.parse(block.text);
		} catch {
			// Text that only looks like JSON stays as it is.
		}
	}
	return copy;
}

function selectResponse(response: unknown, step: McpStep, label: string): unknown {
	const message = response as { id?: unknown; result?: Record<string, unknown>; error?: unknown };
	const { id: _id, ...rest } = message;
	if (step.tools !== undefined) {
		const tools = (rest.result?.tools ?? []) as { name: string }[];
		const missing = step.tools.filter((name) => !tools.some((tool) => tool.name === name));
		if (missing.length > 0) throw new RecordingError(`${label}: the server does not list ${missing.join(", ")}`);
		rest.result = { ...rest.result, tools: tools.filter((tool) => step.tools!.includes(tool.name)) };
	}
	for (const pointer of step.omit ?? []) {
		const keys = pointer.split("/").slice(1).map((key) => key.replace(/~1/g, "/").replace(/~0/g, "~"));
		let parent: unknown = rest.result;
		for (const key of keys.slice(0, -1)) parent = parent && typeof parent === "object" ? (parent as Record<string, unknown>)[key] : undefined;
		// An implementation that never writes the field is the reason for the omission, so an absent field is not an error.
		if (parent && typeof parent === "object") delete (parent as Record<string, unknown>)[keys[keys.length - 1]];
	}
	if (step.pick === undefined) return rest;
	const picked: Record<string, unknown> = {};
	for (const pointer of step.pick) {
		const keys = pointer.split("/").slice(1).map((key) => key.replace(/~1/g, "/").replace(/~0/g, "~"));
		let source: unknown = rest.result;
		for (const key of keys) source = source && typeof source === "object" ? (source as Record<string, unknown>)[key] : undefined;
		if (source === undefined) throw new RecordingError(`${label}: the response has no ${pointer}`);
		let target = picked;
		for (const key of keys.slice(0, -1)) target = (target[key] ??= {}) as Record<string, unknown>;
		target[keys[keys.length - 1]] = source;
	}
	return { jsonrpc: rest.jsonrpc, result: picked };
}

function substituteArgv(argv: string[], bindings: Record<string, unknown>, id: string): string[] {
	try {
		return substitute(argv, bindings) as string[];
	} catch (error) {
		if (error instanceof RecordingError) throw new RecordingError(`${id}: ${error.message}`);
		throw error;
	}
}

async function runCli(target: CliTarget, label: string, argv: string[], cwd: string, env: Record<string, string>): Promise<{ stdout: string; stderr: string; exitCode: number }> {
	let child: ReturnType<typeof Bun.spawn>;
	try {
		child = Bun.spawn([...target.command, ...argv], { cwd, env, stdout: "pipe", stderr: "pipe" });
	} catch (error) {
		throw new RecordingError(`${label}: cannot start ${target.command.join(" ")}: ${(error as Error).message}`);
	}
	const timeoutMs = target.timeoutMs ?? 60_000;
	let timedOut = false;
	const timer = setTimeout(() => {
		timedOut = true;
		child.kill();
	}, timeoutMs);
	const [stdout, stderr, exitCode] = await Promise.all([
		new Response(child.stdout as ReadableStream).text(),
		new Response(child.stderr as ReadableStream).text(),
		child.exited
	]).finally(() => clearTimeout(timer));
	if (timedOut) throw new RecordingError(`${label}: process did not finish within ${timeoutMs} ms`);
	return { stdout, stderr, exitCode };
}

/**
 * Replaces `${name.field}` with a value from an earlier named step. An unresolved name is a failure. A string that is one whole placeholder
 * takes the value as it is, also an object or an array (for a bundle that one step exports and a later step imports). A placeholder inside
 * longer text needs a scalar value.
 */
export function substitute(value: unknown, bindings: Record<string, unknown>): unknown {
	if (typeof value === "string") {
		const resolve = (expression: string): unknown => {
			const [name, ...fields] = expression.split(".");
			if (!(name in bindings)) throw new RecordingError(`unknown step name in \${${expression}}`);
			let current: unknown = bindings[name];
			for (const field of fields) {
				if (current === null || typeof current !== "object" || !(field in current)) throw new RecordingError(`\${${expression}} has no value`);
				current = (current as Record<string, unknown>)[field];
			}
			return current;
		};
		const whole = /^\$\{([\w.]+)\}$/.exec(value);
		if (whole) {
			const resolved = resolve(whole[1]);
			if (resolved !== null && typeof resolved === "object") return structuredClone(resolved);
		}
		return value.replace(/\$\{([\w.]+)\}/g, (_, expression: string) => {
			const current = resolve(expression);
			if (current === null || typeof current === "object") throw new RecordingError(`\${${expression}} is not a scalar value`);
			return String(current);
		});
	}
	if (Array.isArray(value)) return value.map((item) => substitute(item, bindings));
	if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, substitute(item, bindings)]));
	return value;
}

/** One event of a stream: its `retry` line when it has one, and the parsed JSON of its `data` line. */
type ObservedEvent = { retry?: string; data?: unknown };

function parseEvent(block: string): ObservedEvent {
	const event: ObservedEvent = {};
	for (const line of block.split("\n")) {
		if (line.startsWith("retry:")) event.retry = line.slice("retry:".length).trim();
		else if (line.startsWith("data:")) event.data = JSON.parse(line.slice("data:".length).trim());
	}
	return event;
}

/** Opens an event stream, reads `take` events (running the trigger after the first `after` events) and closes the stream. */
async function readEvents(label: string, url: string, headers: Record<string, string>, step: { take: number; headers?: string[] }, trigger: { after: number; run: () => Promise<void> } | undefined, pathName: string): Promise<unknown> {
	const controller = new AbortController();
	const timer = setTimeout(() => controller.abort(), 15_000);
	try {
		const response = await fetch(url, { headers, signal: controller.signal });
		const observed: ObservedEvent[] = [];
		let buffer = "";
		let triggered = trigger === undefined;
		const decoder = new TextDecoder();
		if (response.body) {
			for await (const chunk of response.body as unknown as AsyncIterable<Uint8Array>) {
				buffer += decoder.decode(chunk, { stream: true });
				let boundary = buffer.indexOf("\n\n");
				while (boundary !== -1 && observed.length < step.take) {
					observed.push(parseEvent(buffer.slice(0, boundary)));
					buffer = buffer.slice(boundary + 2);
					boundary = buffer.indexOf("\n\n");
				}
				if (!triggered && observed.length >= trigger!.after) {
					triggered = true;
					await trigger!.run();
				}
				if (observed.length >= step.take) break;
			}
		}
		if (observed.length < step.take) throw new RecordingError(`${label}: the stream gave ${observed.length} of ${step.take} events`);
		return { method: "GET", path: pathName, status: response.status, headers: Object.fromEntries((step.headers ?? []).map((name) => [name, response.headers.get(name)])), events: observed };
	} catch (error) {
		if (error instanceof RecordingError) throw error;
		throw new RecordingError(`${label}: ${(error as Error).message}`);
	} finally {
		clearTimeout(timer);
		controller.abort();
	}
}

export async function recordRpc(target: RpcTarget, testCase: RpcCase | SiteCase): Promise<Observation> {
	const tenantId = target.newTenantId();
	const token = await target.issueToken(tenantId);
	// A case can name its own tenant: ${tenant.id}, and a free ID for a rename: ${tenant.renamed}.
	const renamedTenantId = `${tenantId}-renamed`;
	const bindings: Record<string, unknown> = { tenant: { id: tenantId, renamed: renamedTenantId } };
	const steps: unknown[] = [];
	const releaseNames = testCase.surface === "site" && testCase.instructionRelease && target.instructionRelease ? (await target.instructionRelease()).releaseNames : [];
	for (const [index, step] of testCase.steps.entries()) {
		if ("events" in step) {
			const label = `${testCase.id} step ${index + 1} (GET ${step.events})`;
			const headers = { ...(token ? { authorization: `Bearer ${token}` } : {}), "x-parity-tenant": tenantId };
			const trigger = step.trigger ? { ...step.trigger, post: substitute(step.trigger.post, bindings) as string, body: substitute(step.trigger.body, bindings) } : undefined;
			const post = trigger ? async () => {
				const response = await fetch(`${target.siteUrl ?? target.url}${trigger.post}`, { method: "POST", headers: { ...headers, "content-type": "application/json" }, body: JSON.stringify(trigger.body) });
				if (!response.ok) throw new RecordingError(`${label}: trigger HTTP ${response.status}: ${await response.text()}`);
			} : undefined;
			steps.push(await readEvents(label, `${target.siteUrl ?? target.url}${substitute(step.events, bindings) as string}`, headers, step, trigger && post ? { after: trigger.after, run: post } : undefined, substitute(step.events, bindings) as string));
			continue;
		}
		const isGet = "get" in step;
		const isPost = "post" in step;
		const isSite = isGet || isPost;
		const label = `${testCase.id} step ${index + 1} (${isGet ? `GET ${step.get}` : isPost ? `POST ${step.post}` : step.method})`;
		let status: number;
		let body: unknown;
		let responseHeaders: Record<string, string | null> | undefined;
		try {
			const headers = {
				"content-type": "application/json",
				...(token ? { authorization: `Bearer ${token}` } : {}),
				...(testCase.projectIdentity && !isSite ? { [target.projectIdentityHeader]: testCase.projectIdentity } : {}),
				// The TypeScript site host reads the tenant of the case from here. The .NET host has one tenant and ignores the header.
				...(isSite ? { "x-parity-tenant": tenantId } : {})
			};
			const response = isGet
				? await fetch(`${target.siteUrl ?? target.url}${substitute(step.get, bindings) as string}`, { headers })
				: isPost
				? await fetch(`${target.siteUrl ?? target.url}${substitute(step.post, bindings) as string}`, { method: "POST", headers, body: JSON.stringify(substitute(step.body, bindings)) })
				: await fetch(`${target.url}/rpc`, {
					method: "POST",
					headers,
					body: JSON.stringify({ jsonrpc: "2.0", id: 1, method: step.method, params: substitute(step.params ?? {}, bindings) })
				});
			status = response.status;
			if (isGet) responseHeaders = Object.fromEntries((step.headers ?? []).map((name) => [name, response.headers.get(name)]));
			const text = await response.text();
			try {
				body = JSON.parse(text);
			} catch {
				body = text;
			}
		} catch (error) {
			if (error instanceof RecordingError) throw new RecordingError(`${label}: ${error.message}`);
			throw new RecordingError(`${label}: request failed: ${(error as Error).message}`);
		}
		if (isSite) {
			const expected = (target.candidate ? step.candidateStatus : undefined) ?? step.expectStatus ?? 200;
			if (status !== expected) throw new RecordingError(`${label}: HTTP ${status}, expected ${expected}: ${JSON.stringify(body)}`);
			if (step.as) bindings[step.as] = body;
			steps.push(isGet
				? { method: "GET", path: substitute(step.get, bindings), status, ...(step.headers?.length ? { headers: responseHeaders } : {}), ...(step.omitBody ? {} : { body }) }
				: { method: "POST", path: substitute(step.post, bindings), status, body });
			continue;
		}
		const failed = status < 200 || status >= 300 || (body as { error?: unknown } | null)?.error !== undefined;
		if (failed !== (step.expectError === true)) {
			throw new RecordingError(`${label}: ${failed ? "failed" : "succeeded but expectError is set"} (HTTP ${status}) ${JSON.stringify(body)}`);
		}
		if (step.as) bindings[step.as] = (body as { result?: unknown } | null)?.result;
		steps.push({ method: step.method, status, body });
	}
	const observation = createNormalizer({
		...Object.fromEntries(releaseNames.map((name) => [name, CLI_FIXTURE_RELEASE])),
		[renamedTenantId]: "<renamed-tenant>",
		[tenantId]: "<tenant>",
		[tenantDisplayName(renamedTenantId)]: "<renamed-tenant-name>",
		[tenantDisplayName(tenantId)]: "<tenant-name>"
	})({ steps: target.actorSubject ? maskActor(steps, target.actorSubject) : steps }) as Observation;
	for (const [index, step] of testCase.steps.entries()) {
		const observed = (observation as unknown as { steps: { body?: { result?: unknown } }[] }).steps[index];
		// An RPC step names pointers into the result; a get step names pointers into the response body.
		for (const pointer of "method" in step ? step.unordered ?? [] : "get" in step ? step.unordered ?? [] : []) {
			sortUnordered("method" in step ? observed?.body?.result : observed?.body, pointer.split("/").slice(1).map((key) => key.replace(/~1/g, "/").replace(/~0/g, "~")), `${testCase.id} step ${index + 1}`, pointer);
		}
	}
	return observation;
}

/** Sorts the arrays that a JSON Pointer names (`*` is each element of an array) by the text of their normalized elements. A pointer that names nothing is a failure. */
function sortUnordered(root: unknown, keys: string[], label: string, pointer: string): void {
	const visit = (value: unknown, rest: string[]): void => {
		if (rest.length === 0) {
			if (!Array.isArray(value)) throw new RecordingError(`${label}: unordered ${pointer} is not an array`);
			const keyed = value.map((item) => [JSON.stringify(item), item] as const).sort((a, b) => (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : 0));
			value.splice(0, value.length, ...keyed.map(([, item]) => item));
			return;
		}
		const [key, ...tail] = rest;
		if (key === "*") {
			if (!Array.isArray(value)) throw new RecordingError(`${label}: unordered ${pointer} has no array at *`);
			for (const item of value) visit(item, tail);
			return;
		}
		if (!value || typeof value !== "object" || !(key in value)) throw new RecordingError(`${label}: the response has no ${pointer}`);
		visit((value as Record<string, unknown>)[key], tail);
	};
	visit(root, keys);
}

/** The display name of a tenant ID, as the host writes it: no 12-digit hash suffix, and each word starts with an upper-case letter. */
function tenantDisplayName(tenantId: string): string {
	return tenantId.replace(/-[0-9a-f]{12}$/i, "").split(/[-_]+/).filter((segment) => segment.length > 0).map((segment) => `${segment.charAt(0).toUpperCase()}${segment.slice(1)}`).join(" ");
}

/** The authentication subject of the actor is the login of the host: a fixed name for the TypeScript host, the OS user for the .NET host. A value that is exactly that name is masked. */
function maskActor(value: unknown, subject: string): unknown {
	if (value === subject) return "<actor>";
	if (Array.isArray(value)) return value.map((item) => maskActor(item, subject));
	if (value && typeof value === "object") return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, maskActor(item, subject)]));
	return value;
}
