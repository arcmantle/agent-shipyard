import { readdirSync, readFileSync } from "node:fs";
import path from "node:path";

/** A remote saved login that exists before the case runs. The recorder writes it in the format of the implementation that runs the case. */
export type SavedLoginSeed = { name: string; serviceUrl: string; tenantId: string; userId: string; displayName?: string; accessToken: string; expiresAt: string };
export type CliCase = {
	id: string;
	surface: "cli";
	workspace: { folder: string; files?: Record<string, string> };
	/** Commands that run first in the same home and workspace. Each must exit 0 with JSON output; `as` binds it for `${name.field}` in later arguments. */
	setup?: { argv: string[]; as?: string }[];
	argv: string[];
	stdout: "json" | "text";
	expectExitCode?: number;
	/** The TypeScript command writes the operating-system credential store (the saved login). The recorder then puts a fake credential tool first in PATH, so the real store is never touched. */
	fakeCredentialStore?: boolean;
	/** Remote saved logins that exist before the case runs (the last one is active). Needs fakeCredentialStore. A real login needs a person and a real Azure tenant, so a case cannot create one. */
	savedLogins?: SavedLoginSeed[];
	/** The case reads the fixture instruction release (CLI_FIXTURE_RELEASE): the recorder makes the implementation read the fixture defaults under that name. */
	instructionRelease?: boolean;
};
/**
 * `unordered` lists JSON Pointers into the response `result` of an array whose order the TypeScript host leaves open (a read without ORDER BY, or an order by
 * a random ID). A `*` in a pointer stands for each element of an array. The recorder sorts these arrays by the text of each normalized element, in the recording and in a check, so
 * both hosts compare as a set. A step that comes first in the case must show an ID before an unordered array shows it, so that its placeholder number does not depend on the order.
 */
export type RpcStep = { as?: string; method: string; params?: unknown; expectError?: boolean; unordered?: string[] };
/** `projectIdentity` runs the case in the project that the identity names, as the project identity header of a store does. Use it for a read that spans the project, so the data of another case cannot change the result. */
export type RpcCase = { id: string; surface: "rpc"; projectIdentity?: string; steps: RpcStep[] };
/**
 * One JSON-RPC request of an MCP stdio session. The recorder numbers the requests and sends them one by one after the initialize handshake of the
 * first step. `tools` keeps only the named tools of a `tools/list` result, so a candidate that lists fewer tools than the legacy server still
 * compares the tools that it implements. `pick` keeps only the listed JSON Pointers of the response `result`. `omit` removes the listed JSON Pointers of
 * the `result` (after `tools`) from the observation of both implementations: use it only for a protocol detail of the SDK version that has no behavior, and name it in the case. `as` binds the response `result` for `${name.field}`.
 */
export type McpStep = { method: string; params?: unknown; as?: string; tools?: string[]; pick?: string[]; omit?: string[] };
/**
 * An MCP case runs the CLI with `--mcp` in the workspace. `setup` is the same as for a CLI case. `needsStore` marks a case whose tools read or write the
 * store: the TypeScript server then runs through `legacy-mcp.ts`, over the store that the setup commands filled.
 */
export type McpCase = {
	id: string;
	surface: "mcp";
	workspace: { folder: string; files?: Record<string, string> };
	setup?: { argv: string[]; as?: string }[];
	needsStore?: boolean;
	/** The case reads the fixture instruction release, as for a CLI case. */
	instructionRelease?: boolean;
	steps: McpStep[];
};
/** One request of a site case: a GET of a website route under `/api`. `as` binds the parsed JSON body; `expectStatus` is the HTTP status that the case expects (default 200). */
export type SiteGetStep = {
	as?: string;
	get: string;
	expectStatus?: number;
	/** The status that the .NET candidate gives where it differs from `expectStatus` of the TypeScript host (an intended difference). */
	candidateStatus?: number;
	/** Response headers (lower-case names) that the observation keeps, as `headers`. Use it for a route whose headers are its contract, such as a served file. */
	headers?: string[];
	/** The observation keeps no body. Use it for a served file, whose bytes differ by design between the two releases. */
	omitBody?: boolean;
	/** JSON Pointers into the response body of arrays whose order the TypeScript host leaves open; see `RpcStep`. */
	unordered?: string[];
};
/**
 * One request of a site case that opens the stream `/events`: the observation keeps the response headers named in `headers` and the first `take` events.
 * `trigger.after` is the number of events to read before the trigger runs; the trigger is a POST that changes data, so a later event shows its change.
 * An event is its lines: `retry` and the parsed JSON of `data`. `${name.field}` substitution applies to the path and the trigger.
 */
