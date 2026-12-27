import { LitElement, css, html, type PropertyValues } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import type { LogbookSearchSelect, PopoverSearchSelectOption } from "./theme-studio/search-select.js";

import {
	DEFAULT_PROJECT_GROUP_COLOR,
	PROJECT_GROUP_COLORS,
	PROJECT_GROUP_ICON_ACCEPT,
	PROJECT_GROUP_ICON_MAX_BYTES,
	PROJECT_GROUP_ICON_MIME_TYPES,
	buildProjectGroupIconUrl,
	normalizeProjectGroupColor,
	type CreateProjectGroupRpcRequest,
	type EditProjectGroupRpcRequest,
	type ProjectGroupColorToken,
	type ProjectGroupRecord
} from "../models.js";
import { issueBrowserControlStyles, issueBrowserTypographyStyles } from "../styles/issue-browser-shared-styles.js";
import { AuthenticatedImageController } from "../services/authenticated-image.js";
import {
	DEFAULT_PROJECT_GROUP_ICON,
	PROJECT_GROUP_ICON_KEYS,
	normalizeProjectGroupIconKey,
	renderIcon,
	renderProjectGroupIcon,
	type ProjectGroupIconKey
} from "./icons.js";

export type ProjectGroupDialogSaveDetail =
	| {
			mode: "create";
			request: CreateProjectGroupRpcRequest;
			customIconFile?: File | null;
	  }
	| {
			mode: "edit";
			request: EditProjectGroupRpcRequest;
			customIconFile?: File | null;
			removeCustomIcon?: boolean;
	  };

export class ProjectGroupDialog extends LitElement {
	static override properties = {
		group: { attribute: false },
		availableGroups: { attribute: false },
		customIconUrl: { attribute: false },
		saving: { type: Boolean },
		error: { type: String },
		draftName: { state: true },
		draftDescription: { state: true },
		draftParentGroupId: { state: true },
		draftColor: { state: true },
		draftIcon: { state: true },
		draftSortOrder: { state: true },
		iconQuery: { state: true },
		pendingIconFile: { state: true },
		pendingIconPreviewUrl: { state: true },
		removeExistingCustomIcon: { state: true },
		validationError: { state: true }
	};

	constructor() {
		super();
		this.group = null;
		this.availableGroups = [];
		this.customIconUrl = null;
		this.saving = false;
		this.error = "";
		this.draftName = "";
		this.draftDescription = "";
		this.draftParentGroupId = "";
		this.draftColor = DEFAULT_PROJECT_GROUP_COLOR;
		this.draftIcon = DEFAULT_PROJECT_GROUP_ICON;
		this.draftSortOrder = "0";
		this.iconQuery = "";
		this.pendingIconFile = null;
		this.pendingIconPreviewUrl = null;
		this.removeExistingCustomIcon = false;
		this.validationError = "";
		this.authImages = new AuthenticatedImageController(this);
	}

	public group: ProjectGroupRecord | null;
	public availableGroups: ProjectGroupRecord[];
	public customIconUrl: string | null;
	public saving: boolean;
	public error: string;
	protected draftName: string;
	protected draftDescription: string;
	protected draftParentGroupId: string;
	protected draftColor: ProjectGroupColorToken;
	protected draftIcon: ProjectGroupIconKey;
	protected draftSortOrder: string;
	protected iconQuery: string;
	protected pendingIconFile: File | null;
	protected pendingIconPreviewUrl: string | null;
	protected removeExistingCustomIcon: boolean;
	protected validationError: string;
	protected readonly authImages: AuthenticatedImageController;

	public override disconnectedCallback() {
		this.clearPendingIconPreview();
		super.disconnectedCallback();
	}

	protected clearPendingIconPreview() {
		if (this.pendingIconPreviewUrl && typeof URL.revokeObjectURL === "function") {
			URL.revokeObjectURL(this.pendingIconPreviewUrl);
		}
		this.pendingIconPreviewUrl = null;
	}

