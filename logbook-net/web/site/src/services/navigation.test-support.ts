import { expect, vi } from "vitest";

import type { AgentLogbookStore } from "./agent-logbook-store.js";

/** Waits until a click that loads its target first has switched the view. */
export async function settleNavigation(store: AgentLogbookStore) {
	await vi.waitFor(() => expect(store.navigationPending.get()).toBe(false));
}
