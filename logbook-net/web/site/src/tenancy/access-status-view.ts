import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";

import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import {
	ACCESS_REQUEST_NOTE_MAX_LENGTH,
	type AccessRequestRecord,
	type AccessRequestStatusFilter
} from "./tenant-api.js";
import { messageOf, type Feedback } from "./tenants-access-model.js";

/**
 * Full-page status screen shown to signed-in hosted users whose access request is Pending or Denied.
 * Pending users can submit or update an optional short request note; Denied users see an access-denied
 * message without a note submission form.
 */
export class AccessStatusView extends LitElement {
	static properties = {
		store: { attribute: false },
		status: { type: String },
		message: { type: String },
		actionLabel: { type: String },
		canSignOut: { type: Boolean },
		record: { state: true },
		note: { state: true },
		loading: { state: true },
		saving: { state: true },
		feedback: { state: true }
	};

	constructor() {
		super();
		this.status = "pending";
		this.message = "";
		this.actionLabel = "Sign out";
		this.canSignOut = false;
		this.record = null;
		this.note = "";
		this.loading = false;
		this.saving = false;
		this.feedback = null;
	}

	declare store: AgentLogbookStore;
	declare status: AccessRequestStatusFilter;
	declare message: string;
	declare actionLabel: string;
	declare canSignOut: boolean;
	declare record: AccessRequestRecord | null;
	declare note: string;
	declare loading: boolean;
	declare saving: boolean;
	declare feedback: Feedback | null;

	protected loadGeneration = 0;
	protected loadedForStatus: AccessRequestStatusFilter | null = null;

	protected override updated() {
		if (this.store && this.loadedForStatus !== this.status) {
			this.loadedForStatus = this.status;
			void this.loadStatus();
		}
	}

	protected effectiveStatus(): AccessRequestStatusFilter {
		if (this.record?.approvalStatus === "pending" || this.record?.approvalStatus === "denied") {
			return this.record.approvalStatus;
		}
		return this.status;
	}

	protected async loadStatus() {
		const generation = ++this.loadGeneration;
		this.loading = true;
		try {
			const record = await this.store.tenantApi.getAccessRequest();
			if (generation !== this.loadGeneration) return;
			this.record = record;
			this.note = record.requestNote ?? "";
		} catch {
			if (generation !== this.loadGeneration) return;
			this.record = null;
		} finally {
			if (generation === this.loadGeneration) {
				this.loading = false;
			}
		}
	}

	protected onNoteInput = (event: Event) => {
		const input = event.currentTarget as HTMLTextAreaElement;
		this.note = input.value;
		if (this.feedback?.kind === "success") {
			this.feedback = null;
		}
	};

	protected onSubmitNote = async (event: Event) => {
		event.preventDefault();
		if (this.saving || this.effectiveStatus() !== "pending") return;
		const trimmed = this.note.trim();
		if (trimmed.length > ACCESS_REQUEST_NOTE_MAX_LENGTH) {
			this.feedback = {
				kind: "error",
				message: `Request note must be at most ${ACCESS_REQUEST_NOTE_MAX_LENGTH} characters.`
			};
			return;
		}
		this.saving = true;
		this.feedback = null;
		try {
			const updated = await this.store.tenantApi.updateAccessRequestNote(trimmed.length > 0 ? trimmed : null);
			this.record = updated;
			this.note = updated.requestNote ?? "";
			this.feedback = { kind: "success", message: "Request note saved." };
		} catch (error) {
			this.feedback = { kind: "error", message: messageOf(error) };
		} finally {
			this.saving = false;
		}
	};

	protected onActionClick = () => {
		this.dispatchEvent(new CustomEvent("access-status-action", { bubbles: true, composed: true }));
	};

	protected renderIdentity() {
		const record = this.record;
		if (!record) return nothing;
		const primary = record.displayName ?? record.email ?? record.upn ?? record.subject;
		const secondary = record.email ?? record.upn;
		return html`
		<div
			class="status-identity"
			data-access-identity
		>
			<span class="status-identity-name">${primary}</span>
			${when(
				secondary && secondary !== primary,
				() => html`<span class="status-identity-detail">${secondary}</span>`,
				() => nothing
			)}
		</div>
		`;
	}

	protected renderPendingForm() {
		const hasSavedNote = Boolean(this.record?.requestNote);
		return html`
		<form
			class="status-form"
			data-access-note-form
			@submit=${this.onSubmitNote}
		>
			<label
				class="status-label"
				for="access-request-note"
			>
				Optional request note
			</label>
			<textarea
				class="status-textarea"
				data-access-note-input
				?disabled=${this.loading || this.saving}
				id="access-request-note"
				maxlength=${ACCESS_REQUEST_NOTE_MAX_LENGTH}
				placeholder="Add context for an instance admin (e.g. your team or why you need access)"
				rows="4"
				.value=${this.note}
				@input=${this.onNoteInput}
			></textarea>
			<div class="status-form-footer">
				<span
					class="status-counter"
					data-note-counter
				>
					${this.note.length} / ${ACCESS_REQUEST_NOTE_MAX_LENGTH}
				</span>
				<button
					class="status-button primary"
					data-save-note
					?disabled=${this.loading || this.saving}
					type="submit"
				>
					${when(
						this.saving,
						() => html`Saving…`,
						() => when(hasSavedNote, () => html`Update note`, () => html`Save note`)
					)}
				</button>
			</div>
		</form>
		`;
	}

