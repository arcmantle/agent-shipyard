import { vi } from "vitest";

import { ACCESS_REQUEST_NOTE_MAX_LENGTH, type AccessRequestRecord } from "./tenant-api.js";
import { TENANT_HEADER_NAME } from "./tenant-header.js";

// An in-memory hosted site. It applies the router rule of the production host: a request that names no tenant uses the
// personal tenant, and a tenant that is archived or not a membership of the caller answers HTTP 403.

export type FakeUser = { id: string; objectId: string; displayName: string; email: string; upn: string };

export type FakeTenant = {
	id: string;
	slug: string;
	displayName: string;
	kind: "personal" | "shared";
	status: "active" | "archived";
	dedicatedDatabase?: string | null;
	members: Array<{ userId: string; role: string }>;
	preassignments: Array<{ id: string; emailOrUpn: string | null; objectId: string | null; role: string }>;
	/** The accent color of the active theme of the tenant. */
	accent?: string;
	backgroundImageUrl?: string;
};

export type FakeCall = { method: string; path: string; query: URLSearchParams; tenant: string | null; body: Record<string, unknown> | null };

export const ADA: FakeUser = { id: "u-ada", objectId: "0ada0000-0000-4000-8000-000000000001", displayName: "Ada", email: "ada@example.com", upn: "ada@example.com" };
export const BOB: FakeUser = { id: "u-bob", objectId: "0b0b0000-0000-4000-8000-000000000002", displayName: "Bob", email: "bob@example.com", upn: "bob@example.com" };
export const CY: FakeUser = { id: "u-cy", objectId: "0c1c0000-0000-4000-8000-000000000003", displayName: "Cy", email: "cy@example.com", upn: "cy@example.com" };

/** <paramref name="role"/> is the role of the signed-in user, Ada. Null when she is not a member. */
export function fakeTenant(id: string, displayName: string, role: string | null, options: Partial<FakeTenant> = {}): FakeTenant {
	return {
		id,
		slug: id.replace("t-", ""),
		displayName,
		kind: "shared",
		status: "active",
		members: role ? [{ userId: ADA.id, role }] : [],
		preassignments: [],
		...options
	};
}

