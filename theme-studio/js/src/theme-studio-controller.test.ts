import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	THEME_COMMITTED_EVENT,
	ThemeStudioController,
	applyExternalCanvasScriptUpdate,
	clearAppliedTheme,
	resetThemeEngineForTest,
	type BackgroundAssetItem,
	type CanvasScriptItem,
	type ExternalEditorRequest,
	type PreviewCanvasScriptDetail,
	type ThemeApiClient,
	type ThemeItem
} from "./index.js";

function createFixtureApi() {
	const themes: ThemeItem[] = [
		{
			id: "t-dark",
			name: "Default Dark",
			slug: "default-dark",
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
			name: "Constellation Mesh",
			slug: "constellation-mesh",
			description: "Built-in mesh",
			sourceTs: `
				export const parameters = {
					nodes: { type: 'number', label: 'Nodes', default: 32, min: 8, max: 96, step: 4 }
				};
				export function render(frame: { width: number }) { void frame; }
			`,
			isSystem: true,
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
			for (const t of themes) {
				if (t.backgroundImageId === id) {
					t.backgroundImageId = null;
					t.backgroundImageUrl = null;
					if (t.backgroundMode === "image") {
						t.backgroundMode = "none";
					}
				}
			}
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
			for (const t of themes) {
				if (t.canvasScriptId === id) {
					t.canvasScriptId = null;
					t.canvasScriptName = null;
					t.canvasScriptSource = null;
					if (t.backgroundMode === "canvas") {
						t.backgroundMode = "none";
					}
				}
			}
		})
	};

	return { apiClient, themes, backgrounds, scripts };
}

