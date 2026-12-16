import { afterEach, describe, expect, it, vi } from "vitest";

import "./reference-copy-button.js";

const FULL_REF = "ISS_7VA1FG2ECW8YW9D96N5CW6SPQZ";
const SHORT_REF = "ISS_MTYR79";

const originalClipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");

afterEach(() => {
	vi.useRealTimers();
	if (originalClipboardDescriptor) {
		Object.defineProperty(navigator, "clipboard", originalClipboardDescriptor);
	} else {
		delete (navigator as { clipboard?: unknown }).clipboard;
	}
	document.body.replaceChildren();
});

describe("reference copy button", () => {
	it("copies the full canonical reference via the clipboard API with clear feedback and resets after timeout", async () => {
		vi.useFakeTimers();
		const copiedValues: string[] = [];
		const parentClicks = vi.fn();

		Object.defineProperty(navigator, "clipboard", {
			configurable: true,
			value: {
				writeText: async (text: string) => {
					copiedValues.push(text);
				}
			}
		});

		const wrapper = document.createElement("div");
		wrapper.addEventListener("click", parentClicks);

		const el = document.createElement("agent-logbook-reference-copy");
		el.reference = FULL_REF;
		el.displayReference = SHORT_REF;
		el.feedbackDurationMs = 1200;

		const copiedEvents: string[] = [];
		el.addEventListener("reference-copied", (event) => {
			copiedEvents.push((event as CustomEvent<{ reference: string }>).detail.reference);
		});

		wrapper.appendChild(el);
		document.body.appendChild(wrapper);
		await el.updateComplete;

		const button = el.shadowRoot?.querySelector<HTMLButtonElement>("button.ref-copy-button");
		expect(button).not.toBeNull();
		expect(button?.getAttribute("aria-label")).toBe(`Copy reference ${FULL_REF}`);
		expect(button?.getAttribute("title")).toBe(`Copy ${FULL_REF}`);
		expect(button?.textContent).toContain(SHORT_REF);
		expect(button?.querySelector('svg[data-icon="copy"]')).not.toBeNull();

		button?.click();
		await Promise.resolve();
		await Promise.resolve();
		await el.updateComplete;

		expect(copiedValues).toEqual([FULL_REF]);
		expect(copiedEvents).toEqual([FULL_REF]);
		expect(parentClicks).not.toHaveBeenCalled();
		expect(button?.dataset.copyState).toBe("copied");
		expect(button?.textContent).toContain("Copied");
		expect(button?.querySelector('svg[data-icon="check"]')).not.toBeNull();
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toContain(FULL_REF);

		vi.advanceTimersByTime(1200);
		await el.updateComplete;

		expect(button?.dataset.copyState).toBe("idle");
		expect(button?.querySelector('svg[data-icon="copy"]')).not.toBeNull();
	});

	it("shows clear error feedback when clipboard write fails", async () => {
		vi.useFakeTimers();
		const el = document.createElement("agent-logbook-reference-copy");
		el.reference = FULL_REF;
		el.feedbackDurationMs = 1000;
		el.copyText = async () => {
			throw new Error("Clipboard permission denied");
		};
		document.body.appendChild(el);
		await el.updateComplete;

		const button = el.shadowRoot?.querySelector<HTMLButtonElement>("button.ref-copy-button");
		button?.click();
		await Promise.resolve();
		await Promise.resolve();
		await el.updateComplete;

		expect(button?.dataset.copyState).toBe("error");
		expect(button?.textContent).toContain("Copy failed");
		expect(button?.querySelector('svg[data-icon="error"]')).not.toBeNull();
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toContain("Failed to copy");

		vi.advanceTimersByTime(1000);
		await el.updateComplete;
		expect(button?.dataset.copyState).toBe("idle");
	});

	it("supports compact mode and resets copy feedback on reference change and disconnect", async () => {
		vi.useFakeTimers();
		const el = document.createElement("agent-logbook-reference-copy");
		el.reference = FULL_REF;
		el.compact = true;
		el.feedbackDurationMs = 1500;
		el.copyText = async () => {};
		document.body.appendChild(el);
		await el.updateComplete;

		const button = el.shadowRoot?.querySelector<HTMLButtonElement>("button.ref-copy-button");
		expect(button?.classList.contains("compact")).toBe(true);
		expect(button?.querySelector('svg[data-icon="copy"]')?.getAttribute("width")).toBe("12");

		button?.click();
		await Promise.resolve();
		await Promise.resolve();
		await el.updateComplete;
		expect(button?.dataset.copyState).toBe("copied");

		// Changing reference resets feedback immediately without waiting for the timer.
		const nextRef = "ISS_5C5PH5XGEZ9PS8B0ZD24YFD08M";
		el.reference = nextRef;
		await el.updateComplete;
		expect(button?.dataset.copyState).toBe("idle");
		expect(button?.getAttribute("aria-label")).toBe(`Copy reference ${nextRef}`);

		// Disconnecting during active feedback resets state and clears timers before reconnecting.
		button?.click();
		await Promise.resolve();
		await Promise.resolve();
		await el.updateComplete;
		expect(button?.dataset.copyState).toBe("copied");

		el.remove();
		document.body.appendChild(el);
		await el.updateComplete;
		expect(el.shadowRoot?.querySelector<HTMLButtonElement>("button.ref-copy-button")?.dataset.copyState).toBe("idle");

		vi.advanceTimersByTime(2000);
		await el.updateComplete;
		expect(el.shadowRoot?.querySelector<HTMLButtonElement>("button.ref-copy-button")?.dataset.copyState).toBe("idle");
	});

	it("renders nothing for a blank reference and uses token-based standard CSS", async () => {
		const el = document.createElement("agent-logbook-reference-copy");
		el.reference = "   ";
		document.body.appendChild(el);
		await el.updateComplete;

		expect(el.shadowRoot?.querySelector("button")).toBeNull();

		const styles = (el.constructor as typeof el.constructor & { styles: { cssText: string } }).styles.cssText;
		expect(styles).not.toMatch(/#[0-9a-fA-F]{3,8}\b/);
		expect(styles).not.toMatch(/\b(?:height|width)\s*:\s*stretch\b/);
	});
});
