import { afterEach, describe, expect, it } from "vitest";
import "./popover.js";
import type { LogbookPopover, LogbookSelect, PopoverToggleDetail } from "./popover.js";

describe("logbook-popover", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("uses native popover and CSS anchor positioning and toggles on trigger click", async () => {
		const host = document.createElement("logbook-popover") as LogbookPopover;
		host.placement = "bottom-end";
		host.matchWidth = true;
		const trigger = document.createElement("button");
		trigger.slot = "trigger";
		trigger.textContent = "Open";
		const item = document.createElement("button");
		item.dataset.popoverClose = "";
		item.textContent = "Action";
		host.append(trigger, item);
		document.body.append(host);
		await host.updateComplete;

		const panel = host.shadowRoot?.querySelector<HTMLElement>(".panel");
		expect(panel?.getAttribute("popover")).toBe("auto");
		expect(panel?.getAttribute("data-placement")).toBe("bottom-end");
		expect(panel?.hasAttribute("data-match-width")).toBe(true);

		const styles = (host.constructor as typeof LogbookPopover).styles.cssText;
		expect(styles).toContain("anchor-name: --popover-anchor");
		expect(styles).toContain("position-anchor: --popover-anchor");
		expect(styles).toContain("position-try-fallbacks");
		expect(styles).toContain("width: var(--popover-width, anchor-size(width))");
		expect(styles).toContain("max-inline-size: min(var(--popover-max-width, anchor-size(width)), calc(100vw - 16px))");

		const events: boolean[] = [];
		host.addEventListener("popover-toggle", (e) => {
			events.push((e as CustomEvent<PopoverToggleDetail>).detail.open);
		});

		trigger.click();
		await host.updateComplete;
		expect(host.open).toBe(true);
		expect(trigger.getAttribute("aria-expanded")).toBe("true");
		expect(events).toEqual([true]);

		item.click();
		await host.updateComplete;
		expect(host.open).toBe(false);
		expect(trigger.getAttribute("aria-expanded")).toBe("false");
		expect(events).toEqual([true, false]);
	});

	it("does not re-open when native light-dismiss closes before trigger click", async () => {
		const host = document.createElement("logbook-popover") as LogbookPopover;
		const trigger = document.createElement("button");
		trigger.slot = "trigger";
		trigger.textContent = "Menu";
		host.append(trigger);
		document.body.append(host);
		await host.updateComplete;

		trigger.click();
		await host.updateComplete;
		expect(host.open).toBe(true);

		trigger.dispatchEvent(new Event("pointerdown", { bubbles: true }));
		const panel = host.shadowRoot!.querySelector<HTMLElement>(".panel")!;
		const toggleEvent = new Event("toggle");
		Object.defineProperty(toggleEvent, "newState", { value: "closed" });
		panel.dispatchEvent(toggleEvent);
		await host.updateComplete;
		expect(host.open).toBe(false);

		trigger.click();
		await host.updateComplete;
		expect(host.open).toBe(false);
	});
});

describe("logbook-select", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("renders options, updates value on click, and dispatches change", async () => {
		const select = document.createElement("logbook-select") as LogbookSelect;
		select.label = "Sort by";
		select.options = [
			{ value: "changed", label: "Last changed" },
			{ value: "created", label: "Date created" },
			{ value: "title", label: "Title" }
		];
		select.value = "changed";
		document.body.append(select);
		await select.updateComplete;

		const trigger = select.shadowRoot?.querySelector<HTMLButtonElement>(".trigger");
		expect(trigger?.textContent?.trim()).toBe("Last changed");
		expect(trigger?.getAttribute("aria-expanded")).toBe("false");

		const changes: string[] = [];
		select.addEventListener("change", (e) => {
			changes.push((e.target as LogbookSelect).value);
		});

		trigger!.click();
		await select.updateComplete;
		expect(trigger?.getAttribute("aria-expanded")).toBe("true");

		const option = select.shadowRoot?.querySelector<HTMLButtonElement>('[data-value="title"]');
		expect(option).not.toBeNull();
		option!.click();
		await select.updateComplete;

		expect(select.value).toBe("title");
		expect(trigger?.textContent?.trim()).toBe("Title");
		expect(trigger?.getAttribute("aria-expanded")).toBe("false");
		expect(changes).toEqual(["title"]);
	});

	it("supports keyboard navigation and Escape dismissal", async () => {
		const select = document.createElement("logbook-select") as LogbookSelect;
		select.options = [
			{ value: "a", label: "Alpha" },
			{ value: "b", label: "Beta" },
			{ value: "c", label: "Gamma" }
		];
		select.value = "a";
		document.body.append(select);
		await select.updateComplete;

		const trigger = select.shadowRoot!.querySelector<HTMLButtonElement>(".trigger")!;
		trigger.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("true");

		const listbox = select.shadowRoot!.querySelector<HTMLElement>(".listbox")!;
		listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("false");

		trigger.dispatchEvent(new KeyboardEvent("keydown", { key: "ArrowDown", bubbles: true }));
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("true");

		listbox.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", bubbles: true }));
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("false");
		expect(select.shadowRoot!.activeElement).toBe(trigger);
	});
});
