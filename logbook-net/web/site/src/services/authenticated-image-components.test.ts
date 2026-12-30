import {
	DEFAULT_DARK_TOKENS,
	applyTheme,
	type BackgroundAssetItem,
	type ThemeItem
} from "@arcmantle/theme-studio";
import { afterEach, describe, expect, it, vi } from "vitest";

import "../agent-logbook-app.js";
import type { AgentLogbookApp } from "../agent-logbook-app.js";
import "../components/theme-studio/backgrounds-tab.js";
import type { ThemeStudioBackgroundsTab } from "../components/theme-studio/backgrounds-tab.js";
import "../components/theme-studio/image-cropper.js";
import type { ThemeImageCropper } from "../components/theme-studio/image-cropper.js";
import type { ProjectGroupRecord, ProjectSummary, SiteConfig } from "../models.js";
import { AgentLogbookStore } from "./agent-logbook-store.js";
import { authenticatedImageCache, clearAuthenticatedImageCache } from "./authenticated-image.js";
import { startHostedSession, type OidcUser, type OidcUserManager } from "./hosted-session.js";

const ISSUER = "https://auth.example.com";
const CLIENT = "312345678901234567";
const ORIGIN = window.location.origin;

const mounted: HTMLElement[] = [];
const originalFetch = window.fetch;
const originalEventSource = window.EventSource;

function createFakeOidcClient(token: string): OidcUserManager {
	const user: OidcUser = {
		access_token: token,
		expired: false,
		state: undefined,
		profile: {
			sub: "sub-ada",
			iss: ISSUER,
			aud: CLIENT,
			exp: Math.floor(Date.now() / 1000) + 3600,
			iat: Math.floor(Date.now() / 1000),
			preferred_username: "ada@example.com",
			name: "Ada"
		}
	};
	return {
		getUser: vi.fn(async () => user),
		signinRedirect: vi.fn(async () => {}),
		signinCallback: vi.fn(async () => user),
		signinSilent: vi.fn(async () => user),
		signoutRedirect: vi.fn(async () => {})
	};
}

async function activateHostedSession(token: string, imageRequests: Array<{ url: string; auth: string | null }>) {
	window.fetch = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
		const url = new URL(String(input), ORIGIN);
		if (url.pathname === "/.well-known/agent-logbook") {
			return Response.json({
				auth: {
					provider: "oidc",
					issuer: ISSUER,
					clientId: CLIENT,
					scopes: ["openid", "profile", "email"]
				}
			});
		}
		if (url.pathname.startsWith("/api/project-groups/") || url.pathname.startsWith("/api/themes/backgrounds/")) {
			imageRequests.push({
				url: `${url.pathname}${url.search}`,
				auth: new Headers(init?.headers).get("authorization")
			});
			return new Response(new Blob(["png-bytes"], { type: "image/png" }), { status: 200 });
		}
		return new Response("not found", { status: 404 });
	}) as unknown as typeof fetch;

	return await startHostedSession({
		win: window,
		createClient: () => createFakeOidcClient(token)
	});
}

async function deactivateHostedSession() {
	window.fetch = vi.fn(async () => new Response("missing", { status: 404 })) as unknown as typeof fetch;
	await startHostedSession({ win: window });
	window.fetch = originalFetch;
	window.EventSource = originalEventSource;
}

function createImageTheme(backgroundImageId: string | null): ThemeItem {
	return {
		id: "theme-bg",
		name: "Backdrop Theme",
		slug: "backdrop-theme",
		baseMode: "dark",
		isSystem: false,
		isActive: true,
		tokens: { ...DEFAULT_DARK_TOKENS },
		backgroundMode: backgroundImageId ? "image" : "none",
		backgroundImageId,
		backgroundImageUrl: backgroundImageId ? `/api/themes/backgrounds/${backgroundImageId}` : null,
		backgroundImageFit: "cover",
		backgroundImageCrop: null,
		canvasScriptId: null,
		canvasScriptName: null,
		canvasScriptSource: null,
		canvasScriptParams: {},
		backgroundOpacity: 0.85,
		backgroundBlurPx: 0,
		surfaceOpacity: 0.86,
		surfaceBlurPx: 14
	};
}

