import { readFileSync } from "node:fs";
import path from "node:path";
import { describe, expect, it } from "vitest";
import { AgentLogbookStore, describeInstructionError } from "../services/agent-logbook-store.js";
import { InstructionRequestError } from "@agent-logbook/core/instructions";
import { getJson, postJson, readSource, run, skillKeys, type Source } from "./support.js";

// The routes of the website against the real .NET Local API host.

const generatedTypes = path.resolve(import.meta.dirname, "../../../core/src/generated/api.ts");

/** One request per route of the generated contract. A route answers the request for its method with a status that is not 404, 405, or 5xx. */
const routes: Record<string, { method: "GET" | "POST"; path?: string; body?: unknown }> = {
	"/api/project-summary": { method: "GET" },
	"/api/project-debt": { method: "GET" },
	"/api/project-graph": { method: "GET" },
	"/api/projects": { method: "GET" },
	"/api/snapshot": { method: "GET" },
	"/api/project-context": { method: "GET" },
	"/api/issue-comments": { method: "GET" },
	"/api/plan-entries": { method: "GET" },
	"/api/entity-relations": { method: "GET" },
	"/api/project-adrs": { method: "GET" },
	"/api/initiative-tab": { method: "GET" },
	"/api/initiative-detail": { method: "GET" },
	"/api/entity-detail": { method: "GET" },
	"/api/orchestration/runs": { method: "GET" },
	"/api/orchestration/initiative-runs": { method: "GET" },
	"/api/orchestration/run": { method: "GET" },
	"/api/orchestration/stop": { method: "POST", body: {} },
	"/api/project-mutation": { method: "POST", body: {} },
	"/api/instructions/catalog": { method: "GET" },
	"/api/instructions/source": { method: "GET", path: "/api/instructions/source?key=skill/unknown-key" },
	"/api/instructions/compare": { method: "GET" },
	"/api/instructions/dependencies": { method: "GET" },
	"/api/instructions/history": { method: "GET" },
	"/api/instructions/revision": { method: "GET" },
	"/api/instructions/restore": { method: "POST", body: {} },
	"/api/instructions/preview": { method: "POST", body: {} },
	"/api/instructions/changes": { method: "POST", body: {} },
	"/api/instructions/fragments/create": { method: "POST", body: {} },
	"/api/instructions/fragments/remove": { method: "POST", body: {} },
	"/api/instructions/reset/inspect": { method: "GET" },
	"/api/instructions/reset": { method: "POST", body: {} },
	"/api/instructions/reset-all/inspect": { method: "GET" },
	"/api/instructions/reset-all": { method: "POST", body: {} },
	"/api/search/capability": { method: "GET" },
	"/api/search": { method: "GET" },
	"/api/themes/active": { method: "GET" },
	"/api/themes": { method: "GET" },
	"/api/themes/backgrounds": { method: "GET" },
	"/api/themes/scripts": { method: "GET" },
	"/site-config.json": { method: "GET" }
};

/** Parameterized Theme Studio contract routes covered end-to-end with created resources below. */
const parameterizedThemeRoutes = [
	"/api/themes/{id}",
	"/api/themes/{id}/activate",
	"/api/themes/backgrounds/{id}",
	"/api/themes/scripts/{id}"
] as const;

const tinyPng = new Uint8Array([
	0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a,
	0x00, 0x00, 0x00, 0x0d, 0x49, 0x48, 0x44, 0x52,
	0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
	0x08, 0x06, 0x00, 0x00, 0x00, 0x1f, 0x15, 0xc4,
	0x89, 0x00, 0x00, 0x00, 0x0a, 0x49, 0x44, 0x41,
	0x54, 0x78, 0x9c, 0x63, 0x00, 0x01, 0x00, 0x00,
	0x05, 0x00, 0x01, 0x0d, 0x0a, 0x2d, 0xb4, 0x00,
	0x00, 0x00, 0x00, 0x49, 0x45, 0x4e, 0x44, 0xae,
	0x42, 0x60, 0x82
]);

