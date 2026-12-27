import { SignalWatcher } from "@lit-labs/signals";
import { LitElement, css, html, nothing } from "lit";
import { classMap } from "lit/directives/class-map.js";
import { when } from "lit/directives/when.js";
import "./theme-studio/search-select.js";
import type { LogbookSearchSelect, LogbookSelect, PopoverSearchSelectOption, PopoverSelectOption } from "./theme-studio/index.js";
import type { AsanaBoardInfo, AsanaProjectSettings, AsanaSectionInfo, ExternalTrackerCredentialStatusResult } from "../models.js";
import type { AgentLogbookStore } from "../services/agent-logbook-store.js";
import { readAsanaToken } from "../services/asana-token.js";
import { getHostedSession } from "../services/hosted-session.js";
import { ASANA_APP_URL, asanaBoardUrl } from "./initiative-asana-sync.js";

type SettingsFeedback = {
	kind: "success" | "error";
	message: string;
};

export class ProjectSettingsView extends SignalWatcher(LitElement) {
	static properties = {
		store: { attribute: false },
		boardInput: { state: true },
		defaultColumnInput: { state: true },
		autoPushInput: { state: true },
		boards: { state: true },
		boardsLoading: { state: true },
		boardsError: { state: true },
		sections: { state: true },
		sectionsBoardLabel: { state: true },
		sectionsLoading: { state: true },
		sectionsError: { state: true },
		busyAction: { state: true },
		feedback: { state: true },
		tokenError: { state: true }
	};

	constructor() {
		super();
		this.boardInput = "";
		this.defaultColumnInput = "";
		this.autoPushInput = false;
		this.boards = [];
		this.boardsLoading = false;
		this.boardsError = null;
		this.sections = [];
		this.sectionsBoardLabel = null;
		this.sectionsLoading = false;
		this.sectionsError = null;
		this.busyAction = null;
		this.feedback = null;
		this.tokenError = null;
	}

	declare store: AgentLogbookStore;
	declare boardInput: string;
	declare defaultColumnInput: string;
	declare autoPushInput: boolean;
	declare boards: AsanaBoardInfo[];
	declare boardsLoading: boolean;
	declare boardsError: string | null;
	declare sections: AsanaSectionInfo[];
	declare sectionsBoardLabel: string | null;
	declare sectionsLoading: boolean;
	declare sectionsError: string | null;
	declare busyAction: "save" | "clear" | null;
	declare feedback: SettingsFeedback | null;
	declare tokenError: string | null;

	protected syncedProjectKey: string | null = null;
	protected hydratedSettingsRevision: number | null = null;
	protected formDirty = false;
	protected autoLoadedBoardsForKey: string | null = null;
	protected autoLoadedSectionsForBoard: string | null = null;

	protected override willUpdate() {
		const store = this.store;
		if (!store) {
			return;
		}

		const settingsCache = store.projectSettingsCache.get();
		const record = settingsCache.data;
		const savedAsana = record?.settings.externalTrackers?.asana ?? null;
		const projectKey = this.currentProjectKey();
		this.syncProjectScope(projectKey, savedAsana, record?.revision ?? null);
	}

	protected override updated() {
		const store = this.store;
		if (!store) {
			return;
		}

		const settingsCache = store.projectSettingsCache.get();
		const credentialCache = store.externalTrackerCredentialStatusCache.get();
		const savedAsana = settingsCache.data?.settings.externalTrackers?.asana ?? null;
		const projectKey = this.currentProjectKey();
		this.maybeAutoLoadDiscovery(projectKey, credentialCache.data, savedAsana);
	}

