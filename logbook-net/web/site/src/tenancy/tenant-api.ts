import type { components } from "@agent-logbook/core/api";

import { buildTenantHeaders } from "../services/tenant-storage.js";

type Schemas = components["schemas"];

export type AccessibleTenant = Schemas["AccessibleTenant"];
export type AccessibleTenants = Schemas["AccessibleTenantsResult"];
export type HostedTenant = Schemas["HostedTenantRecord"];
export type KnownUser = Schemas["KnownUserRecord"];
export type TenantMember = Schemas["TenantMemberRecord"];
export type TenantMembers = Schemas["TenantMembersResult"];
export type TenantMemberSelector = Schemas["TenantMemberSelector"];
export type TenantPreassignment = Schemas["TenantPreassignmentRecord"];

export type ApprovalStatus = "pending" | "approved" | "denied";
export type AccessRequestStatusFilter = "pending" | "denied";

export type AccessRequestRecord = {
	userId: string;
	subject: string;
	displayName: string | null;
	email: string | null;
	upn: string | null;
	approvalStatus: ApprovalStatus;
	requestNote: string | null;
	isInstanceAdmin: boolean;
};

export type ApproveUserResult = {
	user: AccessRequestRecord;
	personalTenant: HostedTenant;
	sharedTenant?: AccessibleTenant | null;
};

export const ACCESS_REQUEST_NOTE_MAX_LENGTH = 500;
export const TENANT_ROLES = ["reader", "writer", "admin"] as const;

export class TenantApiError extends Error {
	public constructor(
		message: string,
		status: number,
		options?: { code?: string; approvalStatus?: AccessRequestStatusFilter }
	) {
		super(message);
		this.status = status;
		this.code = options?.code;
		this.approvalStatus = options?.approvalStatus;
	}

	public readonly status: number;
	public readonly code: string | undefined;
	public readonly approvalStatus: AccessRequestStatusFilter | undefined;
}

/**
 * The tenant and membership routes of the hosted site. A read names the tenant to manage in <c>target</c>, and a write in the
 * body property <c>tenant</c>. The host authorizes that tenant. The header only names the tenant that carries the request.
 */
export class TenantApi {
	public constructor(getAccess: () => AccessibleTenants | null) {
		this.getAccess = getAccess;
	}

	protected readonly getAccess: () => AccessibleTenants | null;

	public listAccessible(tenant: string | null) {
		return this.request<AccessibleTenants>("/api/tenants", { headers: buildTenantHeaders(tenant) });
	}

	public listInstance() {
		return this.read<HostedTenant[]>("/api/tenants/instance");
	}

	public listUsers(target: string) {
		return this.read<KnownUser[]>(`/api/tenants/users?${new URLSearchParams({ target })}`, target);
	}

	public listMembers(target: string) {
		return this.read<TenantMembers>(`/api/tenants/members?${new URLSearchParams({ target })}`, target);
	}

	public create(slug: string, displayName: string, firstAdmin: TenantMemberSelector | null) {
		return this.write<HostedTenant>("create", { slug, displayName, ...(firstAdmin ? { firstAdmin } : {}) });
	}

	public registerDedicated(slug: string, displayName: string, database: string | null, firstAdmin: TenantMemberSelector | null) {
		return this.write<HostedTenant>("register-dedicated", {
			slug,
			displayName,
			...(database ? { database } : {}),
			...(firstAdmin ? { firstAdmin } : {})
		});
	}

	public setArchived(tenant: string, archived: boolean) {
		return this.write<HostedTenant>(archived ? "archive" : "reenable", { tenant });
	}

	public update(tenant: string, changes: { slug?: string; displayName?: string }) {
		return this.write<HostedTenant>("update", {
			tenant,
			...(changes.slug !== undefined ? { slug: changes.slug } : {}),
			...(changes.displayName !== undefined ? { displayName: changes.displayName } : {})
		});
	}

	public addMember(tenant: string, member: TenantMemberSelector, role: string) {
		return this.write<Schemas["AddTenantMemberResult"]>("members/add", { tenant, member, role });
	}

	public setMemberRole(tenant: string, userId: string, role: string) {
		return this.write<Schemas["TenantMemberRoleResult"]>("members/role", { tenant, userId, role });
	}

	public removeMember(tenant: string, userId: string) {
		return this.write<Schemas["TenantRemovalResult"]>("members/remove", { tenant, userId });
	}

	public removePreassignment(tenant: string, preassignmentId: string) {
		return this.write<Schemas["TenantRemovalResult"]>("preassignments/remove", { tenant, preassignmentId });
	}

	public getAccessRequest() {
		return this.request<AccessRequestRecord>("/api/access-request", {});
	}

	public updateAccessRequestNote(requestNote: string | null) {
		return this.request<AccessRequestRecord>("/api/access-request/note", {
			method: "POST",
			headers: { "content-type": "application/json" },
			body: JSON.stringify({ requestNote })
		});
	}

	public listAccessRequests(status?: AccessRequestStatusFilter) {
		const path = status
			? `/api/tenants/access-requests?${new URLSearchParams({ status })}`
			: "/api/tenants/access-requests";
		return this.read<AccessRequestRecord[]>(path);
	}

	public approveAccessRequest(userId: string, shared?: { tenant: string; role: string } | null) {
		return this.write<ApproveUserResult>("access-requests/approve", {
			userId,
			...(shared ? { tenant: shared.tenant, role: shared.role } : {})
		});
	}

	public denyAccessRequest(userId: string) {
		return this.write<AccessRequestRecord>("access-requests/deny", { userId });
	}

	/**
	 * The personal tenant, so a selected tenant whose database does not answer does not stop the management. When the
	 * personal tenant is archived, the first of the target and the other accessible tenants that answers.
	 */
	protected async carrier(target: string | null) {
		const access = this.getAccess();
		if (!access) return null;
		const accessible = access.tenants.map((tenant) => tenant.id);
		if (accessible.includes(access.personalTenantId)) return access.personalTenantId;
		for (const candidate of new Set([...accessible.filter((id) => id === target), ...accessible])) {
			if (await this.listAccessible(candidate).then(() => true, () => false)) return candidate;
		}
		return null;
	}

	protected async read<T>(path: string, target: string | null = null) {
		return this.request<T>(path, { headers: buildTenantHeaders(await this.carrier(target)) });
	}

	protected async write<T>(action: string, body: { tenant?: string; [key: string]: unknown }) {
		return this.request<T>(`/api/tenants/${action}`, {
			method: "POST",
			headers: buildTenantHeaders(await this.carrier(body.tenant ?? null), { "content-type": "application/json" }),
			body: JSON.stringify(body)
		});
	}

	protected async request<T>(path: string, init: RequestInit): Promise<T> {
		const response = await fetch(path, { ...init, cache: "no-store" });
		if (!response.ok) {
			const failure = await response.json().catch(() => null) as {
				error?: string;
				code?: string;
				approvalStatus?: string;
			} | null;
			const approvalStatus = parseApprovalStatus(failure?.approvalStatus, failure?.code);
			throw new TenantApiError(
				failure?.error ?? `The request failed with status ${response.status}.`,
				response.status,
				{ code: typeof failure?.code === "string" ? failure.code : undefined, approvalStatus }
			);
		}
		return await response.json() as T;
	}
}

function parseApprovalStatus(status: unknown, code: unknown): AccessRequestStatusFilter | undefined {
	if (status === "pending" || status === "denied") return status;
	if (code === "access_pending") return "pending";
	if (code === "access_denied") return "denied";
	return undefined;
}
