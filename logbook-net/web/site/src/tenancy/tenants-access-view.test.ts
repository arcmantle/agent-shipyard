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
	await find(view, "[data-master-pane]");
	await find(view, "[data-detail-pane]");
	return { app, view };
}

async function openTab(view: TenantsAccessView, tab: "overview" | "members" | "pending") {
	await click(view, `[data-tab="${tab}"]`);
	await find(view, `[data-tab-panel="${tab}"]`);
}

async function selectTenant(view: TenantsAccessView, id: string) {
	await click(view, `[data-tenant-item="${id}"]`);
	await find(view, `[data-selected-tenant="${id}"]`);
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
		await (root as TenantsAccessView).updateComplete;
	}
}

async function type(root: Element, selector: string, value: string) {
	const input = await find<HTMLInputElement>(root, selector);
	input.value = value;
	input.dispatchEvent(new Event("input"));
	if ("updateComplete" in root) {
		await (root as TenantsAccessView).updateComplete;
	}
}

const optionValues = async (root: Element, selector: string) =>
	(await find<HTMLElement & { options: Array<{ value: string }> }>(root, selector)).options.map((option) => option.value);
const bodies = (path: string) => server.callsTo(path).map((call) => call.body);
const rows = (view: TenantsAccessView, attribute: string) =>
	[...view.shadowRoot!.querySelectorAll(`[${attribute}]`)].map((row) => row.getAttribute(attribute));