export type SiteEventsStep = { events: string; take: number; headers?: string[]; trigger?: { after: number; post: string; body: unknown } };
/**
 * A site case drives the website read routes of the host under `/api`. Its steps run in order on one tenant: an RPC step prepares the data, a `get` step
 * reads a route and is observed. `projectIdentity` is the project of the RPC steps; a route names its project in its own `project` query parameter.
 */
export type SiteCase = { id: string; surface: "site"; projectIdentity?: string; /** The case reads the fixture instruction release (CLI_FIXTURE_RELEASE) in both site hosts. */ instructionRelease?: boolean; steps: (RpcStep | SiteGetStep | SitePostStep | SiteEventsStep)[] };
/**
 * One request of a site case that writes: a POST of a JSON `body` to a route under `/api`. `${name.field}` substitution applies to the path and the body.
 * It is observed like a `get` step (method, path, status, body); `as` binds the parsed response body; `expectStatus` defaults to 200.
 */
export type SitePostStep = { as?: string; post: string; body: unknown; expectStatus?: number; candidateStatus?: number };
/**
 * The route that a GET path of a site case belongs to. The served files of the website (`/` and `/index.html`) are no route of the TypeScript source, so the inventory
 * has no surface for them; they belong to `/site-config.json`, the first route that the website loads.
 */
export function siteRoutePath(requestPath: string): string {
	const pathName = requestPath.split("?")[0]!;
	return pathName === "/" || pathName === "/index.html" ? "/site-config.json" : pathName;
}
export type Case = CliCase | RpcCase | McpCase | SiteCase;

export class CaseError extends Error {}

