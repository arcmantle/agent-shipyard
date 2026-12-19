import { afterEach, describe, expect, it } from "vitest";
import "./search-select.js";
import type { LogbookSearchSelect } from "./search-select.js";

describe("logbook-search-select", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("opens in a logbook-popover with a search box, filters options, and dispatches change on selection", async () => {
		const select = document.createElement("logbook-search-select") as LogbookSearchSelect;
		select.label = "Asana board";
		select.placeholder = "Select an Asana board";
		select.searchPlaceholder = "Search boards...";
		select.options = [
			{ value: "1200001", label: "Engineering Roadmap", description: "Acme" },
			{ value: "1200002", label: "Platform Delivery", description: "Acme" },
			{ value: "1200003", label: "Customer Onboarding", description: "Support" }
		];
		document.body.append(select);
		await select.updateComplete;

		const popover = select.shadowRoot?.querySelector("logbook-popover");
		expect(popover).not.toBeNull();
		const trigger = select.shadowRoot?.querySelector<HTMLButtonElement>(".trigger");
		expect(trigger?.textContent?.trim()).toBe("Select an Asana board");

		const changes: string[] = [];
		select.addEventListener("change", (event) => {
			changes.push((event.target as LogbookSearchSelect).value);
		});

		trigger!.click();
		await select.updateComplete;
		expect(trigger?.getAttribute("aria-expanded")).toBe("true");

		const searchInput = select.shadowRoot?.querySelector<HTMLInputElement>(".search-input");
		expect(searchInput).not.toBeNull();
		expect(searchInput?.placeholder).toBe("Search boards...");

		searchInput!.value = "platform";
		searchInput!.dispatchEvent(new Event("input", { bubbles: true }));
		await select.updateComplete;

		const visibleOptions = [...(select.shadowRoot?.querySelectorAll<HTMLButtonElement>(".option") ?? [])];
		expect(visibleOptions.map((option) => option.dataset.value)).toEqual(["1200002"]);

		visibleOptions[0]!.click();
		await select.updateComplete;

		expect(select.value).toBe("1200002");
		expect(trigger?.textContent?.trim()).toBe("Platform Delivery");
		expect(trigger?.getAttribute("aria-expanded")).toBe("false");
		expect(changes).toEqual(["1200002"]);
	});

	it("shows empty state when no options match and clears search when clear button is clicked", async () => {
		const select = document.createElement("logbook-search-select") as LogbookSearchSelect;
		select.emptyText = "No boards match your search.";
		select.options = [
			{ value: "a", label: "Alpha" },
			{ value: "b", label: "Beta" }
		];
		document.body.append(select);
		await select.updateComplete;

		select.shadowRoot!.querySelector<HTMLButtonElement>(".trigger")!.click();
		await select.updateComplete;

		const searchInput = select.shadowRoot!.querySelector<HTMLInputElement>(".search-input")!;
		searchInput.value = "zzz";
		searchInput.dispatchEvent(new Event("input", { bubbles: true }));
		await select.updateComplete;

		expect(select.shadowRoot?.querySelectorAll(".option").length).toBe(0);
		expect(select.shadowRoot?.querySelector(".empty")?.textContent?.trim()).toBe("No boards match your search.");

		const clearButton = select.shadowRoot?.querySelector<HTMLButtonElement>(".search-clear");
		expect(clearButton).not.toBeNull();
		clearButton!.click();
		await select.updateComplete;

		expect(searchInput.value).toBe("");
		expect(select.shadowRoot?.querySelectorAll(".option").length).toBe(2);
	});

	it("supports keyboard navigation from the search box to options and Enter/Escape handling", async () => {
		const select = document.createElement("logbook-search-select") as LogbookSearchSelect;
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

		const searchInput = select.shadowRoot!.querySelector<HTMLInputElement>(".search-input")!;
		searchInput.value = "gam";
		searchInput.dispatchEvent(new Event("input", { bubbles: true }));
		await select.updateComplete;

		searchInput.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
		await select.updateComplete;
		expect(select.value).toBe("c");
		expect(trigger.getAttribute("aria-expanded")).toBe("false");

		trigger.click();
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("true");

		searchInput.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true }));
		await select.updateComplete;
		expect(trigger.getAttribute("aria-expanded")).toBe("false");
		expect(select.shadowRoot!.activeElement).toBe(trigger);
	});
});
