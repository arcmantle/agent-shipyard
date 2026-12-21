import { mkdtemp, mkdir, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, describe, expect, it, vi } from "vitest";
import { BUILT_IN_ANIMATIONS, CANVAS_TYPES_DTS } from "./animations.js";
import { runCli, type CliIo } from "./cli.js";
import type { CanvasScriptItem, ThemeItem } from "./types.js";

const tempDirs: string[] = [];

async function makeTempDir(): Promise<string> {
	const dir = await mkdtemp(join(tmpdir(), "theme-studio-cli-test-"));
	tempDirs.push(dir);
	return dir;
}

afterEach(async () => {
	while (tempDirs.length > 0) {
		const dir = tempDirs.pop()!;
		await rm(dir, { recursive: true, force: true });
	}
});

function createIo(overrides: Partial<CliIo> = {}) {
	let stdout = "";
	let stderr = "";
	const io: CliIo = {
		stdout: (text) => {
			stdout += text;
		},
		stderr: (text) => {
			stderr += text;
		},
		env: {},
		...overrides
	};
	return {
		io,
		getStdout: () => stdout,
		getStderr: () => stderr
	};
}

function jsonResponse(body: unknown, status = 200): Response {
	return new Response(JSON.stringify(body), {
		status,
		headers: { "Content-Type": "application/json" }
	});
}

function voidResponse(status = 204): Response {
	return new Response(null, { status });
}

const SAMPLE_VALID_SCRIPT = `export const parameters: CanvasParameters = {
	speed: { type: "number", label: "Speed", default: 1.5, min: 0.1, max: 5, step: 0.1 },
	glow: { type: "boolean", label: "Glow", default: true }
};

export function render(frame: CanvasFrame): void {
	frame.ctx.clearRect(0, 0, frame.width, frame.height);
}
`;

const SAMPLE_INVALID_SCRIPT = `export function render(frame: CanvasFrame): void {
	const x = ;
}
`;

const SAMPLE_SCRIPT_ITEM: CanvasScriptItem = {
	id: "scr-1",
	name: "Aurora Waves",
	slug: "aurora-waves",
	description: "Soft aurora ribbons",
	sourceTs: SAMPLE_VALID_SCRIPT,
	isSystem: false,
	createdAt: "2026-01-01T00:00:00Z",
	updatedAt: "2026-01-01T00:00:00Z"
};

const SAMPLE_THEME_ITEM: ThemeItem = {
	id: "thm-1",
	name: "Midnight Aurora",
	slug: "midnight-aurora",
	baseMode: "dark",
	isSystem: false,
	isActive: true,
	tokens: { "--accent": "#d6ad4f" },
	backgroundMode: "canvas",
	backgroundImageId: null,
	backgroundImageUrl: null,
	canvasScriptId: "scr-1",
	canvasScriptName: "Aurora Waves",
	canvasScriptSource: SAMPLE_VALID_SCRIPT,
	canvasScriptParams: { speed: 1.5 },
	backgroundOpacity: 1,
	backgroundBlurPx: 0,
	surfaceOpacity: 0.85,
	surfaceBlurPx: 12
};

