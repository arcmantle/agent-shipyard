export const SHELL_LAYOUT_STORAGE_KEY = "agent-logbook-shell-layout";

export const MASTER_WIDTH_DEFAULT = 380;
export const MASTER_WIDTH_MIN = 280;
export const MASTER_WIDTH_MAX = 640;

export type ShellLayoutState = {
	masterWidth: number;
	railCollapsed: boolean;
	masterCollapsed: boolean | null;
};

export function clampMasterWidth(width: number): number {
	if (!Number.isFinite(width)) {
		return MASTER_WIDTH_DEFAULT;
	}

	return Math.min(MASTER_WIDTH_MAX, Math.max(MASTER_WIDTH_MIN, Math.round(width)));
}

function defaultLayout(): ShellLayoutState {
	return { masterWidth: MASTER_WIDTH_DEFAULT, railCollapsed: false, masterCollapsed: null };
}

/** Reads the persisted shell layout. Invalid or missing values fall back to defaults. */
export function readShellLayout(): ShellLayoutState {
	const layout = defaultLayout();
	try {
		const stored = window.localStorage.getItem(SHELL_LAYOUT_STORAGE_KEY);
		if (!stored) {
			return layout;
		}

		const parsed = JSON.parse(stored) as Partial<Record<keyof ShellLayoutState, unknown>> | null;
		if (!parsed || typeof parsed !== "object") {
			return layout;
		}

		if (typeof parsed.masterWidth === "number") {
			layout.masterWidth = clampMasterWidth(parsed.masterWidth);
		}
		if (typeof parsed.railCollapsed === "boolean") {
			layout.railCollapsed = parsed.railCollapsed;
		}
		if (typeof parsed.masterCollapsed === "boolean") {
			layout.masterCollapsed = parsed.masterCollapsed;
		}
	} catch {
		return defaultLayout();
	}

	return layout;
}

/** Merges a partial layout into the persisted shell layout. Storage failures are ignored. */
export function writeShellLayout(patch: Partial<ShellLayoutState>): void {
	try {
		const next = { ...readShellLayout(), ...patch };
		window.localStorage.setItem(SHELL_LAYOUT_STORAGE_KEY, JSON.stringify(next));
	} catch {
		// Persistence is best effort.
	}
}
