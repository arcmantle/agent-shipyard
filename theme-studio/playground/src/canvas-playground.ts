import { LitElement, css, html, nothing, type TemplateResult } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { repeat } from "lit/directives/repeat.js";
import { when } from "lit/directives/when.js";
import {
	DEFAULT_DARK_TOKENS,
	DEFAULT_LIGHT_TOKENS,
	applyTheme,
	extractCanvasParameters,
	resolveCanvasParamValues,
	type CanvasParamValues,
	type CanvasParameterEntry,
	type CanvasWorkerFactory,
	type ThemeItem
} from "@arcmantle/theme-studio";
import { defineCanvasBackdrop } from "@arcmantle/theme-studio/element";
import "./canvas-params-form.js";
import type { CanvasParamsChangeDetail } from "./canvas-params-form.js";
import { BUILT_IN_CANVASES, findCanvasBySlug, type BuiltInCanvasItem } from "./catalog.js";

defineCanvasBackdrop();

// Use a direct same-origin Blob worker in the local playground so built-in WebGPU animations
// run in a secure context with navigator.gpu instead of falling back to 2D inside an opaque-origin iframe.
const createPlaygroundWorker: CanvasWorkerFactory = (workerSource: string) => {
	const url = URL.createObjectURL(new Blob([workerSource], { type: "application/javascript" }));
	const worker = new Worker(url);
	return {
		worker,
		revokeUrl: () => URL.revokeObjectURL(url)
	};
};

type BaseMode = "dark" | "light";

const ACCENT_PRESETS: readonly string[] = [
	"#d6ad4f",
	"#3b82f6",
	"#10b981",
	"#f97316",
	"#ec4899",
	"#a855f7"
];

export class CanvasAnimationsPlayground extends LitElement {
	public static override properties = {
		selectedSlug: { state: true },
		baseMode: { state: true },
		accent: { state: true },
		hudHidden: { state: true },
		paramsBySlug: { state: true },
		canvasError: { state: true }
	};

	public constructor() {
		super();
		const params = new URLSearchParams(window.location.search);
		const initial = findCanvasBySlug(params.get("canvas"));
		this.selectedSlug = initial.slug;
		this.baseMode = params.get("theme") === "light" ? "light" : "dark";
		this.accent = params.get("accent") || (this.baseMode === "dark" ? DEFAULT_DARK_TOKENS["--accent"]! : DEFAULT_LIGHT_TOKENS["--accent"]!);
		this.hudHidden = params.get("standalone") === "1" || params.get("hud") === "0";
		this.paramsBySlug = {};
		this.canvasError = null;
	}

	protected declare selectedSlug: string;
	protected declare baseMode: BaseMode;
	protected declare accent: string;
	protected declare hudHidden: boolean;
	protected declare paramsBySlug: Record<string, CanvasParamValues>;
	protected declare canvasError: string | null;

	public override connectedCallback(): void {
		super.connectedCallback();
		window.addEventListener("keydown", this.onKeyDown);
		window.addEventListener("popstate", this.onPopState);
		this.syncDocumentTheme();
	}

	public override disconnectedCallback(): void {
		window.removeEventListener("keydown", this.onKeyDown);
		window.removeEventListener("popstate", this.onPopState);
		super.disconnectedCallback();
	}

	protected get activeCanvas(): BuiltInCanvasItem {
		return findCanvasBySlug(this.selectedSlug);
	}

	protected get activeParameters(): CanvasParameterEntry[] {
		return extractCanvasParameters(this.activeCanvas.sourceTs) ?? [];
	}

	protected get activeParamValues(): CanvasParamValues {
		return resolveCanvasParamValues(this.activeParameters, this.paramsBySlug[this.selectedSlug]);
	}

	protected buildThemeItem(): ThemeItem {
		const baseTokens = this.baseMode === "dark" ? DEFAULT_DARK_TOKENS : DEFAULT_LIGHT_TOKENS;
		const tokens: Record<string, string> = {
			...baseTokens,
			"--accent": this.accent
		};
		return {
			id: `playground-${this.baseMode}`,
			name: this.baseMode === "dark" ? "Playground Dark" : "Playground Light",
			slug: this.baseMode,
			baseMode: this.baseMode,
			isSystem: true,
			isActive: true,
			tokens,
			backgroundMode: "canvas",
			backgroundImageId: null,
			backgroundImageUrl: null,
			canvasScriptId: this.selectedSlug,
			canvasScriptSource: this.activeCanvas.sourceTs,
			canvasScriptName: this.activeCanvas.name,
			canvasScriptParams: this.activeParamValues,
			backgroundOpacity: 1,
			backgroundBlurPx: 0,
			surfaceOpacity: 0.88,
			surfaceBlurPx: 14
		};
	}

	protected syncDocumentTheme(): void {
		const theme = this.buildThemeItem();
		applyTheme(theme, { persistCache: false });
		document.title = `${this.activeCanvas.name} — Canvas Playground`;
	}