describe("theme-studio CLI", () => {
	it("prints help text for --help and help", async () => {
		const { io, getStdout, getStderr } = createIo();
		const code = await runCli(["--help"], io);
		expect(code).toBe(0);
		expect(getStderr()).toBe("");
		expect(getStdout()).toContain("theme-studio");
		expect(getStdout()).toContain("scripts save");
		expect(getStdout()).toContain("themes activate");
	});

	it("prints CANVAS_TYPES_DTS for types command", async () => {
		const { io, getStdout, getStderr } = createIo();
		const code = await runCli(["types"], io);
		expect(code).toBe(0);
		expect(getStderr()).toBe("");
		expect(getStdout().trim()).toBe(CANVAS_TYPES_DTS.trim());
	});

	it("lists built-in examples as JSON and prints individual example source", async () => {
		const listRun = createIo();
		const listCode = await runCli(["examples"], listRun.io);
		expect(listCode).toBe(0);
		const listed = JSON.parse(listRun.getStdout()) as Array<{
			slug: string;
			name: string;
			description: string;
			context: string;
		}>;
		expect(listed.length).toBe(BUILT_IN_ANIMATIONS.length);
		expect(listed[0]).toEqual({
			slug: BUILT_IN_ANIMATIONS[0]!.slug,
			name: BUILT_IN_ANIMATIONS[0]!.name,
			description: BUILT_IN_ANIMATIONS[0]!.description,
			context: BUILT_IN_ANIMATIONS[0]!.contextType
		});

		const slug = BUILT_IN_ANIMATIONS[0]!.slug;
		const sourceRun = createIo();
		const sourceCode = await runCli(["examples", slug], sourceRun.io);
		expect(sourceCode).toBe(0);
		expect(sourceRun.getStdout().trim()).toBe(BUILT_IN_ANIMATIONS[0]!.sourceTs.trim());

		const jsonSourceRun = createIo();
		const jsonSourceCode = await runCli(["examples", slug, "--json"], jsonSourceRun.io);
		expect(jsonSourceCode).toBe(0);
		expect(JSON.parse(jsonSourceRun.getStdout())).toEqual({
			slug: BUILT_IN_ANIMATIONS[0]!.slug,
			name: BUILT_IN_ANIMATIONS[0]!.name,
			description: BUILT_IN_ANIMATIONS[0]!.description,
			context: BUILT_IN_ANIMATIONS[0]!.contextType,
			sourceTs: BUILT_IN_ANIMATIONS[0]!.sourceTs
		});

		const missingRun = createIo();
		const missingCode = await runCli(["examples", "does-not-exist"], missingRun.io);
		expect(missingCode).toBe(1);
		expect(missingRun.getStderr()).toContain("does-not-exist");
	});

	it("validates valid and invalid canvas scripts", async () => {
		const dir = await makeTempDir();
		const validPath = join(dir, "valid.ts");
		const invalidPath = join(dir, "invalid.ts");
		await writeFile(validPath, SAMPLE_VALID_SCRIPT, "utf8");
		await writeFile(invalidPath, SAMPLE_INVALID_SCRIPT, "utf8");

		const validRun = createIo({ cwd: () => dir });
		const validCode = await runCli(["validate", "valid.ts"], validRun.io);
		expect(validCode).toBe(0);
		const validJson = JSON.parse(validRun.getStdout());
		expect(validJson.ok).toBe(true);
		expect(validJson.diagnostic).toBeNull();
		expect(validJson.params).toEqual([
			{
				key: "speed",
				type: "number",
				label: "Speed",
				default: 1.5,
				min: 0.1,
				max: 5,
				step: 0.1
			},
			{
				key: "glow",
				type: "boolean",
				label: "Glow",
				default: true
			}
		]);

		const invalidRun = createIo({ cwd: () => dir });
		const invalidCode = await runCli(["validate", "invalid.ts"], invalidRun.io);
		expect(invalidCode).toBe(1);
		const invalidJson = JSON.parse(invalidRun.getStdout());
		expect(invalidJson.ok).toBe(false);
		expect(invalidJson.diagnostic.message).toBeTruthy();
		expect(invalidJson.params).toEqual([]);
	});

	it("resolves URL, routePrefix, and headers from .theme-studio.json, env, and CLI flags in precedence order", async () => {
		const rootDir = await makeTempDir();
		const nestedDir = join(rootDir, "apps", "web");
		await mkdir(nestedDir, { recursive: true });
		await writeFile(
			join(rootDir, ".theme-studio.json"),
			JSON.stringify({
				url: "http://config-host:5000",
				routePrefix: "/custom/themes",
				headers: {
					"X-Config": "from-file",
					Authorization: "Bearer from-file"
				}
			}),
			"utf8"
		);

		const calls: Array<{ url: string; headers: Headers }> = [];
		const mockFetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			calls.push({ url: String(input), headers: new Headers(init?.headers) });
			return jsonResponse([SAMPLE_SCRIPT_ITEM]);
		}) as unknown as typeof fetch;

		// 1. Config file only (discovered by walking upward from nestedDir)
		const configRun = createIo({ cwd: () => nestedDir, fetch: mockFetch });
		expect(await runCli(["scripts", "list"], configRun.io)).toBe(0);
		expect(calls[0]!.url).toBe("http://config-host:5000/custom/themes/scripts");
		expect(calls[0]!.headers.get("X-Config")).toBe("from-file");
		expect(calls[0]!.headers.get("Authorization")).toBe("Bearer from-file");

		// 2. Env overrides config (including raw Authorization values containing colons)
		const envRun = createIo({
			cwd: () => nestedDir,
			env: {
				THEME_STUDIO_URL: "http://env-host:6000",
				THEME_STUDIO_AUTH_HEADER: "Bearer tenant:secret-from-env"
			},
			fetch: mockFetch
		});
		expect(await runCli(["scripts", "list"], envRun.io)).toBe(0);
		expect(calls[1]!.url).toBe("http://env-host:6000/custom/themes/scripts");
		expect(calls[1]!.headers.get("Authorization")).toBe("Bearer tenant:secret-from-env");
		expect(calls[1]!.headers.get("X-Config")).toBe("from-file");

		// 3. CLI flags override env and config
		const flagRun = createIo({
			cwd: () => nestedDir,
			env: {
				THEME_STUDIO_URL: "http://env-host:6000",
				THEME_STUDIO_AUTH_HEADER: "Bearer from-env"
			},
			fetch: mockFetch
		});
		expect(
			await runCli(
				[
					"scripts",
					"list",
					"--url",
					"http://flag-host:7000",
					"--route-prefix",
					"/api/v2/themes",
					"--header",
					"Authorization: Bearer from-flag",
					"--header",
					"X-Extra: yes"
				],
				flagRun.io
			)
		).toBe(0);
		expect(calls[2]!.url).toBe("http://flag-host:7000/api/v2/themes/scripts");
		expect(calls[2]!.headers.get("Authorization")).toBe("Bearer from-flag");
		expect(calls[2]!.headers.get("X-Extra")).toBe("yes");
	});

	it("supports scripts list, get, save (with validation guard), and delete", async () => {
		const dir = await makeTempDir();
		const validFile = join(dir, "aurora-waves.ts");
		const badFile = join(dir, "broken.ts");
		await writeFile(validFile, SAMPLE_VALID_SCRIPT, "utf8");
		await writeFile(badFile, SAMPLE_INVALID_SCRIPT, "utf8");

		const requests: Array<{ url: string; method: string; body: string | null }> = [];
		const mockFetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			const body = typeof init?.body === "string" ? init.body : null;
			requests.push({ url, method, body });

			if (method === "GET" && url.endsWith("/api/themes/scripts")) {
				return jsonResponse([SAMPLE_SCRIPT_ITEM]);
			}
			if (method === "GET" && url.endsWith("/api/themes/scripts/scr-1")) {
				return jsonResponse(SAMPLE_SCRIPT_ITEM);
			}
			if (method === "POST" && url.endsWith("/api/themes/scripts")) {
				const parsed = JSON.parse(body ?? "{}") as { name: string; description?: string; sourceTs: string };
				return jsonResponse({ ...SAMPLE_SCRIPT_ITEM, ...parsed }, 201);
			}
			if (method === "PUT" && url.endsWith("/api/themes/scripts/scr-1")) {
				const parsed = JSON.parse(body ?? "{}") as { name: string; description?: string; sourceTs: string };
				return jsonResponse({ ...SAMPLE_SCRIPT_ITEM, ...parsed });
			}
			if (method === "DELETE" && url.endsWith("/api/themes/scripts/scr-1")) {
				return voidResponse();
			}
			return jsonResponse({ error: "Not found" }, 404);
		}) as unknown as typeof fetch;

		const baseOpts = {
			cwd: () => dir,
			env: { THEME_STUDIO_URL: "http://localhost:5000" },
			fetch: mockFetch
		};

		// list without --include-source omits sourceTs
		const listRun = createIo(baseOpts);
		expect(await runCli(["scripts", "list"], listRun.io)).toBe(0);
		const listed = JSON.parse(listRun.getStdout()) as Array<Record<string, unknown>>;
		expect(listed[0]!.id).toBe("scr-1");
		expect("sourceTs" in listed[0]!).toBe(false);

		// list with --include-source keeps sourceTs
		const listFullRun = createIo(baseOpts);
		expect(await runCli(["scripts", "list", "--include-source"], listFullRun.io)).toBe(0);
		const listedFull = JSON.parse(listFullRun.getStdout()) as CanvasScriptItem[];
		expect(listedFull[0]!.sourceTs).toBe(SAMPLE_VALID_SCRIPT);

		// get by --slug with --source-only
		const getSlugRun = createIo(baseOpts);
		expect(await runCli(["scripts", "get", "--slug", "aurora-waves", "--source-only"], getSlugRun.io)).toBe(0);
		expect(getSlugRun.getStdout().trim()).toBe(SAMPLE_VALID_SCRIPT.trim());

		// save rejects invalid syntax before calling fetch
		const countBeforeInvalid = requests.length;
		const badSaveRun = createIo(baseOpts);
		expect(await runCli(["scripts", "save", "--file", "broken.ts"], badSaveRun.io)).toBe(1);
		expect(badSaveRun.getStderr()).toContain("syntax error");
		expect(requests.length).toBe(countBeforeInvalid);

		// save creates new script (POST)
		const createRun = createIo(baseOpts);
		expect(
			await runCli(
				["scripts", "save", "--file", "aurora-waves.ts", "--name", "Aurora Waves", "--description", "Glow"],
				createRun.io
			)
		).toBe(0);
		const created = JSON.parse(createRun.getStdout()) as CanvasScriptItem;
		expect(created.name).toBe("Aurora Waves");
		expect(requests.at(-1)).toMatchObject({
			method: "POST",
			url: "http://localhost:5000/api/themes/scripts"
		});

		// save updates existing script (GET existing metadata + PUT)
		const updateRun = createIo(baseOpts);
		expect(await runCli(["scripts", "save", "--file", "aurora-waves.ts", "--id", "scr-1"], updateRun.io)).toBe(0);
		expect(requests.at(-1)).toMatchObject({
			method: "PUT",
			url: "http://localhost:5000/api/themes/scripts/scr-1"
		});
		const putBody = JSON.parse(requests.at(-1)!.body ?? "{}") as { name: string; description: string };
		expect(putBody.name).toBe("Aurora Waves");
		expect(putBody.description).toBe("Soft aurora ribbons");

		// delete script
		const deleteRun = createIo(baseOpts);
		expect(await runCli(["scripts", "delete", "--id", "scr-1"], deleteRun.io)).toBe(0);
		expect(JSON.parse(deleteRun.getStdout())).toEqual({ deleted: true, id: "scr-1" });
		expect(requests.at(-1)).toMatchObject({
			method: "DELETE",
			url: "http://localhost:5000/api/themes/scripts/scr-1"
		});
	});

	it("supports themes list, get, save (--activate), activate, and delete", async () => {
		const dir = await makeTempDir();
		const themeFile = join(dir, "theme.json");
		await writeFile(
			themeFile,
			JSON.stringify({
				name: "Midnight Aurora",
				baseMode: "dark",
				tokens: { "--accent": "#d6ad4f" },
				backgroundMode: "canvas",
				backgroundImageId: null,
				canvasScriptId: "scr-1",
				canvasScriptParams: { speed: 1.5 },
				backgroundOpacity: 1,
				backgroundBlurPx: 0,
				surfaceOpacity: 0.85,
				surfaceBlurPx: 12
			}),
			"utf8"
		);

		const requests: Array<{ url: string; method: string }> = [];
		const mockFetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			requests.push({ url, method });

			if (method === "GET" && url.endsWith("/api/themes")) {
				return jsonResponse([SAMPLE_THEME_ITEM]);
			}
			if (method === "GET" && url.endsWith("/api/themes/active")) {
				return jsonResponse(SAMPLE_THEME_ITEM);
			}
			if (method === "POST" && url.endsWith("/api/themes")) {
				return jsonResponse({ ...SAMPLE_THEME_ITEM, isActive: false }, 201);
			}
			if (method === "PUT" && url.endsWith("/api/themes/thm-1")) {
				return jsonResponse({ ...SAMPLE_THEME_ITEM, isActive: false });
			}
			if (method === "POST" && url.endsWith("/api/themes/thm-1/activate")) {
				return jsonResponse({ ...SAMPLE_THEME_ITEM, isActive: true });
			}
			if (method === "DELETE" && url.endsWith("/api/themes/thm-1")) {
				return voidResponse();
			}
			return jsonResponse({ error: "Not found" }, 404);
		}) as unknown as typeof fetch;

		const baseOpts = {
			cwd: () => dir,
			env: { THEME_STUDIO_URL: "http://localhost:5000" },
			fetch: mockFetch
		};

		// list
		const listRun = createIo(baseOpts);
		expect(await runCli(["themes", "list"], listRun.io)).toBe(0);
		expect(JSON.parse(listRun.getStdout())).toHaveLength(1);

		// get active (no --id)
		const activeRun = createIo(baseOpts);
		expect(await runCli(["themes", "get"], activeRun.io)).toBe(0);
		expect(requests.at(-1)).toEqual({ method: "GET", url: "http://localhost:5000/api/themes/active" });

		// get by --id
		const getByIdRun = createIo(baseOpts);
		expect(await runCli(["themes", "get", "--id", "thm-1"], getByIdRun.io)).toBe(0);
		expect((JSON.parse(getByIdRun.getStdout()) as ThemeItem).id).toBe("thm-1");

		// save with --activate creates then activates
		const saveActivateRun = createIo(baseOpts);
		expect(await runCli(["themes", "save", "--file", "theme.json", "--activate"], saveActivateRun.io)).toBe(0);
		const savedActive = JSON.parse(saveActivateRun.getStdout()) as ThemeItem;
		expect(savedActive.isActive).toBe(true);
		expect(requests.slice(-2)).toEqual([
			{ method: "POST", url: "http://localhost:5000/api/themes" },
			{ method: "POST", url: "http://localhost:5000/api/themes/thm-1/activate" }
		]);

		// activate
		const activateRun = createIo(baseOpts);
		expect(await runCli(["themes", "activate", "--id", "thm-1"], activateRun.io)).toBe(0);
		expect(requests.at(-1)).toEqual({
			method: "POST",
			url: "http://localhost:5000/api/themes/thm-1/activate"
		});

		// delete
		const deleteRun = createIo(baseOpts);
		expect(await runCli(["themes", "delete", "--id", "thm-1"], deleteRun.io)).toBe(0);
		expect(JSON.parse(deleteRun.getStdout())).toEqual({ deleted: true, id: "thm-1" });
		expect(requests.at(-1)).toEqual({
			method: "DELETE",
			url: "http://localhost:5000/api/themes/thm-1"
		});
	});
});