function createAppStore(groups: ProjectGroupRecord[]): AgentLogbookStore {
	const store = new AgentLogbookStore();
	store.connected = true;
	const project: ProjectSummary = {
		displayName: "Demo",
		id: "proj-1",
		projectKey: "demo",
		reference: "PRJ_1",
		workspacePath: "/tmp/demo"
	};
	const config: SiteConfig = {
		availableProjects: [project],
		availableTenants: [{ displayName: "Demo", id: "demo" }],
		currentTenant: "demo",
		projectDiscovery: { kind: "available" },
		projectGroups: groups,
		project: { displayName: "Demo", id: "proj-1", reference: "PRJ_1" }
	};
	store.config.set(config);
	store.snapshot.set(null);
	store.projectDiscovery.set({
		kind: "available",
		groups,
		projects: [
			{
				completedInitiativeCount: 0,
				epicCount: 1,
				initiativeCount: 1,
				groupId: groups[0]?.id ?? null,
				project: {
					body: "",
					contentHash: "h",
					createdAt: "2026-01-01T00:00:00Z",
					id: "proj-1",
					kind: "project",
					parentId: null,
					reference: "PRJ_1",
					revision: 1,
					status: "active",
					title: "Demo",
					updatedAt: "2026-01-01T00:00:00Z"
				}
			}
		]
	});
	store.selectedTenant.set("demo");
	store.selectedProjectId.set(null);
	store.initialize = vi.fn(async () => {});
	store.loadProjectSummaries = vi.fn(async () => {});
	store.loadProjectOrchestrationRuns = vi.fn(async () => {});
	return store;
}

afterEach(async () => {
	for (const element of mounted.splice(0)) {
		element.remove();
	}
	clearAuthenticatedImageCache();
	await deactivateHostedSession();
	vi.restoreAllMocks();
});

