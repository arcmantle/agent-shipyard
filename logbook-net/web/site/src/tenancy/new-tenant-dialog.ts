import { LitElement, css, html } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";

import "./tenant-user-picker.js";
import type { KnownUser, TenantMemberSelector } from "./tenant-api.js";
import { selectorOfChoice, type TenantUserChoice } from "./tenant-user-picker.js";

export type NewTenantMode = "shared" | "dedicated";

export type NewTenantSubmitDetail = {
	mode: NewTenantMode;
	slug: string;
	displayName: string;
	database: string | null;
	firstAdmin: TenantMemberSelector | null;
};

/**
 * Modal dialog for instance admins to create a shared tenant or register an operator-provisioned dedicated tenant database.
 */
export class NewTenantDialog extends LitElement {
	static properties = {
		users: { attribute: false },
		busy: { type: Boolean },
		error: { type: String },
		mode: { state: true },
		slug: { state: true },
		displayName: { state: true },
		database: { state: true },
		choice: { state: true }
	};

	constructor() {
		super();
		this.users = [];
		this.busy = false;
		this.error = null;
		this.mode = "shared";
		this.slug = "";
		this.displayName = "";
		this.database = "";
		this.choice = { by: "self", value: "" };
	}

	declare users: readonly KnownUser[];
	declare busy: boolean;
	declare error: string | null;
	declare mode: NewTenantMode;
	declare slug: string;
	declare displayName: string;
	declare database: string;
	declare choice: TenantUserChoice;

	public override connectedCallback() {
		super.connectedCallback();
		window.addEventListener("keydown", this.onKeyDown);
	}

	public override disconnectedCallback() {
		window.removeEventListener("keydown", this.onKeyDown);
		super.disconnectedCallback();
	}

	protected canSubmit(): boolean {
		return Boolean(this.slug.trim() && this.displayName.trim() && (this.choice.by === "self" || selectorOfChoice(this.choice)));
	}

	protected close() {
		if (this.busy) return;
		this.dispatchEvent(new CustomEvent("new-tenant-cancel"));
	}

	protected onKeyDown = (event: KeyboardEvent) => {
		if (event.key === "Escape") {
			event.preventDefault();
			this.close();
		}
	};

	protected onBackdropClick = (event: Event) => {
		if (event.target === event.currentTarget) {
			this.close();
		}
	};

	protected onCancel = () => {
		this.close();
	};

	protected onSelectMode = (event: Event) => {
		const mode = (event.currentTarget as HTMLElement).dataset.mode as NewTenantMode | undefined;
		if (mode === "shared" || mode === "dedicated") {
			this.mode = mode;
		}
	};

	protected onSlugInput = (event: Event) => {
		this.slug = (event.currentTarget as HTMLInputElement).value;
	};

	protected onDisplayNameInput = (event: Event) => {
		this.displayName = (event.currentTarget as HTMLInputElement).value;
	};

	protected onDatabaseInput = (event: Event) => {
		this.database = (event.currentTarget as HTMLInputElement).value;
	};

	protected onChoice = (event: CustomEvent<TenantUserChoice>) => {
		this.choice = event.detail;
	};

	protected onSubmit = (event: Event) => {
		event.preventDefault();
		if (this.busy || !this.canSubmit()) return;
		const database = this.mode === "dedicated" && this.database.trim() ? this.database.trim() : null;
		this.dispatchEvent(new CustomEvent<NewTenantSubmitDetail>("new-tenant-submit", {
			detail: {
				mode: this.mode,
				slug: this.slug.trim(),
				displayName: this.displayName.trim(),
				database,
				firstAdmin: selectorOfChoice(this.choice)
			}
		}));
	};

