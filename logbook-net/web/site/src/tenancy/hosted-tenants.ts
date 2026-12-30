import { TenantApiError, type AccessRequestStatusFilter, type AccessibleTenants, type TenantApi } from "./tenant-api.js";

export const NO_ACCESSIBLE_TENANTS_MESSAGE =
	"You have no active tenants, so the site cannot open. Ask an instance admin to enable a tenant or give you access.";

export type HostedTenantResolution =
	/** <c>rejected</c> is the requested tenant that the host refused, when an available active tenant replaced it. */
	| { kind: "resolved"; access: AccessibleTenants; rejected: string | null }
	/** The signed-in user is waiting for approval or was denied access. */
	| { kind: "approval"; status: AccessRequestStatusFilter; message: string }
	/** The user has no active accessible tenants. */
	| { kind: "blocked" }
	/** The host has no tenant management. */
	| { kind: "unmanaged" };

export function findAccessibleTenant(access: AccessibleTenants, tenant: string) {
	return access.tenants.find((candidate) => candidate.id === tenant || candidate.slug === tenant);
}

function isAccessibleTenants(value: unknown): value is AccessibleTenants {
	return Boolean(value && typeof value === "object" && Array.isArray((value as { tenants?: unknown }).tenants));
}

/**
 * Asks the host for the requested tenant and, when it refuses or its database does not answer, asks for the user's
 * active tenants without a tenant header. A requested tenant whose database does not answer (HTTP 503) stays selected
 * so the site opens and the user can switch away from it.
 */
export async function resolveHostedTenant(api: TenantApi, requested: string | null): Promise<HostedTenantResolution> {
	let refused = false;
	if (requested !== null) {
		try {
			const access = await api.listAccessible(requested);
			if (!isAccessibleTenants(access)) {
				return { kind: "unmanaged" };
			}
			return { kind: "resolved", access, rejected: null };
		} catch (error) {
			const approval = approvalOf(error);
			if (approval) {
				return { kind: "approval", status: approval.status, message: approval.message };
			}
			const status = statusOf(error);
			if (status !== 403 && status !== 404 && status !== 503) {
				throw error;
			}
			if (status === 404) {
				return { kind: "unmanaged" };
			}
			refused = status === 403;
		}
	}

	let access: AccessibleTenants;
	try {
		const candidate = await api.listAccessible(null);
		if (!isAccessibleTenants(candidate)) {
			return { kind: "unmanaged" };
		}
		access = candidate;
	} catch (error) {
		const approval = approvalOf(error);
		if (approval) {
			return { kind: "approval", status: approval.status, message: approval.message };
		}
		const status = statusOf(error);
		if (status === 404) {
			return { kind: "unmanaged" };
		}
		if (status === 403) {
			return { kind: "blocked" };
		}
		throw error;
	}

	if (access.tenants.length === 0) {
		return { kind: "blocked" };
	}

	if (requested !== null && !refused) {
		const known = findAccessibleTenant(access, requested);
		if (known) {
			return { kind: "resolved", access: { ...access, currentTenantId: known.id }, rejected: null };
		}
	}

	const fallback = (access.currentTenantId ? findAccessibleTenant(access, access.currentTenantId)?.id : undefined)
		?? access.tenants[0]!.id;
	return { kind: "resolved", access: { ...access, currentTenantId: fallback }, rejected: requested };
}

function statusOf(error: unknown) {
	return error instanceof TenantApiError ? error.status : null;
}

function approvalOf(error: unknown): { status: AccessRequestStatusFilter; message: string } | null {
	if (!(error instanceof TenantApiError) || error.status !== 403 || !error.approvalStatus) {
		return null;
	}
	return { status: error.approvalStatus, message: error.message };
}
