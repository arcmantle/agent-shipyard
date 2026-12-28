import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import "../agent-logbook-app.js";
import { deepText } from "../components/deep-text.test-support.js";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { getHostedSession } from "../services/hosted-session.js";
import { setActiveTenant } from "../services/tenant-storage.js";
import { ADA, BOB, CY, createFakeHostedServer, fakeTenant } from "./fake-hosted-server.test-support.js";
import type { TenantsAccessView } from "./tenants-access-view.js";

vi.mock("../services/hosted-session.js", async (importOriginal) => ({
	...(await importOriginal<typeof import("../services/hosted-session.js")>()),
	getHostedSession: vi.fn(() => undefined)
}));

let server: ReturnType<typeof createFakeHostedServer>;

async function mountApp() {
	const app = document.createElement("agent-logbook-app");
	app.store = new AgentLogbookStore();
	document.body.appendChild(app);
	await vi.waitFor(() => expect(app.store.syncLabel.get()).not.toMatch(/loading|connecting/));
	await app.updateComplete;
	return app;
}

/** Waits for the element. */
async function find<T extends Element>(root: Element, selector: string): Promise<T> {
	return await vi.waitFor(() => {
		const element = root.shadowRoot!.querySelector<T>(selector);
		expect(element, selector).not.toBeNull();
		return element!;
	});
}

const findPanel = (app: Element) => find<TenantsAccessView>(app, "agent-logbook-tenants-view");

async function openPanel() {
	const app = await mountApp();
	(await find<HTMLButtonElement>(app, "agent-logbook-nav-rail [data-open-tenants]")).click();
	const view = await findPanel(app);
	await find(view, "[data-member]");
	return { app, view };
}

async function click(view: TenantsAccessView, selector: string) {
	const button = await find<HTMLButtonElement>(view, selector);
	await vi.waitFor(() => expect(button.disabled).toBe(false));
	button.click();
}

async function choose(view: TenantsAccessView, selector: string, value: string) {
	const select = await find<HTMLElement & { value: string }>(view, selector);
	select.value = value;
	select.dispatchEvent(new Event("change"));
	await view.updateComplete;
}

async function type(view: TenantsAccessView, selector: string, value: string) {
	const input = await find<HTMLInputElement>(view, selector);
	input.value = value;
	input.dispatchEvent(new Event("input"));
	await view.updateComplete;
}

const optionValues = async (view: TenantsAccessView, selector: string) =>
	(await find<HTMLElement & { options: Array<{ value: string }> }>(view, selector)).options.map((option) => option.value);
const bodies = (path: string) => server.callsTo(path).map((call) => call.body);
const rows = (view: TenantsAccessView, attribute: string) =>
	[...view.shadowRoot!.querySelectorAll(`[${attribute}]`)].map((row) => row.getAttribute(attribute));

beforeEach(() => {
	server = createFakeHostedServer();
	server.tenant("t-team").members = [{ userId: ADA.id, role: "admin" }, { userId: BOB.id, role: "reader" }];
	server.tenants.push(fakeTenant("t-guest", "Guest", "reader"));
	vi.spyOn(globalThis, "fetch").mockImplementation(server.fetch);
	vi.mocked(getHostedSession).mockReturnValue({ account: { username: "ada@example.com" }, signOut: async () => {} });
	window.history.replaceState({}, "", "/#tenant=t-team");
});

afterEach(() => {
	document.body.replaceChildren();
	setActiveTenant(null);
	window.localStorage.clear();
	window.history.replaceState({}, "", "/");
	vi.restoreAllMocks();
});