	protected syncUrl(): void {
		const url = new URL(window.location.href);
		url.searchParams.set("canvas", this.selectedSlug);
		url.searchParams.set("theme", this.baseMode);
		if (this.hudHidden) {
			url.searchParams.set("standalone", "1");
		} else {
			url.searchParams.delete("standalone");
		}
		window.history.replaceState(null, "", url.toString());
	}

	protected onPopState = (): void => {
		const params = new URLSearchParams(window.location.search);
		this.selectedSlug = findCanvasBySlug(params.get("canvas")).slug;
		this.baseMode = params.get("theme") === "light" ? "light" : "dark";
		this.hudHidden = params.get("standalone") === "1" || params.get("hud") === "0";
		this.canvasError = null;
		this.syncDocumentTheme();
	};

	protected onKeyDown = (event: KeyboardEvent): void => {
		const target = event.target as HTMLElement | null;
		if (target instanceof HTMLInputElement || target instanceof HTMLSelectElement || target instanceof HTMLTextAreaElement) {
			return;
		}
		if (event.key.toLowerCase() === "h") {
			this.hudHidden = !this.hudHidden;
			this.syncUrl();
		}
	};

	protected onSelectCanvas = (event: Event): void => {
		const select = event.currentTarget as HTMLSelectElement;
		this.selectedSlug = findCanvasBySlug(select.value).slug;
		this.canvasError = null;
		this.syncDocumentTheme();
		this.syncUrl();
	};

	protected onSelectMode = (event: Event): void => {
		const mode = (event.currentTarget as HTMLButtonElement).dataset.mode as BaseMode | undefined;
		if (!mode || mode === this.baseMode) {
			return;
		}
		this.baseMode = mode;
		this.accent = mode === "dark" ? DEFAULT_DARK_TOKENS["--accent"]! : DEFAULT_LIGHT_TOKENS["--accent"]!;
		this.syncDocumentTheme();
		this.syncUrl();
	};

	protected onSelectAccent = (event: Event): void => {
		const color = (event.currentTarget as HTMLButtonElement).dataset.accent;
		if (!color) {
			return;
		}
		this.accent = color;
		this.syncDocumentTheme();
	};

	protected onParamsChange = (event: Event): void => {
		const detail = (event as CustomEvent<CanvasParamsChangeDetail>).detail;
		this.paramsBySlug = {
			...this.paramsBySlug,
			[this.selectedSlug]: detail.values
		};
	};

	protected onResetParams = (): void => {
		const next = { ...this.paramsBySlug };
		delete next[this.selectedSlug];
		this.paramsBySlug = next;
	};

	protected onToggleHud = (): void => {
		this.hudHidden = !this.hudHidden;
		this.syncUrl();
	};

	protected onCanvasError = (event: Event): void => {
		const detail = (event as CustomEvent<{ error?: string | null; message?: string }>).detail;
		this.canvasError = detail?.error ?? detail?.message ?? null;
	};

	public override render(): TemplateResult {
		const active = this.activeCanvas;
		const theme = this.buildThemeItem();
		const parameters = this.activeParameters;
		const paramValues = this.activeParamValues;

		return html`
		<theme-canvas-backdrop
			.theme=${theme}
			.previewScriptSource=${active.sourceTs}
			.previewParams=${paramValues}
			.workerFactory=${createPlaygroundWorker}
			@theme-studio:canvas-error=${this.onCanvasError}
		></theme-canvas-backdrop>
		${when(
			this.hudHidden,
			() => html`
			<button
				class="show-hud-btn"
				type="button"
				@click=${this.onToggleHud}
			>
				Show Controls (H)
			</button>
			`,
			() => html`
			<aside
				class="hud"
				aria-label="Canvas Playground Controls"
			>
				<div class="hud-header">
					<div>
						<div class="hud-title">Canvas Playground</div>
						<div class="hud-subtitle">${active.slug}.ts</div>
					</div>
					<button
						class="ghost-btn"
						type="button"
						@click=${this.onToggleHud}
					>
						Hide (H)
					</button>
				</div>
				<label class="field">
					<span class="field-label">Animation</span>
					<select
						class="select"
						.value=${active.slug}
						@change=${this.onSelectCanvas}
					>
						${repeat(
							BUILT_IN_CANVASES,
							(item) => item.slug,
							(item) => html`
							<option
								value=${item.slug}
								?selected=${item.slug === active.slug}
							>
								${item.name}
							</option>
							`
						)}
					</select>
				</label>
				<p class="description">${active.description}</p>
				<div class="row">
					<span class="field-label">Theme</span>
					<div class="segmented">
						<button
							class=${classMap({ "seg-btn": true, active: this.baseMode === "dark" })}
							data-mode="dark"
							type="button"
							@click=${this.onSelectMode}
						>
							Dark
						</button>
						<button
							class=${classMap({ "seg-btn": true, active: this.baseMode === "light" })}
							data-mode="light"
							type="button"
							@click=${this.onSelectMode}
						>
							Light
						</button>
					</div>
				</div>
				<div class="row">
					<span class="field-label">Accent</span>
					<div class="swatches">
						${repeat(
							ACCENT_PRESETS,
							(color) => color,
							(color) => html`
							<button
								class=${classMap({ swatch: true, active: this.accent.toLowerCase() === color.toLowerCase() })}
								data-accent=${color}
								style=${`background: ${color}`}
								title=${color}
								type="button"
								@click=${this.onSelectAccent}
							></button>
							`
						)}
					</div>
				</div>
				${when(
					this.canvasError,
					() => html`
					<div
						class="error-box"
						role="alert"
					>
						${this.canvasError}
					</div>
					`,
					() => nothing
				)}
				${when(
					parameters.length > 0,
					() => html`
					<div class="params-section">
						<theme-canvas-params-form
							.parameters=${parameters}
							.values=${paramValues}
							heading="Parameters"
							@params-change=${this.onParamsChange}
						></theme-canvas-params-form>
					</div>
					`,
					() => nothing
				)}
			</aside>
			`
		)}
		`;
	}

