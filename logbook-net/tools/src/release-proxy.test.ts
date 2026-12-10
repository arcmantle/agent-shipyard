import { expect, test } from "bun:test";
import { CLI_FIXTURE_RELEASE } from "./instruction-fixtures.ts";
import { validateCase } from "./cases.ts";
import { netInstructionRelease } from "./release-proxy.ts";

test("the proxy sets the version parameter of a call to the fixture release and changes nothing else", async () => {
	const seen: string[] = [];
	const upstream = Bun.serve({
		port: 0,
		hostname: "127.0.0.1",
		async fetch(request) {
			seen.push(await request.text());
			return new Response("{}");
		}
	});
	try {
		const env: Record<string, string> = { AGENT_LOGBOOK_API_URL: `http://127.0.0.1:${upstream.port}` };
		const release = await netInstructionRelease(["sh", "-c", "echo 7.7.7", "tool"])("/", env);
		try {
			expect(release.releaseNames).toEqual(["7.7.7"]);
			expect(env.AGENT_LOGBOOK_API_URL).not.toBe(`http://127.0.0.1:${upstream.port}`);
			await fetch(`${env.AGENT_LOGBOOK_API_URL}/rpc`, { method: "POST", body: JSON.stringify({ id: 1, method: "listInstructionSources", params: { version: "7.7.7", key: "a" } }) });
			await fetch(`${env.AGENT_LOGBOOK_API_URL}/rpc`, { method: "POST", body: JSON.stringify({ id: 2, method: "other", params: { key: "a" } }) });
			expect(seen.map((text) => JSON.parse(text))).toEqual([
				{ id: 1, method: "listInstructionSources", params: { version: CLI_FIXTURE_RELEASE, key: "a" } },
				{ id: 2, method: "other", params: { key: "a" } }
			]);
		} finally {
			release.dispose?.();
		}
	} finally {
		upstream.stop(true);
	}
});

test("a case with instructionRelease must be a boolean", () => {
	const base = { id: "cli/instruction-x", surface: "cli", workspace: { folder: "x" }, argv: ["instruction", "list"], stdout: "text" };
	expect(() => validateCase({ ...base, instructionRelease: true }, "x")).not.toThrow();
	expect(() => validateCase({ ...base, instructionRelease: "yes" }, "x")).toThrow("instructionRelease must be a boolean");
});

test("the site release needs the database of the host", async () => {
	const { netSiteInstructionRelease } = await import("./release-proxy.ts");
	await expect(netSiteInstructionRelease(["sh", "-c", "echo 7.7.7", "tool"], undefined)()).rejects.toThrow("AGENT_LOGBOOK_LOCAL_PG_URL");
});
