import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, html } from "lit";
import { choose } from "lit/directives/choose.js";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";

import "../components/theme-studio/popover.js";
import type { LogbookSelect } from "../components/theme-studio/popover.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import "./access-requests-panel.js";
import "./new-tenant-dialog.js";
import type { NewTenantSubmitDetail } from "./new-tenant-dialog.js";
import "./tenant-user-picker.js";
import type { HostedTenant, KnownUser, TenantMember, TenantMembers, TenantPreassignment } from "./tenant-api.js";
import { selectorOfChoice, userName, type TenantUserChoice } from "./tenant-user-picker.js";
import {
	ROLE_OPTIONS,
	buildMasterTenants,
	capitalize,
	filterTenantMembers,
	messageOf,
	type DetailTab,
	type Feedback,
	type MasterTenant,
	type TenantStatusFilter
} from "./tenants-access-model.js";
import { renderKindBadge, renderMasterPane, renderOverviewTab, renderRoleBadge } from "./tenants-access-render.js";
import { tenantsAccessStyles } from "./tenants-access-styles.js";

type RunOutcome<T> =
	| { ok: true; stale: false; value: T }
	| { ok: false; stale: boolean; error: string };

/**
 * The Tenants / Access panel. Uses a contained master-detail layout: left master tenant list with Active/Archived
 * filtering, search, kind/role badges, and a + New tenant dialog for instance admins; right tabbed detail card
 * with Overview, Members, and Pending tabs. The host authorizes every action again.
 */