	protected getActiveCustomIconUrl(): string | null {
		if (this.pendingIconPreviewUrl) {
			return this.pendingIconPreviewUrl;
		}
		if (!this.removeExistingCustomIcon && this.group?.customIconHash) {
			const rawUrl = this.customIconUrl || buildProjectGroupIconUrl(this.group.id, this.group.customIconHash);
			return this.authImages.resolve(rawUrl);
		}
		return null;
	}

	protected override willUpdate(changed: PropertyValues) {
		if (changed.has("group")) {
			const group = this.group;
			this.clearPendingIconPreview();
			this.draftName = group?.name ?? "";
			this.draftDescription = group?.description ?? "";
			this.draftParentGroupId = group?.parentGroupId ?? "";
			this.draftColor = normalizeProjectGroupColor(group?.color);
			this.draftIcon = normalizeProjectGroupIconKey(group?.icon);
			this.draftSortOrder = String(group?.sortOrder ?? 0);
			this.iconQuery = "";
			this.pendingIconFile = null;
			this.removeExistingCustomIcon = false;
			this.validationError = "";
		}
	}

	protected override updated() {
		const dialog = this.renderRoot.querySelector("dialog");
		if (dialog && !dialog.open) {
			if (typeof dialog.showModal === "function") {
				dialog.showModal();
			} else {
				dialog.setAttribute("open", "");
			}
		}
	}

	protected onNameInput(event: Event) {
		this.draftName = (event.target as HTMLInputElement).value;
		this.validationError = "";
	}

	protected onDescriptionInput(event: Event) {
		this.draftDescription = (event.target as HTMLInputElement).value;
	}

	protected onParentGroupChange(event: Event) {
		const select = event.currentTarget as LogbookSearchSelect;
		this.draftParentGroupId = select.value;
	}

	protected getExcludedParentGroupIds(groupId: string): Set<string> {
		const childrenByParent = new Map<string, string[]>();
		for (const candidate of this.availableGroups) {
			if (!candidate.parentGroupId) {
				continue;
			}
			const list = childrenByParent.get(candidate.parentGroupId);
			if (list) {
				list.push(candidate.id);
			} else {
				childrenByParent.set(candidate.parentGroupId, [candidate.id]);
			}
		}
		const excluded = new Set<string>([groupId]);
		const stack = [groupId];
		while (stack.length > 0) {
			const currentId = stack.pop()!;
			for (const childId of childrenByParent.get(currentId) ?? []) {
				if (!excluded.has(childId)) {
					excluded.add(childId);
					stack.push(childId);
				}
			}
		}
		return excluded;
	}

	protected getGroupAncestorDescription(group: ProjectGroupRecord, byId: Map<string, ProjectGroupRecord>): string | null {
		const names: string[] = [];
		const visited = new Set<string>([group.id]);
		let currentParentId = group.parentGroupId ?? null;
		while (currentParentId && !visited.has(currentParentId)) {
			visited.add(currentParentId);
			const parent = byId.get(currentParentId);
			if (!parent) {
				break;
			}
			names.unshift(parent.name);
			currentParentId = parent.parentGroupId ?? null;
		}
		return names.length > 0 ? `In ${names.join(" / ")}` : null;
	}

	protected buildParentGroupOptions(): PopoverSearchSelectOption[] {
		const excluded = this.group ? this.getExcludedParentGroupIds(this.group.id) : new Set<string>();
		const byId = new Map(this.availableGroups.map((candidate) => [candidate.id, candidate]));
		const options: PopoverSearchSelectOption[] = [
			{ value: "", label: "None (top-level)" }
		];
		for (const candidate of this.availableGroups) {
			if (excluded.has(candidate.id)) {
				continue;
			}
			const description = this.getGroupAncestorDescription(candidate, byId);
			options.push({
				value: candidate.id,
				label: candidate.name,
				...(description ? { description } : {})
			});
		}
		return options;
	}

	protected onSortOrderInput(event: Event) {
		this.draftSortOrder = (event.target as HTMLInputElement).value;
	}

	protected onIconSearchInput(event: Event) {
		this.iconQuery = (event.target as HTMLInputElement).value;
	}

