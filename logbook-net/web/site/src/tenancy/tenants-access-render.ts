import { html, nothing, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";

import {
	capitalize,
	filterMasterTenants,
	type MasterTenant,
	type TenantDisplayKind,
	type TenantStatusFilter
} from "./tenants-access-model.js";

export type MasterPaneProps = {
	all: MasterTenant[];
	targetId: string;
	statusFilter: TenantStatusFilter;
	tenantSearch: string;
	isInstanceAdmin: boolean;
	busy: boolean;
	instanceError: string | null;
	onOpenNewTenant: () => void;
	onStatusFilterClick: (event: Event) => void;
	onTenantSearchInput: (event: Event) => void;
	onSelectTenant: (event: Event) => void;
};

export type OverviewTabProps = {
	tenant: MasterTenant;
	isInstanceAdmin: boolean;
	busy: boolean;
	editing: boolean;
	editDisplayName: string;
	editSlug: string;
	onStartEdit: () => void;
	onCancelEdit: () => void;
	onEditDisplayNameInput: (event: Event) => void;
	onEditSlugInput: (event: Event) => void;
	onSaveEdit: (event: Event) => void;
	renderArchiveControl: (tenant: MasterTenant) => TemplateResult;
	onReenable: (event: Event) => void;
};

export function renderKindBadge(displayKind: TenantDisplayKind) {
	return html`
	<span
		class=${classMap({
			"access-pill": true,
			"kind-personal": displayKind === "Personal",
			"kind-shared": displayKind === "Shared",
			"kind-dedicated": displayKind === "Dedicated"
		})}
		data-kind-badge=${displayKind.toLowerCase()}
	>
		${displayKind}
	</span>
	`;
}

export function renderRoleBadge(role: string | null) {
	return when(
		role,
		() => html`
		<span
			class="access-pill"
			data-role-badge=${role!}
		>
			${capitalize(role!)}
		</span>
		`
	);
}

export function renderMasterPane(props: MasterPaneProps) {
	const {
		all,
		targetId,
		statusFilter,
		tenantSearch,
		isInstanceAdmin,
		busy,
		instanceError,
		onOpenNewTenant,
		onStatusFilterClick,
		onTenantSearchInput,
		onSelectTenant
	} = props;
	const activeCount = all.filter((tenant) => tenant.status === "active").length;
	const archivedCount = all.filter((tenant) => tenant.status === "archived").length;
	const visible = filterMasterTenants(all, statusFilter, tenantSearch);

	return html`
	<section
		aria-label="Tenants"
		class="access-card"
		data-master-pane
	>
		<div class="access-master-header">
			<h2>Tenants</h2>
			${when(isInstanceAdmin, () => html`
			<button
				class="access-button primary"
				data-new-tenant
				?disabled=${busy}
				type="button"
				@click=${onOpenNewTenant}
			>
				+ New tenant
			</button>
			`)}
		</div>
		<div
			aria-label="Tenant status filter"
			class="access-filter-bar"
			role="group"
		>
			<button
				aria-pressed=${String(statusFilter === "active")}
				class=${classMap({ "access-filter-button": true, active: statusFilter === "active" })}
				data-status-filter="active"
				type="button"
				@click=${onStatusFilterClick}
			>
				<span>Active</span>
				<span class="access-count">${activeCount}</span>
			</button>
			<button
				aria-pressed=${String(statusFilter === "archived")}
				class=${classMap({ "access-filter-button": true, active: statusFilter === "archived" })}
				data-status-filter="archived"
				type="button"
				@click=${onStatusFilterClick}
			>
				<span>Archived</span>
				<span class="access-count">${archivedCount}</span>
			</button>
		</div>
		<input
			aria-label="Search tenants"
			class="access-search"
			data-tenant-search
			placeholder="Search by name or slug"
			type="search"
			.value=${tenantSearch}
			@input=${onTenantSearchInput}
		>
		${when(instanceError, () => html`
		<p
			class="access-error"
			role="alert"
		>
			${instanceError}
		</p>
		`)}
		${when(
			visible.length > 0,
			() => html`
			<ul
				class="access-master-list"
				data-tenant-list
			>
				${repeat(visible, (tenant) => tenant.id, (tenant) => {
					const isSelected = tenant.id === targetId;
					return html`
					<li>
						<button
							aria-current=${isSelected ? "true" : nothing}
							class=${classMap({ "access-tenant-item": true, selected: isSelected })}
							data-tenant-item=${tenant.id}
							type="button"
							@click=${onSelectTenant}
						>
							<div class="access-tenant-top">
								<span class="access-name">${tenant.displayName}</span>
								${when(tenant.status === "archived", () => html`<span class="access-pill archived">Archived</span>`)}
							</div>
							<span class="access-tenant-slug">${tenant.slug}</span>
							<div class="access-badges">
								${renderKindBadge(tenant.displayKind)}
								${renderRoleBadge(tenant.role)}
							</div>
						</button>
					</li>
					`;
				})}
			</ul>
			`,
			() => html`
			<p
				class="access-note"
				data-empty-tenants
			>
				${when(
					tenantSearch.trim(),
					() => html`No tenants match "${tenantSearch.trim()}".`,
					() => html`No ${statusFilter} tenants.`
				)}
			</p>
			`
		)}
	</section>
	`;
}

export function renderOverviewTab(props: OverviewTabProps) {
	const {
		tenant,
		isInstanceAdmin,
		busy,
		editing,
		editDisplayName,
		editSlug,
		onStartEdit,
		onCancelEdit,
		onEditDisplayNameInput,
		onEditSlugInput,
		onSaveEdit,
		renderArchiveControl,
		onReenable
	} = props;
	const roleText = tenant.role ? capitalize(tenant.role) : "Not a member (instance admin)";
	const databaseText = tenant.dedicatedDatabase ?? "Shared data database";
	const trimmedDisplayName = editDisplayName.trim();
	const trimmedSlug = editSlug.trim();
	const slugChanged = trimmedSlug !== tenant.slug;
	const hasChanges = trimmedDisplayName !== tenant.displayName || slugChanged;
	const canSave = !busy && hasChanges && trimmedDisplayName.length > 0 && trimmedSlug.length > 0;

	return html`
	<div
		class="access-tab-panel"
		data-tab-panel="overview"
		role="tabpanel"
	>
		<section class="access-subsection">
			<div class="access-subsection-header">
				<h3>Tenant metadata</h3>
				${when(tenant.canEdit && !editing, () => html`
				<button
					class="access-button"
					data-edit-tenant
					?disabled=${busy}
					type="button"
					@click=${onStartEdit}
				>
					Edit
				</button>
				`)}
			</div>
			${when(
				editing,
				() => html`
				<form
					class="access-edit-form"
					data-edit-tenant-form
					@submit=${onSaveEdit}
				>
					<div class="access-edit-fields">
						<label class="access-field">
							<span class="access-field-label">Display name</span>
							<input
								aria-label="Display name"
								class="access-input"
								?disabled=${busy}
								name="editDisplayName"
								required
								type="text"
								.value=${editDisplayName}
								@input=${onEditDisplayNameInput}
							/>
						</label>
						<label class="access-field">
							<span class="access-field-label">Slug</span>
							<input
								aria-label="Slug"
								class="access-input"
								?disabled=${busy}
								name="editSlug"
								required
								type="text"
								.value=${editSlug}
								@input=${onEditSlugInput}
							/>
						</label>
					</div>
					${when(slugChanged, () => html`
					<p
						class="access-note"
						data-slug-change-note
					>
						Changing the slug updates tenant URLs. Update any saved links or CLI bindings that use the old slug.
					</p>
					`)}
					<div class="access-actions">
						<button
							class="access-button primary"
							data-save-tenant
							?disabled=${!canSave}
							type="submit"
						>
							Save
						</button>
						<button
							class="access-button"
							data-cancel-edit-tenant
							?disabled=${busy}
							type="button"
							@click=${onCancelEdit}
						>
							Cancel
						</button>
					</div>
				</form>
				`,
				() => html`
				<dl class="access-meta-grid">
					<div class="access-meta-item">
						<dt class="access-meta-term">Display name</dt>
						<dd class="access-meta-value">${tenant.displayName}</dd>
					</div>
					<div class="access-meta-item">
						<dt class="access-meta-term">Slug</dt>
						<dd class="access-meta-value">${tenant.slug}</dd>
					</div>
					<div class="access-meta-item">
						<dt class="access-meta-term">Kind</dt>
						<dd class="access-meta-value">${tenant.displayKind}</dd>
					</div>
					<div class="access-meta-item">
						<dt class="access-meta-term">Status</dt>
						<dd class="access-meta-value">${capitalize(tenant.status)}</dd>
					</div>
					<div class="access-meta-item">
						<dt class="access-meta-term">Database</dt>
						<dd class="access-meta-value">${databaseText}</dd>
					</div>
					<div class="access-meta-item">
						<dt class="access-meta-term">Your role</dt>
						<dd class="access-meta-value">${roleText}</dd>
					</div>
				</dl>
				`
			)}
		</section>
		${when(tenant.canArchive, () => html`
		<section
			class="access-subsection danger-zone"
			data-lifecycle-section
		>
			<h3>Archive tenant</h3>
			<p class="access-note">Archiving stops access to this tenant until it is enabled again. Its data stays.</p>
			<div class="access-actions">
				${renderArchiveControl(tenant)}
			</div>
		</section>
		`)}
		${when(tenant.canReenable, () => html`
		<section
			class="access-subsection"
			data-lifecycle-section
		>
			<h3>Enable tenant</h3>
			<p class="access-note">This tenant is archived. Enable it again to restore access and member management.</p>
			<div class="access-actions">
				<button
					class="access-button primary"
					data-id=${tenant.id}
					data-reenable
					?disabled=${busy}
					type="button"
					@click=${onReenable}
				>
					Enable again
				</button>
			</div>
		</section>
		`)}
		${when(tenant.isOwnPersonal && isInstanceAdmin, () => html`
		<section class="access-subsection">
			<h3>Lifecycle</h3>
			<p class="access-note">Your own personal tenant cannot be archived.</p>
		</section>
		`)}
	</div>
	`;
}
