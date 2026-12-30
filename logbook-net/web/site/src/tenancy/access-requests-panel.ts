import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";

import "../components/theme-studio/popover.js";
import type { LogbookSelect, PopoverSelectOption } from "../components/theme-studio/popover.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import type { AccessRequestRecord } from "./tenant-api.js";
import {
	ROLE_OPTIONS,
	messageOf,
	type Feedback,
	type MasterTenant
} from "./tenants-access-model.js";

type RequestStatusFilter = "all" | "pending" | "denied";

type ApproveSelection = {
	tenant: string;
	role: string;
};

/**
 * Instance-admin panel listing Pending and Denied access requests with approve (optional shared tenant + role)
 * and deny actions.
 */
export class AccessRequestsPanel extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		sharedTenants: { attribute: false },
		requests: { state: true },
		statusFilter: { state: true },
		loading: { state: true },
		busyUserId: { state: true },
		loadError: { state: true },
		feedback: { state: true },
		selections: { state: true }
	};

	constructor() {
		super();
		this.sharedTenants = [];
		this.requests = [];
		this.statusFilter = "all";
		this.loading = false;
		this.busyUserId = null;
		this.loadError = null;
		this.feedback = null;
		this.selections = new Map();
	}

	declare store: AgentLogbookStore;
	declare sharedTenants: readonly MasterTenant[];
	declare requests: AccessRequestRecord[];
	declare statusFilter: RequestStatusFilter;
	declare loading: boolean;
	declare busyUserId: string | null;
	declare loadError: string | null;
	declare feedback: Feedback | null;
	declare selections: Map<string, ApproveSelection>;

	protected loadGeneration = 0;
	protected loaded = false;
	protected seenDevUser: string | null | undefined = undefined;

	protected override willUpdate() {
		const devUser = this.store?.activeDevUser.get() ?? null;
		if (this.seenDevUser === undefined) {
			this.seenDevUser = devUser;
		} else if (devUser !== this.seenDevUser) {
			this.seenDevUser = devUser;
			this.loaded = false;
			this.loadGeneration += 1;
			this.requests = [];
			this.statusFilter = "all";
			this.busyUserId = null;
			this.loadError = null;
			this.feedback = null;
			this.selections = new Map();
		}
	}

	protected override updated() {
		if (!this.loaded && this.store?.accessibleTenants.get()?.isInstanceAdmin) {
			this.loaded = true;
			void this.loadRequests();
		}
	}

	public async loadRequests() {
		if (!this.store?.accessibleTenants.get()?.isInstanceAdmin) return;
		const generation = ++this.loadGeneration;
		this.loading = true;
		try {
			const requests = await this.store.tenantApi.listAccessRequests();
			if (generation !== this.loadGeneration) return;
			this.requests = requests;
			this.loadError = null;
		} catch (error) {
			if (generation !== this.loadGeneration) return;
			this.loadError = messageOf(error);
		} finally {
			if (generation === this.loadGeneration) {
				this.loading = false;
			}
		}
	}

	protected selectionFor(userId: string): ApproveSelection {
		const existing = this.selections.get(userId);
		if (existing) {
			const stillValid = !existing.tenant || this.sharedTenants.some((t) => t.id === existing.tenant);
			return stillValid ? existing : { tenant: "", role: existing.role };
		}
		return { tenant: "", role: "reader" };
	}

	protected tenantOptions(): PopoverSelectOption[] {
		return [
			{ value: "", label: "No shared tenant" },
			...this.sharedTenants.map((tenant) => ({
				value: tenant.id,
				label: `${tenant.displayName} (${tenant.slug})`
			}))
		];
	}

	protected onFilterClick = (event: Event) => {
		const value = (event.currentTarget as HTMLElement).dataset.requestFilter as RequestStatusFilter | undefined;
		if (value === "all" || value === "pending" || value === "denied") {
			this.statusFilter = value;
			this.feedback = null;
		}
	};

	protected onApproveTenantChange = (event: Event) => {
		const select = event.currentTarget as LogbookSelect;
		const userId = select.dataset.userId;
		if (!userId) return;
		const current = this.selectionFor(userId);
		const next = new Map(this.selections);
		next.set(userId, { tenant: select.value, role: current.role });
		this.selections = next;
	};

	protected onApproveRoleChange = (event: Event) => {
		const select = event.currentTarget as LogbookSelect;
		const userId = select.dataset.userId;
		if (!userId) return;
		const current = this.selectionFor(userId);
		const next = new Map(this.selections);
		next.set(userId, { tenant: current.tenant, role: select.value });
		this.selections = next;
	};

	protected onApproveClick = async (event: Event) => {
		const userId = (event.currentTarget as HTMLElement).dataset.userId;
		if (!userId || this.busyUserId !== null) return;
		const selection = this.selectionFor(userId);
		const shared = selection.tenant ? { tenant: selection.tenant, role: selection.role } : null;
		this.busyUserId = userId;
		this.feedback = null;
		try {
			const result = await this.store.tenantApi.approveAccessRequest(userId, shared);
			const name = this.identityName(result.user);
			const message = result.sharedTenant
				? `Approved ${name} and added to ${result.sharedTenant.displayName} as ${result.sharedTenant.role}.`
				: `Approved ${name}.`;
			this.feedback = { kind: "success", message };
			await this.loadRequests();
			this.dispatchEvent(new CustomEvent("access-requests-changed", { bubbles: true, composed: true }));
		} catch (error) {
			this.feedback = { kind: "error", message: messageOf(error) };
		} finally {
			this.busyUserId = null;
		}
	};

	protected onDenyClick = async (event: Event) => {
		const userId = (event.currentTarget as HTMLElement).dataset.userId;
		if (!userId || this.busyUserId !== null) return;
		this.busyUserId = userId;
		this.feedback = null;
		try {
			const result = await this.store.tenantApi.denyAccessRequest(userId);
			this.feedback = { kind: "success", message: `Denied access for ${this.identityName(result)}.` };
			await this.loadRequests();
			this.dispatchEvent(new CustomEvent("access-requests-changed", { bubbles: true, composed: true }));
		} catch (error) {
			this.feedback = { kind: "error", message: messageOf(error) };
		} finally {
			this.busyUserId = null;
		}
	};

	protected identityName(request: AccessRequestRecord): string {
		return request.displayName ?? request.email ?? request.upn ?? request.subject;
	}

	protected renderRequest(request: AccessRequestRecord) {
		const primary = this.identityName(request);
		const email = request.email ?? request.upn;
		const showSubject = request.subject && request.subject !== primary && request.subject !== email;
		const isPending = request.approvalStatus === "pending";
		const selection = this.selectionFor(request.userId);
		const isBusy = this.busyUserId !== null;
		const tenantOptions = this.tenantOptions();

		return html`
		<li
			class="request-row"
			data-access-request=${request.userId}
			data-approval-status=${request.approvalStatus}
		>
			<div class="request-info">
				<div class="request-header">
					<span
						class="request-name"
						data-request-name
					>
						${primary}
					</span>
					<span
						class=${classMap({
							"request-pill": true,
							pending: isPending,
							denied: !isPending
						})}
						data-request-status
					>
						${when(isPending, () => html`Pending`, () => html`Denied`)}
					</span>
				</div>
				${when(
					email,
					() => html`
					<span
						class="request-email"
						data-request-email
					>
						${email}
					</span>
					`,
					() => nothing
				)}
				${when(
					showSubject,
					() => html`
					<span
						class="request-subject"
						data-request-subject
					>
						${request.subject}
					</span>
					`,
					() => nothing
				)}
				${when(
					request.requestNote,
					() => html`
					<p
						class="request-note"
						data-request-note
					>
						${request.requestNote}
					</p>
					`,
					() => nothing
				)}
			</div>
			<div class="request-controls">
				<div class="request-selectors">
					<logbook-select
						class="request-select"
						data-approve-tenant
						data-user-id=${request.userId}
						?disabled=${isBusy}
						label=${`Shared tenant for ${primary}`}
						.options=${tenantOptions}
						.value=${live(selection.tenant)}
						@change=${this.onApproveTenantChange}
					></logbook-select>
					${when(
						selection.tenant,
						() => html`
						<logbook-select
							class="request-select role"
							data-approve-role
							data-user-id=${request.userId}
							?disabled=${isBusy}
							label=${`Role for ${primary}`}
							.options=${ROLE_OPTIONS}
							.value=${live(selection.role)}
							@change=${this.onApproveRoleChange}
						></logbook-select>
						`,
						() => nothing
					)}
				</div>
				<div class="request-actions">
					<button
						class="request-button primary"
						data-approve-request
						data-user-id=${request.userId}
						?disabled=${isBusy}
						type="button"
						@click=${this.onApproveClick}
					>
						Approve
					</button>
					${when(
						isPending,
						() => html`
						<button
							class="request-button danger"
							data-deny-request
							data-user-id=${request.userId}
							?disabled=${isBusy}
							type="button"
							@click=${this.onDenyClick}
						>
							Deny
						</button>
						`,
						() => nothing
					)}
				</div>
			</div>
		</li>
		`;
	}

	protected override render() {
		const pendingCount = this.requests.filter((r) => r.approvalStatus === "pending").length;
		const deniedCount = this.requests.filter((r) => r.approvalStatus === "denied").length;
		const visible = this.statusFilter === "all"
			? this.requests
			: this.requests.filter((r) => r.approvalStatus === this.statusFilter);

		return html`
		<section
			aria-label="Access requests"
			class="requests-card"
			data-access-requests-panel
		>
			<div class="requests-header">
				<div class="requests-title">
					<h2>Access requests</h2>
					<span
						class=${classMap({ "requests-count": true, attention: pendingCount > 0 })}
						data-access-requests-pending-count
					>
						${pendingCount} pending
					</span>
				</div>
				<div
					aria-label="Access request status filter"
					class="requests-filter-bar"
					data-access-request-filter
					role="group"
				>
					<button
						aria-pressed=${String(this.statusFilter === "all")}
						class=${classMap({ "requests-filter-button": true, active: this.statusFilter === "all" })}
						data-request-filter="all"
						type="button"
						@click=${this.onFilterClick}
					>
						<span>All</span>
						<span class="requests-count">${this.requests.length}</span>
					</button>
					<button
						aria-pressed=${String(this.statusFilter === "pending")}
						class=${classMap({ "requests-filter-button": true, active: this.statusFilter === "pending" })}
						data-request-filter="pending"
						type="button"
						@click=${this.onFilterClick}
					>
						<span>Pending</span>
						<span class="requests-count">${pendingCount}</span>
					</button>
					<button
						aria-pressed=${String(this.statusFilter === "denied")}
						class=${classMap({ "requests-filter-button": true, active: this.statusFilter === "denied" })}
						data-request-filter="denied"
						type="button"
						@click=${this.onFilterClick}
					>
						<span>Denied</span>
						<span class="requests-count">${deniedCount}</span>
					</button>
				</div>
			</div>
			${when(
				this.feedback,
				() => html`
				<p
					class=${classMap({ "requests-feedback": true, error: this.feedback!.kind === "error" })}
					data-access-requests-feedback
					role=${this.feedback!.kind === "error" ? "alert" : "status"}
				>
					${this.feedback!.message}
				</p>
				`,
				() => nothing
			)}
			${when(
				this.loadError,
				() => html`
				<p
					class="requests-error"
					role="alert"
				>
					${this.loadError}
				</p>
				`,
				() => nothing
			)}
			${when(
				this.loading && this.requests.length === 0,
				() => html`<p class="requests-empty">Loading access requests…</p>`,
				() => when(
					visible.length > 0,
					() => html`
					<ul
						class="requests-list"
						data-access-requests-list
					>
						${repeat(visible, (request) => request.userId, (request) => this.renderRequest(request))}
					</ul>
					`,
					() => html`
					<p
						class="requests-empty"
						data-empty-access-requests
					>
						${when(
							this.statusFilter === "all",
							() => html`No pending or denied access requests.`,
							() => html`No ${this.statusFilter} access requests.`
						)}
					</p>
					`
				)
			)}
		</section>
		`;
	}

	static styles = css`
	:host {
		display: block;
	}
	.requests-card {
		box-sizing: border-box;
		display: flex;
		flex-direction: column;
		gap: 14px;
		padding: 16px 18px;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--surface);
		color: var(--text);
	}
	.requests-header {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 12px;
	}
	.requests-title {
		display: flex;
		align-items: center;
		gap: 8px;
	}
	h2 {
		margin: 0;
		font-size: 16px;
		line-height: 1.3;
	}
	.requests-filter-bar {
		display: inline-grid;
		grid-template-columns: repeat(3, auto);
		gap: 4px;
		padding: 3px;
		border: 1px solid var(--border);
		border-radius: 8px;
		background: var(--page-bg);
	}
	.requests-filter-button {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		gap: 6px;
		padding: 5px 10px;
		border: 1px solid transparent;
		border-radius: 6px;
		background: transparent;
		color: var(--muted);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.requests-filter-button.active {
		border-color: var(--accent);
		background: var(--surface);
		color: var(--text);
	}
	.requests-count {
		padding: 1px 6px;
		border-radius: 999px;
		background: var(--surface-muted);
		font-size: 11px;
		font-weight: 600;
		color: var(--muted);
	}
	.requests-count.attention {
		background: var(--accent);
		color: var(--on-accent);
	}
	.requests-list {
		display: flex;
		flex-direction: column;
		gap: 10px;
		margin: 0;
		padding: 0;
		list-style: none;
	}
	.request-row {
		display: flex;
		flex-wrap: wrap;
		align-items: flex-start;
		justify-content: space-between;
		gap: 14px;
		padding: 12px 14px;
		border: 1px solid var(--border-muted);
		border-radius: 9px;
		background: var(--page-bg);
	}
	.request-info {
		display: flex;
		flex-direction: column;
		gap: 4px;
		flex: 1 1 240px;
		min-width: 0;
	}
	.request-header {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.request-name {
		font-size: 13px;
		font-weight: 600;
	}
	.request-email,
	.request-subject {
		font-size: 12px;
		color: var(--muted);
		overflow-wrap: anywhere;
	}
	.request-note {
		margin: 4px 0 0;
		padding: 8px 10px;
		border-left: 2px solid var(--border);
		border-radius: 4px;
		background: var(--surface);
		font-size: 12px;
		line-height: 1.45;
		white-space: pre-wrap;
		overflow-wrap: anywhere;
	}
	.request-pill {
		padding: 2px 8px;
		border-radius: 999px;
		font-size: 11px;
		font-weight: 600;
	}
	.request-pill.pending {
		border: 1px solid var(--warn);
		background: var(--warn-bg);
		color: var(--text);
	}
	.request-pill.denied {
		border: 1px solid var(--danger);
		background: color-mix(in srgb, var(--danger) 14%, transparent);
		color: var(--danger);
	}
	.request-controls {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.request-selectors {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.request-select {
		min-width: 170px;
	}
	.request-select.role {
		min-width: 110px;
	}
	.request-actions {
		display: flex;
		align-items: center;
		gap: 6px;
	}
	.request-button {
		padding: 6px 12px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.request-button.primary {
		border-color: var(--accent);
		background: var(--accent);
		color: var(--on-accent);
	}
	.request-button.danger {
		border-color: var(--danger);
		color: var(--danger);
	}
	.request-button:disabled {
		opacity: 0.55;
		cursor: not-allowed;
	}
	.requests-feedback {
		margin: 0;
		padding: 9px 12px;
		border: 1px solid var(--accent);
		border-radius: 7px;
		background: var(--surface-muted);
		font-size: 12px;
	}
	.requests-feedback.error,
	.requests-error {
		margin: 0;
		padding: 9px 12px;
		border: 1px solid var(--danger);
		border-radius: 7px;
		background: var(--surface-muted);
		font-size: 12px;
		color: var(--danger);
	}
	.requests-empty {
		margin: 0;
		font-size: 13px;
		color: var(--muted);
	}
	`;
}

customElements.define("agent-logbook-access-requests-panel", AccessRequestsPanel);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-access-requests-panel": AccessRequestsPanel;
	}
	interface HTMLElementEventMap {
		"access-requests-changed": CustomEvent<void>;
	}
}
