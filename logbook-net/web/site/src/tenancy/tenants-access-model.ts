import { TENANT_ROLES, type AccessibleTenants, type HostedTenant, type TenantMember } from "./tenant-api.js";

export type Feedback = { kind: "success" | "error"; message: string };
export type TenantStatusFilter = "active" | "archived";
export type DetailTab = "overview" | "members" | "pending";
export type TenantDisplayKind = "Personal" | "Shared" | "Dedicated";

export type MasterTenant = {
	id: string;
	slug: string;
	displayName: string;
	kind: string;
	dedicatedDatabase: string | null;
	displayKind: TenantDisplayKind;
	status: TenantStatusFilter;
	role: string | null;
	isOwnPersonal: boolean;
	canEdit: boolean;
	canManageMembers: boolean;
	canRemove: boolean;
	canArchive: boolean;
	canReenable: boolean;
};

export const ROLE_OPTIONS = TENANT_ROLES.map((role) => ({
	value: role,
	label: `${role.charAt(0).toUpperCase()}${role.slice(1)}`
}));

export const messageOf = (error: unknown) => error instanceof Error ? error.message : String(error);

export const capitalize = (value: string) => value ? `${value.charAt(0).toUpperCase()}${value.slice(1)}` : value;

export function buildMasterTenants(access: AccessibleTenants | null, instanceTenants: HostedTenant[] | null): MasterTenant[] {
	if (!access) return [];
	const roleById = new Map(access.tenants.map((tenant) => [tenant.id, tenant.role]));
	if (access.isInstanceAdmin && instanceTenants) {
		return instanceTenants.map((tenant) => {
			const role = roleById.get(tenant.id) ?? null;
			const status: TenantStatusFilter = tenant.status === "archived" ? "archived" : "active";
			const displayKind: TenantDisplayKind = tenant.kind === "personal"
				? "Personal"
				: tenant.dedicatedDatabase
					? "Dedicated"
					: "Shared";
			const isOwnPersonal = tenant.id === access.personalTenantId;
			return {
				id: tenant.id,
				slug: tenant.slug,
				displayName: tenant.displayName,
				kind: tenant.kind,
				dedicatedDatabase: tenant.dedicatedDatabase ?? null,
				displayKind,
				status,
				role,
				isOwnPersonal,
				canEdit: true,
				canManageMembers: role === "admin" || (status === "active" && tenant.kind === "shared"),
				canRemove: role === "admin",
				canArchive: status === "active" && !isOwnPersonal,
				canReenable: status === "archived"
			};
		});
	}
	return access.tenants
		.filter((tenant) => tenant.role === "admin")
		.map((tenant) => {
			const isOwnPersonal = tenant.id === access.personalTenantId;
			return {
				id: tenant.id,
				slug: tenant.slug,
				displayName: tenant.displayName,
				kind: tenant.kind,
				dedicatedDatabase: null,
				displayKind: tenant.kind === "personal" ? "Personal" : "Shared",
				status: "active",
				role: tenant.role,
				isOwnPersonal,
				canEdit: true,
				canManageMembers: true,
				canRemove: true,
				canArchive: access.isInstanceAdmin && !isOwnPersonal,
				canReenable: false
			};
		});
}

export function filterMasterTenants(all: MasterTenant[], statusFilter: TenantStatusFilter, search: string): MasterTenant[] {
	const query = search.trim().toLowerCase();
	return all.filter((tenant) => {
		if (tenant.status !== statusFilter) return false;
		if (!query) return true;
		return tenant.displayName.toLowerCase().includes(query) || tenant.slug.toLowerCase().includes(query);
	});
}

export function filterTenantMembers(members: readonly TenantMember[], search: string): TenantMember[] {
	const query = search.trim().toLowerCase();
	if (!query) return [...members];
	return members.filter(({ user }) => {
		const haystack = [user.displayName, user.upn, user.email, user.objectId, user.id]
			.filter(Boolean)
			.join(" ")
			.toLowerCase();
		return haystack.includes(query);
	});
}