describe("Authenticated image rendering across components", () => {
	it("loads project-group icons, dialog preview, and ThemeCanvasBackdrop via Bearer-authenticated blob URLs in hosted mode and revokes on replace, unmount, and sign-out", async () => {
		const imageRequests: Array<{ url: string; auth: string | null }> = [];
		const session = await activateHostedSession("token-hosted-app", imageRequests);
		expect(session).toBeDefined();

		let blobIndex = 0;
		const revoked: string[] = [];
		vi.spyOn(URL, "createObjectURL").mockImplementation(() => `blob:hosted-${++blobIndex}`);
		vi.spyOn(URL, "revokeObjectURL").mockImplementation((url) => {
			revoked.push(url);
		});

		const group: ProjectGroupRecord = {
			id: "grp-1",
			name: "Shipyard",
			description: "Core apps",
			color: "blue",
			icon: "folder",
			customIconHash: "hash-v1",
			parentGroupId: null,
			sortOrder: 0,
			projectIds: ["proj-1"],
			createdAt: "2026-01-01T00:00:00Z",
			updatedAt: "2026-01-01T00:00:00Z"
		};
		const store = createAppStore([group]);
		applyTheme(createImageTheme("bg-1"), { persistCache: false, isPreview: true });

		const app = document.createElement("agent-logbook-app") as AgentLogbookApp;
		app.store = store;
		document.body.append(app);
		mounted.push(app);
		await app.updateComplete;

		const backdrop = app.shadowRoot!.querySelector("theme-canvas-backdrop")!;
		// Neither project-group icon nor backdrop renders raw protected URLs.
		const initialGroupImg = app.shadowRoot!.querySelector<HTMLImageElement>("img.project-group-custom-icon");
		expect(initialGroupImg?.getAttribute("src") ?? "").not.toContain("/api/project-groups/");
		const initialBackdropImg = backdrop.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
		expect(initialBackdropImg?.getAttribute("src") ?? "").not.toContain("/api/themes/backgrounds/");

		await vi.waitFor(() => {
			const groupImg = app.shadowRoot!.querySelector<HTMLImageElement>("img.project-group-custom-icon");
			const backdropImg = backdrop.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
			expect(groupImg?.getAttribute("src")).toMatch(/^blob:hosted-/);
			expect(backdropImg?.getAttribute("src")).toMatch(/^blob:hosted-/);
		});

		const iconBlobUrl = app.shadowRoot!.querySelector<HTMLImageElement>("img.project-group-custom-icon")!.getAttribute("src")!;
		const bg1BlobUrl = backdrop.shadowRoot!.querySelector<HTMLImageElement>("img.bg-image")!.getAttribute("src")!;

		expect(imageRequests).toEqual(
			expect.arrayContaining([
				{ url: "/api/project-groups/grp-1/icon?v=hash-v1&tenant=demo", auth: "Bearer token-hosted-app" },
				{ url: "/api/themes/backgrounds/bg-1", auth: "Bearer token-hosted-app" }
			])
		);

		// Opening the edit project-group dialog reuses the authenticated blob URL (no raw /api/ URL).
		app.shadowRoot!.querySelector<HTMLButtonElement>('[data-edit-project-group="grp-1"]')?.click();
		await app.updateComplete;
		const dialog = app.shadowRoot!.querySelector("agent-logbook-project-group-dialog")!;
		await dialog.updateComplete;
		const dialogPreviewImg = dialog.shadowRoot?.querySelector<HTMLImageElement>("[data-group-preview-custom-icon]");
		expect(dialogPreviewImg?.getAttribute("src")).toBe(iconBlobUrl);

		// Replacing the active theme background revokes the old backdrop blob URL and loads the new one.
		applyTheme(createImageTheme("bg-2"), { persistCache: false, isPreview: true });
		await vi.waitFor(() => {
			const backdropImg = backdrop.shadowRoot?.querySelector<HTMLImageElement>("img.bg-image");
			expect(backdropImg?.getAttribute("src")).toMatch(/^blob:hosted-/);
			expect(backdropImg?.getAttribute("src")).not.toBe(bg1BlobUrl);
		});
		expect(revoked).toContain(bg1BlobUrl);

		const bg2BlobUrl = backdrop.shadowRoot!.querySelector<HTMLImageElement>("img.bg-image")!.getAttribute("src")!;

		// Sign-out revokes all active cached blob URLs.
		await session!.signOut();
		expect(revoked).toEqual(expect.arrayContaining([iconBlobUrl, bg1BlobUrl, bg2BlobUrl]));
		expect(authenticatedImageCache.getResolvedUrl("/api/themes/backgrounds/bg-2")).toBeNull();
	});

	it("loads Theme Studio gallery thumbnails and image cropper via Bearer-authenticated blob URLs in hosted mode and keeps direct paths in local mode", async () => {
		const backgrounds: BackgroundAssetItem[] = [
			{
				id: "bg-gallery",
				fileName: "nebula.png",
				contentType: "image/png",
				sizeBytes: 1024,
				url: "/api/themes/backgrounds/bg-gallery",
				createdAt: "2026-01-01T00:00:00Z"
			}
		];

		// Local no-auth mode keeps direct URLs without calling fetch or createObjectURL.
		const localCreateSpy = vi.spyOn(URL, "createObjectURL");
		const localTab = document.createElement("theme-studio-backgrounds-tab") as ThemeStudioBackgroundsTab;
		localTab.backgrounds = backgrounds;
		document.body.append(localTab);
		mounted.push(localTab);
		await localTab.updateComplete;
		expect(localTab.shadowRoot!.querySelector("img")?.getAttribute("src")).toBe("/api/themes/backgrounds/bg-gallery");

		const localCropper = document.createElement("theme-image-cropper") as ThemeImageCropper;
		localCropper.src = "/api/themes/backgrounds/bg-gallery";
		document.body.append(localCropper);
		mounted.push(localCropper);
		await localCropper.updateComplete;
		expect(localCropper.shadowRoot!.querySelector("img")?.getAttribute("src")).toBe("/api/themes/backgrounds/bg-gallery");
		expect(localCreateSpy).not.toHaveBeenCalled();

		localTab.remove();
		localCropper.remove();

		// Hosted OIDC mode fetches with Bearer auth, renders blob: URLs, and revokes on unmount.
		const imageRequests: Array<{ url: string; auth: string | null }> = [];
		await activateHostedSession("token-hosted-studio", imageRequests);

		let blobIndex = 0;
		const revoked: string[] = [];
		vi.spyOn(URL, "createObjectURL").mockImplementation(() => `blob:studio-${++blobIndex}`);
		vi.spyOn(URL, "revokeObjectURL").mockImplementation((url) => {
			revoked.push(url);
		});

		const hostedTab = document.createElement("theme-studio-backgrounds-tab") as ThemeStudioBackgroundsTab;
		hostedTab.backgrounds = backgrounds;
		document.body.append(hostedTab);
		mounted.push(hostedTab);
		await hostedTab.updateComplete;
		expect(hostedTab.shadowRoot!.querySelector("img")?.getAttribute("src") ?? null).not.toBe("/api/themes/backgrounds/bg-gallery");

		const hostedCropper = document.createElement("theme-image-cropper") as ThemeImageCropper;
		hostedCropper.src = "/api/themes/backgrounds/bg-gallery";
		document.body.append(hostedCropper);
		mounted.push(hostedCropper);
		await hostedCropper.updateComplete;
		expect(hostedCropper.shadowRoot!.querySelector("img")?.getAttribute("src") ?? null).not.toBe("/api/themes/backgrounds/bg-gallery");

		await vi.waitFor(() => {
			expect(hostedTab.shadowRoot!.querySelector("img")?.getAttribute("src")).toBe("blob:studio-1");
			expect(hostedCropper.shadowRoot!.querySelector("img")?.getAttribute("src")).toBe("blob:studio-1");
		});
		expect(imageRequests).toEqual([
			{ url: "/api/themes/backgrounds/bg-gallery", auth: "Bearer token-hosted-studio" }
		]);

		// Unmounting only one keeps the shared blob alive; unmounting both revokes it.
		hostedTab.remove();
		expect(revoked).toEqual([]);
		hostedCropper.remove();
		expect(revoked).toEqual(["blob:studio-1"]);
	});
});