async function openNewTenantDialog(view: TenantsAccessView) {
	await click(view, "[data-new-tenant]");
	return await find<TenantsAccessView>(view, "agent-logbook-new-tenant-dialog");
}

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
	it("lets a tenant admin add, pre-assign, change, search and remove the members of a tenant across tabbed sections", async () => {
		const { view } = await openPanel();
		await openTab(view, "members");
		await find(view, "[data-member]");
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);

		// Search members by name or email.
		await type(view, "[data-member-search]", "bob@example.com");
		expect(rows(view, "data-member")).toEqual([BOB.id]);
		await type(view, "[data-member-search]", "");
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
		await vi.waitFor(async () => expect((await find(view, "[data-pending-count]")).textContent?.trim()).toBe("1"));

		await choose(view, "[data-add-member] [data-user-by]", "objectId");
		await type(view, "[data-add-member] [data-user-text]", "0d0d0000-0000-4000-8000-000000000004");
		await click(view, "[data-add-member] button[type=submit]");
		await vi.waitFor(async () => expect((await find(view, "[data-pending-count]")).textContent?.trim()).toBe("2"));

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

		await openTab(view, "pending");
		await find(view, '[data-preassignment="pre-1"]');
		await find(view, '[data-preassignment="pre-2"]');
		await click(view, '[data-preassignment="pre-1"] [data-remove]');
		await click(view, '[data-preassignment="pre-1"] [data-confirm]');
		await vi.waitFor(() => expect(rows(view, "data-preassignment")).toEqual(["pre-2"]));
		expect(bodies("/api/tenants/preassignments/remove")).toEqual([{ tenant: "t-team", preassignmentId: "pre-1" }]);
		expect((await find(view, "[data-pending-count]")).textContent?.trim()).toBe("1");

		expect(server.callsTo("/api/tenants/members").map((call) => call.query.get("target"))).toContain("t-team");
		// The body or target names the managed tenant, so the request itself uses the personal tenant.
		expect(server.calls.filter((call) => call.path.startsWith("/api/tenants/")).every((call) => call.tenant === "t-ada")).toBe(true);
	});

	it("filters Active/Archived tenants, searches by name or slug, and displays kind and role badges", async () => {
		server.isInstanceAdmin = true;
		server.tenants.push(
			fakeTenant("t-dedicated", "Acme Dedicated", "admin", { dedicatedDatabase: "agent_logbook_tenant_acme" }),
			fakeTenant("t-old", "Legacy Archive", null, { status: "archived" })
		);
		const { view } = await openPanel();
		await find(view, '[data-tenant-item="t-dedicated"]');

		// Active filter shows active tenants with kind and role badges.
		expect(rows(view, "data-tenant-item")).toEqual(["t-ada", "t-team", "t-guest", "t-dedicated"]);
		expect((await find(view, '[data-tenant-item="t-ada"] [data-kind-badge]')).textContent?.trim()).toBe("Personal");
		expect((await find(view, '[data-tenant-item="t-ada"] [data-role-badge]')).textContent?.trim()).toBe("Admin");
		expect((await find(view, '[data-tenant-item="t-team"] [data-kind-badge]')).textContent?.trim()).toBe("Shared");
		expect((await find(view, '[data-tenant-item="t-dedicated"] [data-kind-badge]')).textContent?.trim()).toBe("Dedicated");
		expect((await find(view, '[data-tenant-item="t-guest"] [data-role-badge]')).textContent?.trim()).toBe("Reader");

		// Search by display name and by slug.
		await type(view, "[data-tenant-search]", "acme");
		expect(rows(view, "data-tenant-item")).toEqual(["t-dedicated"]);
		await type(view, "[data-tenant-search]", "guest");
		expect(rows(view, "data-tenant-item")).toEqual(["t-guest"]);
		await type(view, "[data-tenant-search]", "does-not-exist");
		expect(rows(view, "data-tenant-item")).toEqual([]);
		await find(view, "[data-empty-tenants]");
		await type(view, "[data-tenant-search]", "");

		// Switch to Archived filter.
		await click(view, '[data-status-filter="archived"]');
		await find(view, '[data-tenant-item="t-old"]');
		expect(rows(view, "data-tenant-item")).toEqual(["t-old"]);
		await find(view, '[data-selected-tenant="t-old"]');
		expect(deepText(view)).toContain("Legacy Archive");
		await find(view, "[data-reenable]");
	});

	it("hides role-change and Remove controls for a personal tenant owner while keeping them for other members", async () => {
		server.tenant("t-ada").members.push({ userId: BOB.id, role: "writer" });
		window.history.replaceState({}, "", "/#tenant=t-ada");
		const { view } = await openPanel();
		await openTab(view, "members");
		await find(view, `[data-member="${ADA.id}"]`);

		const ownerRow = await find(view, `[data-member="${ADA.id}"]`);
		expect(ownerRow.querySelector("[data-member-role]")).toBeNull();
		expect(ownerRow.querySelector("[data-remove]")).toBeNull();
		expect(ownerRow.querySelector("[data-owner-badge]")?.textContent?.trim()).toBe("Owner · Admin");

		const bobRow = await find(view, `[data-member="${BOB.id}"]`);
		expect(bobRow.querySelector("[data-member-role]")).not.toBeNull();
		expect(bobRow.querySelector("[data-remove]")).not.toBeNull();
	});

	it("manages tenants and members while the database of the selected tenant does not answer", async () => {
		server.isInstanceAdmin = true;
		server.unavailable = "t-team";
		const { view } = await openPanel();
		await openTab(view, "members");
		await find(view, "[data-member]");
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));

		const dialog = await openNewTenantDialog(view);
		await type(dialog, "[name=slug]", "docs");
		await type(dialog, "[name=displayName]", "Docs");
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-docs"]');

		await selectTenant(view, "t-guest");
		await openTab(view, "overview");
		await click(view, "[data-archive]");
		await click(view, "[data-confirm]");
		await click(view, '[data-status-filter="archived"]');
		await find(view, '[data-tenant-item="t-guest"]');
		await click(view, "[data-reenable]");
		await vi.waitFor(() => expect(bodies("/api/tenants/reenable")).toEqual([{ tenant: "t-guest" }]));
	});

	it("manages members and tenants through another tenant when the personal tenant is archived", async () => {
		server.isInstanceAdmin = true;
		server.tenant("t-ada").status = "archived";
		const { view } = await openPanel();
		await find(view, '[data-tenant-item="t-guest"]');
		await openTab(view, "members");
		await find(view, "[data-member]");
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);

		const dialog = await openNewTenantDialog(view);
		await choose(dialog, "[data-user-by]", "userId");
		await vi.waitFor(async () => expect(await optionValues(dialog, "[data-user-known]")).toContain(BOB.id));
		await choose(dialog, "[data-user-by]", "self");
		await type(dialog, "[name=slug]", "docs");
		await type(dialog, "[name=displayName]", "Docs");
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-docs"]');

		await selectTenant(view, "t-team");
		await openTab(view, "members");
		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));

		await selectTenant(view, "t-guest");
		await openTab(view, "overview");
		await click(view, "[data-archive]");
		await click(view, "[data-confirm]");
		await click(view, '[data-status-filter="archived"]');
		await selectTenant(view, "t-guest");
		await click(view, "[data-reenable]");
		await vi.waitFor(() => expect(server.tenant("t-guest").status).toBe("active"));

		// The archived personal tenant carries nothing.
		expect(server.calls.filter((call) => call.path.startsWith("/api/tenants/") && call.tenant === "t-ada")).toEqual([]);
	});

	it("manages members and tenants when the personal tenant is archived and the selected database stops to answer", async () => {
		server.isInstanceAdmin = true;
		server.tenant("t-ada").status = "archived";
		const { app, view } = await openPanel();
		await openTab(view, "members");
		await find(view, "[data-member]");
		server.unavailable = "t-team";

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(server.tenant("t-team").members.map((member) => member.role)).toEqual(["admin", "writer"]));

		const dialog = await openNewTenantDialog(view);
		await type(dialog, "[name=slug]", "docs");
		await type(dialog, "[name=displayName]", "Docs");
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-docs"]');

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
		await openTab(view, "members");
		await find(view, "[data-member]");

		expect(app.store.selectedTenant.get()).toBe("t-team");
		expect(app.store.tenantOptions.get().map((tenant) => tenant.id)).toEqual(["t-guest", "t-team"]);
		expect(rows(view, "data-member")).toEqual([ADA.id, BOB.id]);
		expect(server.callsTo("/api/tenants").slice(0, 2).map((call) => call.tenant)).toEqual(["t-team", null]);
	});

	it("lets a personal-only tenant admin manage members by email or object ID without known-user access", async () => {
		server.tenant("t-team").members = [{ userId: ADA.id, role: "writer" }];
		window.history.replaceState({}, "", "/#tenant=t-ada");
		const { view } = await openPanel();
		await openTab(view, "members");
		await find(view, "[data-member]");

		expect(rows(view, "data-member")).toEqual([ADA.id]);
		expect(view.shadowRoot!.querySelector(".access-error")).toBeNull();
		expect(await optionValues(view, "[data-add-member] [data-user-by]")).toEqual(["emailOrUpn", "objectId"]);

		await type(view, "[data-add-member] [data-user-text]", "guest@example.com");
		await click(view, "[data-add-member] button[type=submit]");
		await vi.waitFor(async () => expect((await find(view, "[data-pending-count]")).textContent?.trim()).toBe("1"));

		await choose(view, "[data-add-member] [data-user-by]", "objectId");
		await type(view, "[data-add-member] [data-user-text]", "0d0d0000-0000-4000-8000-000000000004");
		await click(view, "[data-add-member] button[type=submit]");
		await vi.waitFor(async () => expect((await find(view, "[data-pending-count]")).textContent?.trim()).toBe("2"));

		await openTab(view, "pending");
		await find(view, '[data-preassignment="pre-1"]');
		await find(view, '[data-preassignment="pre-2"]');

		expect(bodies("/api/tenants/members/add")).toEqual([
			{ tenant: "t-ada", member: { emailOrUpn: "guest@example.com" }, role: "reader" },
			{ tenant: "t-ada", member: { objectId: "0d0d0000-0000-4000-8000-000000000004" }, role: "reader" }
		]);
		expect(server.callsTo("/api/tenants/users")).toEqual([]);
	});

	it("shows a refusal of the host and keeps the stored role", async () => {
		const { view } = await openPanel();
		await openTab(view, "members");
		await find(view, "[data-member]");

		await choose(view, `[data-member="${ADA.id}"] [data-member-role]`, "reader");

		await vi.waitFor(async () => expect((await find(view, "[data-feedback]")).textContent).toContain("at least one admin"));
		const role = await find<HTMLElement & { value: string }>(view, `[data-member="${ADA.id}"] [data-member-role]`);
		await vi.waitFor(() => expect(role.value).toBe("admin"));
	});

	it("offers no action that the role of the user does not allow", async () => {
		const { app, view } = await openPanel();

		// Ada is a reader of Guest: the master pane does not offer it, and a non-instance admin gets no + New tenant button.
		expect(rows(view, "data-tenant-item")).toEqual(["t-ada", "t-team"]);
		expect(view.shadowRoot!.querySelector("[data-new-tenant]")).toBeNull();
		expect(server.callsTo("/api/tenants/instance")).toEqual([]);

		// The selected tenant is one that Ada cannot manage.
		await app.store.selectTenant("t-guest");
		app.store.openTenants();
		const reopened = await findPanel(app);
		await vi.waitFor(() => expect(deepText(reopened)).toContain("You cannot manage the members of Guest"));
		await find(reopened, '[data-selected-tenant="t-ada"]');

		// Ada gives up the admin role of Team: the master pane stops offering it.
		server.tenant("t-team").members.find((member) => member.userId === BOB.id)!.role = "admin";
		await selectTenant(reopened, "t-team");
		await openTab(reopened, "members");
		await choose(reopened, `[data-member="${ADA.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(rows(reopened, "data-tenant-item")).toEqual(["t-ada"]));
	});

	it("lets a non-member instance admin view members and add or promote an admin on an active shared tenant with Remove hidden", async () => {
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
		await find(view, '[data-tenant-item="t-repair"]');
		await find(view, '[data-tenant-item="t-bob"]');

		// Selecting another user's personal tenant does not allow member management.
		await selectTenant(view, "t-bob");
		await openTab(view, "members");
		expect(deepText(view)).toContain("not available for another user's personal tenant");

		// Selecting an active shared tenant where the instance admin is not a member allows role-change and Add, but hides Remove.
		await selectTenant(view, "t-repair");
		await openTab(view, "members");
		await vi.waitFor(() => expect(rows(view, "data-member")).toEqual([BOB.id]));
		expect(view.shadowRoot!.querySelector("[data-detail-pane] [data-remove]")).toBeNull();

		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "admin");
		await vi.waitFor(() => expect(bodies("/api/tenants/members/role")).toEqual([{ tenant: "t-repair", userId: BOB.id, role: "admin" }]));

		await choose(view, "[data-add-member] [data-user-by]", "userId");
		await choose(view, "[data-add-member] [data-user-known]", CY.id);
		await choose(view, "[data-add-role]", "admin");
		await click(view, "[data-add-member] button[type=submit]");
		await find(view, `[data-member="${CY.id}"]`);
		expect(bodies("/api/tenants/members/add")).toEqual([{ tenant: "t-repair", member: { userId: CY.id }, role: "admin" }]);

		// Pending tab also hides Remove for non-member instance admins.
		await openTab(view, "pending");
		await find(view, '[data-preassignment="pre-existing"]');
		expect(view.shadowRoot!.querySelector('[data-preassignment="pre-existing"] [data-remove]')).toBeNull();
	});

	it("lets an instance admin create Shared tenants, register Dedicated tenant databases, archive and re-enable tenants", async () => {
		server.isInstanceAdmin = true;
		const { app, view } = await openPanel();
		const switcherNames = () => app.store.tenantOptions.get().map((tenant) => tenant.displayName);

		// Create a Shared tenant via + New tenant dialog.
		let dialog = await openNewTenantDialog(view);
		await type(dialog, "[name=slug]", "docs");
		await type(dialog, "[name=displayName]", "Docs");
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-docs"]');
		await vi.waitFor(() => expect(switcherNames()).toContain("Docs"));

		// Create another Shared tenant with a chosen first admin.
		dialog = await openNewTenantDialog(view);
		await type(dialog, "[name=slug]", "ops");
		await type(dialog, "[name=displayName]", "Ops");
		await choose(dialog, "[data-user-by]", "userId");
		await choose(dialog, "[data-user-known]", BOB.id);
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-ops"]');

		expect(bodies("/api/tenants/create")).toEqual([
			{ slug: "docs", displayName: "Docs" },
			{ slug: "ops", displayName: "Ops", firstAdmin: { userId: BOB.id } }
		]);

		// Register a Dedicated tenant database via + New tenant dialog.
		dialog = await openNewTenantDialog(view);
		await click(dialog, '[data-mode="dedicated"]');
		await find(dialog, "[data-dedicated-note]");
		await type(dialog, "[name=slug]", "enterprise");
		await type(dialog, "[name=displayName]", "Enterprise");
		await type(dialog, "[name=database]", "agent_logbook_ent");
		await click(dialog, "[data-dialog-submit]");
		await find(view, '[data-tenant-item="t-enterprise"]');
		expect((await find(view, "[data-feedback]")).textContent).toContain("Dedicated tenant registered.");
		expect((await find(view, '[data-tenant-item="t-enterprise"] [data-kind-badge]')).textContent?.trim()).toBe("Dedicated");
		expect(deepText(view)).toContain("agent_logbook_ent");
		expect(bodies("/api/tenants/register-dedicated")).toEqual([
			{ slug: "enterprise", displayName: "Enterprise", database: "agent_logbook_ent" }
		]);

		// The own personal tenant has no archive action.
		await selectTenant(view, "t-ada");
		await openTab(view, "overview");
		expect(view.shadowRoot!.querySelector("[data-archive]")).toBeNull();

		// Archiving the selected tenant moves the admin to the personal tenant and keeps the panel open.
		await selectTenant(view, "t-team");
		await openTab(view, "overview");
		await click(view, "[data-archive]");
		await click(view, "[data-confirm]");
		await vi.waitFor(() => expect(app.store.selectedTenant.get()).toBe("t-ada"));
		expect(app.store.activePage.get()).toBe("tenants");
		expect(switcherNames()).not.toContain("Team");

		const reopened = await findPanel(app);
		await click(reopened, '[data-status-filter="archived"]');
		await selectTenant(reopened, "t-team");
		await click(reopened, "[data-reenable]");
		await vi.waitFor(() => expect(switcherNames()).toContain("Team"));
		expect((await find(reopened, "[data-feedback]")).textContent).toContain("Tenant enabled again.");
		expect(bodies("/api/tenants/archive")).toEqual([{ tenant: "t-team" }]);
		expect(bodies("/api/tenants/reenable")).toEqual([{ tenant: "t-team" }]);
	});

	it("lets a tenant admin edit their own personal tenant display name and slug and updates the URL hash", async () => {
		server.isInstanceAdmin = false;
		window.history.replaceState({}, "", "/#tenant=ada");
		const { view } = await openPanel();
		await selectTenant(view, "t-ada");
		await openTab(view, "overview");

		await click(view, "[data-edit-tenant]");
		await type(view, '[name="editDisplayName"]', "Ada Home");
		await type(view, '[name="editSlug"]', "ada-home");
		await find(view, "[data-slug-change-note]");
		await click(view, "[data-save-tenant]");

		await vi.waitFor(() => expect((view.shadowRoot!.querySelector("[data-feedback]")?.textContent ?? "")).toContain("Tenant updated."));
		expect(bodies("/api/tenants/update")).toEqual([{ tenant: "t-ada", displayName: "Ada Home", slug: "ada-home" }]);
		expect(window.location.hash).toContain("tenant=ada-home");
	});

	it("defines responsive narrow-viewport collapse styles for the master-detail layout", async () => {
		const { view } = await openPanel();
		const styles = (view.constructor as typeof TenantsAccessView).styles.cssText;
		expect(styles).toContain("@media (max-width: 820px)");
		expect(styles).toContain("grid-template-columns: 1fr");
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

	it("resets busy on Dev user switch during an in-flight mutation and ignores stale completion", async () => {
		const app = await mountApp();
		const store = app.store;

		const view = document.createElement("agent-logbook-tenants-view") as TenantsAccessView;
		view.store = store;
		document.body.appendChild(view);
		await view.updateComplete;
		await find(view, "[data-master-pane]");
		await find(view, "[data-detail-pane]");

		await openTab(view, "members");
		await find(view, `[data-member="${BOB.id}"]`);

		const deferred: Array<() => void> = [];
		const originalSetMemberRole = store.tenantApi.setMemberRole.bind(store.tenantApi);
		vi.spyOn(store.tenantApi, "setMemberRole").mockImplementation(
			(tenant, userId, role) =>
				new Promise((resolve, reject) => {
					deferred.push(() => {
						void originalSetMemberRole(tenant, userId, role).then(resolve, reject);
					});
				})
		);

		// Start first mutation under the initial Dev user.
		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "writer");
		await vi.waitFor(() => expect(deferred).toHaveLength(1));
		expect(view.busy).toBe(true);

		// Switch Dev user while the first mutation is still in flight: busy resets and controls are enabled.
		store.activeDevUser.set("bob");
		await view.updateComplete;
		expect(view.busy).toBe(false);

		await openTab(view, "members");
		const roleSelect = await find<HTMLElement & { value: string; disabled?: boolean }>(view, `[data-member="${BOB.id}"] [data-member-role]`);
		expect(roleSelect.disabled).toBe(false);

		// Start a second mutation under the new Dev user while the first stale mutation is still in flight.
		await choose(view, `[data-member="${BOB.id}"] [data-member-role]`, "admin");
		await vi.waitFor(() => expect(deferred).toHaveLength(2));
		expect(view.busy).toBe(true);

		// Resolve the stale first mutation: it must not prematurely clear busy for the newer mutation.
		deferred[0]!();
		await new Promise((resolve) => setTimeout(resolve, 0));
		await view.updateComplete;
		expect(view.busy).toBe(true);

		// Resolve the newer second mutation: busy clears and controls remain enabled.
		deferred[1]!();
		await vi.waitFor(() => expect(view.busy).toBe(false));
		const finalRoleSelect = await find<HTMLElement & { value: string; disabled?: boolean }>(view, `[data-member="${BOB.id}"] [data-member-role]`);
		expect(finalRoleSelect.disabled).toBe(false);
	});
});
