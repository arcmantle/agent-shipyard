import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, html } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";

import "../components/theme-studio/popover.js";
import type { LogbookSelect } from "../components/theme-studio/popover.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import "./tenant-user-picker.js";
import { TENANT_ROLES, type HostedTenant, type KnownUser, type TenantMember, type TenantMembers, type TenantPreassignment } from "./tenant-api.js";
import { selectorOfChoice, userName, type TenantUserChoice } from "./tenant-user-picker.js";
import { tenantsAccessStyles } from "./tenants-access-styles.js";

type Feedback = { kind: "success" | "error"; message: string };
type ManagedTenant = { id: string; slug: string; displayName: string; kind: string; canRemove: boolean };

const ROLE_OPTIONS = TENANT_ROLES.map((role) => ({ value: role, label: `${role.charAt(0).toUpperCase()}${role.slice(1)}` }));

const messageOf = (error: unknown) => error instanceof Error ? error.message : String(error);

/**
 * The Tenants / Access panel of the hosted site. It offers the members of each tenant in which the user is an admin, and the
 * tenants of the instance to an instance admin. The host authorizes every action again.
 */
export class TenantsAccessView extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		targetId: { state: true },
		members: { state: true },
		membersError: { state: true },
		users: { state: true },
		knownUsersAllowed: { state: true },
		addChoice: { state: true },
		addRole: { state: true },
		instanceTenants: { state: true },
		instanceUsers: { state: true },
		instanceError: { state: true },
		createSlug: { state: true },
		createName: { state: true },
		createChoice: { state: true },
		confirming: { state: true },
		busy: { state: true },
		feedback: { state: true }
	};

	constructor() {
		super();
		this.targetId = "";
		this.members = null;
		this.membersError = null;
		this.users = [];
		this.knownUsersAllowed = true;
		this.addChoice = { by: "userId", value: "" };
		this.addRole = "reader";
		this.instanceTenants = null;
		this.instanceUsers = [];
		this.instanceError = null;
		this.createSlug = "";
		this.createName = "";
		this.createChoice = { by: "self", value: "" };
		this.confirming = null;
		this.busy = false;
		this.feedback = null;
	}

	declare store: AgentLogbookStore;
	declare targetId: string;
	declare members: TenantMembers | null;
	declare membersError: string | null;
	declare users: KnownUser[];
	declare knownUsersAllowed: boolean;
	declare addChoice: TenantUserChoice;
	declare addRole: string;
	declare instanceTenants: HostedTenant[] | null;
	declare instanceUsers: KnownUser[];
	declare instanceError: string | null;
	declare createSlug: string;
	declare createName: string;
	declare createChoice: TenantUserChoice;
	declare confirming: string | null;
	declare busy: boolean;
	declare feedback: Feedback | null;

	protected seenTenant: string | null = null;
	protected shownTarget = "";
	protected loadedTarget = "";
	protected memberLoad = 0;
	protected instanceRequested = false;

	protected override willUpdate() {
		const selected = this.store.selectedTenant.get();
		const managed = this.managedTenants();
		if (selected !== this.seenTenant) {
			this.seenTenant = selected;
			this.targetId = "";
		}
		if (!managed.some((tenant) => tenant.id === this.targetId)) {
			this.targetId = managed.find((tenant) => tenant.id === selected)?.id ?? managed[0]?.id ?? "";
		}
		if (this.targetId !== this.shownTarget) {
			this.shownTarget = this.targetId;
			this.members = null;
			this.membersError = null;
			this.users = [];
			this.knownUsersAllowed = this.canListKnownUsers(this.targetId);
			this.addChoice = { by: this.knownUsersAllowed ? "userId" : "emailOrUpn", value: "" };
			this.addRole = "reader";
			this.confirming = null;
			this.feedback = null;
		}
	}

	protected override updated() {
		if (this.targetId !== this.loadedTarget) {
			this.loadedTarget = this.targetId;
			if (this.targetId) void this.loadMembers();
		}
		if (!this.instanceRequested && this.store.accessibleTenants.get()?.isInstanceAdmin) {
			this.instanceRequested = true;
			void this.loadInstance();
		}
	}

	protected managedTenants(): ManagedTenant[] {
		const access = this.store.accessibleTenants.get();
		const direct: ManagedTenant[] = (access?.tenants.filter((tenant) => tenant.role === "admin") ?? []).map((tenant) => ({
			id: tenant.id,
			slug: tenant.slug,
			displayName: tenant.displayName,
			kind: tenant.kind,
			canRemove: true
		}));
		if (!access?.isInstanceAdmin || !this.instanceTenants) {
			return direct;
		}
		const seen = new Set(direct.map((tenant) => tenant.id));
		const repairable: ManagedTenant[] = this.instanceTenants
			.filter((tenant) => tenant.status === "active" && tenant.kind === "shared" && !seen.has(tenant.id))
			.map((tenant) => ({
				id: tenant.id,
				slug: tenant.slug,
				displayName: tenant.displayName,
				kind: tenant.kind,
				canRemove: false
			}));
		return [...direct, ...repairable];
	}

	protected canRemoveMembers(targetId = this.targetId): boolean {
		return this.managedTenants().find((tenant) => tenant.id === targetId)?.canRemove ?? false;
	}

	protected canListKnownUsers(targetId = this.targetId): boolean {
		const access = this.store.accessibleTenants.get();
		if (access?.isInstanceAdmin) return true;
		return this.managedTenants().find((tenant) => tenant.id === targetId)?.kind === "shared";
	}

	protected async loadMembers() {
		const target = this.targetId;
		const load = ++this.memberLoad;
		const isStale = () => load !== this.memberLoad || target !== this.targetId;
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
		try {
			this.instanceTenants = await this.store.tenantApi.listInstance();
			this.instanceError = null;
		} catch (error) {
			this.instanceError = messageOf(error);
		}
		// The known users are the choices for the first admin. The read needs the admin role in one tenant: the personal tenant
		// gives it, and any other managed one serves when the personal tenant is archived.
		const managed = this.managedTenants();
		const source = managed.find((tenant) => tenant.id === access.personalTenantId) ?? managed[0];
		this.instanceUsers = source ? await this.store.tenantApi.listUsers(source.id).catch(() => []) : [];
	}

	/** Runs one change, then reads the stored state again, so the panel also shows the result of a refused change. */
	protected async run(change: () => Promise<unknown>, done: string): Promise<boolean> {
		if (this.busy) return false;
		this.busy = true;
		this.confirming = null;
		this.feedback = null;
		let succeeded = false;
		try {
			await change();
			succeeded = true;
			this.feedback = { kind: "success", message: done };
		} catch (error) {
			this.feedback = { kind: "error", message: messageOf(error) };
		}
		try {
			await this.store.refreshTenants();
			// A lost tenant closes this panel. The panel that replaces it reads for itself.
			if (this.isConnected) await Promise.all([this.targetId ? this.loadMembers() : undefined, this.loadInstance()]);
		} catch (error) {
			this.feedback = { kind: "error", message: messageOf(error) };
		} finally {
			this.busy = false;
		}
		return succeeded;
	}

	protected onTargetChange = (event: Event) => {
		this.targetId = (event.currentTarget as LogbookSelect).value;
	};

	protected onManageMembers = (event: Event) => {
		this.targetId = (event.currentTarget as HTMLElement).dataset.id!;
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
		if (!selector) return;
		if (await this.run(() => this.store.tenantApi.addMember(target, selector, this.addRole), "Access added.")) {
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

	protected onSlugInput = (event: Event) => {
		this.createSlug = (event.currentTarget as HTMLInputElement).value;
	};

	protected onNameInput = (event: Event) => {
		this.createName = (event.currentTarget as HTMLInputElement).value;
	};

	protected onCreateChoice = (event: CustomEvent<TenantUserChoice>) => {
		this.createChoice = event.detail;
	};

	protected canCreate() {
		return Boolean(this.createSlug.trim() && this.createName.trim() && (this.createChoice.by === "self" || selectorOfChoice(this.createChoice)));
	}

	protected onCreateTenant = async (event: Event) => {
		event.preventDefault();
		if (!this.canCreate()) return;
		const create = () => this.store.tenantApi.create(this.createSlug.trim(), this.createName.trim(), selectorOfChoice(this.createChoice));
		if (await this.run(create, "Tenant created.")) {
			this.createSlug = "";
			this.createName = "";
			this.createChoice = { by: "self", value: "" };
		}
	};

	protected onArchive = (event: Event) => {
		const tenant = (event.currentTarget as HTMLElement).dataset.id!;
		void this.run(() => this.store.tenantApi.setArchived(tenant, true), "Tenant archived. Its data stays.");
	};

	protected onReenable = (event: Event) => {
		const tenant = (event.currentTarget as HTMLElement).dataset.id!;
		void this.run(() => this.store.tenantApi.setArchived(tenant, false), "Tenant enabled again.");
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

	protected renderMember(member: TenantMember) {
		const { user } = member;
		return html`
		<li
			class="access-row"
			data-member=${user.id}
		>
			<div class="access-identity">
				<span class="access-name">${userName(user)}</span>
				<span class="access-detail">${user.upn ?? user.email ?? user.objectId}</span>
			</div>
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
			${when(this.canRemoveMembers(), () => this.renderConfirmable(`member:${user.id}`, user.id, "Remove", "remove", this.onRemoveMember))}
		</li>
		`;
	}

	protected renderPreassignment(preassignment: TenantPreassignment) {
		return html`
		<li
			class="access-row"
			data-preassignment=${preassignment.id}
		>
			<div class="access-identity">
				<span class="access-name">${preassignment.emailOrUpn ?? preassignment.objectId}</span>
				<span class="access-detail">Waits for the first sign-in</span>
			</div>
			<span class="access-pill">${preassignment.role}</span>
			${when(this.canRemoveMembers(), () => this.renderConfirmable(`preassignment:${preassignment.id}`, preassignment.id, "Remove", "remove", this.onRemovePreassignment))}
		</li>
		`;
	}

	protected renderMembers() {
		const selected = this.store.accessibleTenants.get()?.tenants.find((tenant) => tenant.id === this.store.selectedTenant.get());
		const managed = this.managedTenants();
		const memberIds = new Set(this.members?.members.map((member) => member.user.id));

		return html`
		<section
			class="access-card"
			data-tenant-members
		>
			<h2>Members and roles</h2>
			${when(selected && !managed.some((tenant) => tenant.id === selected.id), () => html`
				<p class="access-note">You cannot manage the members of ${selected!.displayName}, because your role in it is ${selected!.role}.</p>
			`)}
			<div class="access-field">
				<span class="access-label">Tenant</span>
				<logbook-select
					class="access-select"
					data-tenant-target
					label="Tenant to manage"
					.options=${managed.map((tenant) => ({ value: tenant.id, label: tenant.displayName }))}
					.value=${live(this.targetId)}
					@change=${this.onTargetChange}
				></logbook-select>
			</div>
			${when(this.membersError, () => html`<p class="access-error" role="alert">${this.membersError}</p>`)}
			${when(
				this.members,
				() => html`
				<ul class="access-list">
					${repeat(this.members!.members, (member) => member.user.id, (member) => this.renderMember(member))}
				</ul>
				<h3>Pending pre-assignments</h3>
				${when(
					this.members!.preassignments.length > 0,
					() => html`
					<ul class="access-list">
						${repeat(this.members!.preassignments, (preassignment) => preassignment.id, (preassignment) => this.renderPreassignment(preassignment))}
					</ul>
					`,
					() => html`<p class="access-note">No pending pre-assignments.</p>`
				)}
				<h3>Add access</h3>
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
				`,
				() => when(!this.membersError, () => html`<p class="access-note">Loading members…</p>`)
			)}
		</section>
		`;
	}

	protected renderInstanceTenant(tenant: HostedTenant, personalTenantId: string) {
		return html`
		<li
			class="access-row"
			data-instance-tenant=${tenant.id}
		>
			<div class="access-identity">
				<span class="access-name">${tenant.displayName}</span>
				<span class="access-detail">${tenant.slug} · ${tenant.kind}${when(tenant.dedicatedDatabase, () => html` · database ${tenant.dedicatedDatabase}`)}</span>
			</div>
			<span class=${classMap({ "access-pill": true, archived: tenant.status === "archived" })}>${tenant.status}</span>
			${when(
				tenant.status === "active" && tenant.kind === "shared",
				() => html`
				<button
					class="access-button"
					data-id=${tenant.id}
					data-manage-members
					?disabled=${this.busy}
					type="button"
					@click=${this.onManageMembers}
				>
					Manage members
				</button>
				`
			)}
			${when(
				tenant.status === "archived",
				() => html`
				<button
					class="access-button"
					data-id=${tenant.id}
					data-reenable
					?disabled=${this.busy}
					type="button"
					@click=${this.onReenable}
				>
					Enable again
				</button>
				`,
				() => when(
					tenant.id !== personalTenantId,
					() => this.renderConfirmable(`tenant:${tenant.id}`, tenant.id, "Archive", "archive", this.onArchive)
				)
			)}
		</li>
		`;
	}

	protected renderInstance(personalTenantId: string) {
		return html`
		<section
			class="access-card"
			data-instance-tenants
		>
			<h2>Tenants of this instance</h2>
			<form
				class="access-form"
				data-create-tenant
				@submit=${this.onCreateTenant}
			>
				<input
					aria-label="Slug"
					class="access-input"
					name="slug"
					placeholder="slug"
					type="text"
					.value=${this.createSlug}
					@input=${this.onSlugInput}
				>
				<input
					aria-label="Display name"
					class="access-input"
					name="displayName"
					placeholder="Display name"
					type="text"
					.value=${this.createName}
					@input=${this.onNameInput}
				>
				<span class="access-label">First admin</span>
				<agent-logbook-tenant-user-picker
					allowSelf
					.choice=${this.createChoice}
					?disabled=${this.busy}
					.users=${this.instanceUsers}
					@tenant-user-choice=${this.onCreateChoice}
				></agent-logbook-tenant-user-picker>
				<button
					class="access-button primary"
					?disabled=${this.busy || !this.canCreate()}
					type="submit"
				>
					Create shared tenant
				</button>
			</form>
			${when(this.instanceError, () => html`<p class="access-error" role="alert">${this.instanceError}</p>`)}
			<ul class="access-list">
				${repeat(this.instanceTenants ?? [], (tenant) => tenant.id, (tenant) => this.renderInstanceTenant(tenant, personalTenantId))}
			</ul>
		</section>
		`;
	}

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

		return html`
		<div
			class="access-page"
			data-tenants-view
		>
			<h1>Tenants / Access</h1>
			${when(this.feedback, () => this.renderFeedback(this.feedback!))}
			${when(
				access,
				() => html`
				${when(this.managedTenants().length > 0, () => this.renderMembers())}
				${when(access!.isInstanceAdmin, () => this.renderInstance(access!.personalTenantId))}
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