export function validateCase(value: unknown, source: string): Case {
	const fail = (message: string): never => {
		throw new CaseError(`${source}: ${message}`);
	};
	if (!value || typeof value !== "object") return fail("case must be an object");
	const item = value as Record<string, unknown>;
	if (typeof item.id !== "string" || !/^[a-z0-9-]+\/[a-z0-9-]+$/.test(item.id)) return fail("id must be <surface>/<name>");
	if (item.surface !== "cli" && item.surface !== "rpc" && item.surface !== "mcp" && item.surface !== "site") return fail("surface must be cli, rpc, mcp or site");
	if (!item.id.startsWith(`${item.surface}/`)) return fail("id must start with the surface");
	if (item.surface === "cli" || item.surface === "mcp") {
		const workspace = item.workspace as { folder?: unknown } | undefined;
		if (typeof workspace?.folder !== "string" || /[\\/]/.test(workspace.folder) || workspace.folder.startsWith(".")) return fail("workspace.folder must be one plain folder name");
		if (item.surface === "cli" && (!Array.isArray(item.argv) || !item.argv.every((arg) => typeof arg === "string"))) return fail("argv must be a string array");
		if (item.setup !== undefined) {
			if (!Array.isArray(item.setup)) return fail("setup must be an array");
			for (const step of item.setup as Record<string, unknown>[]) {
				if (!step || !Array.isArray(step.argv) || !step.argv.every((arg) => typeof arg === "string")) return fail("each setup step needs an argv string array");
				if (step.as !== undefined && typeof step.as !== "string") return fail("setup as must be a string");
			}
		}
		if (item.needsStore !== undefined && (item.surface !== "mcp" || typeof item.needsStore !== "boolean")) return fail("needsStore must be a boolean and applies to mcp cases only");
		if (item.instructionRelease !== undefined && typeof item.instructionRelease !== "boolean") return fail("instructionRelease must be a boolean");
		if (item.fakeCredentialStore !== undefined && (item.surface !== "cli" || typeof item.fakeCredentialStore !== "boolean")) return fail("fakeCredentialStore must be a boolean and applies to cli cases only");
		if (item.savedLogins !== undefined) {
			const valid = item.surface === "cli" && item.fakeCredentialStore === true && Array.isArray(item.savedLogins) && item.savedLogins.length > 0
				&& item.savedLogins.every((login: Record<string, unknown>) => ["name", "serviceUrl", "tenantId", "userId", "accessToken", "expiresAt"].every((key) => typeof login[key] === "string" && login[key] !== "") && (login.displayName === undefined || typeof login.displayName === "string"));
			if (!valid) return fail("savedLogins must be a non-empty list of saved logins (name, serviceUrl, tenantId, userId, accessToken, expiresAt, optional displayName) and applies to cli cases with fakeCredentialStore");
		}
		if (item.surface === "cli") {
			if (item.stdout !== "json" && item.stdout !== "text") return fail("stdout must be json or text");
			if (item.expectExitCode !== undefined && !Number.isInteger(item.expectExitCode)) return fail("expectExitCode must be an integer");
		} else {
			if (!Array.isArray(item.steps) || item.steps.length === 0) return fail("steps must be a non-empty array");
			const steps = item.steps as Record<string, unknown>[];
			if (steps[0]?.method !== "initialize") return fail("the first step must be initialize");
			for (const step of steps) {
				if (!step || typeof step.method !== "string") return fail("each step needs a method");
				for (const key of ["tools", "pick", "omit"]) {
					const list = step[key];
					if (list !== undefined && (!Array.isArray(list) || !list.every((entry) => typeof entry === "string"))) return fail(`step ${key} must be a string array`);
				}
				if (step.tools !== undefined && step.method !== "tools/list") return fail("step tools applies to tools/list only");
			}
		}
	} else {
		if (!Array.isArray(item.steps) || item.steps.length === 0) return fail("steps must be a non-empty array");
		if (item.instructionRelease !== undefined && (item.surface !== "site" || typeof item.instructionRelease !== "boolean")) return fail("instructionRelease must be a boolean");
		if (item.projectIdentity !== undefined && (typeof item.projectIdentity !== "string" || item.projectIdentity.length === 0)) return fail("projectIdentity must be a non-empty string");
		for (const step of item.steps as Record<string, unknown>[]) {
			if (item.surface === "site" && step && typeof step.get === "string") {
				if (!/^(\/api\/[a-z0-9/-]+|\/site-config\.json|\/index\.html|\/)(\?.*)?$/.test(step.get)) return fail("a get step must be a path under /api, /site-config.json, /index.html or /");
				if (step.headers !== undefined && (!Array.isArray(step.headers) || !step.headers.every((name) => typeof name === "string" && name === name.toLowerCase()))) return fail("step headers must be an array of lower-case names");
				if (step.expectStatus !== undefined && !Number.isInteger(step.expectStatus)) return fail("expectStatus must be an integer");
				if (step.candidateStatus !== undefined && !Number.isInteger(step.candidateStatus)) return fail("candidateStatus must be an integer");
				if (step.unordered !== undefined && (!Array.isArray(step.unordered) || !step.unordered.every((entry) => typeof entry === "string" && entry.startsWith("/")))) return fail("step unordered must be an array of JSON Pointers");
				continue;
			}
			if (item.surface === "site" && step && typeof step.events === "string") {
				if (!/^\/events(\?.*)?$/.test(step.events)) return fail("an events step must be the path /events");
				if (!Number.isInteger(step.take) || (step.take as number) < 1) return fail("an events step needs take, a positive integer");
				const trigger = step.trigger as { after?: unknown; post?: unknown; body?: unknown } | undefined;
				if (trigger !== undefined && (!Number.isInteger(trigger.after) || typeof trigger.post !== "string" || !/^\/api\/[a-z0-9/-]+(\?.*)?$/.test(trigger.post) || trigger.body === undefined)) return fail("an events trigger needs after, a post path under /api and a body");
				continue;
			}
			if (item.surface === "site" && step && typeof step.post === "string") {
				if (!/^\/api\/[a-z0-9/-]+(\?.*)?$/.test(step.post)) return fail("a post step must be a path under /api");
				if (step.body === undefined) return fail("a post step needs a body");
				if (step.expectStatus !== undefined && !Number.isInteger(step.expectStatus)) return fail("expectStatus must be an integer");
				if (step.candidateStatus !== undefined && !Number.isInteger(step.candidateStatus)) return fail("candidateStatus must be an integer");
				continue;
			}
			if (!step || typeof step.method !== "string") return fail(item.surface === "site" ? "each step needs a method, a get or a post" : "each step needs a method");
			if (step.unordered !== undefined && (!Array.isArray(step.unordered) || !step.unordered.every((entry) => typeof entry === "string" && entry.startsWith("/")))) return fail("step unordered must be an array of JSON Pointers");
		}
	}
	return item as unknown as Case;
}

export function loadCases(casesRoot: string): Case[] {
	return readdirSync(casesRoot, { recursive: true })
		.map(String)
		.filter((file) => file.endsWith(".case.json"))
		.sort()
		.map((file) => {
			const testCase = validateCase(JSON.parse(readFileSync(path.join(casesRoot, file), "utf8")), file);
			const expected = file.replace(/\.case\.json$/, "").split(path.sep).join("/");
			if (testCase.id !== expected) throw new CaseError(`${file}: id ${testCase.id} must match the file path ${expected}`);
			return testCase;
		});
}
