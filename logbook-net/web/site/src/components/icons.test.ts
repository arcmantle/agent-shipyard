import { describe, expect, it } from "vitest";

import { CONSOLE_SECTIONS } from "../models.js";
import {
	LOGBOOK_ICON_NAMES,
	entityKindIconName,
	renderIcon,
	searchSourceIconName,
	sectionIconName,
	statusIconName,
	themeIconName
} from "./icons.js";

describe("Lucide icon helpers", () => {
	it("renders valid Lucide SVG icons for every registered icon key with size and strokeWidth options", () => {
		expect(LOGBOOK_ICON_NAMES.length).toBeGreaterThan(0);

		for (const name of LOGBOOK_ICON_NAMES) {
			const svg = renderIcon(name, { size: 18, strokeWidth: 1.5 });
			expect(svg.tagName.toLowerCase()).toBe("svg");
			expect(svg.getAttribute("data-icon")).toBe(name);
			expect(svg.getAttribute("width")).toBe("18");
			expect(svg.getAttribute("height")).toBe("18");
			expect(svg.getAttribute("stroke-width")).toBe("1.5");
			expect(svg.getAttribute("aria-hidden")).toBe("true");
			expect(svg.querySelector("path, circle, rect, line, polyline, polygon")).not.toBeNull();
		}

		// Calling renderIcon twice produces distinct SVG nodes so icons can appear multiple times in the DOM.
		const first = renderIcon("copy");
		const second = renderIcon("copy");
		expect(first).not.toBe(second);
	});

	it("applies accessible labeling when a label option is given", () => {
		const svg = renderIcon("sync", { className: "sync-badge", label: "Live updates connected", size: 14 });
		expect(svg.getAttribute("role")).toBe("img");
		expect(svg.getAttribute("aria-label")).toBe("Live updates connected");
		expect(svg.hasAttribute("aria-hidden")).toBe(false);
		expect(svg.getAttribute("class")).toContain("logbook-icon");
		expect(svg.getAttribute("class")).toContain("sync-badge");
	});

	it("maps sections, entity kinds, statuses, and theme modes to typed Lucide icons with safe fallbacks", () => {
		const validNames = new Set<string>(LOGBOOK_ICON_NAMES);

		for (const section of CONSOLE_SECTIONS) {
			const iconName = sectionIconName(section);
			expect(validNames.has(iconName)).toBe(true);
			expect(renderIcon(iconName).tagName.toLowerCase()).toBe("svg");
		}

		for (const kind of ["project", "epic", "initiative", "plan", "prd", "adr", "userStory", "issue", "debt", "handoff", "unknown-kind"]) {
			expect(validNames.has(entityKindIconName(kind))).toBe(true);
		}
		expect(entityKindIconName("adr")).toBe("adrs");
		expect(entityKindIconName("debt")).toBe("debt");
		expect(entityKindIconName("unknown-kind")).toBe("issues");

		for (const status of ["todo", "in-progress", "blocked", "cancelled", "deferred", "done", "complete", "closed", "draft", "active", "paused", "ready", "approved", "superseded", "current", "archived", "open", "resolved", "unknown-status"]) {
			expect(validNames.has(statusIconName(status))).toBe(true);
		}
		expect(statusIconName("blocked")).toBe("statusBlocked");
		expect(statusIconName("cancelled")).toBe("statusBlocked");
		expect(statusIconName("done")).toBe("statusDone");
		expect(statusIconName("complete")).toBe("statusDone");
		expect(statusIconName("closed")).toBe("statusDone");
		expect(statusIconName("unknown-status")).toBe("statusTodo");

		for (const sourceType of ["entity", "context", "context-term", "plan-entry", "issue-comment"] as const) {
			expect(validNames.has(searchSourceIconName(sourceType))).toBe(true);
		}

		expect(themeIconName("light")).toBe("themeLight");
		expect(themeIconName("dark")).toBe("themeDark");
		expect(themeIconName("system")).toBe("themeSystem");
	});
});