	public static override styles = css`
	:host {
		display: block;
		position: relative;
		width: 100vw;
		height: 100vh;
		overflow: hidden;
	}
	.show-hud-btn {
		position: fixed;
		top: 14px;
		right: 14px;
		z-index: 20;
		padding: 7px 12px;
		border: 1px solid var(--border-strong);
		border-radius: 8px;
		background: var(--bg-surface);
		backdrop-filter: var(--surface-backdrop);
		color: var(--text-primary);
		font: inherit;
		font-size: 12px;
		font-weight: 600;
		cursor: pointer;
		opacity: 0.78;
	}
	.show-hud-btn:hover {
		opacity: 1;
		background: var(--bg-hover);
	}
	.hud {
		position: fixed;
		top: 16px;
		right: 16px;
		z-index: 20;
		width: 310px;
		max-height: calc(100vh - 32px);
		overflow-y: auto;
		display: flex;
		flex-direction: column;
		gap: 12px;
		padding: 14px 16px;
		border: 1px solid var(--border-strong);
		border-radius: 12px;
		background: var(--bg-surface);
		backdrop-filter: var(--surface-backdrop);
		color: var(--text-primary);
		box-shadow: 0 12px 32px color-mix(in srgb, var(--text-primary) 16%, transparent);
	}
	.hud-header {
		display: flex;
		align-items: flex-start;
		justify-content: space-between;
		gap: 8px;
	}
	.hud-title {
		font-size: 14px;
		font-weight: 700;
		color: var(--text-primary);
	}
	.hud-subtitle {
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
		font-size: 11px;
		color: var(--text-muted);
	}
	.field {
		display: flex;
		flex-direction: column;
		gap: 5px;
	}
	.field-label {
		font-size: 11px;
		font-weight: 600;
		text-transform: uppercase;
		letter-spacing: 0.04em;
		color: var(--text-muted);
	}
	.select {
		width: 100%;
		padding: 7px 9px;
		border: 1px solid var(--border-strong);
		border-radius: 7px;
		background: var(--bg-elevated);
		color: var(--text-primary);
		font: inherit;
		font-size: 13px;
	}
	.description {
		margin: 0;
		font-size: 12px;
		line-height: 1.45;
		color: var(--text-secondary);
	}
	.row {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 10px;
	}
	.segmented {
		display: inline-flex;
		border: 1px solid var(--border-strong);
		border-radius: 7px;
		overflow: hidden;
	}
	.seg-btn {
		padding: 4px 10px;
		border: 0;
		background: transparent;
		color: var(--text-secondary);
		font: inherit;
		font-size: 12px;
		font-weight: 600;
		cursor: pointer;
	}
	.seg-btn.active {
		background: var(--accent-soft);
		color: var(--accent);
	}
	.swatches {
		display: inline-flex;
		align-items: center;
		gap: 6px;
	}
	.swatch {
		width: 18px;
		height: 18px;
		padding: 0;
		border: 2px solid transparent;
		border-radius: 999px;
		cursor: pointer;
	}
	.swatch.active {
		border-color: var(--text-primary);
	}
	.ghost-btn {
		padding: 5px 9px;
		border: 1px solid var(--border-strong);
		border-radius: 7px;
		background: var(--bg-elevated);
		color: var(--text-primary);
		font: inherit;
		font-size: 11px;
		font-weight: 600;
		cursor: pointer;
	}
	.ghost-btn:hover {
		background: var(--bg-hover);
	}
	.reset-btn {
		align-self: flex-start;
		margin-top: 8px;
	}
	.params-section {
		display: flex;
		flex-direction: column;
		padding-top: 8px;
		border-top: 1px solid var(--border-subtle);
	}
	.error-box {
		padding: 8px 10px;
		border: 1px solid var(--danger);
		border-radius: 8px;
		background: color-mix(in srgb, var(--danger) 12%, transparent);
		color: var(--danger);
		font-size: 12px;
		word-break: break-word;
	}
	`;
}

if (!customElements.get("canvas-animations-playground")) {
	customElements.define("canvas-animations-playground", CanvasAnimationsPlayground);
}

declare global {
	interface HTMLElementTagNameMap {
		"canvas-animations-playground": CanvasAnimationsPlayground;
	}
}