describe("website routes against the real API", () => {
	it("covers every route of the generated contract, and the host answers each of them", async () => {
		const contract = [...readFileSync(generatedTypes, "utf8").matchAll(/^ {4}"(\/[^"]+)": \{$/gm)].map((match) => match[1]!);
		// /events is a stream: the next test reads its head.
		expect([...contract].filter((route) => route !== "/events").sort()).toEqual([...Object.keys(routes), ...parameterizedThemeRoutes].sort());
		expect(contract).toContain("/events");

		for (const [route, request] of Object.entries(routes)) {
			const response = await fetch(request.path ?? route, request.method === "POST" ? { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(request.body) } : undefined);
			expect([404, 405], `${request.method} ${route} answered ${response.status}`).not.toContain(response.status);
			expect(response.status, `${request.method} ${route}`).toBeLessThan(500);
			await response.body?.cancel();
		}
	});

	it("serves the embedded site, the site configuration, and the event stream", async () => {
		const page = await fetch("/");
		expect(page.status).toBe(200);
		expect(page.headers.get("content-type")).toContain("text/html");
		expect(await page.text()).toContain("<script");

		const config = await getJson<{ currentTenant: string; availableTenants: unknown[] }>("/site-config.json");
		expect(typeof config.currentTenant).toBe("string");
		expect(Array.isArray(config.availableTenants)).toBe(true);

		const controller = new AbortController();
		const events = await fetch("/events", { signal: controller.signal });
		expect(events.status).toBe(200);
		expect(events.headers.get("content-type")).toContain("text/event-stream");
		controller.abort();
	});

	it("loads the instruction catalog through the site store with the owner of the login", async () => {
		const store = new AgentLogbookStore();
		await store.loadInstructionCatalog();
		const catalog = store.instructionCatalog.get();
		expect(store.instructionError.get()).toBeNull();
		expect(catalog?.items.length).toBeGreaterThan(0);
		expect(catalog?.owner).toMatchObject({ type: "cloud" });
	});

	it("exercises all Theme Studio CRUD, upload, and activation routes against the real API", async () => {
		const initialActive = await getJson<{ id: string }>("/api/themes/active");
		expect(initialActive.id).toBeTruthy();

		const createdThemeResponse = await postJson("/api/themes", {
			name: `Workflow Theme ${run}`,
			baseMode: "dark",
			tokens: { "--accent": "#d6ad4f" },
			backgroundMode: "none",
			backgroundImageId: null,
			canvasScriptId: null,
			canvasScriptParams: {},
			backgroundOpacity: 0.85,
			backgroundBlurPx: 0,
			surfaceOpacity: 0.86,
			surfaceBlurPx: 14
		});
		expect(createdThemeResponse.status).toBe(201);
		const createdTheme = (await createdThemeResponse.json()) as { id: string; name: string };

		const updatedThemeResponse = await fetch(`/api/themes/${encodeURIComponent(createdTheme.id)}`, {
			method: "PUT",
			headers: { "content-type": "application/json" },
			body: JSON.stringify({
				name: `Workflow Theme Updated ${run}`,
				baseMode: "light",
				tokens: { "--accent": "#8a6410" },
				backgroundMode: "none",
				backgroundImageId: null,
				canvasScriptId: null,
				canvasScriptParams: {},
				backgroundOpacity: 0.8,
				backgroundBlurPx: 2,
				surfaceOpacity: 0.9,
				surfaceBlurPx: 10
			})
		});
		expect(updatedThemeResponse.status).toBe(200);

		const activateResponse = await fetch(`/api/themes/${encodeURIComponent(createdTheme.id)}/activate`, { method: "POST" });
		expect(activateResponse.status).toBe(200);

		const restoreResponse = await fetch(`/api/themes/${encodeURIComponent(initialActive.id)}/activate`, { method: "POST" });
		expect(restoreResponse.status).toBe(200);

		const deleteThemeResponse = await fetch(`/api/themes/${encodeURIComponent(createdTheme.id)}`, { method: "DELETE" });
		expect(deleteThemeResponse.status).toBe(204);

		const boundary = `----logbookWorkflow${run}`;
		const encoder = new TextEncoder();
		const multipartBody = Buffer.concat([
			encoder.encode(`--${boundary}\r\nContent-Disposition: form-data; name="file"; filename="workflow-${run}.png"\r\nContent-Type: image/png\r\n\r\n`),
			tinyPng,
			encoder.encode(`\r\n--${boundary}--\r\n`)
		]);
		const uploadResponse = await fetch("/api/themes/backgrounds", {
			method: "POST",
			headers: { "content-type": `multipart/form-data; boundary=${boundary}` },
			body: multipartBody
		});
		expect(uploadResponse.status).toBe(201);
		const uploaded = (await uploadResponse.json()) as { id: string; url: string };

		const streamResponse = await fetch(uploaded.url);
		expect(streamResponse.status).toBe(200);
		expect(streamResponse.headers.get("content-type")).toContain("image/png");
		await streamResponse.body?.cancel();

		const deleteBgResponse = await fetch(`/api/themes/backgrounds/${encodeURIComponent(uploaded.id)}`, { method: "DELETE" });
		expect(deleteBgResponse.status).toBe(204);

		const createdScriptResponse = await postJson("/api/themes/scripts", {
			name: `Workflow Script ${run}`,
			description: "Workflow test script",
			sourceTs: "export function render() {}"
		});
		expect(createdScriptResponse.status).toBe(201);
		const createdScript = (await createdScriptResponse.json()) as { id: string };

		const fetchedScript = await getJson<{ id: string }>(`/api/themes/scripts/${encodeURIComponent(createdScript.id)}`);
		expect(fetchedScript.id).toBe(createdScript.id);

		const updatedScriptResponse = await fetch(`/api/themes/scripts/${encodeURIComponent(createdScript.id)}`, {
			method: "PUT",
			headers: { "content-type": "application/json" },
			body: JSON.stringify({
				name: `Workflow Script Updated ${run}`,
				description: "Updated",
				sourceTs: "export function render() { return; }"
			})
		});
		expect(updatedScriptResponse.status).toBe(200);

		const deleteScriptResponse = await fetch(`/api/themes/scripts/${encodeURIComponent(createdScript.id)}`, { method: "DELETE" });
		expect(deleteScriptResponse.status).toBe(204);
	});
});