	protected override render() {
		const effectiveStatus = this.effectiveStatus();
		const isPending = effectiveStatus === "pending";
		const description = this.message
			|| (isPending
				? "Your account is waiting for an instance admin to approve access before your personal workspace is created."
				: "Your access request was denied by an instance admin. Contact an instance admin if you believe this is a mistake.");

		return html`
		<main
			class="status-screen"
			data-access-status=${effectiveStatus}
			role="alert"
		>
			<section class="status-card">
				<div class="status-header">
					<span
						class=${classMap({
							"status-badge": true,
							pending: isPending,
							denied: !isPending
						})}
						data-status-badge
					>
						${when(isPending, () => html`Pending approval`, () => html`Access denied`)}
					</span>
					<h1>
						${when(isPending, () => html`Access pending approval`, () => html`Access denied`)}
					</h1>
				</div>
				<p
					class="status-message"
					data-access-message
				>
					${description}
				</p>
				${this.renderIdentity()}
				${when(
					this.feedback,
					() => html`
					<p
						class=${classMap({
							"status-feedback": true,
							error: this.feedback!.kind === "error"
						})}
						data-access-feedback
						role=${this.feedback!.kind === "error" ? "alert" : "status"}
					>
						${this.feedback!.message}
					</p>
					`,
					() => nothing
				)}
				${when(isPending, () => this.renderPendingForm(), () => nothing)}
				${when(
					this.canSignOut,
					() => html`
					<div class="status-actions">
						<button
							class="status-button"
							data-sign-out
							type="button"
							@click=${this.onActionClick}
						>
							${this.actionLabel}
						</button>
					</div>
					`,
					() => nothing
				)}
			</section>
		</main>
		`;
	}

	static styles = css`
	:host {
		display: block;
		height: 100%;
	}
	.status-screen {
		box-sizing: border-box;
		display: flex;
		align-items: center;
		justify-content: center;
		height: 100%;
		padding: 24px;
		background: var(--page-bg);
		color: var(--text);
	}
	.status-card {
		box-sizing: border-box;
		display: flex;
		flex-direction: column;
		gap: 16px;
		width: 100%;
		max-width: 480px;
		padding: 24px 26px;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--surface);
		box-shadow: 0 12px 32px var(--shadow);
	}
	.status-header {
		display: flex;
		flex-direction: column;
		align-items: flex-start;
		gap: 8px;
	}
	.status-badge {
		display: inline-flex;
		align-items: center;
		padding: 3px 9px;
		border-radius: 999px;
		font-size: 11px;
		font-weight: 600;
	}
	.status-badge.pending {
		border: 1px solid var(--warn);
		background: var(--warn-bg);
		color: var(--text);
	}
	.status-badge.denied {
		border: 1px solid var(--danger);
		background: color-mix(in srgb, var(--danger) 14%, transparent);
		color: var(--danger);
	}
	h1 {
		margin: 0;
		font-size: 20px;
		line-height: 1.25;
	}
	.status-message {
		margin: 0;
		font-size: 13px;
		line-height: 1.5;
		color: var(--muted);
	}
	.status-identity {
		display: flex;
		flex-direction: column;
		gap: 2px;
		padding: 10px 12px;
		border: 1px solid var(--border-muted);
		border-radius: 8px;
		background: var(--page-bg);
	}
	.status-identity-name {
		font-size: 13px;
		font-weight: 600;
	}
	.status-identity-detail {
		font-size: 12px;
		color: var(--muted);
		overflow-wrap: anywhere;
	}
	.status-form {
		display: flex;
		flex-direction: column;
		gap: 8px;
	}
	.status-label {
		font-size: 12px;
		font-weight: 600;
		color: var(--text);
	}
	.status-textarea {
		box-sizing: border-box;
		width: 100%;
		padding: 9px 11px;
		border: 1px solid var(--border);
		border-radius: 7px;
		background: var(--page-bg);
		color: var(--text);
		font: inherit;
		font-size: 13px;
		line-height: 1.45;
		resize: vertical;
	}
	.status-form-footer {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 10px;
	}
	.status-counter {
		font-size: 11px;
		color: var(--muted);
	}
	.status-feedback {
		margin: 0;
		padding: 9px 12px;
		border: 1px solid var(--accent);
		border-radius: 7px;
		background: var(--surface-muted);
		font-size: 12px;
	}
	.status-feedback.error {
		border-color: var(--danger);
		color: var(--danger);
	}
	.status-actions {
		display: flex;
		justify-content: flex-end;
		padding-top: 4px;
		border-top: 1px solid var(--border-muted);
	}
	.status-button {
		padding: 7px 14px;
		border: 1px solid var(--border);
		border-radius: 7px;
		background: var(--surface);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.status-button.primary {
		border-color: var(--accent);
		background: var(--accent);
		color: var(--on-accent);
	}
	.status-button:disabled {
		opacity: 0.55;
		cursor: not-allowed;
	}
	`;
}

customElements.define("agent-logbook-access-status-view", AccessStatusView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-access-status-view": AccessStatusView;
	}
	interface HTMLElementEventMap {
		"access-status-action": CustomEvent<void>;
	}
}