export class TenantsAccessView extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		targetId: { state: true },
		statusFilter: { state: true },
		tenantSearch: { state: true },
		activeTab: { state: true },
		memberSearch: { state: true },
		members: { state: true },
		membersError: { state: true },
		users: { state: true },
		knownUsersAllowed: { state: true },
		addChoice: { state: true },
		addRole: { state: true },
		instanceTenants: { state: true },
		instanceUsers: { state: true },
		instanceError: { state: true },
		newTenantOpen: { state: true },
		newTenantError: { state: true },
		editingTenantId: { state: true },
		editDisplayName: { state: true },
		editSlug: { state: true },
		confirming: { state: true },
		busy: { state: true },
		feedback: { state: true }
	};

	constructor() {
		super();
		this.targetId = "";
		this.statusFilter = "active";
		this.tenantSearch = "";
		this.activeTab = "overview";
		this.memberSearch = "";
		this.members = null;
		this.membersError = null;
		this.users = [];
		this.knownUsersAllowed = true;
		this.addChoice = { by: "userId", value: "" };
		this.addRole = "reader";
		this.instanceTenants = null;
		this.instanceUsers = [];
		this.instanceError = null;
		this.newTenantOpen = false;
		this.newTenantError = null;
		this.editingTenantId = null;
		this.editDisplayName = "";
		this.editSlug = "";
		this.confirming = null;
		this.busy = false;
		this.feedback = null;
	}

	declare store: AgentLogbookStore;
	declare targetId: string;
	declare statusFilter: TenantStatusFilter;
	declare tenantSearch: string;
	declare activeTab: DetailTab;
	declare memberSearch: string;
	declare members: TenantMembers | null;
	declare membersError: string | null;
	declare users: KnownUser[];
	declare knownUsersAllowed: boolean;
	declare addChoice: TenantUserChoice;
	declare addRole: string;
	declare instanceTenants: HostedTenant[] | null;
	declare instanceUsers: KnownUser[];
	declare instanceError: string | null;
	declare newTenantOpen: boolean;
	declare newTenantError: string | null;
	declare editingTenantId: string | null;
	declare editDisplayName: string;
	declare editSlug: string;
	declare confirming: string | null;
	declare busy: boolean;
	declare feedback: Feedback | null;

	protected seenDevUser: string | null | undefined = undefined;
	protected seenTenant: string | null = null;
	protected shownTarget = "";
	protected loadedTarget = "";
	protected memberLoad = 0;
	protected instanceLoad = 0;
	protected mutationRun = 0;
	protected instanceRequested = false;

	protected resetInstanceState() {
		this.instanceLoad += 1;
		this.instanceTenants = null;
		this.instanceUsers = [];
		this.instanceError = null;
		this.instanceRequested = false;
		this.newTenantOpen = false;
		this.newTenantError = null;
	}

	protected override willUpdate() {
		const devUser = this.store.activeDevUser.get();
		const selected = this.store.selectedTenant.get();
		if (this.seenDevUser === undefined) {
			this.seenDevUser = devUser;
		} else if (devUser !== this.seenDevUser) {
			this.seenDevUser = devUser;
			this.seenTenant = selected;
			this.targetId = "";
			this.shownTarget = "";
			this.loadedTarget = "";
			this.statusFilter = "active";
			this.tenantSearch = "";
			this.activeTab = "overview";
			this.memberSearch = "";
			this.memberLoad += 1;
			this.mutationRun += 1;
			this.busy = false;
			this.members = null;
			this.membersError = null;
			this.users = [];
			this.editingTenantId = null;
			this.confirming = null;
			this.feedback = null;
			this.resetInstanceState();
		}
		if (!this.store.accessibleTenants.get()?.isInstanceAdmin && (this.instanceRequested || this.instanceTenants !== null || this.instanceUsers.length > 0)) {
			this.resetInstanceState();
		}
		const all = this.masterTenants();
		const inStatus = all.filter((tenant) => tenant.status === this.statusFilter);
		if (selected !== this.seenTenant) {
			this.seenTenant = selected;
			this.targetId = "";
		}
		const currentTarget = all.find((tenant) => tenant.id === this.targetId);
		if (!currentTarget || currentTarget.status !== this.statusFilter) {
			this.targetId = inStatus.find((tenant) => tenant.id === selected)?.id ?? inStatus[0]?.id ?? "";
		}
		if (this.targetId !== this.shownTarget) {
			this.shownTarget = this.targetId;
			this.loadedTarget = "";
			this.memberLoad += 1;
			this.members = null;
			this.membersError = null;
			this.users = [];
			this.memberSearch = "";
			this.knownUsersAllowed = this.canListKnownUsers(this.targetId);
			this.addChoice = { by: this.knownUsersAllowed ? "userId" : "emailOrUpn", value: "" };
			this.addRole = "reader";
			this.confirming = null;
			const target = all.find((tenant) => tenant.id === this.targetId);
			if (target && !target.canManageMembers && this.activeTab !== "overview") {
				this.activeTab = "overview";
			}
		}
	}

	protected override updated() {
		const target = this.selectedMasterTenant();
		if (this.targetId !== this.loadedTarget) {
			this.loadedTarget = this.targetId;
			if (target?.canManageMembers) {
				void this.loadMembers();
			}
		}
		if (!this.instanceRequested && this.store.accessibleTenants.get()?.isInstanceAdmin) {
			this.instanceRequested = true;
			void this.loadInstance();
		}
	}

	protected masterTenants(): MasterTenant[] {
		return buildMasterTenants(this.store.accessibleTenants.get(), this.instanceTenants);
	}

	protected selectedMasterTenant(): MasterTenant | null {
		return this.masterTenants().find((tenant) => tenant.id === this.targetId) ?? null;
	}

	protected canListKnownUsers(targetId = this.targetId): boolean {
		const access = this.store.accessibleTenants.get();
		if (access?.isInstanceAdmin) return true;
		return this.masterTenants().find((tenant) => tenant.id === targetId)?.kind === "shared";
	}

	protected isPersonalTenantOwner(tenant: MasterTenant, member: TenantMember): boolean {
		const access = this.store.accessibleTenants.get();
		return Boolean(access && tenant.kind === "personal" && tenant.id === access.personalTenantId && member.user.id === access.userId);
	}

	protected async loadMembers() {
		const target = this.targetId;
		if (!target) return;
		const load = ++this.memberLoad;
		const devUser = this.store.activeDevUser.get();
		const isStale = () => load !== this.memberLoad || target !== this.targetId || devUser !== this.store.activeDevUser.get();
		const allowUsers = this.canListKnownUsers(target);
		try {
			const membersPromise = this.store.tenantApi.listMembers(target);
			const usersPromise = allowUsers
				? this.store.tenantApi.listUsers(target).then(
					(users) => ({ allowed: true as const, users }),
					() => ({ allowed: false as const, users: [] as KnownUser[] })
				)
				: Promise.resolve({ allowed: false as const, users: [] as KnownUser[] });
			const [members, usersResult] = await Promise.all([membersPromise, usersPromise]);
			if (isStale()) return;
			this.members = members;
			this.users = usersResult.users;
			this.knownUsersAllowed = usersResult.allowed;
			if (!usersResult.allowed && this.addChoice.by === "userId") {
				this.addChoice = { by: "emailOrUpn", value: "" };
			}
			this.membersError = null;
		} catch (error) {
			if (isStale()) return;
			this.members = null;
			this.membersError = messageOf(error);
			await this.store.refreshTenants();
		}
	}

	protected async loadInstance() {
		const access = this.store.accessibleTenants.get();
		if (!access?.isInstanceAdmin) return;
		const load = ++this.instanceLoad;
		const devUser = this.store.activeDevUser.get();
		const isStale = () => load !== this.instanceLoad || devUser !== this.store.activeDevUser.get();
		try {
			const tenants = await this.store.tenantApi.listInstance();
			if (isStale()) return;
			this.instanceTenants = tenants;
			this.instanceError = null;
		} catch (error) {
			if (isStale()) return;
			this.instanceError = messageOf(error);
		}
		// The known users are the choices for the first admin. The read needs the admin role in one tenant: the personal tenant
		// gives it, and any other managed one serves when the personal tenant is archived.
		const manageable = this.masterTenants().filter((tenant) => tenant.canManageMembers);
		const source = manageable.find((tenant) => tenant.id === access.personalTenantId) ?? manageable[0];
		const users = source ? await this.store.tenantApi.listUsers(source.id).catch(() => []) : [];
		if (isStale()) return;
		this.instanceUsers = users;
	}

	/** Runs one change, then reads the stored state again, so the panel also shows the result of a refused change. */
	protected async run<T>(change: () => Promise<T>, done: string): Promise<RunOutcome<T>> {
		if (this.busy) return { ok: false, stale: false, error: "Another operation is in progress." };
		const runId = ++this.mutationRun;
		const devUser = this.store.activeDevUser.get();
		const isStale = () => runId !== this.mutationRun || devUser !== this.store.activeDevUser.get();
		this.busy = true;
		this.confirming = null;
		this.feedback = null;
		try {
			let outcome: RunOutcome<T>;
			try {
				const value = await change();
				if (isStale()) return { ok: false, stale: true, error: "" };
				outcome = { ok: true, stale: false, value };
				this.feedback = { kind: "success", message: done };
			} catch (error) {
				if (isStale()) return { ok: false, stale: true, error: "" };
				const message = messageOf(error);
				outcome = { ok: false, stale: false, error: message };
				this.feedback = { kind: "error", message };
			}
			try {
				await this.store.refreshTenants();
				if (isStale()) return { ok: false, stale: true, error: "" };
				// A lost tenant closes this panel. The panel that replaces it reads for itself.
				if (this.isConnected) {
					await this.loadInstance();
					if (isStale()) return { ok: false, stale: true, error: "" };
					const selected = this.selectedMasterTenant();
					if (selected?.canManageMembers) {
						await this.loadMembers();
					}
				}
			} catch (error) {
				if (!isStale()) {
					this.feedback = { kind: "error", message: messageOf(error) };
				}
			}
			return isStale() ? { ok: false, stale: true, error: "" } : outcome;
		} finally {
			if (runId === this.mutationRun) {
				this.busy = false;
			}
		}
	}

	protected onStatusFilterClick = (event: Event) => {
		const status = (event.currentTarget as HTMLElement).dataset.statusFilter as TenantStatusFilter | undefined;
		if (status === "active" || status === "archived") {
			this.statusFilter = status;
			this.feedback = null;
		}
	};

	protected onTenantSearchInput = (event: Event) => {
		this.tenantSearch = (event.currentTarget as HTMLInputElement).value;
	};

	protected onSelectTenant = (event: Event) => {
		const id = (event.currentTarget as HTMLElement).dataset.tenantItem;
		if (id) {
			this.targetId = id;
			this.editingTenantId = null;
			this.feedback = null;
		}
	};

	protected onStartEdit = () => {
		const tenant = this.selectedMasterTenant();
		if (!tenant || !tenant.canEdit) return;
		this.editingTenantId = tenant.id;
		this.editDisplayName = tenant.displayName;
		this.editSlug = tenant.slug;
		this.feedback = null;
	};

	protected onCancelEdit = () => {
		this.editingTenantId = null;
		this.editDisplayName = "";
		this.editSlug = "";
	};

	protected onEditDisplayNameInput = (event: Event) => {
		this.editDisplayName = (event.currentTarget as HTMLInputElement).value;
	};

	protected onEditSlugInput = (event: Event) => {
		this.editSlug = (event.currentTarget as HTMLInputElement).value;
	};

	protected onSaveEdit = async (event: Event) => {
		event.preventDefault();
		const tenant = this.selectedMasterTenant();
		if (!tenant || this.editingTenantId !== tenant.id) return;
		const displayName = this.editDisplayName.trim();
		const slug = this.editSlug.trim();
		if (!displayName || !slug) return;
		const changes: { slug?: string; displayName?: string } = {};
		if (displayName !== tenant.displayName) changes.displayName = displayName;
		if (slug !== tenant.slug) changes.slug = slug;
		if (!changes.displayName && !changes.slug) {
			this.editingTenantId = null;
			return;
		}
		const result = await this.run(() => this.store.tenantApi.update(tenant.id, changes), "Tenant updated.");
		if (result.stale) return;
		if (result.ok) {
			this.editingTenantId = null;
		}
	};

	protected onTabClick = (event: Event) => {
		const tab = (event.currentTarget as HTMLElement).dataset.tab as DetailTab | undefined;
		if (tab === "overview" || tab === "members" || tab === "pending") {
			this.activeTab = tab;
			this.feedback = null;
		}
	};

	protected onMemberSearchInput = (event: Event) => {
		this.memberSearch = (event.currentTarget as HTMLInputElement).value;
	};

	protected onOpenNewTenant = () => {
		this.newTenantError = null;
		this.newTenantOpen = true;
	};

	protected onCloseNewTenant = () => {
		this.newTenantOpen = false;
		this.newTenantError = null;
	};

	protected onNewTenantSubmit = async (event: CustomEvent<NewTenantSubmitDetail>) => {
		const { mode, slug, displayName, database, firstAdmin } = event.detail;
		this.newTenantError = null;
		const request = mode === "dedicated"
			? () => this.store.tenantApi.registerDedicated(slug, displayName, database, firstAdmin)
			: () => this.store.tenantApi.create(slug, displayName, firstAdmin);
		const message = mode === "dedicated" ? "Dedicated tenant registered." : "Tenant created.";
		const result = await this.run(request, message);
		if (result.stale) return;
		if (result.ok) {
			this.newTenantOpen = false;
			this.newTenantError = null;
			this.statusFilter = "active";
			this.targetId = result.value.id;
		} else {
			this.newTenantError = result.error;
		}
	};

	protected onAddChoice = (event: CustomEvent<TenantUserChoice>) => {
		this.addChoice = event.detail;
	};

	protected onAddRoleChange = (event: Event) => {
		this.addRole = (event.currentTarget as LogbookSelect).value;
	};

	protected onAddMember = async (event: Event) => {
		event.preventDefault();
		const target = this.targetId;
		const selector = selectorOfChoice(this.addChoice);
		if (!selector || !target) return;
		const result = await this.run(() => this.store.tenantApi.addMember(target, selector, this.addRole), "Access added.");
		if (result.stale) return;
		if (result.ok) {
			this.addChoice = { by: this.addChoice.by, value: "" };
			// The next user starts with the least access again.
			this.addRole = "reader";
		}
	};

	protected onMemberRoleChange = (event: Event) => {
		const select = event.currentTarget as LogbookSelect;
		const target = this.targetId;
		void this.run(() => this.store.tenantApi.setMemberRole(target, select.dataset.userId!, select.value), "Role changed.");
	};

	protected onAskConfirm = (event: Event) => {
		this.confirming = (event.currentTarget as HTMLElement).dataset.key!;
	};

	protected onCancelConfirm = () => {
		this.confirming = null;
	};

	protected onRemoveMember = (event: Event) => {
		const userId = (event.currentTarget as HTMLElement).dataset.id!;
		const target = this.targetId;
		void this.run(() => this.store.tenantApi.removeMember(target, userId), "Member removed.");
	};

	protected onRemovePreassignment = (event: Event) => {
		const preassignmentId = (event.currentTarget as HTMLElement).dataset.id!;
		const target = this.targetId;
		void this.run(() => this.store.tenantApi.removePreassignment(target, preassignmentId), "Pre-assignment removed.");
	};

	protected onArchive = (event: Event) => {
		const tenant = (event.currentTarget as HTMLElement).dataset.id!;
		void this.run(() => this.store.tenantApi.setArchived(tenant, true), "Tenant archived. Its data stays.");
	};

	protected onReenable = async (event: Event) => {
		const tenant = (event.currentTarget as HTMLElement).dataset.id!;
		const result = await this.run(() => this.store.tenantApi.setArchived(tenant, false), "Tenant enabled again.");
		if (result.stale) return;
		if (result.ok) {
			this.statusFilter = "active";
			this.targetId = tenant;
		}
	};

	/** A destructive action asks for a second click. */
	protected renderConfirmable(key: string, id: string, label: string, attribute: "remove" | "archive", action: (event: Event) => void) {
		return when(
			this.confirming === key,
			() => html`
			<button
				class="access-button danger"
				data-confirm
				data-id=${id}
				?disabled=${this.busy}
				type="button"
				@click=${action}
			>
				Confirm ${label.toLowerCase()}
			</button>
			<button
				class="access-button"
				data-cancel
				type="button"
				@click=${this.onCancelConfirm}
			>
				Cancel
			</button>
			`,
			() => html`
			<button
				class="access-button"
				?data-archive=${attribute === "archive"}
				data-key=${key}
				?data-remove=${attribute === "remove"}
				?disabled=${this.busy}
				type="button"
				@click=${this.onAskConfirm}
			>
				${label}
			</button>
			`
		);
	}

	protected renderArchiveControl = (tenant: MasterTenant) =>
		this.renderConfirmable(`tenant:${tenant.id}`, tenant.id, "Archive", "archive", this.onArchive);

	protected renderMember(tenant: MasterTenant, member: TenantMember) {
		const { user } = member;
		const isPersonalOwner = this.isPersonalTenantOwner(tenant, member);

		return html`
		<li
			class="access-row"
			data-member=${user.id}
		>
			<div class="access-identity">
				<span class="access-name">${userName(user)}</span>
				<span class="access-detail">${user.upn ?? user.email ?? user.objectId}</span>
			</div>
			${when(
				isPersonalOwner,
				() => html`
				<span
					class="access-pill owner"
					data-owner-badge
				>
					Owner · Admin
				</span>
				`,
				() => html`
				<logbook-select
					class="access-select"
					data-member-role
					data-user-id=${user.id}
					?disabled=${this.busy}
					label=${`Role of ${userName(user)}`}
					.options=${ROLE_OPTIONS}
					.value=${live(member.role)}
					@change=${this.onMemberRoleChange}
				></logbook-select>
				${when(tenant.canRemove, () => this.renderConfirmable(`member:${user.id}`, user.id, "Remove", "remove", this.onRemoveMember))}
				`
			)}
		</li>
		`;
	}

	protected renderMembersTab(tenant: MasterTenant) {
		if (!tenant.canManageMembers) {
			return html`
			<div
				class="access-tab-panel"
				data-tab-panel="members"
				role="tabpanel"
			>
				<p class="access-note">
					${when(
						tenant.status === "archived",
						() => html`Enable this tenant in the Overview tab to manage its members.`,
						() => html`Member management is not available for another user's personal tenant.`
					)}
				</p>
			</div>
			`;
		}

		const memberIds = new Set(this.members?.members.map((member) => member.user.id));
		const visibleMembers = filterTenantMembers(this.members?.members ?? [], this.memberSearch);

		return html`
		<div
			class="access-tab-panel"
			data-tab-panel="members"
			role="tabpanel"
		>
			${when(this.membersError, () => html`
			<p
				class="access-error"
				role="alert"
			>
				${this.membersError}
			</p>
			`)}
			${when(
				this.members,
				() => html`
				<section class="access-subsection">
					<input
						aria-label="Search members"
						class="access-search"
						data-member-search
						placeholder="Search members by name, email, or ID"
						type="search"
						.value=${this.memberSearch}
						@input=${this.onMemberSearchInput}
					>
					${when(
						visibleMembers.length > 0,
						() => html`
						<ul class="access-list">
							${repeat(visibleMembers, (member) => member.user.id, (member) => this.renderMember(tenant, member))}
						</ul>
						`,
						() => html`
						<p
							class="access-note"
							data-empty-members
						>
							No matching members.
						</p>
						`
					)}
				</section>
				<section
					class="access-subsection"
					data-add-member-section
				>
					<h3>+ Add member</h3>
					<form
						class="access-form"
						data-add-member
						@submit=${this.onAddMember}
					>
						<agent-logbook-tenant-user-picker
							.allowKnownUsers=${this.knownUsersAllowed}
							.choice=${this.addChoice}
							?disabled=${this.busy}
							.users=${this.users.filter((user) => !memberIds.has(user.id))}
							@tenant-user-choice=${this.onAddChoice}
						></agent-logbook-tenant-user-picker>
						<logbook-select
							class="access-select"
							data-add-role
							?disabled=${this.busy}
							label="Role"
							.options=${ROLE_OPTIONS}
							.value=${live(this.addRole)}
							@change=${this.onAddRoleChange}
						></logbook-select>
						<button
							class="access-button primary"
							?disabled=${this.busy || selectorOfChoice(this.addChoice) === null}
							type="submit"
						>
							Add
						</button>
					</form>
				</section>
				`,
				() => when(!this.membersError, () => html`<p class="access-note">Loading members…</p>`)
			)}
		</div>
		`;
	}

	protected renderPreassignment(tenant: MasterTenant, preassignment: TenantPreassignment) {
		return html`
		<li
			class="access-row"
			data-preassignment=${preassignment.id}
		>
			<div class="access-identity">
				<span class="access-name">${preassignment.emailOrUpn ?? preassignment.objectId}</span>
				<span class="access-detail">Waits for the first sign-in</span>
			</div>
			<span class="access-pill">${capitalize(preassignment.role)}</span>
			${when(tenant.canRemove, () => this.renderConfirmable(`preassignment:${preassignment.id}`, preassignment.id, "Remove", "remove", this.onRemovePreassignment))}
		</li>
		`;
	}

	protected renderPendingTab(tenant: MasterTenant) {
		if (!tenant.canManageMembers) {
			return html`
			<div
				class="access-tab-panel"
				data-tab-panel="pending"
				role="tabpanel"
			>
				<p class="access-note">
					${when(
						tenant.status === "archived",
						() => html`Enable this tenant in the Overview tab to manage pending pre-assignments.`,
						() => html`Pending pre-assignments are not available for another user's personal tenant.`
					)}
				</p>
			</div>
			`;
		}

		return html`
		<div
			class="access-tab-panel"
			data-tab-panel="pending"
			role="tabpanel"
		>
			${when(this.membersError, () => html`
			<p
				class="access-error"
				role="alert"
			>
				${this.membersError}
			</p>
			`)}
			${when(
				this.members,
				() => html`
				<section class="access-subsection">
					<h3>Pending pre-assignments</h3>
					${when(
						this.members!.preassignments.length > 0,
						() => html`
						<ul class="access-list">
							${repeat(this.members!.preassignments, (preassignment) => preassignment.id, (preassignment) => this.renderPreassignment(tenant, preassignment))}
						</ul>
						`,
						() => html`<p class="access-note">No pending pre-assignments.</p>`
					)}
				</section>
				`,
				() => when(!this.membersError, () => html`<p class="access-note">Loading pending pre-assignments…</p>`)
			)}
		</div>
		`;
	}

	protected renderDetailPane(isInstanceAdmin: boolean) {
		const tenant = this.selectedMasterTenant();
		if (!tenant) {
			return html`
			<section
				aria-label="Tenant details"
				class="access-card"
				data-detail-pane
			>
				<p class="access-note">Select a tenant to view its details.</p>
			</section>
			`;
		}

		const pendingCount = this.members?.preassignments.length ?? 0;

		return html`
		<section
			aria-label="Tenant details"
			class="access-card"
			data-detail-pane
			data-selected-tenant=${tenant.id}
		>
			<div class="access-detail-header">
				<div class="access-detail-title">
					<h2>${tenant.displayName}</h2>
					<span class="access-tenant-slug">${tenant.slug}</span>
				</div>
				<div class="access-badges">
					${renderKindBadge(tenant.displayKind)}
					${renderRoleBadge(tenant.role)}
					${when(tenant.status === "archived", () => html`<span class="access-pill archived">Archived</span>`)}
				</div>
			</div>
			<div
				aria-label="Tenant sections"
				class="access-tabs"
				role="tablist"
			>
				<button
					aria-selected=${String(this.activeTab === "overview")}
					class=${classMap({ "access-tab": true, active: this.activeTab === "overview" })}
					data-tab="overview"
					role="tab"
					type="button"
					@click=${this.onTabClick}
				>
					Overview
				</button>
				<button
					aria-selected=${String(this.activeTab === "members")}
					class=${classMap({ "access-tab": true, active: this.activeTab === "members" })}
					data-tab="members"
					role="tab"
					type="button"
					@click=${this.onTabClick}
				>
					<span>Members</span>
					${when(tenant.canManageMembers && this.members, () => html`
						<span
							class="access-count"
							data-members-count
						>
							${this.members!.members.length}
						</span>
					`)}
				</button>
				<button
					aria-selected=${String(this.activeTab === "pending")}
					class=${classMap({ "access-tab": true, active: this.activeTab === "pending" })}
					data-tab="pending"
					role="tab"
					type="button"
					@click=${this.onTabClick}
				>
					<span>Pending</span>
					${when(tenant.canManageMembers, () => html`
						<span
							class=${classMap({ "access-count": true, attention: pendingCount > 0 })}
							data-pending-count
						>
							${pendingCount}
						</span>
					`)}
				</button>
			</div>
			${choose(this.activeTab, [
				["overview", () => renderOverviewTab({
					tenant,
					isInstanceAdmin,
					busy: this.busy,
					editing: this.editingTenantId === tenant.id,
					editDisplayName: this.editDisplayName,
					editSlug: this.editSlug,
					onStartEdit: this.onStartEdit,
					onCancelEdit: this.onCancelEdit,
					onEditDisplayNameInput: this.onEditDisplayNameInput,
					onEditSlugInput: this.onEditSlugInput,
					onSaveEdit: this.onSaveEdit,
					renderArchiveControl: this.renderArchiveControl,
					onReenable: this.onReenable
				})],
				["members", () => this.renderMembersTab(tenant)],
				["pending", () => this.renderPendingTab(tenant)]
			])}
		</section>
		`;
	}

	protected onAccessRequestsChanged = async () => {
		await this.store.refreshTenants();
		if (!this.isConnected) return;
		await this.loadInstance();
		const selected = this.selectedMasterTenant();
		if (selected?.canManageMembers) {
			await this.loadMembers();
		}
	};

	protected renderFeedback({ kind, message }: Feedback) {
		const role = kind === "error" ? "alert" : "status";
		return html`
		<p
			class=${classMap({ "access-feedback": true, error: kind === "error" })}
			data-feedback
			role=${role}
		>
			${message}
		</p>
		`;
	}

	protected override render() {
		const access = this.store.accessibleTenants.get();
		const all = this.masterTenants();
		const selected = access?.tenants.find((tenant) => tenant.id === this.store.selectedTenant.get());
		const unmanageableSelected = Boolean(selected && !all.some((tenant) => tenant.id === selected.id && tenant.canManageMembers));

		return html`
		<div
			class="access-page"
			data-tenants-view
		>
			<div class="access-page-header">
				<h1>Tenants / Access</h1>
			</div>
			${when(this.feedback, () => this.renderFeedback(this.feedback!))}
			${when(unmanageableSelected && selected, () => html`
				<p
					class="access-note"
					data-unmanageable-note
				>
					You cannot manage the members of ${selected!.displayName}, because your role in it is ${selected!.role}.
				</p>
			`)}
			${when(
				access,
				() => html`
				<div class="access-layout">
					${renderMasterPane({
						all,
						targetId: this.targetId,
						statusFilter: this.statusFilter,
						tenantSearch: this.tenantSearch,
						isInstanceAdmin: access!.isInstanceAdmin,
						busy: this.busy,
						instanceError: this.instanceError,
						onOpenNewTenant: this.onOpenNewTenant,
						onStatusFilterClick: this.onStatusFilterClick,
						onTenantSearchInput: this.onTenantSearchInput,
						onSelectTenant: this.onSelectTenant
					})}
					${this.renderDetailPane(access!.isInstanceAdmin)}
				</div>
				${when(access!.isInstanceAdmin, () => html`
				<agent-logbook-access-requests-panel
					.sharedTenants=${all.filter((tenant) => tenant.kind === "shared" && tenant.status === "active")}
					.store=${this.store}
					@access-requests-changed=${this.onAccessRequestsChanged}
				></agent-logbook-access-requests-panel>
				`)}
				${when(this.newTenantOpen && access!.isInstanceAdmin, () => html`
				<agent-logbook-new-tenant-dialog
					?busy=${this.busy}
					.error=${this.newTenantError}
					.users=${this.instanceUsers}
					@new-tenant-cancel=${this.onCloseNewTenant}
					@new-tenant-submit=${this.onNewTenantSubmit}
				></agent-logbook-new-tenant-dialog>
				`)}
				`,
				() => html`<p class="access-note">Tenant management is available on a hosted site only.</p>`
			)}
		</div>
		`;
	}

	static styles = tenantsAccessStyles;
}

customElements.define("agent-logbook-tenants-view", TenantsAccessView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-tenants-view": TenantsAccessView;
	}
}
