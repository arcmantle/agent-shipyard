import { LitElement, css, html, type TemplateResult } from "lit";
import { map } from "lit/directives/map.js";
import { when } from "lit/directives/when.js";
import { themeStudioBaseStyles, themeStudioLayoutStyles } from "./studio-styles.js";
import { formatByteLimit, formatBytes, type BackgroundAssetItem } from "@arcmantle/theme-studio";
import { AuthenticatedImageController } from "../../services/authenticated-image.js";

export class ThemeStudioBackgroundsTab extends LitElement {
	static properties = {
		backgrounds: { attribute: false },
		maxUploadBytes: { type: Number },
		busy: { type: Boolean }
	};

	constructor() {
		super();
		this.backgrounds = [];
		this.maxUploadBytes = 5 * 1024 * 1024;
		this.busy = false;
		this.authImages = new AuthenticatedImageController(this);
	}

	public backgrounds: readonly BackgroundAssetItem[];
	public maxUploadBytes: number;
	public busy: boolean;
	protected readonly authImages: AuthenticatedImageController;

	protected emit<T>(name: string, detail?: T): void {
		this.dispatchEvent(
			new CustomEvent<T>(name, {
				detail,
				bubbles: true,
				composed: true
			})
		);
	}

	protected handleUploadChange(event: Event): void {
		const input = event.target as HTMLInputElement;
		const file = input.files?.[0];
		if (!file) {
			return;
		}
		this.emit("background-upload", { file });
		input.value = "";
	}

	override render(): TemplateResult {
		const maxLabel = formatByteLimit(this.maxUploadBytes);

		return html`
			<section class="card">
				<h2>Uploaded Background Images</h2>
				<p class="sub">
					Images are stored on the server with persistent metadata (PNG, JPEG, WebP, GIF, AVIF up to ${maxLabel}).
				</p>

				<div class="btn-row no-top">
					<label class="button primary upload-label">
						Upload Image
						<input
							type="file"
							accept="image/png,image/jpeg,image/webp,image/gif,image/avif"
							class="hidden-file"
							?disabled=${this.busy}
							@change=${this.handleUploadChange}
						/>
					</label>
				</div>

				${when(
					this.backgrounds.length === 0,
					() => html`<p class="sub empty-note">No background images uploaded yet. Upload your first image above.</p>`,
					() => html`
						<div class="gallery">
							${map(
								this.backgrounds,
								(img) => {
									const resolvedUrl = this.authImages.resolve(img.url);
									return html`
									<div class="img-card">
										${when(
											resolvedUrl,
											(src) => html`
											<img
												alt=${img.fileName}
												loading="lazy"
												src=${src}
											/>
											`,
											() => html`<div aria-hidden="true" class="img-placeholder"></div>`
										)}
										<div class="img-card-body">
											<strong class="img-name">${img.fileName}</strong>
											<span class="item-meta">${formatBytes(img.sizeBytes)}</span>
											<div class="img-actions">
												<button
													type="button"
													class="button primary compact-btn grow"
													data-action="use-background"
													data-image-id=${img.id}
													?disabled=${this.busy}
													@click=${() => this.emit("background-use", { id: img.id })}
												>
													Use as Backdrop
												</button>
												<button
													type="button"
													class="button danger compact-btn"
													data-action="delete-background"
													aria-label=${`Delete ${img.fileName}`}
													data-image-id=${img.id}
													?disabled=${this.busy}
													@click=${() => this.emit("background-delete", { id: img.id })}
												>
													&times;
												</button>
											</div>
										</div>
									</div>
								`;
								}
							)}
						</div>
					`
				)}
			</section>
		`;
	}

	static override styles = [
		themeStudioBaseStyles,
		themeStudioLayoutStyles,
		css`
			:host {
				display: block;
			}
			.empty-note {
				margin-top: 16px;
			}
			.btn-row.no-top {
				margin-top: 0;
			}
			.gallery {
				display: grid;
				grid-template-columns: repeat(auto-fill, minmax(220px, 1fr));
				gap: 14px;
				margin-top: 14px;
			}
			.img-card {
				border: 1px solid var(--border-subtle);
				border-radius: var(--radius-md, 8px);
				overflow: hidden;
				background: var(--bg-canvas);
				display: flex;
				flex-direction: column;
			}
			.img-card img {
				width: 100%;
				height: 136px;
				object-fit: cover;
				display: block;
			}
			.img-placeholder {
				width: 100%;
				height: 136px;
				background: var(--bg-surface);
			}
			.img-card-body {
				padding: 10px;
				display: flex;
				flex-direction: column;
				gap: 6px;
			}
			.img-name {
				font-size: 12px;
				overflow: hidden;
				text-overflow: ellipsis;
				white-space: nowrap;
			}
			.img-actions {
				display: flex;
				gap: 6px;
			}
			.grow {
				flex: 1;
			}
		`
	];
}

if (typeof customElements !== "undefined" && !customElements.get("theme-studio-backgrounds-tab")) {
	customElements.define("theme-studio-backgrounds-tab", ThemeStudioBackgroundsTab);
}

declare global {
	interface HTMLElementTagNameMap {
		"theme-studio-backgrounds-tab": ThemeStudioBackgroundsTab;
	}
}
