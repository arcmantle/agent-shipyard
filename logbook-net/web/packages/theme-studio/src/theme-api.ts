import type {
	BackgroundAssetItem,
	CanvasExternalEditor,
	CanvasScriptItem,
	ThemeApiClient,
	ThemeItem,
	UpsertCanvasScriptPayload,
	UpsertThemePayload
} from "./types.js";

export interface HttpThemeApiClientOptions {
	baseUrl?: string;
	activeThemeUrl?: string;
	fetch?: typeof fetch;
	getHeaders?: () => Record<string, string> | Promise<Record<string, string>>;
}

async function readErrorMessage(response: Response): Promise<string> {
	try {
		const contentType = response.headers.get("content-type") ?? "";
		if (contentType.includes("application/json")) {
			const data = (await response.json()) as { error?: string; detail?: string; title?: string };
			return data.error || data.detail || data.title || `Request failed (${response.status}).`;
		}

		const text = (await response.text()).trim();
		if (text) {
			return text;
		}
	} catch {
		// Fall through to status message.
	}

	return `Request failed (${response.status}).`;
}

export function createHttpThemeApiClient(options: HttpThemeApiClientOptions = {}): ThemeApiClient {
	const base = (options.baseUrl ?? "/api/themes").replace(/\/+$/, "");
	const activeUrl = options.activeThemeUrl ?? `${base}/active`;
	const fetchImpl = options.fetch ?? ((input: RequestInfo | URL, init?: RequestInit) => globalThis.fetch(input, init));

	async function mergeHeaders(extra?: HeadersInit): Promise<Headers> {
		const headers = new Headers(extra);
		if (options.getHeaders) {
			const custom = await options.getHeaders();
			for (const [key, value] of Object.entries(custom)) {
				headers.set(key, value);
			}
		}
		return headers;
	}

	async function requestJson<T>(url: string, init?: RequestInit): Promise<T> {
		const headers = await mergeHeaders(init?.headers);
		const response = await fetchImpl(url, {
			cache: "no-store",
			...init,
			headers
		});
		if (!response.ok) {
			throw new Error(await readErrorMessage(response));
		}
		return (await response.json()) as T;
	}

	async function requestVoid(url: string, init?: RequestInit): Promise<void> {
		const headers = await mergeHeaders(init?.headers);
		const response = await fetchImpl(url, {
			cache: "no-store",
			...init,
			headers
		});
		if (!response.ok) {
			throw new Error(await readErrorMessage(response));
		}
	}

	return {
		getActiveTheme() {
			return requestJson<ThemeItem>(activeUrl);
		},

		getThemes() {
			return requestJson<ThemeItem[]>(base);
		},

		createTheme(payload: UpsertThemePayload) {
			return requestJson<ThemeItem>(base, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify(payload)
			});
		},

		updateTheme(id: string, payload: UpsertThemePayload) {
			return requestJson<ThemeItem>(`${base}/${encodeURIComponent(id)}`, {
				method: "PUT",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify(payload)
			});
		},

		activateTheme(id: string) {
			return requestJson<ThemeItem>(`${base}/${encodeURIComponent(id)}/activate`, {
				method: "POST"
			});
		},

		deleteTheme(id: string) {
			return requestVoid(`${base}/${encodeURIComponent(id)}`, {
				method: "DELETE"
			});
		},

		getBackgrounds() {
			return requestJson<BackgroundAssetItem[]>(`${base}/backgrounds`);
		},

		uploadBackground(file: File) {
			const form = new FormData();
			form.append("file", file, file.name);
			return requestJson<BackgroundAssetItem>(`${base}/backgrounds`, {
				method: "POST",
				body: form
			});
		},

		deleteBackground(id: string) {
			return requestVoid(`${base}/backgrounds/${encodeURIComponent(id)}`, {
				method: "DELETE"
			});
		},

		getCanvasScripts() {
			return requestJson<CanvasScriptItem[]>(`${base}/scripts`);
		},

		getCanvasScript(id: string) {
			return requestJson<CanvasScriptItem>(`${base}/scripts/${encodeURIComponent(id)}`);
		},

		createCanvasScript(payload: UpsertCanvasScriptPayload) {
			return requestJson<CanvasScriptItem>(`${base}/scripts`, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify(payload)
			});
		},

		uploadCanvasScriptFile(file: File) {
			const form = new FormData();
			form.append("file", file, file.name);
			return requestJson<CanvasScriptItem>(`${base}/scripts`, {
				method: "POST",
				body: form
			});
		},

		updateCanvasScript(id: string, payload: UpsertCanvasScriptPayload) {
			return requestJson<CanvasScriptItem>(`${base}/scripts/${encodeURIComponent(id)}`, {
				method: "PUT",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify(payload)
			});
		},

		deleteCanvasScript(id: string) {
			return requestVoid(`${base}/scripts/${encodeURIComponent(id)}`, {
				method: "DELETE"
			});
		},

		async openCanvasScriptInEditor(id: string, editor: CanvasExternalEditor) {
			await requestVoid(`${base}/scripts/${encodeURIComponent(id)}/open-editor`, {
				method: "POST",
				headers: { "Content-Type": "application/json" },
				body: JSON.stringify({ editor })
			});
		}
	};
}

export function formatBytes(bytes: number): string {
	if (!Number.isFinite(bytes) || bytes < 0) {
		return "0 B";
	}
	if (bytes < 1024) {
		return `${bytes} B`;
	}
	if (bytes < 1024 * 1024) {
		return `${(bytes / 1024).toFixed(1)} KB`;
	}
	return `${(bytes / (1024 * 1024)).toFixed(2)} MB`;
}

export function formatByteLimit(bytes: number): string {
	if (bytes > 0 && bytes % (1024 * 1024) === 0) {
		return `${bytes / (1024 * 1024)} MB`;
	}
	return formatBytes(bytes);
}