	protected syncProjectScope(projectKey: string, saved: AsanaProjectSettings | null, revision: number | null) {
		if (this.syncedProjectKey !== projectKey) {
			this.syncedProjectKey = projectKey;
			this.hydratedSettingsRevision = null;
			this.formDirty = false;
			this.autoLoadedBoardsForKey = null;
			this.autoLoadedSectionsForBoard = null;
			this.boardInput = saved?.boardGid ?? "";
			this.defaultColumnInput = saved?.defaultColumnGid ?? "";
			this.autoPushInput = saved?.autoPush === true;
			this.boards = [];
			this.boardsLoading = false;
			this.boardsError = null;
			this.sections = [];
			this.sectionsBoardLabel = null;
			this.sectionsLoading = false;
			this.sectionsError = null;
			this.busyAction = null;
			this.feedback = null;
		}

		if (!this.formDirty && revision !== null && this.hydratedSettingsRevision !== revision) {
			this.hydratedSettingsRevision = revision;
			this.boardInput = saved?.boardGid ?? "";
			this.defaultColumnInput = saved?.defaultColumnGid ?? "";
			this.autoPushInput = saved?.autoPush === true;
		}
	}

	protected maybeAutoLoadDiscovery(
		projectKey: string,
		credentialStatus: ExternalTrackerCredentialStatusResult | null,
		saved: AsanaProjectSettings | null
	) {
		if (!credentialStatus?.configured) {
			return;
		}

		if (this.autoLoadedBoardsForKey !== projectKey && !this.boardsLoading) {
			this.autoLoadedBoardsForKey = projectKey;
			void this.loadBoards(projectKey);
		}

		const savedBoardGid = saved?.boardGid?.trim() ?? "";
		if (
			savedBoardGid.length > 0 &&
			this.autoLoadedSectionsForBoard !== `${projectKey}:${savedBoardGid}` &&
			!this.sectionsLoading
		) {
			this.autoLoadedSectionsForBoard = `${projectKey}:${savedBoardGid}`;
			void this.loadSections(savedBoardGid, projectKey);
		}
	}

	protected async loadBoards(expectedKey?: string) {
		const store = this.store;
		if (!store) {
			return;
		}

		const projectKey = expectedKey ?? this.currentProjectKey();
		this.boardsLoading = true;
		this.boardsError = null;
		try {
			const result = await store.listExternalTrackerBoards("asana");
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.boards = result.boards;
		} catch (error) {
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.boardsError = error instanceof Error ? error.message : String(error);
		} finally {
			if (this.syncedProjectKey === projectKey) {
				this.boardsLoading = false;
			}
		}
	}

	protected async loadSections(board: string, expectedKey?: string) {
		const store = this.store;
		const trimmedBoard = board.trim();
		if (!store || trimmedBoard.length === 0) {
			return;
		}

		const projectKey = expectedKey ?? this.currentProjectKey();
		this.sectionsLoading = true;
		this.sectionsError = null;
		try {
			const result = await store.listExternalTrackerSections(trimmedBoard, "asana");
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.sections = result.sections;
			this.sectionsBoardLabel = result.board.name || result.board.gid;
			if (
				this.defaultColumnInput.length > 0 &&
				!result.sections.some((section) => section.gid === this.defaultColumnInput)
			) {
				this.defaultColumnInput = "";
			}
		} catch (error) {
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.sections = [];
			this.sectionsBoardLabel = null;
			this.sectionsError = error instanceof Error ? error.message : String(error);
		} finally {
			if (this.syncedProjectKey === projectKey) {
				this.sectionsLoading = false;
			}
		}
	}

	protected currentProjectKey(): string {
		const tenant = this.store?.selectedTenant.get() ?? "";
		const project = this.store?.selectedProjectId.get() ?? "";
		return `${tenant}:${project}`;
	}

	protected formatCredentialSource(source: string): string {
		if (source === "environment") {
			return "Environment variable (ASANA_ACCESS_TOKEN)";
		}
		if (source === "requestHeader") {
			return "Your token in this browser tab";
		}
		if (source === "local_file" || source === "local-file") {
			return "Local credential file";
		}
		return "None";
	}

	protected onRetrySettings = () => {
		void this.store?.retryProjectSettings();
		void this.store?.loadExternalTrackerCredentialStatus(true);
	};

