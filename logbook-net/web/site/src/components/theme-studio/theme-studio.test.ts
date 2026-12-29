import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { EditorView } from "@codemirror/view";
import {
	applyExternalCanvasScriptUpdate,
	clearAppliedTheme,
	resetThemeEngineForTest,
	type BackgroundAssetItem,
	type CanvasScriptItem,
	type ExternalEditorRequest,
	type PreviewCanvasScriptDetail,
	type ThemeApiClient,
	type ThemeItem
} from "@arcmantle/theme-studio";
import "./index.js";
import type { ThemeStudio } from "./index.js";

function createFixtureApi() {
	const themes: ThemeItem[] = [
		{
			id: "t-dark",
			name: "Slate Dark",
			slug: "dark",
			baseMode: "dark",
			isSystem: true,
			isActive: true,
			tokens: {
				"--bg-canvas": "#0f141d",
				"--bg-surface": "#1b2433",
				"--accent": "#2e70e5",
				"--text-primary": "#edf2f8"
			},
			backgroundMode: "none",
			backgroundImageId: null,
			backgroundImageUrl: null,
			canvasScriptId: null,
			canvasScriptName: null,
			canvasScriptSource: null,
			canvasScriptParams: {},
			backgroundOpacity: 0.85,
			backgroundBlurPx: 0,
			surfaceOpacity: 0.86,
			surfaceBlurPx: 14
		},
		{
			id: "t-custom",
			name: "Custom Ocean",
			slug: "custom-ocean",
			baseMode: "light",
			isSystem: false,
			isActive: false,
			tokens: {
				"--bg-canvas": "#f0f4f9",
				"--bg-surface": "#ffffff",
				"--accent": "#1d58c4",
				"--text-primary": "#0f1c2e"
			},
			backgroundMode: "none",
			backgroundImageId: null,
			backgroundImageUrl: null,
			canvasScriptId: null,
			canvasScriptName: null,
			canvasScriptSource: null,
			canvasScriptParams: {},
			backgroundOpacity: 0.85,
			backgroundBlurPx: 0,
			surfaceOpacity: 0.86,
			surfaceBlurPx: 12
		}
	];

	const backgrounds: BackgroundAssetItem[] = [
		{
			id: "bg-1",
			fileName: "nebula.webp",
			contentType: "image/webp",
			sizeBytes: 240_000,
			url: "/api/themes/backgrounds/bg-1",
			createdAt: "2026-01-01T00:00:00Z"
		}
	];

	const scripts: CanvasScriptItem[] = [
		{
			id: "sc-1",
			name: "Custom Mesh",
			slug: "custom-mesh",
			description: "Editable custom mesh",
			sourceTs: `
				export const parameters = {
					nodes: { type: 'number', label: 'Nodes', default: 32, min: 8, max: 96, step: 4 }
				};
				export function render(frame: { width: number }) { void frame; }
			`,
			isSystem: false,
			createdAt: "2026-01-01T00:00:00Z",
			updatedAt: "2026-01-01T00:00:00Z"
		}
	];

	const apiClient: ThemeApiClient = {
		getActiveTheme: vi.fn(async () => themes.find((t) => t.isActive) ?? themes[0]!),
		getThemes: vi.fn(async () => themes.map((t) => ({ ...t }))),
		createTheme: vi.fn(async (payload) => {
			const created: ThemeItem = {
				id: `t-${themes.length + 1}`,
				slug: payload.name.toLowerCase().replace(/\s+/g, "-"),
				isSystem: false,
				isActive: false,
				backgroundImageUrl: payload.backgroundImageId ? `/api/themes/backgrounds/${payload.backgroundImageId}` : null,
				canvasScriptName: scripts.find((s) => s.id === payload.canvasScriptId)?.name ?? null,
				canvasScriptSource: scripts.find((s) => s.id === payload.canvasScriptId)?.sourceTs ?? null,
				...payload
			};
			themes.push(created);
			return { ...created };
		}),
		updateTheme: vi.fn(async (id, payload) => {
			const idx = themes.findIndex((t) => t.id === id);
			const updated: ThemeItem = {
				...themes[idx]!,
				...payload,
				backgroundImageUrl: payload.backgroundImageId ? `/api/themes/backgrounds/${payload.backgroundImageId}` : null,
				canvasScriptName: scripts.find((s) => s.id === payload.canvasScriptId)?.name ?? null,
				canvasScriptSource: scripts.find((s) => s.id === payload.canvasScriptId)?.sourceTs ?? null
			};
			themes[idx] = updated;
			return { ...updated };
		}),
		activateTheme: vi.fn(async (id) => {
			for (const t of themes) {
				t.isActive = t.id === id;
			}
			return { ...themes.find((t) => t.id === id)! };
		}),
		deleteTheme: vi.fn(async (id) => {
			const idx = themes.findIndex((t) => t.id === id);
			if (idx !== -1) themes.splice(idx, 1);
		}),
		getBackgrounds: vi.fn(async () => [...backgrounds]),
		uploadBackground: vi.fn(async (file) => {
			const asset: BackgroundAssetItem = {
				id: `bg-${backgrounds.length + 1}`,
				fileName: file.name,
				contentType: file.type || "image/png",
				sizeBytes: file.size,
				url: `/api/themes/backgrounds/bg-${backgrounds.length + 1}`,
				createdAt: "2026-01-02T00:00:00Z"
			};
			backgrounds.unshift(asset);
			return asset;
		}),
		deleteBackground: vi.fn(async (id) => {
			const idx = backgrounds.findIndex((b) => b.id === id);
			if (idx !== -1) backgrounds.splice(idx, 1);
		}),
		getCanvasScripts: vi.fn(async () => scripts.map((s) => ({ ...s }))),
		getCanvasScript: vi.fn(async (id) => ({ ...scripts.find((s) => s.id === id)! })),
		createCanvasScript: vi.fn(async (payload) => {
			const created: CanvasScriptItem = {
				id: `sc-${scripts.length + 1}`,
				slug: payload.name.toLowerCase().replace(/\s+/g, "-"),
				description: payload.description ?? "",
				name: payload.name,
				sourceTs: payload.sourceTs,
				isSystem: false,
				createdAt: "2026-01-02T00:00:00Z",
				updatedAt: "2026-01-02T00:00:00Z"
			};
			scripts.push(created);
			return { ...created };
		}),
		uploadCanvasScriptFile: vi.fn(async (file) => {
			const created: CanvasScriptItem = {
				id: `sc-${scripts.length + 1}`,
				slug: "uploaded-script",
				name: file.name.replace(/\.ts$/, ""),
				description: "Uploaded script",
				sourceTs: "export function render() {}",
				isSystem: false,
				createdAt: "2026-01-02T00:00:00Z",
				updatedAt: "2026-01-02T00:00:00Z"
			};
			scripts.push(created);
			return { ...created };
		}),
		updateCanvasScript: vi.fn(async (id, payload) => {
			const idx = scripts.findIndex((s) => s.id === id);
			const updated: CanvasScriptItem = {
				...scripts[idx]!,
				name: payload.name,
				description: payload.description ?? "",
				sourceTs: payload.sourceTs
			};
			scripts[idx] = updated;
			return { ...updated };
		}),
		deleteCanvasScript: vi.fn(async (id) => {
			const idx = scripts.findIndex((s) => s.id === id);
			if (idx !== -1) scripts.splice(idx, 1);
		})
	};

	return { apiClient, themes, backgrounds, scripts };
}