	protected onCustomIconFileChange(event: Event) {
		const input = event.target as HTMLInputElement;
		const file = input.files?.[0] ?? null;
		input.value = "";
		if (!file) {
			return;
		}
		if (
			file.type &&
			!(PROJECT_GROUP_ICON_MIME_TYPES as readonly string[]).includes(file.type.toLowerCase())
		) {
			this.validationError = "Custom icon must be a PNG, JPEG, WebP, GIF, or AVIF image.";
			return;
		}
		if (file.size > PROJECT_GROUP_ICON_MAX_BYTES) {
			this.validationError = "Custom icon must be 1 MB or smaller.";
			return;
		}
		this.validationError = "";
		this.clearPendingIconPreview();
		this.pendingIconFile = file;
		this.removeExistingCustomIcon = false;
		if (typeof URL.createObjectURL === "function") {
			this.pendingIconPreviewUrl = URL.createObjectURL(file);
		}
	}

	protected onRemoveCustomIcon() {
		this.clearPendingIconPreview();
		this.pendingIconFile = null;
		this.removeExistingCustomIcon = Boolean(this.group?.customIconHash);
		this.validationError = "";
	}

	protected onSelectColor(event: Event) {
		const token = (event.currentTarget as HTMLElement).dataset.groupColorOption;
		if (!token) {
			return;
		}
		this.draftColor = normalizeProjectGroupColor(token);
	}

	protected onSelectIcon(event: Event) {
		const key = (event.currentTarget as HTMLElement).dataset.groupIconOption;
		if (!key) {
			return;
		}
		this.draftIcon = normalizeProjectGroupIconKey(key);
	}

	protected onCancel(event?: Event) {
		event?.preventDefault();
		if (this.saving) {
			return;
		}
		this.clearPendingIconPreview();
		this.pendingIconFile = null;
		this.dispatchEvent(new CustomEvent("project-group-cancel", { bubbles: true, composed: true }));
	}

	protected onSubmit(event: Event) {
		event.preventDefault();
		const trimmedName = this.draftName.trim();
		if (!trimmedName) {
			this.validationError = "Project group name is required.";
			return;
		}
		const trimmedDescription = this.draftDescription.trim();
		const parsedSort = Number.parseInt(this.draftSortOrder.trim(), 10);
		const sortOrder = Number.isFinite(parsedSort) ? parsedSort : 0;
		const selectedParentId = this.draftParentGroupId.trim() || null;
		const previousParentId = this.group?.parentGroupId ?? null;
		const clearParentGroup = selectedParentId === null && previousParentId !== null;

		const detail: ProjectGroupDialogSaveDetail = this.group
			? {
					mode: "edit",
					request: {
						groupId: this.group.id,
						name: trimmedName,
						description: trimmedDescription.length > 0 ? trimmedDescription : null,
						clearDescription: trimmedDescription.length === 0 && Boolean(this.group.description),
						color: this.draftColor,
						icon: this.draftIcon,
						sortOrder,
						...(clearParentGroup
							? { clearParentGroup: true }
							: selectedParentId
								? { parentGroupId: selectedParentId }
								: {})
					},
					customIconFile: this.pendingIconFile,
					removeCustomIcon:
						this.removeExistingCustomIcon && !this.pendingIconFile && Boolean(this.group.customIconHash)
				}
			: {
					mode: "create",
					request: {
						name: trimmedName,
						...(trimmedDescription.length > 0 ? { description: trimmedDescription } : {}),
						color: this.draftColor,
						icon: this.draftIcon,
						sortOrder,
						...(selectedParentId ? { parentGroupId: selectedParentId } : {})
					},
					customIconFile: this.pendingIconFile
				};

		this.dispatchEvent(
			new CustomEvent<ProjectGroupDialogSaveDetail>("project-group-save", {
				bubbles: true,
				composed: true,
				detail
			})
		);
	}