	protected onRefreshCredentialStatus = () => {
		void this.store?.loadExternalTrackerCredentialStatus(true);
	};

	protected onSaveToken = (event: Event) => {
		event.preventDefault();
		const input = (event.currentTarget as HTMLFormElement).querySelector<HTMLInputElement>("[data-asana-token-input]");
		if (input?.value.trim()) {
			this.changeToken(input.value);
			input.value = "";
		}
	};

	protected onClearToken = () => {
		this.changeToken(null);
	};

	/** The boards and columns belong to the previous token, so they load again for the new one. */
	protected changeToken(token: string | null) {
		this.tokenError = null;
		try {
			this.store?.setAsanaToken(token);
		} catch (error) {
			this.tokenError = error instanceof Error ? error.message : String(error);
			return;
		}
		this.autoLoadedBoardsForKey = null;
		this.autoLoadedSectionsForBoard = null;
		this.boards = [];
		this.boardsError = null;
		this.sections = [];
		this.sectionsBoardLabel = null;
		this.sectionsError = null;
	}

	/** A hosted user brings an own token. The server reads none of its own for them. */
	protected renderTokenForm() {
		return html`
		<form
			class="settings-field"
			data-asana-token-form="true"
			@submit=${this.onSaveToken}
		>
			<label
				class="settings-label"
				for="asana-token-input"
			>
				Your Asana personal access token
			</label>
			<div class="settings-input-row">
				<input
					autocomplete="off"
					class="settings-input"
					data-asana-token-input="true"
					id="asana-token-input"
					type="password"
				>
				<button
					class="settings-button"
					data-asana-action="save-token"
					type="submit"
				>
					Save token
				</button>
				<button
					class="settings-button"
					data-asana-action="clear-token"
					?disabled=${readAsanaToken() === null}
					type="button"
					@click=${this.onClearToken}
				>
					Clear token
				</button>
			</div>
			${when(
				this.tokenError,
				(message) => html`<p class="settings-inline-error" role="alert">${message}</p>`,
				() => nothing
			)}
			<p class="settings-note">
				The token stays in this browser tab until you sign out or close the tab. Requests that use Asana send it to this server, which does not store it.
			</p>
		</form>
		`;
	}

	protected onBoardInput = (event: Event) => {
		const input = event.target as HTMLInputElement;
		const nextValue = input.value;
		const changed = nextValue !== this.boardInput;
		this.formDirty = true;
		this.boardInput = nextValue;
		if (changed) {
			this.defaultColumnInput = "";
			this.sections = [];
			this.sectionsBoardLabel = null;
			this.sectionsError = null;
		}
		this.feedback = null;
	};

	protected onBoardSelectChange = (event: Event) => {
		const select = event.currentTarget as LogbookSearchSelect;
		const selectedGid = select.value;
		this.formDirty = true;
		this.boardInput = selectedGid;
		this.defaultColumnInput = "";
		this.sections = [];
		this.sectionsBoardLabel = null;
		this.sectionsError = null;
		this.feedback = null;
		if (selectedGid.trim().length > 0) {
			void this.loadSections(selectedGid);
		}
	};

	protected onColumnSelectChange = (event: Event) => {
		const select = event.currentTarget as LogbookSelect;
		this.formDirty = true;
		this.defaultColumnInput = select.value;
		this.feedback = null;
	};

	protected onAutoPushChange = (event: Event) => {
		const input = event.target as HTMLInputElement;
		this.formDirty = true;
		this.autoPushInput = input.checked;
		this.feedback = null;
	};

	protected onLoadBoardsClick = () => {
		void this.loadBoards();
	};

	protected onLoadColumnsClick = () => {
		void this.loadSections(this.boardInput);
	};