async function settle(el: ThemeStudio) {
	await Promise.resolve();
	await Promise.resolve();
	await el.updateComplete;
	await Promise.resolve();
	await el.updateComplete;
}

describe("theme-studio", () => {
	beforeEach(() => {
		localStorage.clear();
		resetThemeEngineForTest();
	});

	afterEach(() => {
		document.body.replaceChildren();
		clearAppliedTheme();
		resetThemeEngineForTest();
		localStorage.clear();
		vi.restoreAllMocks();
	});

	it("loads themes, previews token edits locally, clones, saves and activates, and switches tabs", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		document.body.append(studio);
		await settle(studio);

		const themesTab = studio.shadowRoot?.querySelector("theme-studio-themes-tab");
		expect(themesTab).not.toBeNull();
		await themesTab!.updateComplete;

		// Edit accent token -> live draft preview updates document root immediately.
		const accentInput = themesTab!.shadowRoot?.querySelector<HTMLInputElement>(
			'input[type="text"][data-token-key="--accent"]'
		);
		expect(accentInput).not.toBeNull();
		accentInput!.value = "#ff5500";
		accentInput!.dispatchEvent(new Event("input"));
		await settle(studio);

		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#ff5500");

		// Clone and Save & Activate creates a new theme via apiClient.
		themesTab!.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="clone-theme"]')?.click();
		await settle(studio);
		await themesTab!.updateComplete;

		themesTab!.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="save-activate-theme"]')?.click();
		await settle(studio);

		expect(apiClient.createTheme).toHaveBeenCalledTimes(1);
		expect(apiClient.activateTheme).toHaveBeenCalledTimes(1);

		// Tab switching emits tab-change and renders the Backgrounds tab.
		const tabChanges: string[] = [];
		studio.addEventListener("tab-change", (e) => {
			tabChanges.push((e as CustomEvent<{ tab: string }>).detail.tab);
		});
		studio.shadowRoot?.querySelector<HTMLButtonElement>('button[data-tab="backgrounds"]')?.click();
		await settle(studio);

		expect(tabChanges).toEqual(["backgrounds"]);
		expect(studio.shadowRoot?.querySelector("theme-studio-backgrounds-tab")).not.toBeNull();
	});

	it("layers an image with a canvas and saves the image layout and a crop made with the pointer and keyboard", async () => {
		const { apiClient } = createFixtureApi();
		vi.mocked(apiClient.getBackgrounds).mockResolvedValue([
			{
				id: "bg-1",
				fileName: "sky.png",
				contentType: "image/png",
				sizeBytes: 3,
				url: "/api/themes/backgrounds/bg-1",
				createdAt: "2026-01-01T00:00:00Z"
			}
		]);
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		document.body.append(studio);
		await settle(studio);

		const themesTab = studio.shadowRoot!.querySelector("theme-studio-themes-tab")!;
		await themesTab.updateComplete;
		const choose = async (id: string, value: string) => {
			const select = themesTab.shadowRoot!.querySelector(`logbook-select#${id}`) as HTMLElement & { value: string };
			select.value = value;
			select.dispatchEvent(new Event("change"));
			await settle(studio);
			await themesTab.updateComplete;
		};

		await choose("theme-bg-mode", "image-canvas");
		expect(themesTab.shadowRoot!.querySelector("#theme-canvas-script")).not.toBeNull();
		await choose("theme-bg-fit", "contain");

		const cropper = themesTab.shadowRoot!.querySelector("theme-image-cropper")!;
		await cropper.updateComplete;
		const stage = cropper.shadowRoot!.querySelector<HTMLElement>(".stage")!;
		stage.getBoundingClientRect = () => ({ left: 0, top: 0, width: 200, height: 100 }) as DOMRect;
		const pointer = (type: string, clientX: number, clientY: number) =>
			stage.dispatchEvent(new PointerEvent(type, { clientX, clientY, button: 0, pointerId: 1 }));

		// Drawing from the bottom right towards the top left gives the same area as the other direction.
		pointer("pointerdown", 150, 75);
		pointer("pointermove", 50, 25);
		pointer("pointerup", 50, 25);
		await settle(studio);
		await themesTab.updateComplete;
		await cropper.updateComplete;
		expect(cropper.crop).toEqual({ x: 0.25, y: 0.25, width: 0.5, height: 0.5 });

		cropper.shadowRoot!.querySelector(".selection")!.dispatchEvent(
			new KeyboardEvent("keydown", { key: "ArrowRight" })
		);
		await settle(studio);

		themesTab.shadowRoot!.querySelector<HTMLButtonElement>('[data-action="save-theme"]')!.click();
		await settle(studio);

		expect(apiClient.updateTheme).toHaveBeenCalledWith(
			"t-dark",
			expect.objectContaining({
				backgroundMode: "image-canvas",
				backgroundImageId: "bg-1",
				backgroundImageFit: "contain",
				backgroundImageCrop: { x: 0.27, y: 0.25, width: 0.5, height: 0.5 }
			})
		);
	});

	it("validates 5 MB background upload limit and applies uploaded images as backdrop", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "backgrounds";
		document.body.append(studio);
		await settle(studio);

		const bgTab = studio.shadowRoot?.querySelector("theme-studio-backgrounds-tab");
		expect(bgTab).not.toBeNull();
		await bgTab!.updateComplete;

		const fileInput = bgTab!.shadowRoot?.querySelector<HTMLInputElement>('input[type="file"]');
		expect(fileInput).not.toBeNull();

		// Oversized file (> 5 MB) is rejected client-side without hitting API.
		const bigFile = new File([new Uint8Array(6 * 1024 * 1024)], "huge.png", { type: "image/png" });
		Object.defineProperty(fileInput!, "files", { value: [bigFile], configurable: true });
		fileInput!.dispatchEvent(new Event("change"));
		await settle(studio);

		expect(apiClient.uploadBackground).not.toHaveBeenCalled();
		expect(studio.shadowRoot?.querySelector(".feedback.error")?.textContent).toContain("5 MB");

		// Valid file uploads and can be applied as backdrop.
		const smallFile = new File(["png-bytes"], "forest.png", { type: "image/png" });
		Object.defineProperty(fileInput!, "files", { value: [smallFile], configurable: true });
		fileInput!.dispatchEvent(new Event("change"));
		await settle(studio);
		await bgTab!.updateComplete;

		expect(apiClient.uploadBackground).toHaveBeenCalledWith(smallFile);

		bgTab!.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="use-background"]')?.click();
		await settle(studio);

		expect(apiClient.updateTheme).toHaveBeenCalledWith(
			"t-dark",
			expect.objectContaining({ backgroundMode: "image" })
		);
	});

	it("renders Canvas tab with lightweight code editor, sucrase diagnostics, .ts upload, live preview, and optional external editor action", async () => {
		const { apiClient } = createFixtureApi();
		const externalRequests: ExternalEditorRequest[] = [];
		const previewEvents: PreviewCanvasScriptDetail[] = [];

		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "canvas";
		studio.addEventListener("preview-canvas-script", (e) => {
			previewEvents.push((e as CustomEvent<PreviewCanvasScriptDetail>).detail);
		});
		document.body.append(studio);
		await settle(studio);

		const canvasTab = studio.shadowRoot?.querySelector("theme-studio-canvas-tab");
		expect(canvasTab).not.toBeNull();
		await canvasTab!.updateComplete;

		// External editor button is hidden when no handler is provided.
		expect(canvasTab!.shadowRoot?.querySelector('[data-action="open-external-editor"]')).toBeNull();

		// Provide externalEditorHandler -> button appears and invokes handler with current script context.
		studio.externalEditorHandler = (req) => {
			externalRequests.push(req);
		};
		await settle(studio);
		await canvasTab!.updateComplete;

		const extBtn = canvasTab!.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="open-external-editor"]');
		expect(extBtn).not.toBeNull();
		extBtn!.click();
		expect(externalRequests).toHaveLength(1);
		expect(externalRequests[0]?.scriptId).toBe("sc-1");

		// Invalid TypeScript in lightweight code editor triggers inline sucrase diagnostic.
		const editor = canvasTab!.shadowRoot?.querySelector("theme-code-editor");
		expect(editor).not.toBeNull();
		await editor!.updateComplete;

		const cmEditor = editor!.shadowRoot?.querySelector<HTMLElement>(".cm-editor");
		expect(cmEditor).not.toBeNull();
		const view = EditorView.findFromDOM(cmEditor!);
		expect(view).not.toBeNull();
		view!.dispatch({
			changes: { from: 0, to: view!.state.doc.length, insert: "export function render( {" }
		});
		await settle(studio);
		await canvasTab!.updateComplete;
		await editor!.updateComplete;

		expect(editor!.shadowRoot?.querySelector('[role="alert"]')?.textContent).toBeTruthy();

		// Valid TypeScript clears diagnostic and toggles live preview.
		view!.dispatch({
			changes: { from: 0, to: view!.state.doc.length, insert: "export function render() {}" }
		});
		await settle(studio);
		await editor!.updateComplete;
		expect(editor!.shadowRoot?.querySelector('[role="alert"]')).toBeNull();

		canvasTab!.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="toggle-live-preview"]')?.click();
		await settle(studio);
		expect(previewEvents.at(-1)?.source).toBe("export function render() {}");

		// Upload .ts file calls apiClient.uploadCanvasScriptFile.
		const tsInput = canvasTab!.shadowRoot?.querySelector<HTMLInputElement>('input[type="file"]');
		const tsFile = new File(["export function render() {}"], "aurora.ts", { type: "text/plain" });
		Object.defineProperty(tsInput!, "files", { value: [tsFile], configurable: true });
		tsInput!.dispatchEvent(new Event("change"));
		await settle(studio);

		expect(apiClient.uploadCanvasScriptFile).toHaveBeenCalledWith(tsFile);

		// Disconnecting studio while live preview is active emits a clear preview event.
		studio.remove();
		expect(previewEvents.at(-1)?.source).toBeNull();
	});

	it("applies external script updates and forwards the canvas-editor-actions slot", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "canvas";

		const customBtn = document.createElement("button");
		customBtn.slot = "canvas-editor-actions";
		customBtn.textContent = "Open in Zed";
		studio.append(customBtn);

		document.body.append(studio);
		await settle(studio);

		const canvasTab = studio.shadowRoot?.querySelector("theme-studio-canvas-tab");
		expect(canvasTab).not.toBeNull();
		await canvasTab!.updateComplete;

		const innerSlot = canvasTab!.shadowRoot?.querySelector<HTMLSlotElement>('slot[name="canvas-editor-actions"]');
		expect(innerSlot).not.toBeNull();
		expect(innerSlot!.assignedElements({ flatten: true })).toContain(customBtn);

		const updatedSource = `
			export const parameters = {
				speed: { type: 'number', label: 'Speed', default: 2, min: 1, max: 5 }
			};
			export function render() {}
		`;
		studio.applyExternalScriptUpdate("sc-1", updatedSource);
		await settle(studio);
		await canvasTab!.updateComplete;

		const editor = canvasTab!.shadowRoot?.querySelector("theme-code-editor");
		expect(editor?.value).toBe(updatedSource);
		expect(canvasTab!.extractedParams.map((p) => p.key)).toEqual(["speed"]);
	});

	it("shows Zed and VS Code buttons only when the host supports external editors, and opens the saved script through the API", async () => {
		const { apiClient } = createFixtureApi();
		apiClient.getExternalEditorSupport = vi.fn(async () => true);
		apiClient.openCanvasScriptInEditor = vi.fn(async () => {});

		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "canvas";
		document.body.append(studio);
		await settle(studio);
		await settle(studio);

		const canvasTab = studio.shadowRoot?.querySelector("theme-studio-canvas-tab");
		await canvasTab!.updateComplete;
		const buttons = canvasTab!.shadowRoot?.querySelectorAll<HTMLButtonElement>('[data-action="open-external-editor"]');
		expect([...(buttons ?? [])].map((button) => button.dataset.editor)).toEqual(["zed", "vscode"]);

		buttons![1]!.click();
		await settle(studio);
		await settle(studio);

		expect(apiClient.openCanvasScriptInEditor).toHaveBeenCalledWith("sc-1", "vscode");
		studio.remove();
	});

	it("renders sizing token sliders and live-previews formatted size tokens on documentElement", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		document.body.append(studio);
		await settle(studio);

		const themesTab = studio.shadowRoot?.querySelector("theme-studio-themes-tab");
		expect(themesTab).not.toBeNull();
		await themesTab!.updateComplete;

		const fontSlider = themesTab!.shadowRoot?.querySelector<HTMLInputElement>('[data-size-slider="--font-size-base"]');
		expect(fontSlider).not.toBeNull();
		fontSlider!.value = "18";
		fontSlider!.dispatchEvent(new Event("input"));
		await settle(studio);
		await themesTab!.updateComplete;

		expect(document.documentElement.style.getPropertyValue("--font-size-base")).toBe("18px");

		const fontText = themesTab!.shadowRoot?.querySelector<HTMLInputElement>('[data-token-key="--font-size-base"]');
		expect(fontText?.value).toBe("18px");

		// CSS expression disables the range slider without crashing.
		fontText!.value = "clamp(14px, 1vw, 18px)";
		fontText!.dispatchEvent(new Event("input"));
		await settle(studio);
		await themesTab!.updateComplete;
		expect(fontSlider!.disabled).toBe(true);
		expect(document.documentElement.style.getPropertyValue("--font-size-base")).toBe("clamp(14px, 1vw, 18px)");
	});

	it("hides the external editor buttons when the host does not support them", async () => {
		const { apiClient } = createFixtureApi();
		apiClient.getExternalEditorSupport = vi.fn(async () => false);
		apiClient.openCanvasScriptInEditor = vi.fn(async () => {});

		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "canvas";
		document.body.append(studio);
		await settle(studio);
		await settle(studio);

		const canvasTab = studio.shadowRoot?.querySelector("theme-studio-canvas-tab");
		await canvasTab!.updateComplete;
		expect(canvasTab!.shadowRoot?.querySelector('[data-action="open-external-editor"]')).toBeNull();
		studio.remove();
	});

	it("reloads the open editor when an external canvas script update arrives through the engine", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		studio.tab = "canvas";
		document.body.append(studio);
		await settle(studio);

		applyExternalCanvasScriptUpdate("sc-1", "export function render() { /* from Zed */ }");
		await settle(studio);

		const canvasTab = studio.shadowRoot?.querySelector("theme-studio-canvas-tab");
		await canvasTab!.updateComplete;
		expect(canvasTab!.shadowRoot?.querySelector("theme-code-editor")?.value).toBe("export function render() { /* from Zed */ }");
		studio.remove();
	});

	it("renders save and delete buttons at the top of the themes card and not at the bottom", async () => {
		const { apiClient } = createFixtureApi();
		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		document.body.append(studio);
		await settle(studio);

		const themesTab = studio.shadowRoot!.querySelector("theme-studio-themes-tab")!;
		await themesTab.updateComplete;

		const root = themesTab.shadowRoot!;
		const head = root.querySelector(".theme-head");
		const grid = root.querySelector("section.card > .grid");
		expect(head).not.toBeNull();
		expect(grid).not.toBeNull();
		expect(root.querySelectorAll('[data-action="save-activate-theme"]')).toHaveLength(1);
		expect(root.querySelectorAll('[data-action="save-theme"]')).toHaveLength(1);
		expect(head!.querySelector('[data-action="save-activate-theme"]')).not.toBeNull();
		expect(head!.querySelector('[data-action="save-theme"]')).not.toBeNull();
		expect(head!.compareDocumentPosition(grid!) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0);
		expect(root.querySelector("section.card > .btn-row")).toBeNull();
		studio.remove();
	});

	it("loads built-in canvas animation parameters on the main Themes tab and saves customized values", async () => {
		const { apiClient, scripts, themes } = createFixtureApi();
		const builtInScript: CanvasScriptItem = {
			id: "sc-builtin",
			name: "Built-in Sandworm",
			slug: "arrakis-sandworm",
			description: "Built-in animation",
			sourceTs: `
				export const parameters = {
					speed: { type: 'number', label: 'Speed', default: 1, min: 0.2, max: 3, step: 0.1 },
					mouseInteraction: { type: 'boolean', label: 'Mouse Interaction', default: true }
				};
				export function render(frame: { width: number }) { void frame; }
			`,
			isSystem: true,
			createdAt: "2026-01-01T00:00:00Z",
			updatedAt: "2026-01-01T00:00:00Z"
		};
		scripts.push(builtInScript);
		vi.mocked(apiClient.getCanvasScripts).mockImplementation(async () =>
			scripts.map((s) => ({ ...s, sourceTs: "" }))
		);

		const studio = document.createElement("theme-studio") as ThemeStudio;
		studio.apiClient = apiClient;
		document.body.append(studio);
		await settle(studio);

		const themesTab = studio.shadowRoot!.querySelector("theme-studio-themes-tab")!;
		await themesTab.updateComplete;

		const bgSelect = themesTab.shadowRoot!.querySelector("logbook-select#theme-bg-mode") as HTMLElement & { value: string };
		bgSelect.value = "canvas";
		bgSelect.dispatchEvent(new Event("change"));
		await settle(studio);
		await themesTab.updateComplete;

		const scriptSelect = themesTab.shadowRoot!.querySelector("logbook-select#theme-canvas-script") as HTMLElement & { value: string };
		scriptSelect.value = "sc-builtin";
		scriptSelect.dispatchEvent(new Event("change"));
		await settle(studio);
		await settle(studio);
		await themesTab.updateComplete;

		const paramsForm = themesTab.shadowRoot!.querySelector("theme-canvas-params-form");
		expect(paramsForm).not.toBeNull();
		await paramsForm!.updateComplete;

		const speedInput = paramsForm!.shadowRoot!.querySelector<HTMLInputElement>('input[data-param-key="speed"]');
		expect(speedInput).not.toBeNull();
		speedInput!.value = "2.2";
		speedInput!.dispatchEvent(new Event("input"));
		await settle(studio);

		themesTab.shadowRoot!.querySelector<HTMLButtonElement>('[data-action="save-activate-theme"]')!.click();
		await settle(studio);

		expect(apiClient.updateTheme).toHaveBeenCalledWith(
			themes[0]!.id,
			expect.objectContaining({
				backgroundMode: "canvas",
				canvasScriptId: "sc-builtin",
				canvasScriptParams: expect.objectContaining({ speed: 2.2 })
			})
		);
		studio.remove();
	});
});
