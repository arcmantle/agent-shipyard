import { afterEach, describe, expect, it, vi } from "vitest";
import type { LogbookSearchSelect, LogbookSelect } from "./theme-studio/index.js";
import "./project-settings-view.js";
import type { ProjectSettingsView } from "./project-settings-view.js";
import { AgentLogbookStore, ExternalTrackerPushToBoardError } from "../services/agent-logbook-store.js";
import { getHostedSession } from "../services/hosted-session.js";

vi.mock("../services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("../services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

function signIn(username: string | null): void {
	vi.mocked(getHostedSession).mockReturnValue(username === null ? undefined : { account: { username }, signOut: async () => {} });
}

/** Answers every request and records the Asana token that each path was sent with. */
function recordAsanaTokens(): Record<string, string | null> {
	const sent: Record<string, string | null> = {};
	vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
		const url = new URL(String(input), "http://localhost");
		const method = url.pathname === "/api/project-mutation" ? `:${(JSON.parse(String(init?.body)) as { method: string }).method}` : "";
		sent[`${url.pathname}${method}`] = new Headers(init?.headers).get("x-asana-access-token");
		return new Response(JSON.stringify(method ? { event: { correlationId: "c" }, result: null } : { boards: [], sections: [] }), { status: 200 });
	});
	return sent;
}

function makeStore(): AgentLogbookStore {
	const store = new AgentLogbookStore();
	store.config.set({
		availableTenants: [{ displayName: "Demo", id: "demo" }],
		currentTenant: "demo",
		dbPath: "/tmp/demo.sqlite"
	});
	store.selectedTenant.set("demo");
	store.selectedProjectId.set("PROJ1");
	return store;
}

async function mountSettingsView(store: AgentLogbookStore): Promise<ProjectSettingsView> {
	const view = document.createElement("agent-logbook-project-settings-view") as ProjectSettingsView;
	view.store = store;
	document.body.appendChild(view);
	await view.updateComplete;
	return view;
}