describe("Tenants / Access panel", () => {
	it("lets a tenant admin add, pre-assign, change and remove the members of a tenant", async () => {
		const { view } = await openPanel();
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);

		// A known user who is not a member yet.
		await choose(view, "[data-add-member] [data-user-by]", "userId");
		await vi.waitFor(async () => expect(await optionValues(view, "[data-add-member] [data-user-known]")).toEqual([CY.id]));
		await choose(view, "[data-add-member] [data-user-known]", CY.id);
		await choose(view, "[data-add-role]", "writer");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, `[data-member="${CY.id}"]`);

		await choose(view, "[data-add-member] [data-user-by]", "emailOrUpn");
		await type(view, "[data-add-member] [data-user-text]", " new@example.com ");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, '[data-preassignment="pre-1"]');

		await choose(view, "[data-add-member] [data-user-by]", "objectId");
		await type(view, "[data-add-member] [data-user-text]", "0d0d0000-0000-4000-8000-000000000004");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, '[data-preassignment="pre-2"]');

		expect(bodies("/api/tenants/members/add")).toEqual([
			{ tenant: "t-team", member: { userId: CY.id }, role: "writer" },
			{ tenant: "t-team", member: { emailOrUpn: "new@example.com" }, role: "reader" },
			{ tenant: "t-team", member: { objectId: "0d0d0000-0000-4000-8000-000000000004" }, role: "reader" }
		]);

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(bodies("/api/tenants/members/role")).toEqual([{ tenant: "t-team", userId: BOB.id, role: "writer" }]));

		await click(view, `[data-member="${BOB.id}"] [data-remove]`);
		expect(bodies("/api/tenants/members/remove")).toEqual([]);
		await click(view, `[data-member="${BOB.id}"] [data-confirm]`);
		await vi.waitFor(() => expect(rows(view, "data-member")).toEqual([ADA.id, CY.id]));

		await click(view, '[data-preassignment="pre-1"] [data-remove]');
		await click(view, '[data-preassignment="pre-1"] [data-confirm]');
		await vi.waitFor(() => expect(rows(view, "data-preassignment")).toEqual(["pre-2"]));
		expect(bodies("/api/tenants/preassignments/remove")).toEqual([{ tenant: "t-team", preassignmentId: "pre-1" }]);

		expect(server.callsTo("/api/tenants/members").map((call) => call.query.get("target"))).toContain("t-team");
		// The body or target names the managed tenant, so the request itself uses the personal tenant.
		expect(server.calls.filter((call) => call.path.startsWith("/api/tenants/")).every((call) => call.tenant === "t-ada")).toBe(true);
	});

	it("manages tenants and members while the database of the selected tenant does not answer", async () => {
		server.isInstanceAdmin = true;
		server.unavailable = "t-team";
		const { view } = await openPanel();
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));

		await type(view, "[data-create-tenant] [name=slug]", "docs");
		await type(view, "[data-create-tenant] [name=displayName]", "Docs");
		await click(view, "[data-create-tenant] button[type=submit]");
		await find(view, '[data-instance-tenant="t-docs"]');

		await click(view, '[data-instance-tenant="t-guest"] [data-archive]');
		await click(view, '[data-instance-tenant="t-guest"] [data-confirm]');
		await click(view, '[data-instance-tenant="t-guest"] [data-reenable]');
		await vi.waitFor(() => expect(bodies("/api/tenants/reenable")).toEqual([{ tenant: "t-guest" }]));
	});

	it("manages members and tenants through another tenant when the personal tenant is archived", async () => {
		server.isInstanceAdmin = true;
		server.tenant("t-ada").status = "archived";
		const { view } = await openPanel();
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);
		await find(view, '[data-instance-tenant="t-guest"]');
		await choose(view, "[data-create-tenant] [data-user-by]", "userId");
		await vi.waitFor(async () => expect(await optionValues(view, "[data-create-tenant] [data-user-known]")).toContain(BOB.id));

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));
		await click(view, '[data-instance-tenant="t-guest"] [data-archive]');
		await click(view, '[data-instance-tenant="t-guest"] [data-confirm]');
		await click(view, '[data-instance-tenant="t-guest"] [data-reenable]');
		await vi.waitFor(() => expect(server.tenant("t-guest").status).toBe("active"));
		await choose(view, "[data-create-tenant] [data-user-by]", "self");
		await type(view, "[data-create-tenant] [name=slug]", "docs");
		await type(view, "[data-create-tenant] [name=displayName]", "Docs");
		await click(view, "[data-create-tenant] button[type=submit]");
		await find(view, '[data-instance-tenant="t-docs"]');

		// The archived personal tenant carries nothing.
		expect(server.calls.filter((call) => call.path.startsWith("/api/tenants/") && call.tenant === "t-ada")).toEqual([]);
	});

	it("manages members and tenants when the personal tenant is archived and the selected database stops to answer", async () => {
		server.isInstanceAdmin = true;
		server.tenant("t-ada").status = "archived";
		const { app, view } = await openPanel();
		server.unavailable = "t-team";

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));
		await type(view, "[data-create-tenant] [name=slug]", "docs");
		await type(view, "[data-create-tenant] [name=displayName]", "Docs");
		await click(view, "[data-create-tenant] button[type=submit]");
		await find(view, '[data-instance-tenant="t-docs"]');

		expect(app.store.tenantBlocked.get()).toBeNull();
		expect(app.store.selectedTenant.get()).toBe("t-team");
	});

	it("opens after a reload when the personal tenant is archived and the saved tenant's database does not answer", async () => {
		server.tenant("t-ada").status = "archived";
		setActiveTenant("t-team");
		setActiveTenant(null, { persist: false });
		window.history.replaceState({}, "", "/");
		server.unavailable = "t-team";
		server.calls.length = 0;

		const { app, view } = await openPanel();

		expect(app.store.selectedTenant.get()).toBe("t-team");
		expect(app.store.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-guest", "t-team"]);
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);
		expect(server.callsTo("/api/tenants").slice(0, 2).map((call) => call.tenant)).toEqual(["t-team", null]);
	});

	it("lets a personal-only tenant admin manage members by email or object ID without known-user access", async () => {
		server.tenant("t-team").members = [{ userId: ADA.id, role: "writer" }];
		window.history.replaceState({}, "", "/#tenant=t-ada");
		const { view } = await openPanel();

		expect(rows(view, "data-member")).toEqual([ADA.id]);
		expect(view.shadowRoot!.querySelector(".access-error")).toBeNull();
		expect(await optionValues(view, "[data-add-member] [data-user-by]")).toEqual(["emailOrUpn", "objectId"]);

		await type(view, "[data-add-member] [data-user-text]", "guest@example.com");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, '[data-preassignment="pre-1"]');

		await choose(view, "[data-add-member] [data-user-by]", "objectId");
		await type(view, "[data-add-member] [data-user-text]", "0d0d0000-0000-4000-8000-000000000004");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, '[data-preassignment="pre-2"]');

		expect(bodies("/api/tenants/members/add")).toEqual([
			{ tenant: "t-ada", member: { emailOrUpn: "guest@example.com" }, role: "reader" },
			{ tenant: "t-ada", member: { objectId: "0d0d0000-0000-4000-8000-000000000004" }, role: "reader" }
		]);
		expect(server.callsTo("/api/tenants/users")).toEqual([]);
	});

	it("shows a refusal of the host and keeps the stored role", async () => {
		const { view } = await openPanel();

		await choose(view, `[data-member="${ADA.id}"] [data-member-role]`, "reader");

		await vi.waitFor(async () => expect((await find(view, "[data-feedback]")).textContent).toContain("at least one admin"));
		const role = await find<HTMLElement & { value: string }>(view, `[data-member="${ADA.id}"] [data-member-role]`);
		await vi.waitFor(() => expect(role.value).toBe("admin"));
	});

	it("offers no action that the role of the user does not allow", async () => {
		const { app, view } = await openPanel();

		// Ada is a reader of Guest: the panel does not offer it, and a user without the instance role gets no tenant actions.
		expect(await optionValues(view, "[data-tenant-target]")).toEqual(["t-ada", "t-team"]);
		expect(view.shadowRoot!.querySelector("[data-instance-tenants]")).toBeNull();
		expect(server.callsTo("/api/tenants/instance")).toEqual([]);

		// The selected tenant is one that Ada cannot manage.
		await app.store.selectTenant("t-guest");
		app.store.openTenants();
		const reopened = await findPanel(app);
		await vi.waitFor(() => expect(deepText(reopened)).toContain("You cannot manage the members of Guest"));
		expect((await find<HTMLElement & { value: string }>(reopened, "[data-tenant-target]")).value).toBe("t-ada");

		// Ada gives up the admin role of Team: the panel stops offering it.
		server.tenant("t-team").members.find((member) => member.userId === BOB.id)!.role = "admin";
		await choose(reopened, "[data-tenant-target]", "t-team");
		await choose(reopened, `[data-member="${ADA.id}"] [data-member-role]`, "writer");
		await vi.waitFor(async () => expect(await optionValues(reopened, "[data-tenant-target]")).toEqual(["t-ada"]));
	});

	it("lets a non-member instance admin view members and add or promote an admin on an active shared tenant", async () => {
		server.isInstanceAdmin = true;
		const repair = fakeTenant("t-repair", "Repair", null, {
			members: [{ userId: BOB.id, role: "writer" }],
			preassignments: [{ id: "pre-existing", emailOrUpn: "pending@example.com", objectId: null, role: "reader" }]
		});
		const bobPersonal = fakeTenant("t-bob", "Bob personal", null, {
			kind: "personal",
			members: [{ userId: BOB.id, role: "admin" }]
		});
		server.tenants.push(repair, bobPersonal);
		const { view } = await openPanel();

		await find(view, '[data-instance-tenant="t-repair"] [data-manage-members]');
		expect(view.shadowRoot!.querySelector('[data-instance-tenant="t-bob"] [data-manage-members]')).toBeNull();
		expect(await optionValues(view, "[data-tenant-target]")).toContain("t-repair");
		expect(await optionValues(view, "[data-tenant-target]")).not.toContain("t-bob");

		await click(view, '[data-instance-tenant="t-repair"] [data-manage-members]');
		await vi.waitFor(() => expect(rows(view, "data-member")).toEqual([BOB.id]));
		expect(view.shadowRoot!.querySelector("[data-tenant-members] [data-remove]")).toBeNull();

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "admin");
		await vi.waitFor(() => expect(bodies("/api/tenants/members/role")).toEqual([{ tenant: "t-repair", userId: BOB.id, role: "admin" }]));

		await choose(view, "[data-add-member] [data-user-by]", "userId");
		await choose(view, "[data-add-member] [data-user-known]", CY.id);
		await choose(view, "[data-add-role]", "admin");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, `[data-member="${CY.id}"]`);
		expect(bodies("/api/tenants/members/add")).toEqual([{ tenant: "t-repair", member: { userId: CY.id }, role: "admin" }]);
	});

	it("lets an instance admin create, archive and enable tenants", async () => {
		server.isInstanceAdmin = true;
		const { app, view } = await openPanel();
		const switcherNames = () => app.store.tenantOptions.get().map((tenant) => tenant.displayName);

		await type(view, "[data-create-tenant] [name=slug]", "docs");
		await type(view, "[data-create-tenant] [name=displayName]", "Docs");
		await click(view, "[data-create-tenant] button[type=submit]");
		await find(view, '[data-instance-tenant="t-docs"]');
		await vi.waitFor(() => expect(switcherNames()).toContain("Docs"));

		await type(view, "[data-create-tenant] [name=slug]", "ops");
		await type(view, "[data-create-tenant] [name=displayName]", "Ops");
		await choose(view, "[data-create-tenant] [data-user-by]", "userId");
		await choose(view, "[data-create-tenant] [data-user-known]", BOB.id);
		await click(view, "[data-create-tenant] button[type=submit]");
		await find(view, '[data-instance-tenant="t-ops"]');

		expect(bodies("/api/tenants/create")).toEqual([
			{ slug: "docs", displayName: "Docs" },
			{ slug: "ops", displayName: "Ops", firstAdmin: { userId: BOB.id } }
		]);

		// The own personal tenant has no archive action.
		expect(view.shadowRoot!.querySelector('[data-instance-tenant="t-ada"] [data-archive]')).toBeNull();

		// Archiving the selected tenant moves the admin to the personal tenant and keeps the panel open.
		await click(view, '[data-instance-tenant="t-team"] [data-archive]');
		await click(view, '[data-instance-tenant="t-team"] [data-confirm]');
		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-ada"));
		expect(app.store.activePage.get()).toBe("tenants");
		expect(switcherNames()).not.toContain("Team");

		const reopened = await findPanel(app);
		await click(reopened, '[data-instance-tenant="t-team"] [data-reenable]');
		await vi.waitFor(() => expect(switcherNames()).toContain("Team"));
		expect(bodies("/api/tenants/archive")).toEqual([{ tenant: "t-team" }]);
		expect(bodies("/api/tenants/reenable")).toEqual([{ tenant: "t-team" }]);
	});

	it("closes the views of the previous tenant when the selected tenant changes", async () => {
		const app = await mountApp();
		(await find<HTMLButtonElement>(app, "[data-create-project-group]")).click();
		await find(app, "agent-logbook-project-group-dialog");

		server.tenant("t-team").members = [];
		await app.store.refreshTenants();
		await app.updateComplete;
		expect(app.shadowRoot!.querySelector("agent-logbook-project-group-dialog")).toBeNull();

		app.store.openThemes();
		const studio = await find(app, "theme-studio");
		window.history.replaceState({}, "", "/#tenant=t-guest&page=themes");
		await app.store.onPopState();
		await vi.waitFor(() => expect(app.shadowRoot!.querySelector("theme-studio")).not.toBe(studio));
	});

	it("announces a lost tenant and blocks the site when no active tenant remains", async () => {
		window.history.replaceState({}, "", "/#tenant=t-gone");
		const app = await mountApp();
		const notice = await find(app, "[data-tenant-notice]");
		expect(notice.textContent).toContain("personal tenant");
		notice.querySelector("button")!.click();
		await vi.waitFor(() => expect(app.shadowRoot!.querySelector("[data-tenant-notice]")).toBeNull());

		for (const tenant of server.tenants) {
			tenant.status = "archived";
		}
		await app.store.refreshTenants();

		expect((await find(app, "[data-tenant-blocked]")).textContent).toContain("no active tenants");
		expect(app.shadowRoot!.querySelector("agent-logbook-nav-rail")).toBeNull();
	});
});