describe("ThemeStudioController", () => {
	beforeEach(() => {
		localStorage.clear();
		resetThemeEngineForTest();
	});

	afterEach(() => {
		clearAppliedTheme();
		resetThemeEngineForTest();
		localStorage.clear();
		vi.restoreAllMocks();
	});

	it("loads themes, backgrounds, and scripts and notifies subscribers until unsubscribed", async () => {
		const { apiClient } = createFixtureApi();
		const controller = new ThemeStudioController({ apiClient });
		const snapshots: number[] = [];
		const unsubscribe = controller.subscribe((state) => {
			snapshots.push(state.themes.length);
		});

		await controller.load();

		const state = controller.getState();
		expect(state.themes).toHaveLength(2);
		expect(state.backgrounds).toHaveLength(1);
		expect(state.scripts).toHaveLength(1);
		expect(state.themeDraft.editingThemeId).toBe("t-dark");
		expect(state.canvasDraft.editingScriptId).toBe("sc-1");
		expect(state.extractedParams.map((p) => p.key)).toEqual(["nodes"]);
		expect(snapshots.at(-1)).toBe(2);

		const countBeforeUnsub = snapshots.length;
		unsubscribe();
		controller.setTab("backgrounds");
		expect(snapshots.length).toBe(countBeforeUnsub);
		expect(controller.getState().tab).toBe("backgrounds");
	});

	it("previews theme draft edits locally, auto-selects backdrop assets, and restores committed theme on select or disconnect", async () => {
		const { apiClient } = createFixtureApi();
		const controller = new ThemeStudioController({ apiClient });
		await controller.load();

		controller.updateThemeToken("--accent", "#ff5500");
		expect(controller.getState().hasDraftPreview).toBe(true);
		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#ff5500");

		// Switching backgroundMode to canvas auto-selects the default script and exposes its parameters.
		controller.updateThemeDraftField("backgroundMode", "canvas");
		expect(controller.getState().themeDraft.canvasScriptId).toBe("sc-1");
		expect(controller.getState().selectedThemeScriptParams.map((p) => p.key)).toEqual(["nodes"]);

		controller.updateThemeCanvasParams({ nodes: 64 });
		expect(controller.getState().themeDraft.canvasScriptParams).toEqual({ nodes: 64 });

		// Switching backgroundMode to image auto-selects the first uploaded background.
		controller.updateThemeDraftField("backgroundMode", "image");
		expect(controller.getState().themeDraft.backgroundImageId).toBe("bg-1");

		// Selecting another theme discards the draft preview and restores the committed active theme.
		controller.selectTheme("t-custom");
		expect(controller.getState().hasDraftPreview).toBe(false);
		expect(controller.getState().themeDraft.editingThemeId).toBe("t-custom");
		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#2e70e5");

		// Disconnecting during an unsaved draft preview also restores the committed active theme.
		controller.updateThemeToken("--accent", "#00aa88");
		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#00aa88");
		controller.disconnect();
		expect(controller.getState().hasDraftPreview).toBe(false);
		expect(document.documentElement.style.getPropertyValue("--accent")).toBe("#2e70e5");
	});

	it("clones, saves, activates, and deletes custom themes while protecting system themes", async () => {
		const { apiClient } = createFixtureApi();
		const confirm = vi.fn(() => true);
		const controller = new ThemeStudioController({ apiClient, confirm });
		await controller.load();

		// System theme cannot be deleted.
		expect(await controller.deleteSelectedTheme()).toBe(false);
		expect(apiClient.deleteTheme).not.toHaveBeenCalled();

		// Clone and save + activate creates a new custom theme.
		controller.cloneThemeDraft();
		expect(controller.getState().themeDraft.editingThemeId).toBeNull();
		expect(controller.getState().themeDraft.isSystem).toBe(false);
		expect(controller.getState().themeDraft.name).toBe("Default Dark Copy");

		const created = await controller.saveTheme(true);
		expect(created?.name).toBe("Default Dark Copy");
		expect(apiClient.createTheme).toHaveBeenCalledTimes(1);
		expect(apiClient.activateTheme).toHaveBeenCalledWith(created!.id);
		expect(controller.getState().committedActiveTheme?.id).toBe(created!.id);
		expect(controller.getState().isError).toBe(false);

		// Activate another theme by id.
		await controller.activateTheme("t-custom");
		expect(controller.getState().committedActiveTheme?.id).toBe("t-custom");
		expect(controller.getState().themeDraft.editingThemeId).toBe("t-custom");

		// Cancel confirmation prevents deletion.
		confirm.mockReturnValueOnce(false);
		expect(await controller.deleteSelectedTheme()).toBe(false);
		expect(apiClient.deleteTheme).not.toHaveBeenCalled();

		// Confirm deletion removes custom theme and reloads active theme.
		confirm.mockReturnValueOnce(true);
		expect(await controller.deleteSelectedTheme()).toBe(true);
		expect(apiClient.deleteTheme).toHaveBeenCalledWith("t-custom");
		expect(controller.getState().feedback).toContain("deleted");
	});

	it("lazily fetches script source on selection when getCanvasScripts omits sourceTs", async () => {
		const { apiClient, scripts } = createFixtureApi();
		const fullSource = scripts[0]!.sourceTs;
		apiClient.getCanvasScripts = vi.fn(async () =>
			scripts.map((s) => ({ ...s, sourceTs: "" }))
		);
		apiClient.getCanvasScript = vi.fn(async (id: string) => ({
			...scripts.find((s) => s.id === id)!,
			sourceTs: fullSource
		}));

		const controller = new ThemeStudioController({ apiClient });
		await controller.load();
		// Wait for the lazy getCanvasScript microtask to settle.
		await new Promise((resolve) => setTimeout(resolve, 0));

		expect(apiClient.getCanvasScript).toHaveBeenCalledTimes(1);
		expect(apiClient.getCanvasScript).toHaveBeenCalledWith("sc-1");
		expect(controller.getState().canvasDraft.sourceTs).toBe(fullSource);
		expect(controller.getState().extractedParams.map((p) => p.key)).toEqual(["nodes"]);
	});

	it("hydrates selectedThemeScriptParams when THEME_COMMITTED_EVENT arrives for a script with empty list sourceTs", async () => {
		const { apiClient, scripts, themes } = createFixtureApi();
		const fullSource = scripts[0]!.sourceTs;
		apiClient.getCanvasScripts = vi.fn(async () =>
			scripts.map((s) => ({ ...s, sourceTs: "" }))
		);

		const controller = new ThemeStudioController({ apiClient });
		controller.connect();
		await new Promise((resolve) => setTimeout(resolve, 0));

		window.dispatchEvent(
			new CustomEvent<ThemeItem>(THEME_COMMITTED_EVENT, {
				detail: {
					...themes[0]!,
					backgroundMode: "canvas",
					canvasScriptId: "sc-1",
					canvasScriptName: scripts[0]!.name,
					canvasScriptSource: fullSource,
					canvasScriptParams: { nodes: 48 }
				}
			})
		);

		expect(controller.getState().selectedThemeScriptParams.map((p) => p.key)).toEqual(["nodes"]);
		expect(controller.getState().themeDraft.canvasScriptParams).toEqual({ nodes: 48 });
		controller.disconnect();
	});

	it("records error feedback when load or theme mutations fail", async () => {
		const { apiClient } = createFixtureApi();
		apiClient.getThemes = vi.fn(async () => {
			throw new Error("Themes offline");
		});
		const controller = new ThemeStudioController({ apiClient });
		await controller.load();
		expect(controller.getState().isError).toBe(true);
		expect(controller.getState().feedback).toBe("Themes offline");

		controller.clearFeedback();
		expect(controller.getState().feedback).toBe("");
		expect(controller.getState().isError).toBe(false);
	});

	it("keeps both layers of an image-canvas theme and ties the crop to its image", async () => {
		const { apiClient } = createFixtureApi();
		const controller = new ThemeStudioController({ apiClient });
		await controller.load();
		const crop = { x: 0.1, y: 0.2, width: 0.5, height: 0.5 };

		controller.updateThemeDraftField("backgroundMode", "image-canvas");
		expect(controller.getState().themeDraft).toMatchObject({ backgroundImageId: "bg-1", canvasScriptId: "sc-1" });
		controller.updateThemeCanvasParams({ nodes: 64 });
		controller.updateThemeDraftField("backgroundImageFit", "tile");
		controller.updateThemeDraftField("backgroundImageCrop", crop);
		await controller.saveTheme(true);

		expect(apiClient.updateTheme).toHaveBeenLastCalledWith(
			"t-dark",
			expect.objectContaining({
				backgroundMode: "image-canvas",
				backgroundImageFit: "tile",
				backgroundImageCrop: crop,
				canvasScriptParams: { nodes: 64 }
			})
		);
		expect(controller.getState().activeCanvasScriptId).toBe("sc-1");

		// Applying an image from the gallery keeps the canvas; a different image drops the old crop.
		await controller.useBackground("bg-other");
		expect(apiClient.updateTheme).toHaveBeenLastCalledWith(
			"t-dark",
			expect.objectContaining({
				backgroundMode: "image-canvas",
				backgroundImageId: "bg-other",
				backgroundImageCrop: null,
				canvasScriptId: "sc-1"
			})
		);
	});

	it("validates background upload size, uploads and applies images, and clears draft reference on delete", async () => {
		const { apiClient } = createFixtureApi();
		const controller = new ThemeStudioController({ apiClient });
		await controller.load();

		const bigFile = new File([new Uint8Array(6 * 1024 * 1024)], "huge.png", { type: "image/png" });
		expect(await controller.uploadBackground(bigFile)).toBeNull();
		expect(apiClient.uploadBackground).not.toHaveBeenCalled();
		expect(controller.getState().isError).toBe(true);
		expect(controller.getState().feedback).toContain("5 MB");

		const smallFile = new File(["png-bytes"], "forest.png", { type: "image/png" });
		const uploaded = await controller.uploadBackground(smallFile);
		expect(uploaded?.fileName).toBe("forest.png");
		expect(controller.getState().backgrounds[0]?.id).toBe(uploaded!.id);

		const active = await controller.useBackground(uploaded!.id);
		expect(active?.backgroundMode).toBe("image");
		expect(active?.backgroundImageId).toBe(uploaded!.id);

		// Delete the currently referenced background and verify draft resets backgroundMode to none.
		expect(await controller.deleteBackground(uploaded!.id)).toBe(true);
		expect(apiClient.deleteBackground).toHaveBeenCalledWith(uploaded!.id);
		expect(controller.getState().themeDraft.backgroundImageId).toBeNull();
		expect(controller.getState().themeDraft.backgroundMode).toBe("none");
	});

	it("validates canvas script source, extracts parameters, and drives live preview lifecycle", async () => {
		const { apiClient } = createFixtureApi();
		const previewEvents: PreviewCanvasScriptDetail[] = [];
		const controller = new ThemeStudioController({
			apiClient,
			initialTab: "canvas",
			onPreviewCanvasScript: (detail) => previewEvents.push(detail)
		});
		await controller.load();

		// Invalid TypeScript sets syntaxDiagnostic and blocks save.
		controller.updateScriptSource("export function render( {");
		expect(controller.getState().syntaxDiagnostic).not.toBeNull();
		expect(await controller.saveScript(false)).toBeNull();
		expect(apiClient.updateCanvasScript).not.toHaveBeenCalled();

		// Valid TypeScript clears diagnostic and extracts parameters.
		const validSource = `
			export const parameters = {
				speed: { type: 'number', label: 'Speed', default: 2, min: 1, max: 5 }
			};
			export function render() {}
		`;
		controller.updateScriptSource(validSource);
		expect(controller.getState().syntaxDiagnostic).toBeNull();
		expect(controller.getState().extractedParams.map((p) => p.key)).toEqual(["speed"]);
		expect(controller.getState().previewParams).toEqual({ speed: 2 });

		// Toggling live preview emits source and params, and param updates re-emit.
		controller.toggleLivePreview();
		expect(controller.getState().livePreviewScript).toBe(true);
		expect(previewEvents.at(-1)?.source).toBe(validSource);
		expect(previewEvents.at(-1)?.params).toEqual({ speed: 2 });

		controller.updateScriptPreviewParams({ speed: 4 });
		expect(previewEvents.at(-1)?.params).toEqual({ speed: 4 });

		// Switching away from canvas tab stops live preview and clears backdrop preview.
		controller.setTab("themes");
		expect(controller.getState().livePreviewScript).toBe(false);
		expect(previewEvents.at(-1)?.source).toBeNull();

		// Disconnecting while live preview is active also clears preview.
		controller.setTab("canvas");
		controller.toggleLivePreview();
		expect(controller.getState().livePreviewScript).toBe(true);
		controller.disconnect();
		expect(controller.getState().livePreviewScript).toBe(false);
		expect(previewEvents.at(-1)?.source).toBeNull();
	});

	it("creates, uploads, applies, and deletes custom canvas scripts while protecting system scripts", async () => {
		const { apiClient } = createFixtureApi();
		const controller = new ThemeStudioController({ apiClient, initialTab: "canvas" });
		await controller.load();

		// Built-in script cannot be deleted.
		expect(await controller.deleteSelectedScript()).toBe(false);
		expect(apiClient.deleteCanvasScript).not.toHaveBeenCalled();

		// Create new script, reject blank name, then save and apply as active backdrop.
		controller.newScript();
		controller.updateScriptDraftField("name", "   ");
		expect(await controller.saveScript(false)).toBeNull();
		expect(controller.getState().isError).toBe(true);

		controller.updateScriptDraftField("name", "Aurora Waves");
		controller.updateScriptDraftField("description", "Custom wave backdrop");
		const created = await controller.saveScript(true);
		expect(created?.name).toBe("Aurora Waves");
		expect(apiClient.createCanvasScript).toHaveBeenCalledTimes(1);
		expect(controller.getState().activeCanvasScriptId).toBe(created!.id);

		// Upload .ts file selects the newly uploaded script.
		const tsFile = new File(["export function render() {}"], "aurora.ts", { type: "text/plain" });
		const uploaded = await controller.uploadScriptFile(tsFile);
		expect(uploaded?.name).toBe("aurora");
		expect(controller.getState().canvasDraft.editingScriptId).toBe(uploaded!.id);

		// Delete custom script removes it.
		expect(await controller.deleteSelectedScript()).toBe(true);
		expect(apiClient.deleteCanvasScript).toHaveBeenCalledWith(uploaded!.id);
	});

	it("launches external editors through custom handler or API client and applies live external script updates", async () => {
		const { apiClient } = createFixtureApi();
		apiClient.getExternalEditorSupport = vi.fn(async () => true);
		apiClient.openCanvasScriptInEditor = vi.fn(async () => {});

		const controller = new ThemeStudioController({ apiClient, initialTab: "canvas" });
		controller.connect();
		await controller.load();
		await controller.detectLocalEditorSupport();

		expect(controller.getState().localEditorSupported).toBe(true);
		expect(controller.getState().showExternalEditor).toBe(true);

		// Dirty script is auto-saved before launching the local editor via API.
		controller.updateScriptSource("export function render() { /* edited */ }");
		await controller.openExternalEditor("vscode");
		expect(apiClient.updateCanvasScript).toHaveBeenCalledTimes(1);
		expect(apiClient.openCanvasScriptInEditor).toHaveBeenCalledWith("sc-1", "vscode");
		expect(controller.getState().isError).toBe(false);
		expect(controller.getState().feedback).toContain("VS Code");

		// Unsaved new script reports an error instead of launching local editor.
		controller.newScript();
		expect(controller.getState().showExternalEditor).toBe(false);
		await controller.openExternalEditor("zed");
		expect(controller.getState().isError).toBe(true);
		expect(controller.getState().feedback).toContain("Save the script");

		// Custom externalEditorHandler takes precedence over API client.
		const requests: ExternalEditorRequest[] = [];
		controller.setExternalEditorHandler((req) => {
			requests.push(req);
		});
		expect(controller.getState().showExternalEditor).toBe(true);
		await controller.openExternalEditor("zed");
		expect(requests).toHaveLength(1);
		expect(requests[0]?.editor).toBe("zed");

		// External script update event reloads the open script draft and extracted parameters.
		controller.selectScript("sc-1");
		const externalSource = `
			export const parameters = {
				density: { type: 'number', label: 'Density', default: 12, min: 1, max: 50 }
			};
			export function render() { /* from Zed */ }
		`;
		applyExternalCanvasScriptUpdate("sc-1", externalSource);
		expect(controller.getState().canvasDraft.sourceTs).toBe(externalSource);
		expect(controller.getState().extractedParams.map((p) => p.key)).toEqual(["density"]);

		controller.disconnect();
	});
});
