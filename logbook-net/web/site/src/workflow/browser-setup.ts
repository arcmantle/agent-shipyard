import { afterEach, beforeEach, inject, vi } from "vitest";

/** The requests that the site clients sent to the host in the current test, in order. */
export const requests: { method: string; path: string; body: unknown }[] = [];

export const apiUrl = inject("apiUrl");

// When a test ends, the page is cleared before React has unmounted the BlockNote tree of the editor, and React then removes a node that is already gone
// (a NotFoundError of the teardown, as in `src/components/instructions-view.test.ts`). A window error listener turns off the default report of Vitest,
// so this listener ignores only that error and reports every other uncaught error as Vitest does.
window.addEventListener("error", (event) => {
	const error = event.error as { name?: string; message?: string } | null;
	if (error?.name === "NotFoundError" && /node to be removed is not a child/.test(error.message ?? "")) {
		event.preventDefault();
		return;
	}

	if (error != null) {
		event.preventDefault();
		process.emit("uncaughtException", error as Error);
	}
});

beforeEach(() => {
	requests.length = 0;
	const real = globalThis.fetch;
	// The site clients use paths relative to the origin of the page. In the real site the host serves the page; here the paths go to the host.
	vi.stubGlobal("fetch", async (input: RequestInfo | URL, init?: RequestInit) => {
		const url = new URL(input instanceof Request ? input.url : String(input), apiUrl);
		const host = new URL(apiUrl);
		url.protocol = host.protocol;
		url.host = host.host;
		const raw = init?.body;
		requests.push({ method: init?.method ?? "GET", path: url.pathname + url.search, body: typeof raw === "string" ? JSON.parse(raw) : undefined });
		return real(url, init);
	});
	Object.defineProperty(document, "execCommand", { configurable: true, value: vi.fn(() => false) });
	vi.stubGlobal("matchMedia", (query: string) => ({
		matches: false, media: query, onchange: null,
		addListener() {}, removeListener() {}, addEventListener() {}, removeEventListener() {}, dispatchEvent() { return true; }
	}));
	Object.defineProperties(HTMLDialogElement.prototype, {
		showModal: { configurable: true, value(this: HTMLDialogElement) { this.open = true; } },
		close: { configurable: true, value(this: HTMLDialogElement) { this.open = false; } }
	});
});

afterEach(async () => {
	// The editor unmounts its React tree when its view leaves the page. Wait for that before the next test.
	document.body.replaceChildren();
	await new Promise((resolve) => setTimeout(resolve, 50));
	Reflect.deleteProperty(document, "execCommand");
	vi.restoreAllMocks();
	vi.unstubAllGlobals();
});
