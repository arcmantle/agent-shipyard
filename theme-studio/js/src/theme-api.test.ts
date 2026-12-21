import { describe, expect, it, vi } from "vitest";
import { createHttpThemeApiClient, formatByteLimit, formatBytes } from "./index.js";

function jsonResponse(body: unknown, status = 200): Response {
	return new Response(JSON.stringify(body), {
		status,
		headers: { "content-type": "application/json" }
	});
}

describe("theme-api", () => {
	it("routes requests with encoded IDs, merges custom headers, and sends FormData for uploads", async () => {
		const calls: Array<{ url: string; method: string; headers: Headers; body: BodyInit | null | undefined }> = [];
		const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			calls.push({ url, method, headers: new Headers(init?.headers), body: init?.body });
			if (method === "DELETE") {
				return new Response(null, { status: 204 });
			}
			return jsonResponse({ ok: true });
		});

		const client = createHttpThemeApiClient({
			baseUrl: "/custom/themes/",
			activeThemeUrl: "/custom/active",
			fetch: fetchMock as unknown as typeof fetch,
			getHeaders: async () => ({ Authorization: "Bearer tok-1" })
		});

		await client.getActiveTheme();
		await client.getThemes();
		await client.createTheme({ name: "N" } as never);
		await client.updateTheme("id 1", { name: "U" } as never);
		await client.activateTheme("id 1");
		await client.deleteTheme("id 1");
		await client.getBackgrounds();
		await client.uploadBackground(new File(["img"], "bg.png", { type: "image/png" }));
		await client.deleteBackground("bg/1");
		await client.getCanvasScripts();
		await client.getCanvasScript("sc 1");
		await client.createCanvasScript({ name: "S", sourceTs: "export function render() {}" });
		await client.uploadCanvasScriptFile(new File(["export function render() {}"], "wave.ts"));
		await client.updateCanvasScript("sc 1", { name: "S2", sourceTs: "export function render() {}" });
		await client.deleteCanvasScript("sc 1");

		expect(calls.map((c) => `${c.method} ${c.url}`)).toEqual([
			"GET /custom/active",
			"GET /custom/themes",
			"POST /custom/themes",
			"PUT /custom/themes/id%201",
			"POST /custom/themes/id%201/activate",
			"DELETE /custom/themes/id%201",
			"GET /custom/themes/backgrounds",
			"POST /custom/themes/backgrounds",
			"DELETE /custom/themes/backgrounds/bg%2F1",
			"GET /custom/themes/scripts",
			"GET /custom/themes/scripts/sc%201",
			"POST /custom/themes/scripts",
			"POST /custom/themes/scripts",
			"PUT /custom/themes/scripts/sc%201",
			"DELETE /custom/themes/scripts/sc%201"
		]);
		expect(calls.every((c) => c.headers.get("authorization") === "Bearer tok-1")).toBe(true);
		expect(calls[7]?.body).toBeInstanceOf(FormData);
		expect(calls[12]?.body).toBeInstanceOf(FormData);
	});

	it("extracts JSON, plain-text, and status fallback error messages and formats byte sizes", async () => {
		const responses = [
			jsonResponse({ error: "Too large" }, 413),
			jsonResponse({ detail: "Invalid payload" }, 400),
			jsonResponse({ title: "Forbidden" }, 403),
			new Response("Plain failure", { status: 500, headers: { "content-type": "text/plain" } }),
			new Response("", { status: 502 })
		];
		const client = createHttpThemeApiClient({
			fetch: (async () => responses.shift()!) as unknown as typeof fetch
		});

		await expect(client.getThemes()).rejects.toThrow("Too large");
		await expect(client.getThemes()).rejects.toThrow("Invalid payload");
		await expect(client.getThemes()).rejects.toThrow("Forbidden");
		await expect(client.getThemes()).rejects.toThrow("Plain failure");
		await expect(client.deleteTheme("x")).rejects.toThrow("Request failed (502).");

		expect(formatBytes(-1)).toBe("0 B");
		expect(formatBytes(512)).toBe("512 B");
		expect(formatBytes(2048)).toBe("2.0 KB");
		expect(formatBytes(1.5 * 1024 * 1024)).toBe("1.50 MB");
		expect(formatByteLimit(5 * 1024 * 1024)).toBe("5 MB");
		expect(formatByteLimit(1536)).toBe("1.5 KB");
	});

	it("posts the chosen editor to the open-editor route of a script", async () => {
		const fetchMock = vi.fn(async () => jsonResponse({ folder: "/f", file: "/f/a.ts" }));
		const client = createHttpThemeApiClient({ fetch: fetchMock as unknown as typeof fetch });

		await client.openCanvasScriptInEditor!("id 1", "zed");

		const [url, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit];
		expect(url).toBe("/api/themes/scripts/id%201/open-editor");
		expect(init.method).toBe("POST");
		expect(init.body).toBe(JSON.stringify({ editor: "zed" }));
	});
});