describe("instruction-route differences of the .NET host", () => {
	it("answers a request that is not valid with HTTP 400 and a text", async () => {
		const missingKey = await fetch("/api/instructions/source");
		const otherTenant = await fetch("/api/instructions/catalog?tenant=someone-else");

		for (const response of [missingKey, otherTenant]) {
			expect(response.status).toBe(400);
			expect(response.headers.get("content-type")).toContain("text/plain");
			expect((await response.text()).length).toBeGreaterThan(0);
		}
	});

	it("answers a refused write with HTTP 422 and the JSON error with its data, and the store names the reason", async () => {
		const key = (await skillKeys())[7]!;
		const before = await readSource(key);
		const broken = "\n<!-- include:fragment/missing-for-workflow -->\n";

		const response = await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: broken, expectedRevision: before.source.revision });
		const refusal = await response.json() as { error: string; data: { instructionWriteError: boolean; reason: string } };

		expect(response.status).toBe(422);
		expect(response.headers.get("content-type")).toContain("application/json");
		expect(refusal.error.length).toBeGreaterThan(0);
		expect(refusal.data).toMatchObject({ instructionWriteError: true, reason: "invalid-source" });

		const store = new AgentLogbookStore();
		await store.openInstructions();
		store.selectInstructionCategory("skill");
		await store.selectInstruction(key);
		expect(await store.saveInstructionSource(broken)).toBe(false);
		expect(store.instructionError.get()).toBe(describeInstructionError(new InstructionRequestError(refusal.error, refusal.data as never)));
		// A refusal for another reason than a stale revision opens no conflict panel.
		expect(store.instructionConflict.get()).toBeNull();
		expect((await readSource(key)).source.revision).toBe(before.source.revision);
	});

	it("answers a stale revision with HTTP 422 and the current source as error data", async () => {
		const key = (await skillKeys())[8]!;
		const before = await readSource(key);
		const first = await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: `\nFirst ${run}.\n`, expectedRevision: before.source.revision });
		expect(first.status).toBe(200);

		const stale = await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: `\nSecond ${run}.\n`, expectedRevision: before.source.revision });
		const refusal = await stale.json() as { data: { reason: string; currentSource: Source } };

		expect(stale.status).toBe(422);
		expect(refusal.data.reason).toBe("revision-conflict");
		expect(refusal.data.currentSource).toMatchObject({ key, frontmatter: before.frontmatter, body: `\nFirst ${run}.\n` });
		expect(refusal.data.currentSource.source.revision).toBe(before.source.revision + 1);
	});

	it("answers a Reset All with stale revisions with HTTP 409 and the JSON error", async () => {
		const key = (await skillKeys())[9]!;
		const before = await readSource(key);
		expect((await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: `\nOverride ${run}.\n`, expectedRevision: before.source.revision })).status).toBe(200);
		const inspection = await getJson<{ confirmationToken: string; expectedRevisions: { key: string; sourceType: string; expectedRevision: number }[] }>("/api/instructions/reset-all/inspect");
		expect(inspection.expectedRevisions.some((revision) => revision.key === key)).toBe(true);

		const withoutToken = await postJson("/api/instructions/reset-all", { expectedRevisions: inspection.expectedRevisions });
		const stale = await postJson("/api/instructions/reset-all", {
			expectedRevisions: inspection.expectedRevisions.map((revision) => ({ ...revision, expectedRevision: 9999 })),
			confirmationToken: inspection.confirmationToken
		});
		const refusal = await stale.json() as { error: string; data: { instructionResetAllError: boolean; reason: string } };

		expect(withoutToken.status).toBe(400);
		expect(stale.status).toBe(409);
		expect(stale.headers.get("content-type")).toContain("application/json");
		expect(refusal.data).toMatchObject({ instructionResetAllError: true, reason: "revision-conflict" });
		expect((await readSource(key)).body).toBe(`\nOverride ${run}.\n`);
	});
});
