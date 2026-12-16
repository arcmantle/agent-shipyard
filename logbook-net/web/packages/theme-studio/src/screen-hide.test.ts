import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
	IDLE_HIDE_TIMEOUT_MS,
	ScreenHideController,
	type ThemeScreenHideRestore
} from "./index.js";

describe("ScreenHideController", () => {
	beforeEach(() => {
		vi.useFakeTimers();
		document.body.className = "";
		document.body.replaceChildren();
	});

	afterEach(() => {
		vi.useRealTimers();
		document.body.className = "";
		document.body.replaceChildren();
	});

	it("supports manual hide, body scroll lock, Escape key restore with focus restoration, and restore button click", async () => {
		const trigger = document.createElement("button");
		document.body.append(trigger);
		const focusSpy = vi.spyOn(trigger, "focus");

		const states: boolean[] = [];
		const controller = new ScreenHideController({
			canAutoHide: () => true,
			onChange: (hidden) => states.push(hidden)
		});
		controller.connect();

		// Simulate keyboard activation (detail === 0), then verify repeated hide() keeps saved trigger.
		const keyClick = new MouseEvent("click", { detail: 0 });
		Object.defineProperty(keyClick, "currentTarget", { value: trigger });
		controller.hide(keyClick, trigger);
		controller.hide();

		expect(controller.hidden).toBe(true);
		expect(document.body.classList.contains("screen-hidden")).toBe(true);
		expect(states).toEqual([true]);

		const esc = new KeyboardEvent("keydown", { key: "Escape", cancelable: true });
		document.dispatchEvent(esc);
		expect(esc.defaultPrevented).toBe(true);
		expect(controller.hidden).toBe(false);
		expect(document.body.classList.contains("screen-hidden")).toBe(false);
		await Promise.resolve();
		expect(focusSpy).toHaveBeenCalledTimes(1);

		// Restore via <theme-screen-hide-restore> button click.
		controller.hide();
		expect(controller.hidden).toBe(true);
		const restoreBtn = document.createElement("theme-screen-hide-restore") as ThemeScreenHideRestore;
		restoreBtn.addEventListener("restore-screen", () => controller.show());
		document.body.append(restoreBtn);
		await restoreBtn.updateComplete;

		restoreBtn.shadowRoot?.querySelector<HTMLButtonElement>('[data-action="show-screen"]')?.click();
		expect(controller.hidden).toBe(false);

		controller.disconnect();
	});

	it("auto-hides after 5 minutes of inactivity, resets on user activity, and skips auto-hide when disabled", () => {
		expect(IDLE_HIDE_TIMEOUT_MS).toBe(5 * 60 * 1000);

		let allowAutoHide = true;
		const controller = new ScreenHideController({
			canAutoHide: () => allowAutoHide
		});
		controller.connect();

		// Advance 4 minutes, then trigger user activity -> should NOT hide at 5 minutes.
		vi.advanceTimersByTime(4 * 60 * 1000);
		document.dispatchEvent(new Event("pointermove"));
		vi.advanceTimersByTime(2 * 60 * 1000);
		expect(controller.hidden).toBe(false);

		// Advance remaining 3 minutes without activity -> auto-hides.
		vi.advanceTimersByTime(3 * 60 * 1000);
		expect(controller.hidden).toBe(true);

		controller.show();
		allowAutoHide = false;
		controller.syncIdleTimer();
		vi.advanceTimersByTime(IDLE_HIDE_TIMEOUT_MS + 1000);
		expect(controller.hidden).toBe(false);

		controller.disconnect();
	});
});
