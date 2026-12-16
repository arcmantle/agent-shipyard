import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it } from "vitest";

const BROWSING_SOURCES = [
	"../agent-logbook-app.ts",
	"context-view.ts",
	"entity-detail-renderers.ts",
	"global-search-overlay.ts",
	"initiative-detail-view.ts",
	"issue-detail-view.ts",
	"issue-list-view.ts",
	"orchestration-view.ts",
	"record-browser-elements.ts"
];

describe("browsing view styles", () => {
	for (const file of BROWSING_SOURCES) {
		const source = readFileSync(resolve(process.cwd(), "src/components", file), "utf8");

		it(`${file} uses design tokens instead of hardcoded colors`, () => {
			expect(source).not.toMatch(/#[0-9a-fA-F]{3,8}\b/);
			expect(source).not.toMatch(/\brgba?\(/);
			expect(source).not.toMatch(/color-mix\([^)]*\b(white|black)\b/);
		});

		it(`${file} avoids non-portable stretch widths`, () => {
			expect(source).not.toContain("width: stretch");
		});
	}
});
