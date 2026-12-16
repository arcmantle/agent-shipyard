import { afterEach, describe, expect, it } from "vitest";
import {
	MASTER_WIDTH_DEFAULT,
	MASTER_WIDTH_MAX,
	MASTER_WIDTH_MIN,
	SHELL_LAYOUT_STORAGE_KEY,
	clampMasterWidth,
	readShellLayout,
	writeShellLayout
} from "./shell-layout.js";

afterEach(() => {
	window.localStorage.removeItem(SHELL_LAYOUT_STORAGE_KEY);
});

describe("shell layout persistence", () => {
	it("clamps the master width to its bounds and falls back for invalid numbers", () => {
		expect(clampMasterWidth(10)).toBe(MASTER_WIDTH_MIN);
		expect(clampMasterWidth(5000)).toBe(MASTER_WIDTH_MAX);
		expect(clampMasterWidth(412.4)).toBe(412);
		expect(clampMasterWidth(Number.NaN)).toBe(MASTER_WIDTH_DEFAULT);
	});

	it("reads defaults when nothing or invalid data is stored", () => {
		expect(readShellLayout()).toEqual({ masterCollapsed: null, masterWidth: MASTER_WIDTH_DEFAULT, railCollapsed: false });

		window.localStorage.setItem(SHELL_LAYOUT_STORAGE_KEY, "{not json");
		expect(readShellLayout().masterWidth).toBe(MASTER_WIDTH_DEFAULT);

		window.localStorage.setItem(SHELL_LAYOUT_STORAGE_KEY, JSON.stringify({ masterCollapsed: "yes", masterWidth: "wide", railCollapsed: 1 }));
		expect(readShellLayout()).toEqual({ masterCollapsed: null, masterWidth: MASTER_WIDTH_DEFAULT, railCollapsed: false });
	});

	it("merges written values and clamps a stored width that is out of bounds", () => {
		writeShellLayout({ masterWidth: 500 });
		writeShellLayout({ railCollapsed: true });
		expect(readShellLayout()).toEqual({ masterCollapsed: null, masterWidth: 500, railCollapsed: true });

		window.localStorage.setItem(SHELL_LAYOUT_STORAGE_KEY, JSON.stringify({ masterWidth: 9999 }));
		expect(readShellLayout().masterWidth).toBe(MASTER_WIDTH_MAX);
	});
});