describe("ProjectSettingsView and Project settings store flows", () => {
	afterEach(() => {
		document.body.innerHTML = "";
		vi.restoreAllMocks();
	});

	it("renders read-only Asana credential status without any token inputs", async () => {
		const store = makeStore();
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 0,
				settings: { externalTrackers: { asana: null } },
				updatedAt: null
			},
			error: null,
			loading: false
		});
		store.externalTrackerCredentialStatusCache.set({
			data: {
				configured: false,
				environmentConfigured: false,
				localFileConfigured: false,
				localFilePath: "/home/dev/.config/agent-logbook/asana.json",
				provider: "asana",
				source: "none"
			},
			error: null,
			loading: false
		});

		const view = await mountSettingsView(store);

		expect(view.shadowRoot?.querySelector('[data-project-settings-section="integrations"]')).not.toBeNull();
		expect(view.shadowRoot?.querySelector('[data-asana-credential-configured="false"]')?.textContent?.trim()).toBe("Not configured");
		expect(view.shadowRoot?.querySelector('[data-asana-credential-source="none"]')).not.toBeNull();
		expect(view.shadowRoot?.querySelectorAll('input[type="password"]').length).toBe(0);
		expect(view.shadowRoot?.textContent).not.toMatch(/enter.*token|paste.*token/i);
	});

	it("supports pasting a board URL/GID, loading live columns, saving defaults, and clearing defaults", async () => {
		const store = makeStore();
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 0,
				settings: { externalTrackers: { asana: null } },
				updatedAt: null
			},
			error: null,
			loading: false
		});
		store.externalTrackerCredentialStatusCache.set({
			data: {
				configured: true,
				environmentConfigured: true,
				localFileConfigured: false,
				localFilePath: "/home/dev/.config/agent-logbook/asana.json",
				provider: "asana",
				source: "environment"
			},
			error: null,
			loading: false
		});

		const requests: Array<{ body?: Record<string, unknown>; method: string; url: string }> = [];
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			const body = init?.body ? JSON.parse(String(init.body)) as Record<string, unknown> : undefined;
			requests.push({ body, method, url });

			if (url.includes("/api/external-tracker/boards")) {
				return new Response(JSON.stringify({
					boards: [
						{
							archived: false,
							gid: "1200001",
							name: "Engineering Roadmap",
							permalinkUrl: "https://app.asana.com/0/1200001/board",
							workspaceGid: "1100001",
							workspaceName: "Acme"
						}
					],
					provider: "asana"
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/sections")) {
				return new Response(JSON.stringify({
					board: {
						archived: false,
						gid: "1200009",
						name: "Platform Delivery",
						permalinkUrl: "https://app.asana.com/0/1200009/board",
						workspaceGid: "1100001",
						workspaceName: "Acme"
					},
					provider: "asana",
					sections: [
						{ gid: "3300001", name: "Triage" },
						{ gid: "3300002", name: "Ready" }
					]
				}), { status: 200 });
			}
			if (url.includes("/api/project-settings/asana")) {
				return new Response(JSON.stringify({
					projectId: "PROJ1",
					revision: 1,
					settings: {
						externalTrackers: {
							asana: {
								boardGid: "1200009",
								boardName: "Platform Delivery",
								defaultColumnGid: "3300002",
								defaultColumnName: "Ready",
								workspaceGid: "1100001",
								workspaceName: "Acme"
							}
						}
					},
					updatedAt: "2026-12-19T12:10:00Z"
				}), { status: 200 });
			}
			if (url.includes("/api/project-settings/clear")) {
				return new Response(JSON.stringify({
					projectId: "PROJ1",
					revision: 2,
					settings: { externalTrackers: { asana: null } },
					updatedAt: "2026-12-19T12:11:00Z"
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		});

		const view = await mountSettingsView(store);
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		// Paste board URL and load live sections.
		const boardInput = view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-board-input]");
		expect(boardInput).not.toBeNull();
		boardInput!.value = "https://app.asana.com/0/1200009/board";
		boardInput!.dispatchEvent(new Event("input", { bubbles: true }));
		await view.updateComplete;

		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="load-columns"]')?.click();
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const columnSelect = view.shadowRoot?.querySelector<LogbookSelect>("[data-asana-column-select]");
		expect(columnSelect?.options.length).toBe(3);
		columnSelect!.value = "3300002";
		columnSelect!.dispatchEvent(new Event("change", { bubbles: true }));
		await view.updateComplete;

		const autoPushInput = view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-auto-push-input]");
		expect(autoPushInput).not.toBeNull();
		expect(autoPushInput!.checked).toBe(false);
		autoPushInput!.checked = true;
		autoPushInput!.dispatchEvent(new Event("change", { bubbles: true }));
		await view.updateComplete;

		view.shadowRoot?.querySelector<HTMLFormElement>("[data-asana-settings-form]")?.dispatchEvent(
			new Event("submit", { bubbles: true, cancelable: true })
		);
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const saveCall = requests.find((entry) => entry.url.includes("/api/project-settings/asana"));
		expect(saveCall?.method).toBe("POST");
		expect(saveCall?.body).toEqual({
			board: "https://app.asana.com/0/1200009/board",
			defaultColumn: "3300002",
			autoPush: true
		});
		expect(view.shadowRoot?.querySelector('[data-asana-saved-board="1200009"]')?.textContent).toContain("Platform Delivery");
		expect(view.shadowRoot?.querySelector<HTMLAnchorElement>('[data-asana-action="open-asana"]')?.href).toBe("https://app.asana.com/0/1200009/board");
		expect(view.shadowRoot?.querySelector('[data-asana-saved-column="3300002"]')?.textContent?.trim()).toBe("Ready");
		expect(view.shadowRoot?.querySelector('[data-project-settings-feedback-kind="success"]')?.textContent).toContain("Saved Asana defaults");

		// Clear defaults.
		view.shadowRoot?.querySelector<HTMLButtonElement>('[data-asana-action="clear"]')?.click();
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const clearCall = requests.find((entry) => entry.url.includes("/api/project-settings/clear"));
		expect(clearCall?.body).toEqual({ provider: "asana" });
		expect(view.shadowRoot?.querySelector('[data-asana-defaults-status="unconfigured"]')).not.toBeNull();
		expect(view.shadowRoot?.querySelector('[data-project-settings-feedback-kind="success"]')?.textContent).toContain("Cleared Asana defaults");
	});

	it("selects from live Asana boards and automatically loads sections into the column dropdown", async () => {
		const store = makeStore();
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 0,
				settings: { externalTrackers: { asana: null } },
				updatedAt: null
			},
			error: null,
			loading: false
		});
		store.externalTrackerCredentialStatusCache.set({
			data: {
				configured: true,
				environmentConfigured: true,
				localFileConfigured: false,
				localFilePath: "/home/dev/.config/agent-logbook/asana.json",
				provider: "asana",
				source: "environment"
			},
			error: null,
			loading: false
		});

		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = String(input);
			if (url.includes("/api/external-tracker/boards")) {
				return new Response(JSON.stringify({
					boards: [
						{
							archived: false,
							gid: "1200001",
							name: "Engineering Roadmap",
							permalinkUrl: "https://app.asana.com/0/1200001/board",
							workspaceGid: "1100001",
							workspaceName: "Acme"
						}
					],
					provider: "asana"
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/sections")) {
				return new Response(JSON.stringify({
					board: {
						archived: false,
						gid: "1200001",
						name: "Engineering Roadmap",
						permalinkUrl: "https://app.asana.com/0/1200001/board",
						workspaceGid: "1100001",
						workspaceName: "Acme"
					},
					provider: "asana",
					sections: [
						{ gid: "4400001", name: "Inbox" },
						{ gid: "4400002", name: "Doing" }
					]
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		});

		const view = await mountSettingsView(store);
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const boardSelect = view.shadowRoot?.querySelector<LogbookSearchSelect>("[data-asana-board-select]");
		expect(boardSelect?.tagName.toLowerCase()).toBe("logbook-search-select");
		expect(boardSelect?.options.length).toBe(1);
		await boardSelect!.updateComplete;
		boardSelect!.shadowRoot?.querySelector<HTMLButtonElement>(".trigger")?.click();
		await boardSelect!.updateComplete;
		const searchInput = boardSelect!.shadowRoot?.querySelector<HTMLInputElement>(".search-input");
		expect(searchInput).not.toBeNull();
		searchInput!.value = "roadmap";
		searchInput!.dispatchEvent(new Event("input", { bubbles: true }));
		await boardSelect!.updateComplete;
		boardSelect!.shadowRoot?.querySelector<HTMLButtonElement>('[data-value="1200001"]')?.click();
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		expect(view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-board-input]")?.value).toBe("1200001");
		const columnSelect = view.shadowRoot?.querySelector<LogbookSelect>("[data-asana-column-select]");
		expect(columnSelect?.tagName.toLowerCase()).toBe("logbook-select");
		expect((columnSelect?.options ?? []).map((option) => option.label)).toEqual([
			"Board default (no specific column)",
			"Inbox",
			"Doing"
		]);
	});

	it("clears the previous board's default column selection and sections when pasting a different board URL or GID", async () => {
		const store = makeStore();
		store.projectSettingsCache.set({
			data: {
				projectId: "PROJ1",
				revision: 1,
				settings: {
					externalTrackers: {
						asana: {
							boardGid: "1200001",
							boardName: "Engineering Roadmap",
							defaultColumnGid: "4400002",
							defaultColumnName: "Doing",
							workspaceGid: "1100001",
							workspaceName: "Acme"
						}
					}
				},
				updatedAt: "2026-12-19T12:00:00Z"
			},
			error: null,
			loading: false
		});
		store.externalTrackerCredentialStatusCache.set({
			data: {
				configured: true,
				environmentConfigured: true,
				localFileConfigured: false,
				localFilePath: "/home/dev/.config/agent-logbook/asana.json",
				provider: "asana",
				source: "environment"
			},
			error: null,
			loading: false
		});

		const requests: Array<{ body?: Record<string, unknown>; method: string; url: string }> = [];
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
			const url = String(input);
			const method = init?.method ?? "GET";
			const body = init?.body ? JSON.parse(String(init.body)) as Record<string, unknown> : undefined;
			requests.push({ body, method, url });

			if (url.includes("/api/external-tracker/boards")) {
				return new Response(JSON.stringify({
					boards: [
						{
							archived: false,
							gid: "1200001",
							name: "Engineering Roadmap",
							permalinkUrl: "https://app.asana.com/0/1200001/board",
							workspaceGid: "1100001",
							workspaceName: "Acme"
						}
					],
					provider: "asana"
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/sections")) {
				return new Response(JSON.stringify({
					board: {
						archived: false,
						gid: "1200001",
						name: "Engineering Roadmap",
						permalinkUrl: "https://app.asana.com/0/1200001/board",
						workspaceGid: "1100001",
						workspaceName: "Acme"
					},
					provider: "asana",
					sections: [
						{ gid: "4400001", name: "Inbox" },
						{ gid: "4400002", name: "Doing" }
					]
				}), { status: 200 });
			}
			if (url.includes("/api/project-settings/asana")) {
				return new Response(JSON.stringify({
					projectId: "PROJ1",
					revision: 2,
					settings: {
						externalTrackers: {
							asana: {
								boardGid: "1200009",
								boardName: "Platform Delivery",
								workspaceGid: "1100001",
								workspaceName: "Acme"
							}
						}
					},
					updatedAt: "2026-12-19T12:10:00Z"
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		});

		const view = await mountSettingsView(store);
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const columnSelect = view.shadowRoot?.querySelector<LogbookSelect>("[data-asana-column-select]");
		expect(columnSelect?.value).toBe("4400002");
		expect(columnSelect?.options.length).toBe(3);

		const boardInput = view.shadowRoot?.querySelector<HTMLInputElement>("[data-asana-board-input]");
		boardInput!.value = "https://app.asana.com/0/1200009/board";
		boardInput!.dispatchEvent(new Event("input", { bubbles: true }));
		await view.updateComplete;

		expect(columnSelect?.value).toBe("");
		expect((columnSelect?.options ?? []).map((option) => option.label)).toEqual([
			"Board default (no specific column)"
		]);
		expect(view.shadowRoot?.textContent).not.toContain("Loaded 2 columns from Engineering Roadmap.");

		view.shadowRoot?.querySelector<HTMLFormElement>("[data-asana-settings-form]")?.dispatchEvent(
			new Event("submit", { bubbles: true, cancelable: true })
		);
		await new Promise((resolve) => setTimeout(resolve, 20));
		await view.updateComplete;

		const saveCall = requests.find((entry) => entry.url.includes("/api/project-settings/asana"));
		expect(saveCall?.method).toBe("POST");
		expect(saveCall?.body).toEqual({
			board: "https://app.asana.com/0/1200009/board",
			autoPush: false
		});
		expect(saveCall?.body).not.toHaveProperty("defaultColumn");
	});

	it("exposes store methods for project settings, credential status, discovery, and partial-failure push-to-board", async () => {
		const store = makeStore();
		vi.spyOn(globalThis, "fetch").mockImplementation(async (input) => {
			const url = String(input);
			if (url.includes("/api/project-settings")) {
				return new Response(JSON.stringify({
					projectId: "PROJ1",
					revision: 3,
					settings: {
						externalTrackers: {
							asana: {
								boardGid: "1200001",
								boardName: "Engineering Roadmap"
							}
						}
					},
					updatedAt: "2026-12-19T12:00:00Z"
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/credential-status")) {
				return new Response(JSON.stringify({
					configured: true,
					environmentConfigured: false,
					localFileConfigured: true,
					localFilePath: "/home/dev/.config/agent-logbook/asana.json",
					provider: "asana",
					source: "local_file"
				}), { status: 200 });
			}
			if (url.includes("/api/external-tracker/push-to-board")) {
				return new Response(JSON.stringify({
					data: {
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						linkId: "link-99",
						parentTaskGid: "8800001",
						parentTaskName: "Initiative One",
						parentTaskUrl: "https://app.asana.com/0/1200001/8800001",
						partialFailure: true,
						provider: "asana"
					},
					error: "Subtask push failed after parent task creation."
				}), { status: 422 });
			}
			if (url.includes("/api/external-tracker/link")) {
				return new Response(JSON.stringify({
					link: {
						createdAt: "2026-12-19T12:00:00Z",
						id: "link-99",
						initiativeId: "INIT1",
						initiativeReference: "INIT_1",
						lastPushAt: null,
						lastPushHash: null,
						managedSubtaskId: null,
						parentExternalId: "8800001",
						provider: "asana",
						updatedAt: "2026-12-19T12:00:00Z"
					},
					linked: true
				}), { status: 200 });
			}
			return new Response(JSON.stringify({ kind: "unavailable" }), { status: 200 });
		});

		const settings = await store.loadProjectSettings(true);
		expect(settings?.settings.externalTrackers?.asana?.boardGid).toBe("1200001");
		expect(store.projectAsanaSettings.get()?.boardName).toBe("Engineering Roadmap");

		const status = await store.loadExternalTrackerCredentialStatus(true);
		expect(status?.configured).toBe(true);
		expect(status?.source).toBe("local_file");

		await expect(store.pushExternalTrackerToBoard("INIT1")).rejects.toMatchObject({
			parentTaskGid: "8800001",
			parentTaskUrl: "https://app.asana.com/0/1200001/8800001",
			partialFailure: true
		});
		try {
			await store.pushExternalTrackerToBoard("INIT1");
		} catch (error) {
			expect(error).toBeInstanceOf(ExternalTrackerPushToBoardError);
		}
		expect(store.externalTrackerLinkForInitiative("INIT1")?.data?.linked).toBe(true);
		expect(store.externalTrackerLinkForInitiative("INIT1")?.data?.link?.parentExternalId).toBe("8800001");
	});
});

describe("The Asana token of a hosted user", () => {
	afterEach(() => {
		document.body.innerHTML = "";
		sessionStorage.clear();
		signIn(null);
		vi.restoreAllMocks();
	});

	async function useAsana(store: AgentLogbookStore): Promise<void> {
		await store.listExternalTrackerBoards();
		await store.saveProjectSettingsAsana("1200001");
		await store.mutateProject("updateEntityStatus", {});
		await store.mutateProject("setEntityBody", {});
		await store.loadProjectSettings(true);
	}

	it("sends the token of the signed-in user with the requests that can reach Asana and no other", async () => {
		const sent = recordAsanaTokens();
		const store = makeStore();
		signIn("ada@example.com");
		store.setAsanaToken(" pat-ada ");

		await useAsana(store);

		expect(Object.fromEntries(Object.entries(sent).filter(([, token]) => token !== null))).toEqual({
			"/api/external-tracker/credential-status": "pat-ada",
			"/api/external-tracker/boards": "pat-ada",
			"/api/project-settings/asana": "pat-ada",
			"/api/project-mutation:updateEntityStatus": "pat-ada"
		});
		expect(sent).toMatchObject({ "/api/project-mutation:setEntityBody": null, "/api/project-settings": null });
	});

	it.each([
		["another user in the same tab", "grace@example.com"],
		["a local site", null]
	])("is not sent for %s", async (_, username) => {
		const sent = recordAsanaTokens();
		const store = makeStore();
		signIn("ada@example.com");
		store.setAsanaToken("pat-ada");
		// The status read of the sign-in above is not part of what the next user sends.
		delete sent["/api/external-tracker/credential-status"];
		signIn(username);

		await useAsana(store);

		expect(Object.values(sent).filter((token) => token !== null)).toEqual([]);
		expect(Object.keys(sent)).toEqual(expect.arrayContaining(["/api/external-tracker/boards", "/api/project-mutation:updateEntityStatus"]));
	});

	it("is set and cleared in Project settings", async () => {
		const sent = recordAsanaTokens();
		signIn("ada@example.com");
		const view = await mountSettingsView(makeStore());
		const find = <T extends Element>(selector: string) => view.shadowRoot!.querySelector<T>(selector)!;
		const input = find<HTMLInputElement>("[data-asana-token-input]");

		input.value = "pat-ada";
		find<HTMLFormElement>("[data-asana-token-form]").dispatchEvent(new Event("submit", { cancelable: true }));
		await vi.waitFor(() => expect(sent["/api/external-tracker/credential-status"]).toBe("pat-ada"));
		await view.updateComplete;
		expect(input.type).toBe("password");
		expect(input.value).toBe("");

		find<HTMLButtonElement>('[data-asana-action="clear-token"]').click();
		await vi.waitFor(() => expect(sent["/api/external-tracker/credential-status"]).toBeNull());
	});
});
