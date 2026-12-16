import { afterEach, describe, expect, it } from "vitest";

import { onTablistKeyDown } from "./tablist-keyboard.js";

function mountTablist() {
	const tablist = document.createElement("div");
	tablist.setAttribute("role", "tablist");
	const clicked: string[] = [];
	for (const name of ["one", "two", "three"]) {
		const tab = document.createElement("button");
		tab.setAttribute("role", "tab");
		tab.dataset.tab = name;
		tab.addEventListener("click", () => clicked.push(name));
		tablist.appendChild(tab);
	}
	tablist.addEventListener("keydown", onTablistKeyDown);
	document.body.appendChild(tablist);
	return { clicked, tabs: [...tablist.querySelectorAll<HTMLButtonElement>("button")] };
}

function press(target: HTMLElement, key: string) {
	const event = new KeyboardEvent("keydown", { bubbles: true, cancelable: true, key });
	target.dispatchEvent(event);
	return event;
}

afterEach(() => {
	document.body.replaceChildren();
});

describe("tablist keyboard navigation", () => {
	it("moves focus and selection with arrow keys and wraps around", () => {
		const { clicked, tabs } = mountTablist();
		tabs[0]!.focus();

		expect(press(tabs[0]!, "ArrowRight").defaultPrevented).toBe(true);
		expect(document.activeElement).toBe(tabs[1]);
		press(tabs[1]!, "ArrowRight");
		press(tabs[2]!, "ArrowRight");
		expect(document.activeElement).toBe(tabs[0]);
		press(tabs[0]!, "ArrowLeft");
		expect(document.activeElement).toBe(tabs[2]);
		expect(clicked).toEqual(["two", "three", "one", "three"]);
	});

	it("jumps to the first and last tab with Home and End", () => {
		const { tabs } = mountTablist();
		tabs[1]!.focus();

		press(tabs[1]!, "End");
		expect(document.activeElement).toBe(tabs[2]);
		press(tabs[2]!, "Home");
		expect(document.activeElement).toBe(tabs[0]);
	});

	it("ignores other keys", () => {
		const { clicked, tabs } = mountTablist();
		tabs[0]!.focus();

		expect(press(tabs[0]!, "a").defaultPrevented).toBe(false);
		expect(clicked).toEqual([]);
	});
});