	override render() {
		const isEdit = Boolean(this.group);
		const iconSearch = this.iconQuery.trim().toLowerCase();
		const visibleIcons = iconSearch
			? PROJECT_GROUP_ICON_KEYS.filter((key) => key.includes(iconSearch))
			: PROJECT_GROUP_ICON_KEYS;
		const displayError = this.validationError || this.error;
		const previewStyle = `--preview-accent:var(--group-color-${this.draftColor});--preview-bg:var(--group-panel-bg-${this.draftColor})`;
		const activeCustomIconUrl = this.getActiveCustomIconUrl();
		const hasCustomIcon = Boolean(
			this.pendingIconFile || (this.group?.customIconHash && !this.removeExistingCustomIcon)
		);
		const parentGroupOptions = this.buildParentGroupOptions();

		return html`
		<dialog
			aria-labelledby="project-group-dialog-title"
			class="group-dialog"
			@cancel=${this.onCancel}
		>
			<form
				class="group-dialog-form"
				@submit=${this.onSubmit}
			>
				<div class="group-dialog-head">
					<div>
						<h2 id="project-group-dialog-title">
							${when(isEdit, () => html`Edit project group`, () => html`New project group`)}
						</h2>
						<p class="small-copy">Organize related projects under one expandable chooser card.</p>
					</div>
					<button
						aria-label="Close dialog"
						class="dialog-close"
						type="button"
						?disabled=${this.saving}
						@click=${this.onCancel}
					>
						${renderIcon("close", { size: 16 })}
					</button>
				</div>
				<div
					class="group-preview"
					style=${previewStyle}
				>
					<span class="group-preview-icon">
						${when(
							activeCustomIconUrl,
							(src) => html`
							<img
								alt=""
								class="group-preview-custom-icon"
								data-group-preview-custom-icon
								src=${src}
							/>
							`,
							() => renderProjectGroupIcon(this.draftIcon, { size: 18 })
						)}
					</span>
					<div class="group-preview-copy">
						<strong>${this.draftName.trim() || "Untitled group"}</strong>
						${when(
							this.draftDescription.trim().length > 0,
							() => html`<span>${this.draftDescription.trim()}</span>`
						)}
					</div>
				</div>
				<div class="field-row">
					<label class="field">
						<span class="field-label">Name</span>
						<input
							data-group-name
							maxlength="120"
							placeholder="e.g. Shipyard"
							required
							type="text"
							.value=${this.draftName}
							@input=${this.onNameInput}
						/>
					</label>
					<label class="field field-sort">
						<span class="field-label">Sort order</span>
						<input
							data-group-sort-order
							step="1"
							type="number"
							.value=${this.draftSortOrder}
							@input=${this.onSortOrderInput}
						/>
					</label>
				</div>
				<label class="field">
					<span class="field-label">Description</span>
					<input
						data-group-description
						maxlength="240"
						placeholder="Optional short summary"
						type="text"
						.value=${this.draftDescription}
						@input=${this.onDescriptionInput}
					/>
				</label>
				<div class="field">
					<span class="field-label">Parent group</span>
					<logbook-search-select
						class="parent-group-select"
						data-group-parent-select
						?disabled=${this.saving}
						empty-text="No matching groups."
						label="Parent group"
						.options=${parentGroupOptions}
						placeholder="None (top-level)"
						search-placeholder="Search groups…"
						.value=${this.draftParentGroupId}
						@change=${this.onParentGroupChange}
					></logbook-search-select>
				</div>
				<div class="field">
					<span class="field-label">Accent color</span>
					<div
						aria-label="Project group accent color"
						class="color-grid"
						role="group"
					>
						${map(PROJECT_GROUP_COLORS, (token) => html`
						<button
							aria-pressed=${String(this.draftColor === token)}
							class=${classMap({ "color-chip": true, selected: this.draftColor === token })}
							data-group-color-option=${token}
							style=${`--chip-color:var(--group-color-${token})`}
							type="button"
							@click=${this.onSelectColor}
						>
							<span class="color-dot"></span>
							<span>${token}</span>
						</button>
						`)}
					</div>
				</div>
				<div class="field">
					<span class="field-label">Custom icon image</span>
					<div class="custom-icon-controls">
						<input
							accept=${PROJECT_GROUP_ICON_ACCEPT}
							class="custom-icon-input"
							data-group-custom-icon-input
							id="project-group-custom-icon-input"
							type="file"
							?disabled=${this.saving}
							@change=${this.onCustomIconFileChange}
						/>
						<label
							class="dialog-btn"
							for="project-group-custom-icon-input"
						>
							${when(hasCustomIcon, () => html`Replace image`, () => html`Upload image`)}
						</label>
						${when(
							hasCustomIcon,
							() => html`
							<button
								class="dialog-btn"
								data-remove-group-custom-icon
								type="button"
								?disabled=${this.saving}
								@click=${this.onRemoveCustomIcon}
							>
								Remove custom icon
							</button>
							`
						)}
						<span class="small-copy custom-icon-status">
							${when(
								this.pendingIconFile,
								(file) => html`${file.name}`,
								() => when(
									hasCustomIcon,
									() => html`Custom icon set`,
									() => html`PNG, JPEG, WebP, GIF, or AVIF (max 1 MB)`
								)
							)}
						</span>
					</div>
				</div>
				<div class="field">
					<div class="icon-picker-head">
						<span class="field-label">Fallback icon (${this.draftIcon})</span>
						<input
							aria-label="Filter icons"
							class="icon-search"
							data-group-icon-search
							placeholder="Filter Lucide icons…"
							type="search"
							.value=${this.iconQuery}
							@input=${this.onIconSearchInput}
						/>
					</div>
					${when(
						visibleIcons.length > 0,
						() => html`
						<div
							aria-label="Project group icon"
							class="icon-grid"
							role="group"
						>
							${map(visibleIcons, (key) => html`
							<button
								aria-label=${key}
								aria-pressed=${String(this.draftIcon === key)}
								class=${classMap({ "icon-option": true, selected: this.draftIcon === key })}
								data-group-icon-option=${key}
								title=${key}
								type="button"
								@click=${this.onSelectIcon}
							>
								${renderProjectGroupIcon(key, { size: 16 })}
							</button>
							`)}
						</div>
						`,
						() => html`<div class="small-copy">No icons match "${this.iconQuery.trim()}".</div>`
					)}
				</div>
				${when(
					displayError.length > 0,
					() => html`<div class="dialog-error" role="alert">${displayError}</div>`
				)}
				<div class="dialog-actions">
					<button
						class="dialog-btn"
						data-cancel-project-group
						type="button"
						?disabled=${this.saving}
						@click=${this.onCancel}
					>
						Cancel
					</button>
					<button
						class="dialog-btn primary"
						data-save-project-group
						type="submit"
						?disabled=${this.saving}
					>
						${renderIcon("save", { size: 14 })}
						<span>${when(isEdit, () => html`Save changes`, () => html`Create group`)}</span>
					</button>
				</div>
			</form>
		</dialog>
		`;
	}

