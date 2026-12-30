import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import "../agent-logbook-app.js";
import { deepText } from "../components/deep-text.test-support.js";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { getHostedSession } from "../services/hosted-session.js";
import { setActiveTenant } from "../services/tenant-storage.js";
import type { AccessRequestsPanel } from "./access-requests-panel.js";
import type { AccessStatusView } from "./access-status-view.js";
import { ADA, BOB, createFakeHostedServer, fakeTenant } from "./fake-hosted-server.test-support.js";
import type { AccessRequestRecord } from "./tenant-api.js";
import type { TenantsAccessView } from "./tenants-access-view.js";

vi.mock("../services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("../services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

let server: ReturnType<typeof createFakeHostedServer>;
let signOut: ReturnType<typeof vi.fn<() => Promise<void>>>;

async function mountApp() {
	const app = document.createElement("agent-logbook-app");
	app.store = new AgentLogbookStore();
	document.body.appendChild(app);
	await vi.waitFor(() => expect(app.store.syncLabel.get()).not.toMatch(/loading|connecting/));
	await app.updateComplete;
	return app;
}

async function find<T extends Element>(root: Element, selector: string): Promise<T> {
	return await vi.waitFor(() => {
		const element = root.shadowRoot!.querySelector<T>(selector);
		expect(element, selector).not.toBeNull();
		return element!;
	});
}

async function click(root: Element, selector: string) {
	const button = await find<HTMLButtonElement>(root, selector);
	await vi.waitFor(() => expect(button.disabled).toBe(false));
	button.click();
}

async function choose(root: Element, selector: string, value: string) {
	const select = await find<HTMLElement & { value: string }>(root, selector);
	select.value = value;
	select.dispatchEvent(new Event("change"));
	if ("updateComplete" in root) {
		await (root as AccessRequestsPanel).updateComplete;
	}
}

async function openTenantsPanel() {
	const app = await mountApp();
	(await find<HTMLButtonElement>(app, "agent-logbook-nav-rail [data-open-tenants]")).click();
	const view = await find<TenantsAccessView>(app, "agent-logbook-tenants-view");
	await find(view, "[data-master-pane]");
	return { app, view };
}

function makeRequest(overrides: Partial<AccessRequestRecord>): AccessRequestRecord {
	return {
		userId: "u-pending-1",
		subject: "sub-pending-1",
		displayName: "Dana Dev",
		email: "dana@example.com",
		upn: "dana@example.com",
		approvalStatus: "pending",
		requestNote: "Need access for the platform team",
		isInstanceAdmin: false,
		...overrides
	};
}

beforeEach(() => {
	server = createFakeHostedServer();
	signOut = vi.fn(async () => {});
	vi.spyOn(globalThis, "fetch").mockImplementation(server.fetch);
	vi.mocked(getHostedSession).mockReturnValue({
		account: { name: "Ada", username: "ada@example.com" },
		signOut
	});
});

afterEach(() => {
	document.body.replaceChildren();
	setActiveTenant(null);
	window.localStorage.clear();
	window.history.replaceState({}, "", "/");
	vi.restoreAllMocks();
});

describe("Pending and Denied startup status screen", () => {
	it("shows the pending approval screen with sign-out and lets a Pending user save and update an optional request note", async () => {
		server.approvalStatus = "pending";
		const app = await mountApp();

		expect(app.store.accessApproval.get()).toEqual({
			status: "pending",
			message: "Your access request is pending approval by an instance admin."
		});
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail")).toBeNull();

		const statusView = await find<AccessStatusView>(app, "agent-logbook-access-status-view");
		await find(statusView, '[data-access-status="pending"]');
		await find(statusView, "[data-access-identity]");
		expect(deepText(statusView)).toContain("Access pending approval");
		expect(deepText(statusView)).toContain("Ada");
		expect(deepText(statusView)).toContain("ada@example.com");

		const textarea = await find<HTMLTextAreaElement>(statusView, "[data-access-note-input]");
		expect(textarea.value).toBe("");
		expect((await find(statusView, "[data-save-note]")).textContent?.trim()).toBe("Save note");

		// Save a request note.
		textarea.value = "Joining the infra team";
		textarea.dispatchEvent(new Event("input"));
		await statusView.updateComplete;
		expect((await find(statusView, "[data-note-counter]")).textContent?.trim()).toBe("22 / 500");

		await click(statusView, "[data-save-note]");
		await vi.waitFor(() =>
			expect(server.callsTo("/api/access-request/note").map((c) => c.body)).toEqual([
				{ requestNote: "Joining the infra team" }
			])
		);
		await vi.waitFor(async () =>
			expect((await find(statusView, "[data-access-feedback]")).textContent?.trim()).toBe("Request note saved.")
		);
		expect((await find(statusView, "[data-save-note]")).textContent?.trim()).toBe("Update note");

		// Update the request note.
		textarea.value = "Joining the infra team for Q4 rollout";
		textarea.dispatchEvent(new Event("input"));
		await statusView.updateComplete;
		await click(statusView, "[data-save-note]");
		await vi.waitFor(() =>
			expect(server.callsTo("/api/access-request/note").map((c) => c.body)).toEqual([
				{ requestNote: "Joining the infra team" },
				{ requestNote: "Joining the infra team for Q4 rollout" }
			])
		);

		// Sign out triggers the hosted session signOut without looping.
		await click(statusView, "[data-sign-out]");
		expect(signOut).toHaveBeenCalledTimes(1);
	});

	it("shows the access-denied screen without a note submission form and allows sign-out", async () => {
		server.approvalStatus = "denied";
		const app = await mountApp();

		expect(app.store.accessApproval.get()).toEqual({
			status: "denied",
			message: "Your access request was denied by an instance admin."
		});
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail")).toBeNull();

		const statusView = await find<AccessStatusView>(app, "agent-logbook-access-status-view");
		await find(statusView, '[data-access-status="denied"]');
		await find(statusView, "[data-access-identity]");
		expect(deepText(statusView)).toContain("Access denied");
		expect(deepText(statusView)).toContain("ada@example.com");
		expect(statusView.shadowRoot!.querySelector("[data-access-note-form]")).toBeNull();
		expect(statusView.shadowRoot!.querySelector("[data-access-note-input]")).toBeNull();

		await click(statusView, "[data-sign-out]");
		expect(signOut).toHaveBeenCalledTimes(1);
	});
});

describe("Instance admin Access requests panel", () => {
	it("hides the Access requests panel for non-instance-admin tenant admins", async () => {
		server.isInstanceAdmin = false;
		server.tenant("t-team").members = [{ userId: ADA.id, role: "admin" }, { userId: BOB.id, role: "reader" }];
		const { view } = await openTenantsPanel();

		expect(view.shadowRoot!.querySelector("agent-logbook-access-requests-panel")).toBeNull();
		expect(server.callsTo("/api/tenants/access-requests")).toEqual([]);
	});

	it("lists Pending and Denied requests, filters by status, approves with or without a shared tenant and role, and denies Pending requests", async () => {
		server.isInstanceAdmin = true;
		server.tenant("t-team").members = [{ userId: ADA.id, role: "admin" }];
		server.tenants.push(fakeTenant("t-ops", "Operations", "admin"));
		server.accessRequests = [
			makeRequest({
				userId: "u-dana",
				subject: "sub-dana",
				displayName: "Dana Dev",
				email: "dana@example.com",
				approvalStatus: "pending",
				requestNote: "Need access for the platform team"
			}),
			makeRequest({
				userId: "u-eli",
				subject: "sub-eli",
				displayName: "Eli Ops",
				email: "eli@example.com",
				approvalStatus: "pending",
				requestNote: "On-call engineer"
			}),
			makeRequest({
				userId: "u-fay",
				subject: "sub-fay",
				displayName: "Fay External",
				email: "fay@example.com",
				approvalStatus: "denied",
				requestNote: null
			})
		];

		const { view } = await openTenantsPanel();
		const panel = await find<AccessRequestsPanel>(view, "agent-logbook-access-requests-panel");
		await find(panel, '[data-access-request="u-dana"]');
		await find(panel, '[data-access-request="u-eli"]');
		await find(panel, '[data-access-request="u-fay"]');

		// Shows identity, email, request note, and status badges.
		const danaRow = await find(panel, '[data-access-request="u-dana"]');
		expect(danaRow.textContent).toContain("Dana Dev");
		expect(danaRow.textContent).toContain("dana@example.com");
		expect(danaRow.querySelector("[data-request-note]")?.textContent?.trim()).toBe("Need access for the platform team");
		expect(danaRow.querySelector("[data-deny-request]")).not.toBeNull();

		// Denied row has Approve (reversible) but no Deny button.
		const fayRow = await find(panel, '[data-access-request="u-fay"]');
		expect(fayRow.querySelector("[data-approve-request]")).not.toBeNull();
		expect(fayRow.querySelector("[data-deny-request]")).toBeNull();

		// Filter by Pending and Denied.
		await click(panel, '[data-request-filter="pending"]');
		expect([...panel.shadowRoot!.querySelectorAll("[data-access-request]")].map((r) => r.getAttribute("data-access-request"))).toEqual([
			"u-dana",
			"u-eli"
		]);
		await click(panel, '[data-request-filter="denied"]');
		expect([...panel.shadowRoot!.querySelectorAll("[data-access-request]")].map((r) => r.getAttribute("data-access-request"))).toEqual([
			"u-fay"
		]);
		await click(panel, '[data-request-filter="all"]');

		// Approve Dana with a shared tenant and writer role.
		await choose(panel, '[data-access-request="u-dana"] [data-approve-tenant]', "t-ops");
		await choose(panel, '[data-access-request="u-dana"] [data-approve-role]', "writer");
		await click(panel, '[data-access-request="u-dana"] [data-approve-request]');

		await vi.waitFor(() =>
			expect(panel.shadowRoot!.querySelector('[data-access-request="u-dana"]')).toBeNull()
		);
		expect(server.callsTo("/api/tenants/access-requests/approve").map((c) => c.body)).toEqual([
			{ userId: "u-dana", tenant: "t-ops", role: "writer" }
		]);
		// Master tenant list refreshed with Dana's newly created personal tenant.
		await find(view, '[data-tenant-item="t-personal-u-dana"]');

		// Deny Eli's pending request.
		await click(panel, '[data-access-request="u-eli"] [data-deny-request]');
		await vi.waitFor(() =>
			expect(panel.shadowRoot!.querySelector('[data-access-request="u-eli"]')?.getAttribute("data-approval-status")).toBe("denied")
		);
		expect(server.callsTo("/api/tenants/access-requests/deny").map((c) => c.body)).toEqual([
			{ userId: "u-eli" }
		]);
		expect(panel.shadowRoot!.querySelector('[data-access-request="u-eli"] [data-deny-request]')).toBeNull();

		// Approve previously denied Fay without a shared tenant.
		await click(panel, '[data-access-request="u-fay"] [data-approve-request]');
		await vi.waitFor(() =>
			expect(panel.shadowRoot!.querySelector('[data-access-request="u-fay"]')).toBeNull()
		);
		expect(server.callsTo("/api/tenants/access-requests/approve").map((c) => c.body)).toEqual([
			{ userId: "u-dana", tenant: "t-ops", role: "writer" },
			{ userId: "u-fay" }
		]);
	});
});