	protected onSaveSubmit = async (event: Event) => {
		event.preventDefault();
		const store = this.store;
		if (!store || this.busyAction !== null) {
			return;
		}

		const board = this.boardInput.trim();
		if (board.length === 0) {
			this.feedback = { kind: "error", message: "Enter an Asana board URL or GID, or select a board." };
			return;
		}

		const projectKey = this.currentProjectKey();
		this.busyAction = "save";
		this.feedback = null;
		try {
			const record = await store.saveProjectSettingsAsana(
				board,
				this.defaultColumnInput.trim().length > 0 ? this.defaultColumnInput.trim() : null,
				this.autoPushInput
			);
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			const savedAsana = record.settings.externalTrackers?.asana;
			this.hydratedSettingsRevision = record.revision;
			this.formDirty = false;
			this.boardInput = savedAsana?.boardGid ?? board;
			this.defaultColumnInput = savedAsana?.defaultColumnGid ?? "";
			this.autoPushInput = savedAsana?.autoPush === true;
			const boardLabel = savedAsana?.boardName ?? savedAsana?.boardGid ?? board;
			const columnLabel = savedAsana?.defaultColumnName ?? savedAsana?.defaultColumnGid;
			this.feedback = {
				kind: "success",
				message: columnLabel
					? `Saved Asana defaults: board ${boardLabel}, default column ${columnLabel}.`
					: `Saved Asana defaults: board ${boardLabel} (board default column).`
			};
		} catch (error) {
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.feedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.syncedProjectKey === projectKey) {
				this.busyAction = null;
			}
		}
	};

	protected onClearClick = async () => {
		const store = this.store;
		if (!store || this.busyAction !== null) {
			return;
		}

		const projectKey = this.currentProjectKey();
		this.busyAction = "clear";
		this.feedback = null;
		try {
			const record = await store.clearProjectSettingsProvider("asana");
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.hydratedSettingsRevision = record.revision;
			this.formDirty = false;
			this.boardInput = "";
			this.defaultColumnInput = "";
			this.autoPushInput = false;
			this.sections = [];
			this.sectionsBoardLabel = null;
			this.sectionsError = null;
			this.feedback = {
				kind: "success",
				message: "Cleared Asana defaults for this project."
			};
		} catch (error) {
			if (this.syncedProjectKey !== projectKey) {
				return;
			}
			this.feedback = {
				kind: "error",
				message: error instanceof Error ? error.message : String(error)
			};
		} finally {
			if (this.syncedProjectKey === projectKey) {
				this.busyAction = null;
			}
		}
	};

	protected renderCredentialStatus(
		status: ExternalTrackerCredentialStatusResult | null,
		loading: boolean,
		error: string | null
	) {
		const configured = status?.configured === true;
		const hosted = getHostedSession() !== undefined;
		return html`
		<div
			class="settings-card"
			data-asana-credential-status="true"
		>
			<div class="settings-card-head">
				<div class="settings-title-row">
					<h3>Asana credential status</h3>
					<span
						class=${classMap({ "settings-pill": true, configured })}
						data-asana-credential-configured=${loading ? "loading" : String(configured)}
					>
						${when(
							loading,
							() => html`Checking`,
							() => when(configured, () => html`Configured`, () => html`Not configured`)
						)}
					</span>
				</div>
				<button
					class="settings-button"
					data-asana-action="refresh-credentials"
					?disabled=${loading}
					type="button"
					@click=${this.onRefreshCredentialStatus}
				>
					Refresh status
				</button>
			</div>
			${when(
				Boolean(error),
				() => html`
				<div
					class="settings-feedback error"
					role="alert"
				>
					${error}
				</div>
				`,
				() => nothing
			)}
			${when(
				status,
				(current) => html`
				<div class="settings-meta-grid">
					<span class="settings-meta-item">
						<span>Active source:</span>
						<span
							class="settings-meta-value"
							data-asana-credential-source=${current.source}
						>
							${this.formatCredentialSource(current.source)}
						</span>
					</span>
					${when(!hosted, () => html`
					<span class="settings-meta-item">
						<span>ASANA_ACCESS_TOKEN:</span>
						<span class="settings-meta-value">
							${when(current.environmentConfigured, () => html`Set`, () => html`Not set`)}
						</span>
					</span>
					<span class="settings-meta-item">
						<span>Local credential file:</span>
						<span class="settings-meta-value">
							${when(current.localFileConfigured, () => html`Set`, () => html`Not set`)}
						</span>
					</span>
					`)}
					${when(
						Boolean(current.localFilePath),
						() => html`
						<span class="settings-meta-item">
							<span>File path:</span>
							<span class="settings-meta-value">${current.localFilePath}</span>
						</span>
						`,
						() => nothing
					)}
				</div>
				`,
				() => nothing
			)}
			${when(
				hosted,
				() => this.renderTokenForm(),
				() => html`
				<p class="settings-note">
					Read-only status. The Web UI never accepts or stores Asana tokens. Configure credentials with ASANA_ACCESS_TOKEN or run alog asana token set.
				</p>
				`
			)}
		</div>
		`;
	}

	protected renderSavedDefaults(saved: AsanaProjectSettings | null, updatedAt: string | null) {
		const savedBoardGid = saved?.boardGid ?? "";
		const hasSavedBoard = savedBoardGid.length > 0;
		const boardHref = hasSavedBoard ? asanaBoardUrl(savedBoardGid) : ASANA_APP_URL;
		return html`
		<div
			class="settings-card"
			data-asana-saved-settings="true"
		>
			<div class="settings-card-head">
				<div class="settings-title-row">
					<h3>Saved Asana defaults</h3>
					<span
						class=${classMap({ "settings-pill": true, configured: hasSavedBoard })}
						data-asana-defaults-status=${hasSavedBoard ? "configured" : "unconfigured"}
					>
						${when(hasSavedBoard, () => html`Configured`, () => html`Not configured`)}
					</span>
				</div>
				<a
					class="settings-button settings-link-button"
					data-asana-action="open-asana"
					href=${boardHref}
					rel="noopener noreferrer"
					target="_blank"
				>
					Open in Asana
				</a>
			</div>
			${when(
				hasSavedBoard && saved,
				() => html`
				<div class="settings-meta-grid">
					<span class="settings-meta-item">
						<span>Board:</span>
						<a
							class="settings-meta-value settings-link"
							data-asana-saved-board=${saved?.boardGid ?? ""}
							href=${boardHref}
							rel="noopener noreferrer"
							target="_blank"
						>
							${when(
								Boolean(saved?.boardName),
								() => html`${saved?.boardName} (${saved?.boardGid})`,
								() => html`${saved?.boardGid}`
							)}
						</a>
					</span>
					${when(
						Boolean(saved?.workspaceName || saved?.workspaceGid),
						() => html`
						<span class="settings-meta-item">
							<span>Workspace:</span>
							<span class="settings-meta-value">${saved?.workspaceName ?? saved?.workspaceGid}</span>
						</span>
						`,
						() => nothing
					)}
					<span class="settings-meta-item">
						<span>Default column:</span>
						<span
							class="settings-meta-value"
							data-asana-saved-column=${saved?.defaultColumnGid ?? ""}
						>
							${when(
								Boolean(saved?.defaultColumnGid),
								() => html`${saved?.defaultColumnName ?? saved?.defaultColumnGid}`,
								() => html`Board default`
							)}
						</span>
					</span>
					<span class="settings-meta-item">
						<span>Auto-push:</span>
						<span
							class="settings-meta-value"
							data-asana-saved-auto-push=${String(saved?.autoPush === true)}
						>
							${when(saved?.autoPush === true, () => html`Enabled`, () => html`Disabled`)}
						</span>
					</span>
					${when(
						Boolean(updatedAt),
						() => html`
						<span class="settings-meta-item">
							<span>Updated:</span>
							<span class="settings-meta-value">${this.store.formatTimestamp(updatedAt!)}</span>
						</span>
						`,
						() => nothing
					)}
				</div>
				`,
				() => html`<p class="settings-note">No Asana board is configured for this project yet.</p>`
			)}
		</div>
		`;
	}

	override render() {
		const store = this.store;
		if (!store) {
			return nothing;
		}

		const settingsCache = store.projectSettingsCache.get();
		const credentialCache = store.externalTrackerCredentialStatusCache.get();
		const record = settingsCache.data;
		const savedAsana = record?.settings.externalTrackers?.asana ?? null;

		const isBusy = this.busyAction !== null;
		const hasSavedBoard = Boolean(savedAsana?.boardGid);
		const matchedBoardGid = this.boards.some((board) => board.gid === this.boardInput.trim())
			? this.boardInput.trim()
			: "";
		const savedColumnMissingFromSections =
			this.defaultColumnInput.length > 0 &&
			!this.sections.some((section) => section.gid === this.defaultColumnInput);
		const fallbackColumnLabel = savedAsana?.defaultColumnGid === this.defaultColumnInput && savedAsana?.defaultColumnName
			? savedAsana.defaultColumnName
			: this.defaultColumnInput;
		const boardPlaceholder = this.boardsLoading
			? "Loading boards..."
			: this.boards.length > 0
				? "Select an Asana board"
				: "No live boards loaded";
		const boardOptions: PopoverSearchSelectOption[] = this.boards.map((board) => ({
			value: board.gid,
			label: board.name,
			description: board.workspaceName ?? undefined,
			keywords: board.gid
		}));
		const columnOptions: PopoverSelectOption[] = [
			{ value: "", label: "Board default (no specific column)" },
			...(savedColumnMissingFromSections
				? [{ value: this.defaultColumnInput, label: fallbackColumnLabel }]
				: []),
			...this.sections.map((section) => ({ value: section.gid, label: section.name }))
		];

		return html`
		<div
			class="settings-page"
			data-project-settings-page="true"
		>
			<div class="ai-crumbs">${store.selectedTenantDisplayName.get()} · Settings</div>
			<h1 class="d-title">Project settings</h1>
			<p class="d-sub">Configure non-secret project defaults and integrations for the current project.</p>
			${when(
				Boolean(settingsCache.error),
				() => html`
				<div
					class="settings-feedback error"
					data-project-settings-load-error="true"
					role="alert"
				>
					<span>${settingsCache.error}</span>
					<button
						class="settings-button"
						data-asana-action="retry-settings"
						type="button"
						@click=${this.onRetrySettings}
					>
						Retry
					</button>
				</div>
				`,
				() => nothing
			)}
			<section
				class="settings-section"
				data-project-settings-section="integrations"
			>
				<div class="settings-section-head">
					<h2>Integrations</h2>
					<p class="settings-section-copy">Connect this project to an Asana board and optional default column for Push to board.</p>
				</div>
				${this.renderCredentialStatus(credentialCache.data, credentialCache.loading, credentialCache.error)}
				${this.renderSavedDefaults(savedAsana, record?.updatedAt ?? null)}
				<form
					class="settings-card settings-form"
					data-asana-settings-form="true"
					@submit=${this.onSaveSubmit}
				>
					<h3>Asana board and default column</h3>
					<div class="settings-field">
						<label
							class="settings-label"
							for="asana-board-input"
						>
							Asana board URL or GID
						</label>
						<div class="settings-input-row">
							<input
								class="settings-input"
								data-asana-board-input="true"
								?disabled=${isBusy}
								id="asana-board-input"
								placeholder="Paste Asana board URL or numeric GID"
								type="text"
								.value=${this.boardInput}
								@input=${this.onBoardInput}
							>
							<button
								class="settings-button"
								data-asana-action="load-columns"
								?disabled=${isBusy || this.sectionsLoading || this.boardInput.trim().length === 0}
								type="button"
								@click=${this.onLoadColumnsClick}
							>
								${when(this.sectionsLoading, () => html`Loading columns...`, () => html`Load columns`)}
							</button>
						</div>
					</div>
					<div class="settings-field">
						<label
							class="settings-label"
							for="asana-board-select"
						>
							Or pick from live Asana boards
						</label>
						<div class="settings-input-row">
							<logbook-search-select
								class="settings-select"
								data-asana-board-select="true"
								?disabled=${isBusy || this.boardsLoading}
								empty-text="No matching boards."
								id="asana-board-select"
								label="Or pick from live Asana boards"
								.options=${boardOptions}
								placeholder=${boardPlaceholder}
								search-placeholder="Search boards..."
								.value=${matchedBoardGid}
								@change=${this.onBoardSelectChange}
							></logbook-search-select>
							<button
								class="settings-button"
								data-asana-action="load-boards"
								?disabled=${isBusy || this.boardsLoading}
								type="button"
								@click=${this.onLoadBoardsClick}
							>
								${when(this.boardsLoading, () => html`Loading...`, () => html`Load boards`)}
							</button>
						</div>
						${when(
							Boolean(this.boardsError),
							() => html`<p class="settings-inline-error" data-asana-boards-error="true">${this.boardsError}</p>`,
							() => nothing
						)}
					</div>
					<div class="settings-field">
						<label
							class="settings-label"
							for="asana-column-select"
						>
							Default column (optional)
						</label>
						<logbook-select
							class="settings-select"
							data-asana-column-select="true"
							?disabled=${isBusy || this.sectionsLoading}
							id="asana-column-select"
							label="Default column (optional)"
							.options=${columnOptions}
							.value=${this.defaultColumnInput}
							@change=${this.onColumnSelectChange}
						></logbook-select>
						${when(
							Boolean(this.sectionsBoardLabel),
							() => html`<p class="settings-note">Loaded ${this.sections.length} columns from ${this.sectionsBoardLabel}.</p>`,
							() => nothing
						)}
						${when(
							Boolean(this.sectionsError),
							() => html`<p class="settings-inline-error" data-asana-sections-error="true">${this.sectionsError}</p>`,
							() => nothing
						)}
					</div>
					<div class="settings-field">
						<label
							class="settings-checkbox-label"
							for="asana-auto-push-input"
						>
							<input
								.checked=${this.autoPushInput}
								data-asana-auto-push-input="true"
								?disabled=${isBusy}
								id="asana-auto-push-input"
								type="checkbox"
								@change=${this.onAutoPushChange}
							>
							<span>Automatically create and push Asana tasks when initiatives are created or statuses change</span>
						</label>
					</div>
					<div class="settings-actions">
						<button
							class="settings-button settings-button-primary"
							data-asana-action="save"
							?disabled=${isBusy || this.boardInput.trim().length === 0}
							type="submit"
						>
							${when(this.busyAction === "save", () => html`Saving...`, () => html`Save defaults`)}
						</button>
						<button
							class="settings-button"
							data-asana-action="clear"
							?disabled=${isBusy || !hasSavedBoard}
							type="button"
							@click=${this.onClearClick}
						>
							${when(this.busyAction === "clear", () => html`Clearing...`, () => html`Clear defaults`)}
						</button>
					</div>
					${when(
						this.feedback,
						(currentFeedback) => html`
						<div
							class=${classMap({
								"settings-feedback": true,
								error: currentFeedback.kind === "error",
								success: currentFeedback.kind === "success"
							})}
							data-project-settings-feedback-kind=${currentFeedback.kind}
							role=${currentFeedback.kind === "error" ? "alert" : "status"}
						>
							${currentFeedback.message}
						</div>
						`,
						() => nothing
					)}
				</form>
			</section>
		</div>
		`;
	}

	static styles = css`
	:host {
		display: block;
	}
	.settings-page {
		max-width: 860px;
		margin: 0 auto;
		padding: 28px 32px 48px;
		display: flex;
		flex-direction: column;
		gap: 18px;
	}
	.ai-crumbs {
		font-size: 12px;
		color: var(--muted);
	}
	.d-title {
		margin: 0;
		font-size: 24px;
		line-height: 1.2;
		color: var(--text);
	}
	.d-sub {
		margin: 0;
		font-size: 13px;
		color: var(--muted);
	}
	.settings-section {
		display: flex;
		flex-direction: column;
		gap: 14px;
	}
	.settings-section-head h2 {
		margin: 0 0 4px;
		font-size: 16px;
		color: var(--text);
	}
	.settings-section-copy {
		margin: 0;
		font-size: 13px;
		color: var(--muted);
	}
	.settings-card {
		padding: 16px 18px;
		border: 1px solid var(--border);
		border-radius: 10px;
		background: var(--surface);
		display: flex;
		flex-direction: column;
		gap: 12px;
	}
	.settings-card h3 {
		margin: 0;
		font-size: 14px;
		color: var(--text);
	}
	.settings-card-head {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 10px;
	}
	.settings-title-row {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.settings-pill {
		display: inline-flex;
		align-items: center;
		padding: 2px 8px;
		border-radius: 999px;
		font-size: 11px;
		font-weight: 600;
		border: 1px solid var(--border);
		background: var(--surface-muted);
		color: var(--muted);
	}
	.settings-pill.configured {
		border-color: var(--accent);
		color: var(--accent);
	}
	.settings-meta-grid {
		display: flex;
		flex-wrap: wrap;
		gap: 8px 18px;
		font-size: 12px;
		color: var(--muted);
	}
	.settings-meta-item {
		display: inline-flex;
		align-items: center;
		gap: 6px;
	}
	.settings-meta-value {
		color: var(--text);
		font-weight: 600;
		font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
	}
	.settings-note {
		margin: 0;
		font-size: 12px;
		color: var(--muted);
	}
	.settings-field {
		display: flex;
		flex-direction: column;
		gap: 6px;
	}
	.settings-label {
		font-size: 12px;
		font-weight: 600;
		color: var(--text);
	}
	.settings-checkbox-label {
		display: inline-flex;
		align-items: center;
		gap: 8px;
		font-size: 13px;
		color: var(--text);
		cursor: pointer;
	}
	.settings-input-row {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.settings-input {
		flex: 1 1 260px;
		min-width: 200px;
		padding: 7px 10px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--bg);
		color: var(--text);
		font: inherit;
		font-size: 13px;
	}
	.settings-select {
		width: 100%;
		max-width: 100%;
		--select-bg: var(--bg);
	}
	.settings-input-row > .settings-select {
		flex: 1 1 260px;
		min-width: 200px;
		width: auto;
	}
	.settings-actions {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
	}
	.settings-button {
		padding: 6px 12px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface-muted);
		color: var(--text);
		cursor: pointer;
		font: inherit;
		font-size: 12px;
		font-weight: 600;
	}
	.settings-button:hover:not(:disabled) {
		border-color: var(--accent);
	}
	.settings-button:disabled {
		opacity: 0.6;
		cursor: default;
	}
	.settings-button-primary {
		border-color: var(--accent);
		background: var(--accent);
		color: var(--surface);
	}
	.settings-link-button {
		display: inline-flex;
		align-items: center;
		text-decoration: none;
	}
	.settings-link {
		color: var(--accent);
		text-decoration: none;
	}
	.settings-link:hover {
		text-decoration: underline;
	}
	.settings-feedback {
		padding: 10px 12px;
		border-radius: 8px;
		border: 1px solid var(--border);
		background: var(--surface-muted);
		color: var(--text);
		font-size: 12px;
		line-height: 1.45;
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		justify-content: space-between;
		gap: 8px;
	}
	.settings-feedback.success {
		border-color: var(--accent);
	}
	.settings-feedback.error {
		border-color: var(--danger);
		color: var(--danger);
	}
	.settings-inline-error {
		margin: 0;
		font-size: 12px;
		color: var(--danger);
	}
	`;
}

customElements.define("agent-logbook-project-settings-view", ProjectSettingsView);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-project-settings-view": ProjectSettingsView;
	}
}
