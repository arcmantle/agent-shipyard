import "./canvas-params-form.js";
import "./image-cropper.js";
import "./popover.js";

import { LitElement, css, html, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { live } from "lit/directives/live.js";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import {
	DESIGN_TOKENS,
	backgroundModeUsesCanvas,
	backgroundModeUsesImage,
	formatSizeTokenValue,
	normalizeBackgroundImageFit,
	normalizeColorInput,
	parseSizeTokenValue,
	type BackgroundAssetItem,
	type CanvasParameterEntry,
	type CanvasScriptItem,
	type SizeTokenMeta,
	type ThemeBackgroundMode,
	type ThemeBaseMode,
	type ThemeDraftState,
	type ThemeItem
} from "@arcmantle/theme-studio";
import { LOGBOOK_DEFAULT_SIZE_TOKENS, LOGBOOK_SIZE_TOKENS } from "../../services/theme-bridge.js";
import { themeStudioBaseStyles, themeStudioLayoutStyles } from "./studio-styles.js";
import type { CanvasParamsChangeDetail } from "./canvas-params-form.js";
import type { CropChangeDetail } from "./image-cropper.js";
import type { LogbookSelect, PopoverSelectOption } from "./popover.js";

export type { ThemeDraftState };

const BASE_MODE_OPTIONS: readonly PopoverSelectOption[] = [
	{ value: "dark", label: "Dark Mode" },
	{ value: "light", label: "Light Mode" }
];

const BACKGROUND_MODE_OPTIONS: readonly PopoverSelectOption[] = [
	{ value: "none", label: "Solid Color (No Backdrop)" },
	{ value: "image", label: "Uploaded Background Image" },
	{ value: "canvas", label: "Animated TypeScript Canvas" },
	{ value: "image-canvas", label: "Image + Animated Canvas" }
];

const IMAGE_FIT_OPTIONS: readonly PopoverSelectOption[] = [
	{ value: "cover", label: "Fill (crop edges to cover)" },
	{ value: "contain", label: "Fit (show whole image)" },
	{ value: "stretch", label: "Stretch" },
	{ value: "center", label: "Center (original size)" },
	{ value: "tile", label: "Tile (repeat)" }
];

export class ThemeStudioThemesTab extends LitElement {
	static properties = {
		themes: { attribute: false },
		backgrounds: { attribute: false },
		scripts: { attribute: false },
		draft: { attribute: false },
		selectedScriptParams: { attribute: false },
		hasDraftPreview: { type: Boolean },
		busy: { type: Boolean }
	};

	public themes: readonly ThemeItem[] = [];
	public backgrounds: readonly BackgroundAssetItem[] = [];
	public scripts: readonly CanvasScriptItem[] = [];
	public draft: ThemeDraftState | null = null;
	public selectedScriptParams: readonly CanvasParameterEntry[] = [];
	public hasDraftPreview = false;
	public busy = false;

	protected emit<T>(name: string, detail?: T): void {
		this.dispatchEvent(
			new CustomEvent<T>(name, {
				detail,
				bubbles: true,
				composed: true
			})
		);
	}

	protected formatCanvasScriptSuffix(theme: ThemeItem): string {
		const scriptName = theme.canvasScriptName ?? this.scripts.find((s) => s.id === theme.canvasScriptId)?.name;
		return scriptName ? ` (${scriptName})` : "";
	}

	protected handleSelectThemeClick(event: Event): void {
		const id = (event.currentTarget as HTMLElement).dataset.themeId;
		if (id) {
			this.emit("theme-select", { id });
		}
	}

	protected handleUseThemeClick(event: Event): void {
		event.stopPropagation();
		const id = (event.currentTarget as HTMLElement).dataset.themeId;
		if (id) {
			this.emit("theme-activate", { id });
		}
	}

	protected handleFieldChange(field: keyof ThemeDraftState, value: unknown): void {
		this.emit("theme-draft-change", { field, value });
	}

	protected handleTokenInput(event: Event): void {
		const input = event.target as HTMLInputElement;
		const key = input.dataset.tokenKey;
		if (key) {
			this.emit("theme-token-change", { key, value: input.value });
		}
	}

	protected handleSizeSliderInput(meta: SizeTokenMeta, event: Event): void {
		const input = event.target as HTMLInputElement;
		const numeric = Number(input.value);
		if (Number.isFinite(numeric)) {
			this.emit("theme-token-change", {
				key: meta.key,
				value: formatSizeTokenValue(numeric, meta)
			});
		}
	}

	protected handleBaseModeChange(event: Event): void {
		const val = (event.target as LogbookSelect).value;
		this.handleFieldChange("baseMode", val === "light" ? "light" : "dark");
	}

	protected handleBackgroundModeChange(event: Event): void {
		const val = (event.target as LogbookSelect).value;
		const nextMode: ThemeBackgroundMode =
			val === "image" || val === "canvas" || val === "image-canvas" ? val : "none";
		this.handleFieldChange("backgroundMode", nextMode);
	}

	protected handleBackgroundImageChange(event: Event): void {
		this.handleFieldChange("backgroundImageId", (event.target as LogbookSelect).value || null);
	}

	protected handleImageFitChange(event: Event): void {
		this.handleFieldChange("backgroundImageFit", normalizeBackgroundImageFit((event.target as LogbookSelect).value));
	}

	protected handleCropChange(event: CustomEvent<CropChangeDetail>): void {
		this.handleFieldChange("backgroundImageCrop", event.detail.crop);
	}

	protected handleCanvasScriptChange(event: Event): void {
		this.handleFieldChange("canvasScriptId", (event.target as LogbookSelect).value || null);
	}

	protected handleCanvasParamsChange(event: CustomEvent<CanvasParamsChangeDetail>): void {
		this.emit("theme-canvas-params-change", event.detail);
	}

	protected handleSaveActivateClick(): void {
		this.emit("theme-save", { activate: true });
	}

	protected handleSaveOnlyClick(): void {
		this.emit("theme-save", { activate: false });
	}

	protected handleDeleteThemeClick(): void {
		this.emit("theme-delete");
	}

	override render(): TemplateResult {
		const draft = this.draft;
		if (!draft) {
			return html``;
		}

		const selectedScript = this.scripts.find((s) => s.id === draft.canvasScriptId);
		const selectedImage = this.backgrounds.find((b) => b.id === draft.backgroundImageId);

		return html`
			<div class="split">
				<aside class="card">
					<div class="item-head list-header">
						<h2>Themes</h2>
						<button
							type="button"
							class="button primary compact-btn"
							data-action="clone-theme"
							@click=${() => this.emit("theme-clone")}
						>
							+ Clone New
						</button>
					</div>
					<p class="sub">Dark and Light presets are built in. Edit tokens or clone to create a custom theme.</p>
					${map(
						this.themes,
						(theme) => html`
							<div
								class=${classMap({ "list-item": true, selected: draft.editingThemeId === theme.id })}
								data-theme-id=${theme.id}
								@click=${this.handleSelectThemeClick}
							>
								<div class="item-head">
									<strong class="item-title">${theme.name}</strong>
									${when(
										theme.isActive,
										() => html`<span class="pill active-pill">Active</span>`,
										() => html`
											<button
												type="button"
												class="button tiny-btn"
												data-action="use-theme"
												data-theme-id=${theme.id}
												?disabled=${this.busy}
												@click=${this.handleUseThemeClick}
											>
												Use
											</button>
										`
									)}
								</div>
								<div class="item-meta">
									${theme.baseMode} · bg: ${theme.backgroundMode}${when(
										backgroundModeUsesCanvas(theme.backgroundMode) && Boolean(theme.canvasScriptId),
										() => this.formatCanvasScriptSuffix(theme)
									)}
								</div>
								<div class="swatch-bar">
									<span class="swatch" style=${`background:${theme.tokens["--bg-canvas"] || "var(--bg-canvas)"}`}></span>
									<span class="swatch" style=${`background:${theme.tokens["--bg-surface"] || "var(--bg-surface)"}`}></span>
									<span class="swatch" style=${`background:${theme.tokens["--accent"] || "var(--accent)"}`}></span>
									<span class="swatch" style=${`background:${theme.tokens["--text-primary"] || "var(--text-primary)"}`}></span>
								</div>
							</div>
						`
					)}
				</aside>

				<section class="card">
					<div class="theme-head">
						<div>
							<h2>
								${when(
									Boolean(draft.editingThemeId),
									() => html`Edit Theme: ${draft.name}`,
									() => html`New Custom Theme`
								)}
							</h2>
							<p class="sub">Changes preview live across the workspace as you edit tokens or backdrop settings.</p>
						</div>
						<div class="theme-actions">
							<button
								class="button primary"
								data-action="save-activate-theme"
								?disabled=${this.busy}
								type="button"
								@click=${this.handleSaveActivateClick}
							>
								Save &amp; Activate
							</button>
							<button
								class="button"
								data-action="save-theme"
								?disabled=${this.busy}
								type="button"
								@click=${this.handleSaveOnlyClick}
							>
								Save Only
							</button>
							${when(
								Boolean(draft.editingThemeId) && !draft.isSystem,
								() => html`
								<button
									class="button danger"
									data-action="delete-theme"
									?disabled=${this.busy}
									type="button"
									@click=${this.handleDeleteThemeClick}
								>
									Delete Theme
								</button>
								`
							)}
						</div>
					</div>

					${when(
						this.hasDraftPreview,
						() => html`
						<div
							class="draft-notice"
							role="status"
						>
							Previewing unsaved changes. Select Save &amp; Activate to apply them permanently.
						</div>
						`
					)}

					<div class="grid">
						<div>
							<label class="field-label" for="theme-name">Theme Name</label>
							<input
								id="theme-name"
								type="text"
								class="text-input"
								.value=${live(draft.name)}
								@input=${(e: Event) => this.handleFieldChange("name", (e.target as HTMLInputElement).value)}
							/>
						</div>
						<div>
							<label
								class="field-label"
								for="theme-base-mode"
							>
								Base Color Scheme
							</label>
							<logbook-select
								aria-label="Base Color Scheme"
								id="theme-base-mode"
								.options=${BASE_MODE_OPTIONS}
								.value=${live(draft.baseMode)}
								@change=${this.handleBaseModeChange}
							></logbook-select>
						</div>
						<div>
							<label
								class="field-label"
								for="theme-bg-mode"
							>
								Site-Wide Background Layer
							</label>
							<logbook-select
								aria-label="Site-Wide Background Layer"
								id="theme-bg-mode"
								.options=${BACKGROUND_MODE_OPTIONS}
								.value=${live(draft.backgroundMode)}
								@change=${this.handleBackgroundModeChange}
							></logbook-select>
						</div>
						${when(
							backgroundModeUsesImage(draft.backgroundMode),
							() => html`
							<div>
								<label
									class="field-label"
									for="theme-bg-image"
								>
									Background Image
								</label>
								<logbook-select
									aria-label="Background Image"
									id="theme-bg-image"
									.options=${[
										{ value: "", label: "(Choose an uploaded image)" },
										...this.backgrounds.map((b) => ({ value: b.id, label: b.fileName }))
									]}
									.value=${live(draft.backgroundImageId ?? "")}
									@change=${this.handleBackgroundImageChange}
								></logbook-select>
							</div>
							<div>
								<label
									class="field-label"
									for="theme-bg-fit"
								>
									Image Layout
								</label>
								<logbook-select
									aria-label="Image Layout"
									id="theme-bg-fit"
									.options=${IMAGE_FIT_OPTIONS}
									.value=${live(draft.backgroundImageFit)}
									@change=${this.handleImageFitChange}
								></logbook-select>
							</div>
							`
						)}
						${when(
							backgroundModeUsesCanvas(draft.backgroundMode),
							() => html`
							<div>
								<label
									class="field-label"
									for="theme-canvas-script"
								>
									Canvas Animation Script
								</label>
								<logbook-select
									aria-label="Canvas Animation Script"
									id="theme-canvas-script"
									.options=${[
										{ value: "", label: "(Choose a TypeScript script)" },
										...this.scripts.map((s) => ({ value: s.id, label: s.name }))
									]}
									.value=${live(draft.canvasScriptId ?? "")}
									@change=${this.handleCanvasScriptChange}
								></logbook-select>
							</div>
							`
						)}
					</div>

					${when(
						backgroundModeUsesImage(draft.backgroundMode) && selectedImage !== undefined,
						() => html`
							<div class="section-sep">Image Crop</div>
							<theme-image-cropper
								.src=${selectedImage!.url}
								.crop=${draft.backgroundImageCrop}
								?disabled=${this.busy}
								@crop-change=${this.handleCropChange}
							></theme-image-cropper>
						`
					)}

					${when(
						draft.backgroundMode !== "none",
						() => html`
							<div class="section-sep">Backdrop &amp; Glass Surface Controls</div>
							<div class="grid">
								<div>
									<label class="field-label" for="bg-opacity">
										Background Opacity (${Math.round(draft.backgroundOpacity * 100)}%)
									</label>
									<input
										id="bg-opacity"
										type="range"
										min="0.1"
										max="1"
										step="0.05"
										.value=${live(String(draft.backgroundOpacity))}
										@input=${(e: Event) =>
											this.handleFieldChange("backgroundOpacity", Number((e.target as HTMLInputElement).value))}
									/>
								</div>
								${when(
									backgroundModeUsesImage(draft.backgroundMode),
									() => html`
										<div>
											<label class="field-label" for="bg-blur">Background Image Blur (${draft.backgroundBlurPx}px)</label>
											<input
												id="bg-blur"
												type="range"
												min="0"
												max="24"
												step="1"
												.value=${live(String(draft.backgroundBlurPx))}
												@input=${(e: Event) =>
													this.handleFieldChange("backgroundBlurPx", Number((e.target as HTMLInputElement).value))}
											/>
										</div>
									`
								)}
								<div>
									<label class="field-label" for="surface-opacity">
										UI Surface Opacity (${Math.round(draft.surfaceOpacity * 100)}%)
									</label>
									<input
										id="surface-opacity"
										type="range"
										min="0.4"
										max="1"
										step="0.02"
										.value=${live(String(draft.surfaceOpacity))}
										@input=${(e: Event) =>
											this.handleFieldChange("surfaceOpacity", Number((e.target as HTMLInputElement).value))}
									/>
								</div>
								<div>
									<label class="field-label" for="surface-blur">Surface Frosted Blur (${draft.surfaceBlurPx}px)</label>
									<input
										id="surface-blur"
										type="range"
										min="0"
										max="28"
										step="1"
										.value=${live(String(draft.surfaceBlurPx))}
										@input=${(e: Event) =>
											this.handleFieldChange("surfaceBlurPx", Number((e.target as HTMLInputElement).value))}
									/>
								</div>
							</div>
							${when(
								backgroundModeUsesCanvas(draft.backgroundMode) && Boolean(selectedScript),
								() => when(
									this.selectedScriptParams.length > 0,
									() => html`
									<theme-canvas-params-form
										?disabled=${this.busy}
										.heading=${`Animation Parameters: ${selectedScript!.name}`}
										.parameters=${this.selectedScriptParams}
										.values=${draft.canvasScriptParams}
										@params-change=${this.handleCanvasParamsChange}
									></theme-canvas-params-form>
									`,
									() => html`
									<div class="params-status">
										${when(
											Boolean(selectedScript!.sourceTs),
											() => html`${selectedScript!.name} has no configurable animation parameters.`,
											() => html`Loading animation parameters for ${selectedScript!.name}...`
										)}
									</div>
									`
								)
							)}
						`
					)}

					<div class="section-sep">Design Tokens (CSS Custom Properties)</div>
					<div class="token-grid">
						${map(DESIGN_TOKENS, (meta) => {
							const val = draft.tokens[meta.key] ?? "";
							return html`
								<div class="token-item">
									<label class="token-label">
										<strong>${meta.label}</strong>
										<span class="token-key">${meta.key}</span>
									</label>
									<div class="token-row">
										${when(
											meta.kind === "color",
											() => html`
												<input
													type="color"
													aria-label=${`${meta.label} color`}
													data-token-key=${meta.key}
													.value=${normalizeColorInput(val)}
													@input=${this.handleTokenInput}
												/>
											`
										)}
										<input
											type="text"
											class="text-input"
											aria-label=${meta.label}
											data-token-key=${meta.key}
											.value=${live(val)}
											@input=${this.handleTokenInput}
										/>
									</div>
								</div>
							`;
						})}
					</div>

					<div class="section-sep">Sizing &amp; Layout Tokens</div>
					<div class="token-grid">
						${map(LOGBOOK_SIZE_TOKENS, (meta) => {
							const val = draft.tokens[meta.key] ?? LOGBOOK_DEFAULT_SIZE_TOKENS[meta.key] ?? "";
							const parsed = parseSizeTokenValue(val, meta);
							return html`
								<div class="token-item">
									<label class="token-label">
										<strong>${meta.label}</strong>
										<span class="token-key">${meta.key}</span>
									</label>
									<div class="token-row">
										<input
											type="range"
											class="size-slider"
											aria-label=${`${meta.label} slider`}
											data-size-slider=${meta.key}
											min=${String(meta.min)}
											max=${String(meta.max)}
											step=${String(meta.step)}
											?disabled=${this.busy || parsed.isExpression}
											.value=${live(String(parsed.numeric))}
											@input=${(event: Event) => this.handleSizeSliderInput(meta, event)}
										/>
										<input
											type="text"
											class="text-input size-text"
											aria-label=${meta.label}
											data-token-key=${meta.key}
											.value=${live(val)}
											@input=${this.handleTokenInput}
										/>
									</div>
								</div>
							`;
						})}
					</div>
				</section>
			</div>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		themeStudioLayoutStyles,
		css`
			:host {
				display: block;
			}
			.swatch-bar {
				display: flex;
				gap: 4px;
				margin-top: 4px;
			}
			.swatch {
				width: 14px;
				height: 14px;
				border-radius: 4px;
				border: 1px solid var(--border-strong);
			}
			.section-sep {
				margin: 18px 0 10px;
				padding-top: 12px;
				border-top: 1px solid var(--border-subtle);
				font-size: 11px;
				font-weight: 700;
				color: var(--text-secondary);
				text-transform: uppercase;
				letter-spacing: 0.05em;
			}
			.token-grid {
				display: grid;
				grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
				gap: 10px;
			}
			.token-item {
				padding: 8px 10px;
				border-radius: var(--radius-md, 8px);
				border: 1px solid var(--border-subtle);
				background: var(--bg-canvas);
				display: flex;
				flex-direction: column;
				gap: 6px;
			}
			.token-label {
				display: block;
				font-size: 12px;
				color: var(--text-secondary);
			}
			.token-key {
				color: var(--text-muted);
				font-family: var(--font-mono, ui-monospace, SFMono-Regular, monospace);
				font-size: 10px;
				display: block;
			}
			.token-row {
				display: flex;
				align-items: center;
				gap: 8px;
			}
			.size-slider {
				flex: 1 1 auto;
				min-width: 0;
				accent-color: var(--accent);
			}
			.size-text {
				width: 84px;
				flex: 0 0 84px;
			}
			.theme-head {
				display: flex;
				align-items: flex-start;
				justify-content: space-between;
				gap: 12px;
				flex-wrap: wrap;
			}
			.theme-actions {
				display: flex;
				align-items: center;
				gap: 8px;
				flex-wrap: wrap;
				flex-shrink: 0;
			}
			.params-status {
				margin-top: 14px;
				padding-top: 12px;
				border-top: 1px solid var(--border-subtle);
				font-size: 12px;
				color: var(--text-muted);
			}
			.draft-notice {
				margin: 0 0 14px;
				padding: 8px 12px;
				border-radius: var(--radius-sm, 6px);
				font-size: 12px;
				background: color-mix(in srgb, var(--warning) 14%, transparent);
				border: 1px solid color-mix(in srgb, var(--warning) 40%, transparent);
				color: var(--warning);
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-studio-themes-tab")) {
	customElements.define("theme-studio-themes-tab", ThemeStudioThemesTab);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-studio-themes-tab": ThemeStudioThemesTab;
	}
}
