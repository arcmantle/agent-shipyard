import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { IDLE_HIDE_TIMEOUT_MS, ScreenHideController, type ScreenHideHost } from "./index.js";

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

	it("supports manual hide, body scroll lock, Escape key restore with focus restoration, and host notifications", async () => {
		const trigger = document.createElement("button");
		document.body.append(trigger);
		const focusSpy = vi.spyOn(trigger, "focus");
		const focusRestoreSpy = vi.fn();

		let registered: ScreenHideController | null = null;
		const requestUpdate = vi.fn();
		const host: ScreenHideHost = {
			addController: (ctrl) => {
				registered = ctrl;
			},
			requestUpdate,
			updateComplete: Promise.resolve()
		};

		const states: boolean[] = [];
		const controller = new ScreenHideController({
			host,
			canAutoHide: () => true,
			onChange: (hidden) => states.push(hidden),
			onFocusRestoreButton: focusRestoreSpy
		});
		expect(registered).toBe(controller);
		controller.hostConnected();

		const keyClick = new MouseEvent("click", { detail: 0 });
		Object.defineProperty(keyClick, "currentTarget", { value: trigger });
		controller.hide(keyClick, trigger);
		controller.hide();

		expect(controller.hidden).toBe(true);
		expect(document.body.classList.contains("screen-hidden")).toBe(true);
		expect(states).toEqual([true]);
		expect(requestUpdate).toHaveBeenCalledTimes(1);
		await Promise.resolve();
		expect(focusRestoreSpy).toHaveBeenCalledTimes(1);

		const esc = new KeyboardEvent("keydown", { key: "Escape", cancelable: true });
		document.dispatchEvent(esc);
		expect(esc.defaultPrevented).toBe(true);
		expect(controller.hidden).toBe(false);
		expect(document.body.classList.contains("screen-hidden")).toBe(false);
		await Promise.resolve();
		expect(focusSpy).toHaveBeenCalledTimes(1);

		controller.toggle();
		expect(controller.hidden).toBe(true);
		controller.toggle();
		expect(controller.hidden).toBe(false);

		controller.hostDisconnected();
	});

	it("auto-hides after 5 minutes of inactivity, resets on user activity, and skips auto-hide when disabled", () => {
		expect(IDLE_HIDE_TIMEOUT_MS).toBe(5 * 60 * 1000);

		let allowAutoHide = true;
		const controller = new ScreenHideController({
			canAutoHide: () => allowAutoHide
		});
		controller.connect();

		vi.advanceTimersByTime(4 * 60 * 1000);
		document.dispatchEvent(new Event("pointermove"));
		vi.advanceTimersByTime(2 * 60 * 1000);
		expect(controller.hidden).toBe(false);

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