	protected override render() {
		const defaultDbPlaceholder = this.slug.trim()
			? `agent_logbook_tenant_${this.slug.trim().replace(/-/g, "_")}`
			: "agent_logbook_tenant_<slug>";

		return html`
		<div
			class="dialog-backdrop"
			data-new-tenant-dialog
			@click=${this.onBackdropClick}
		>
			<div
				aria-labelledby="new-tenant-title"
				aria-modal="true"
				class="dialog-card"
				role="dialog"
			>
				<div class="dialog-header">
					<h2 id="new-tenant-title">New tenant</h2>
					<button
						aria-label="Close dialog"
						class="dialog-close"
						data-dialog-close
						?disabled=${this.busy}
						type="button"
						@click=${this.onCancel}
					>
						×
					</button>
				</div>
				<div
					aria-label="Tenant provisioning mode"
					class="mode-switch"
					role="group"
				>
					<button
						aria-pressed=${String(this.mode === "shared")}
						class=${classMap({ "mode-button": true, active: this.mode === "shared" })}
						data-mode="shared"
						?disabled=${this.busy}
						type="button"
						@click=${this.onSelectMode}
					>
						Shared tenant
					</button>
					<button
						aria-pressed=${String(this.mode === "dedicated")}
						class=${classMap({ "mode-button": true, active: this.mode === "dedicated" })}
						data-mode="dedicated"
						?disabled=${this.busy}
						type="button"
						@click=${this.onSelectMode}
					>
						Dedicated database
					</button>
				</div>
				${when(
					this.mode === "dedicated",
					() => html`
					<p
						class="dialog-note"
						data-dedicated-note
					>
						Registers an operator-provisioned database on the server. The running API does not create or drop databases.
					</p>
					`,
					() => html`
					<p class="dialog-note">
						Creates a new shared tenant in the shared data database with row-level security isolation.
					</p>
					`
				)}
				${when(this.error, () => html`
					<p
						class="dialog-error"
						data-dialog-error
						role="alert"
					>
						${this.error}
					</p>
				`)}
				<form
					class="dialog-form"
					data-create-tenant
					@submit=${this.onSubmit}
				>
					<label class="dialog-field">
						<span class="dialog-label">Slug</span>
						<input
							aria-label="Slug"
							class="access-input"
							?disabled=${this.busy}
							name="slug"
							placeholder="team-slug"
							required
							type="text"
							.value=${this.slug}
							@input=${this.onSlugInput}
						>
					</label>
					<label class="dialog-field">
						<span class="dialog-label">Display name</span>
						<input
							aria-label="Display name"
							class="access-input"
							?disabled=${this.busy}
							name="displayName"
							placeholder="Team name"
							required
							type="text"
							.value=${this.displayName}
							@input=${this.onDisplayNameInput}
						>
					</label>
					${when(this.mode === "dedicated", () => html`
					<label class="dialog-field">
						<span class="dialog-label">Database name (optional)</span>
						<input
							aria-label="Database name"
							class="access-input"
							?disabled=${this.busy}
							name="database"
							placeholder=${defaultDbPlaceholder}
							type="text"
							.value=${this.database}
							@input=${this.onDatabaseInput}
						>
					</label>
					`)}
					<div class="dialog-field">
						<span class="dialog-label">First admin</span>
						<agent-logbook-tenant-user-picker
							allowSelf
							.choice=${this.choice}
							?disabled=${this.busy}
							.users=${this.users}
							@tenant-user-choice=${this.onChoice}
						></agent-logbook-tenant-user-picker>
					</div>
					<div class="dialog-actions">
						<button
							class="access-button"
							data-dialog-cancel
							?disabled=${this.busy}
							type="button"
							@click=${this.onCancel}
						>
							Cancel
						</button>
						<button
							class="access-button primary"
							data-dialog-submit
							?disabled=${this.busy || !this.canSubmit()}
							type="submit"
						>
							${when(
								this.mode === "dedicated",
								() => html`Register dedicated tenant`,
								() => html`Create shared tenant`
							)}
						</button>
					</div>
				</form>
			</div>
		</div>
		`;
	}

	static styles = css`
	:host {
		display: block;
	}
	.dialog-backdrop {
		position: fixed;
		inset: 0;
		z-index: 900;
		display: flex;
		align-items: center;
		justify-content: center;
		padding: 20px;
		background: color-mix(in srgb, var(--page-bg) 68%, transparent);
		backdrop-filter: blur(2px);
	}
	.dialog-card {
		box-sizing: border-box;
		display: flex;
		flex-direction: column;
		gap: 14px;
		width: 100%;
		max-width: 480px;
		padding: 20px 22px;
		border: 1px solid var(--border);
		border-radius: 12px;
		background: var(--surface);
		color: var(--text);
		box-shadow: 0 18px 42px rgba(0, 0, 0, 0.28);
	}
	.dialog-header {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 12px;
	}
	h2 {
		margin: 0;
		font-size: 17px;
		line-height: 1.3;
	}
	.dialog-close {
		width: 28px;
		height: 28px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface-muted);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 16px;
		line-height: 1;
	}
	.dialog-close:hover:not(:disabled) {
		border-color: var(--accent);
	}
	.mode-switch {
		display: grid;
		grid-template-columns: 1fr 1fr;
		gap: 6px;
		padding: 4px;
		border: 1px solid var(--border);
		border-radius: 8px;
		background: var(--page-bg);
	}
	.mode-button {
		padding: 7px 10px;
		border: 1px solid transparent;
		border-radius: 6px;
		background: transparent;
		color: var(--muted);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.mode-button.active {
		border-color: var(--accent);
		background: var(--surface);
		color: var(--text);
	}
	.dialog-note {
		margin: 0;
		font-size: 12px;
		line-height: 1.45;
		color: var(--muted);
	}
	.dialog-error {
		margin: 0;
		padding: 8px 10px;
		border: 1px solid var(--danger);
		border-radius: 6px;
		background: var(--surface-muted);
		font-size: 12px;
		color: var(--danger);
	}
	.dialog-form {
		display: flex;
		flex-direction: column;
		gap: 12px;
	}
	.dialog-field {
		display: flex;
		flex-direction: column;
		gap: 6px;
	}
	.dialog-label {
		font-size: 12px;
		font-weight: 600;
	}
	agent-logbook-tenant-user-picker {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.access-select {
		flex: 0 0 auto;
		width: 150px;
		--select-bg: var(--page-bg);
	}
	.access-select.grow {
		flex: 1 1 200px;
	}
	.access-input {
		box-sizing: border-box;
		flex: 1 1 auto;
		width: 100%;
		min-width: 140px;
		padding: 7px 10px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--page-bg);
		color: var(--text);
		font: inherit;
		font-size: 13px;
	}
	.dialog-actions {
		display: flex;
		justify-content: flex-end;
		gap: 8px;
		margin-top: 4px;
	}
	.access-button {
		padding: 7px 14px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface-muted);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.access-button:hover:not(:disabled) {
		border-color: var(--accent);
	}
	.access-button:disabled {
		opacity: 0.6;
		cursor: default;
	}
	.access-button.primary {
		border-color: var(--accent);
		background: var(--accent);
		color: var(--on-accent);
	}
	`;
}

customElements.define("agent-logbook-new-tenant-dialog", NewTenantDialog);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-new-tenant-dialog": NewTenantDialog;
	}
	interface HTMLElementEventMap {
		"new-tenant-submit": CustomEvent<NewTenantSubmitDetail>;
		"new-tenant-cancel": CustomEvent<void>;
	}
}