export function createFakeHostedServer() {
	const server = {
		isInstanceAdmin: false,
		/** Approval status of the signed-in user, Ada. */
		approvalStatus: "approved" as "approved" | "pending" | "denied",
		/** Optional note stored on Ada's own access request. */
		selfRequestNote: null as string | null,
		/** Access requests visible to an instance admin. */
		accessRequests: [] as AccessRequestRecord[],
		/** The ID of a tenant whose database does not answer. */
		unavailable: null as string | null,
		users: [ADA, BOB, CY],
		tenants: [
			fakeTenant("t-ada", "Ada personal", "admin", { kind: "personal", accent: "#111111" }),
			fakeTenant("t-team", "Team", "writer", { accent: "#222222", backgroundImageUrl: "/api/themes/backgrounds/bg-team" })
		],
		calls: [] as FakeCall[],
		/** The project groups that a test creates, each in the tenant of the request. */
		groups: [] as Array<{ id: string; tenantId: string; name: string }>,
		callsTo(path: string) {
			return server.calls.filter((call) => call.path === path);
		},
		tenant(id: string) {
			return server.tenants.find((tenant) => tenant.id === id || tenant.slug === id)!;
		},
		fetch: vi.fn(async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
			const url = new URL(String(input), "http://localhost/");
			const call: FakeCall = {
				method: init?.method ?? "GET",
				path: url.pathname,
				query: url.searchParams,
				tenant: new Headers(init?.headers).get(TENANT_HEADER_NAME),
				body: typeof init?.body === "string" ? JSON.parse(init.body) as Record<string, unknown> : null
			};
			server.calls.push(call);
			return route(call);
		})
	};

	const roleIn = (tenant: FakeTenant | undefined) => tenant?.status === "active" ? tenant.members.find((member) => member.userId === ADA.id)?.role : undefined;
	const accessible = (tenant: FakeTenant) => ({ id: tenant.id, slug: tenant.slug, displayName: tenant.displayName, kind: tenant.kind, role: roleIn(tenant)! });
	const hosted = (tenant: FakeTenant) => ({
		id: tenant.id,
		slug: tenant.slug,
		displayName: tenant.displayName,
		kind: tenant.kind,
		status: tenant.status,
		dedicatedDatabase: tenant.dedicatedDatabase ?? null
	});
	const error = (status: number, message: string) => Response.json({ error: message }, { status });
	const user = (id: unknown) => server.users.find((candidate) => candidate.id === id)!;

	const selfAccessRequest = (): AccessRequestRecord => ({
		userId: ADA.id,
		subject: ADA.objectId,
		displayName: ADA.displayName,
		email: ADA.email,
		upn: ADA.upn,
		approvalStatus: server.approvalStatus,
		requestNote: server.selfRequestNote,
		isInstanceAdmin: server.isInstanceAdmin
	});

	function route(call: FakeCall): Response {
		if (call.path === "/api/access-request" && call.method === "GET") {
			return Response.json(selfAccessRequest());
		}
		if (call.path === "/api/access-request/note" && call.method === "POST") {
			if (server.approvalStatus !== "pending") {
				return error(422, "Only pending access requests can update a request note.");
			}
			const raw = call.body?.requestNote;
			const note = typeof raw === "string" && raw.trim().length > 0 ? raw.trim() : null;
			if (note && note.length > ACCESS_REQUEST_NOTE_MAX_LENGTH) {
				return error(422, `Request note must be at most ${ACCESS_REQUEST_NOTE_MAX_LENGTH} characters.`);
			}
			server.selfRequestNote = note;
			return Response.json(selfAccessRequest());
		}
		if (server.approvalStatus === "pending") {
			return Response.json(
				{
					error: "Your access request is pending approval by an instance admin.",
					code: "access_pending",
					approvalStatus: "pending"
				},
				{ status: 403 }
			);
		}
		if (server.approvalStatus === "denied") {
			return Response.json(
				{
					error: "Your access request was denied by an instance admin.",
					code: "access_denied",
					approvalStatus: "denied"
				},
				{ status: 403 }
			);
		}

		const personal = server.tenants.find((tenant) => tenant.kind === "personal")!;
		if (call.path === "/api/tenants" && call.method === "GET" && call.tenant === null) {
			return Response.json({
				tenants: server.tenants.filter(roleIn).map(accessible),
				currentTenantId: roleIn(personal) ? personal.id : "",
				personalTenantId: personal.id,
				userId: ADA.id,
				isInstanceAdmin: server.isInstanceAdmin
			});
		}
		const current = call.tenant === null ? personal : server.tenant(call.tenant);
		if (!current || !roleIn(current)) {
			return error(403, "The tenant does not exist, or you do not have access to it.");
		}

		if (current.id === server.unavailable) {
			return error(503, "The database of the tenant is not available.");
		}

		if (call.path === "/api/tenants") {
			return Response.json({
				tenants: server.tenants.filter(roleIn).map(accessible),
				currentTenantId: current.id,
				personalTenantId: personal.id,
				userId: ADA.id,
				isInstanceAdmin: server.isInstanceAdmin
			});
		}
		const theme = {
			id: `theme-${current.slug}`,
			name: `${current.displayName} theme`,
			slug: current.slug,
			baseMode: "dark",
			isSystem: false,
			isActive: true,
			tokens: current.accent ? { "--accent": current.accent } : {},
			backgroundMode: current.backgroundImageUrl ? "image" : "none",
			backgroundImageUrl: current.backgroundImageUrl ?? null
		};
		if (call.path === "/api/themes/active") {
			return Response.json(theme);
		}
		if (call.path === "/api/themes") {
			return Response.json(call.method === "GET" ? [theme] : theme);
		}
		if (call.path === "/api/themes/backgrounds" || call.path === "/api/themes/scripts") {
			return Response.json([]);
		}
		if (/^\/api\/themes\/theme-[^/]+(\/activate)?$/.test(call.path)) {
			return call.method === "DELETE" ? new Response(null, { status: 204 }) : Response.json(theme);
		}
		if (call.path === "/api/projects") {
			const project = { id: `PROJ-${current.slug}`, kind: "project", reference: `PROJ-${current.slug}`, title: `${current.displayName} project`, status: "active" };
			return Response.json({
				kind: "available",
				projects: [{ project, epicCount: 0, initiativeCount: 0, completedInitiativeCount: 0, groupId: `group-${current.slug}` }],
				groups: [{ id: `group-${current.slug}`, name: `${current.displayName} group`, projectIds: [project.id], sortOrder: 0, customIconHash: "hash" }]
			});
		}
		if (call.path === "/api/project-summary") {
			return Response.json({
				kind: "available",
				projectId: call.query.get("project"),
				initiatives: [],
				epics: [],
				shared: { context: { exists: false, key: "shared", scopeKind: "default", scopeLabel: "Shared", summary: "", title: "Shared Context" }, terms: [] },
				users: []
			});
		}
		if (call.path === "/api/project-groups/create") {
			const group = { id: `new-${server.groups.length + 1}`, tenantId: current.id, name: String(call.body?.name) };
			server.groups.push(group);
			return Response.json({ result: { id: group.id, name: group.name, projectIds: [], sortOrder: 0 } });
		}
		const icon = /^\/api\/project-groups\/([^/]+)\/icon$/.exec(call.path);
		if (icon) {
			const group = server.groups.find((candidate) => candidate.id === icon[1] && candidate.tenantId === current.id);
			return group ? Response.json({ result: { id: group.id, name: group.name, projectIds: [], sortOrder: 0 } }) : error(404, "The project group does not exist.");
		}
		if (call.path === "/api/tenants/instance") {
			return server.isInstanceAdmin ? Response.json(server.tenants.map(hosted)) : error(403, "This operation requires the instance admin role.");
		}
		if (call.path.startsWith("/api/tenants/")) {
			return manage(call, current, personal);
		}
		return Response.json({ kind: "unavailable" });
	}

	function manage(call: FakeCall, current: FakeTenant, personal: FakeTenant): Response {
		const body = call.body ?? {};
		const action = call.path.slice("/api/tenants/".length);
		if (action === "access-requests") {
			if (!server.isInstanceAdmin) {
				return error(403, "This operation requires the instance admin role.");
			}
			const status = call.query.get("status");
			const list = server.accessRequests.filter((request) =>
				status ? request.approvalStatus === status : request.approvalStatus === "pending" || request.approvalStatus === "denied"
			);
			return Response.json(list);
		}
		if (action === "access-requests/approve") {
			if (!server.isInstanceAdmin) {
				return error(403, "This operation requires the instance admin role.");
			}
			const request = server.accessRequests.find((candidate) => candidate.userId === body.userId);
			if (!request) {
				return error(422, `User '${body.userId}' does not exist.`);
			}
			const tenantName = typeof body.tenant === "string" && body.tenant.trim() ? body.tenant.trim() : null;
			const roleName = typeof body.role === "string" && body.role.trim() ? body.role.trim() : null;
			if ((tenantName === null) !== (roleName === null)) {
				return error(422, "Provide both a shared tenant and a role, or neither.");
			}
			let sharedTenant: FakeTenant | undefined;
			if (tenantName !== null) {
				sharedTenant = server.tenant(tenantName);
				if (!sharedTenant || sharedTenant.kind !== "shared" || sharedTenant.status !== "active") {
					return error(422, `Shared tenant '${tenantName}' is not available.`);
				}
				sharedTenant.members.push({ userId: request.userId, role: roleName! });
			}
			request.approvalStatus = "approved";
			const personalSlug = `personal-${request.userId}`;
			const personalTenant = fakeTenant(`t-${personalSlug}`, `${request.displayName ?? request.userId} personal`, null, {
				kind: "personal",
				slug: personalSlug,
				members: [{ userId: request.userId, role: "admin" }]
			});
			server.tenants.push(personalTenant);
			return Response.json({
				user: request,
				personalTenant: hosted(personalTenant),
				...(sharedTenant
					? {
						sharedTenant: {
							id: sharedTenant.id,
							slug: sharedTenant.slug,
							displayName: sharedTenant.displayName,
							kind: sharedTenant.kind,
							role: roleName!
						}
					}
					: {})
			});
		}
		if (action === "access-requests/deny") {
			if (!server.isInstanceAdmin) {
				return error(403, "This operation requires the instance admin role.");
			}
			const request = server.accessRequests.find((candidate) => candidate.userId === body.userId);
			if (!request) {
				return error(422, `User '${body.userId}' does not exist.`);
			}
			if (request.approvalStatus !== "pending") {
				return error(422, "Only pending access requests can be denied.");
			}
			request.approvalStatus = "denied";
			return Response.json(request);
		}
		if (action === "create" || action === "register-dedicated" || action === "archive" || action === "reenable") {
			if (!server.isInstanceAdmin) {
				return error(403, "This operation requires the instance admin role.");
			}
			if (action === "create" || action === "register-dedicated") {
				const slug = String(body.slug ?? "");
				const database = action === "register-dedicated"
					? (typeof body.database === "string" && body.database.trim() ? body.database.trim() : `agent_logbook_tenant_${slug.replace(/-/g, "_")}`)
					: null;
				const tenant = fakeTenant(`t-${slug}`, String(body.displayName), body.firstAdmin ? null : "admin", {
					dedicatedDatabase: database
				});
				if (server.tenant(tenant.slug)) {
					return error(422, `The slug '${tenant.slug}' is in use.`);
				}
				server.tenants.push(tenant);
				return Response.json(hosted(tenant));
			}
			const tenant = server.tenant(String(body.tenant));
			if (tenant === personal) {
				return error(422, "You cannot archive your own personal tenant.");
			}
			tenant.status = action === "archive" ? "archived" : "active";
			return Response.json(hosted(tenant));
		}

		if (action === "update") {
			const tenant = server.tenant(String(body.tenant));
			if (!tenant) {
				return error(422, `Tenant '${body.tenant}' does not exist.`);
			}
			if (!server.isInstanceAdmin && (tenant.status !== "active" || roleIn(tenant) !== "admin")) {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			if (typeof body.slug === "string") {
				const nextSlug = body.slug.trim();
				if (!/^[a-z0-9][a-z0-9-]{0,41}$/.test(nextSlug) || nextSlug === "default") {
					return error(422, `The tenant slug '${nextSlug}' is not valid.`);
				}
				const collision = server.tenants.find((candidate) => candidate.id !== tenant.id && candidate.slug === nextSlug);
				if (collision) {
					return error(422, `A tenant with the slug '${nextSlug}' already exists.`);
				}
				tenant.slug = nextSlug;
			}
			if (typeof body.displayName === "string") {
				const nextName = body.displayName.trim();
				if (!nextName) {
					return error(422, "A tenant needs a display name.");
				}
				tenant.displayName = nextName;
			}
			return Response.json(hosted(tenant));
		}

		const named = call.method === "GET" ? call.query.get("target") : body.tenant;
		const target = typeof named === "string" ? server.tenant(named) : current;
		if (action === "users") {
			if (server.isInstanceAdmin) {
				return Response.json(server.users);
			}
			if (roleIn(target) !== "admin") {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			if (target.kind !== "shared") {
				return error(403, "Listing known users requires the instance admin role or the admin role in a shared tenant.");
			}
			return Response.json(server.users);
		}
		const isTenantAdmin = roleIn(target) === "admin";
		const isInstanceRepair = server.isInstanceAdmin && target?.status === "active" && target.kind === "shared";
		if (action === "members") {
			if (!isTenantAdmin && !isInstanceRepair) {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			const tenantInfo = roleIn(target)
				? accessible(target)
				: { id: target.id, slug: target.slug, displayName: target.displayName, kind: target.kind, role: "admin" };
			return Response.json({
				tenant: tenantInfo,
				members: target.members.map((member) => ({ user: user(member.userId), role: member.role })),
				preassignments: target.preassignments
			});
		}
		if (action === "members/add") {
			if (!isTenantAdmin && !isInstanceRepair) {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			const selector = body.member as { userId?: string; emailOrUpn?: string; objectId?: string };
			const role = String(body.role);
			if (selector.userId) {
				target.members.push({ userId: selector.userId, role });
				return Response.json({ member: { user: user(selector.userId), role }, preassignment: null });
			}
			const preassignment = { id: `pre-${target.preassignments.length + 1}`, emailOrUpn: selector.emailOrUpn ?? null, objectId: selector.objectId ?? null, role };
			target.preassignments.push(preassignment);
			return Response.json({ member: null, preassignment });
		}
		if (action === "preassignments/remove") {
			if (!isTenantAdmin) {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			target.preassignments = target.preassignments.filter((preassignment) => preassignment.id !== body.preassignmentId);
			return Response.json({ removed: true });
		}

		if (action === "members/role") {
			if (!isTenantAdmin && !isInstanceRepair) {
				return error(403, "This operation requires the admin role in the tenant.");
			}
			const admins = target.members.filter((member) => member.role === "admin");
			if (admins.length === 1 && admins[0]!.userId === body.userId && body.role !== "admin") {
				return error(422, "A tenant needs at least one admin. Give another member the admin role first.");
			}
			target.members.find((member) => member.userId === body.userId)!.role = String(body.role);
			return Response.json({ tenantId: target.id, userId: body.userId, role: body.role });
		}
		if (!isTenantAdmin) {
			return error(403, "This operation requires the admin role in the tenant.");
		}
		const admins = target.members.filter((member) => member.role === "admin");
		if (admins.length === 1 && admins[0]!.userId === body.userId) {
			return error(422, "A tenant needs at least one admin. Give another member the admin role first.");
		}
		target.members = target.members.filter((member) => member.userId !== body.userId);
		return Response.json({ removed: true });
	}

	return server;
}