	static override styles = [
		issueBrowserTypographyStyles,
		issueBrowserControlStyles,
		css`
		.group-dialog {
			width: min(620px, calc(100vw - 32px));
			max-height: calc(100vh - 32px);
			padding: 0;
			border: 1px solid var(--border);
			border-radius: 12px;
			background: var(--surface);
			color: var(--text);
			box-shadow: 0 18px 48px var(--shadow);
		}
		.group-dialog::backdrop {
			background: var(--overlay-backdrop);
		}
		.group-dialog-form {
			display: grid;
			gap: 16px;
			padding: 20px 22px;
		}
		.group-dialog-head {
			display: flex;
			gap: 12px;
			justify-content: space-between;
			align-items: start;
		}
		.group-dialog-head h2 {
			font-size: 18px;
		}
		.dialog-close {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			width: 30px;
			height: 30px;
			padding: 0;
			border: 1px solid var(--border-muted);
			border-radius: 6px;
			background: transparent;
			color: var(--muted);
			cursor: pointer;
		}
		.dialog-close:hover {
			border-color: var(--border);
			color: var(--text);
		}
		.group-preview {
			display: flex;
			gap: 12px;
			align-items: center;
			padding: 12px 14px;
			border: 1px solid color-mix(in srgb, var(--preview-accent) 38%, var(--border));
			border-radius: 8px;
			background: var(--preview-bg);
		}
		.group-preview-icon {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			width: 34px;
			height: 34px;
			border-radius: 8px;
			background: color-mix(in srgb, var(--preview-accent) 16%, var(--surface));
			color: var(--preview-accent);
			flex-shrink: 0;
			overflow: hidden;
		}
		.group-preview-custom-icon {
			display: block;
			width: 100%;
			height: 100%;
			border-radius: inherit;
			object-fit: cover;
		}
		.custom-icon-controls {
			display: flex;
			flex-wrap: wrap;
			gap: 8px;
			align-items: center;
		}
		.custom-icon-input {
			position: absolute;
			width: 1px;
			height: 1px;
			padding: 0;
			margin: -1px;
			overflow: hidden;
			clip: rect(0, 0, 0, 0);
			white-space: nowrap;
			border: 0;
		}
		.custom-icon-status {
			min-width: 0;
			overflow: hidden;
			text-overflow: ellipsis;
		}
		.group-preview-copy {
			display: grid;
			gap: 2px;
			min-width: 0;
		}
		.group-preview-copy strong {
			font-size: 14px;
		}
		.group-preview-copy span {
			color: var(--muted);
			font-size: 12px;
		}
		.field-row {
			display: grid;
			grid-template-columns: 1fr 120px;
			gap: 12px;
		}
		.field {
			display: grid;
			gap: 6px;
		}
		.field-label {
			color: var(--muted);
			font-size: 12px;
			font-weight: 600;
		}
		.parent-group-select {
			width: 100%;
		}
		.color-grid {
			display: flex;
			flex-wrap: wrap;
			gap: 6px;
		}
		.color-chip {
			display: inline-flex;
			align-items: center;
			gap: 6px;
			padding: 5px 9px;
			border: 1px solid var(--border-muted);
			border-radius: 999px;
			background: var(--surface);
			color: var(--text);
			font-size: 12px;
			cursor: pointer;
		}
		.color-chip:hover {
			border-color: var(--chip-color);
		}
		.color-chip.selected {
			border-color: var(--chip-color);
			background: color-mix(in srgb, var(--chip-color) 14%, var(--surface));
			font-weight: 600;
		}
		.color-dot {
			width: 10px;
			height: 10px;
			border-radius: 999px;
			background: var(--chip-color);
		}
		.icon-picker-head {
			display: flex;
			gap: 12px;
			justify-content: space-between;
			align-items: center;
		}
		.icon-search {
			max-width: 220px;
			padding: 6px 10px;
			font-size: 12px;
		}
		.icon-grid {
			display: grid;
			grid-template-columns: repeat(auto-fill, minmax(36px, 1fr));
			gap: 6px;
			max-height: 176px;
			overflow-y: auto;
			padding: 8px;
			border: 1px solid var(--border-muted);
			border-radius: 8px;
			background: var(--surface-muted);
		}
		.icon-option {
			display: inline-flex;
			align-items: center;
			justify-content: center;
			height: 34px;
			padding: 0;
			border: 1px solid transparent;
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			cursor: pointer;
		}
		.icon-option:hover {
			border-color: var(--border);
		}
		.icon-option.selected {
			border-color: var(--accent);
			background: var(--accent-soft);
			color: var(--accent-text);
		}
		.dialog-error {
			padding: 10px 12px;
			border: 1px solid color-mix(in srgb, var(--danger) 30%, transparent);
			border-radius: 6px;
			background: var(--danger-bg);
			color: var(--danger);
			font-size: 13px;
		}
		.dialog-actions {
			display: flex;
			gap: 8px;
			justify-content: flex-end;
			padding-top: 4px;
		}
		.dialog-btn {
			display: inline-flex;
			align-items: center;
			gap: 6px;
			min-height: 34px;
			padding: 0 14px;
			border: 1px solid var(--border);
			border-radius: 6px;
			background: var(--surface);
			color: var(--text);
			font-size: 13px;
			font-weight: 600;
			cursor: pointer;
		}
		.dialog-btn.primary {
			border-color: var(--accent);
			background: var(--accent);
			color: var(--on-accent);
		}
		.dialog-btn:disabled {
			opacity: 0.6;
			cursor: default;
		}
		`
	];
}

customElements.define("agent-logbook-project-group-dialog", ProjectGroupDialog);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-project-group-dialog": ProjectGroupDialog;
	}
	interface HTMLElementEventMap {
		"project-group-save": CustomEvent<ProjectGroupDialogSaveDetail>;
		"project-group-cancel": CustomEvent<void>;
	}
}
