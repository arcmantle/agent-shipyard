// @vitest-environment jsdom
import { afterEach, describe, expect, it, vi } from "vitest";

import { markdownProseStyles } from "../styles/markdown-prose-styles.js";
import "./markdown-view.js";

afterEach(() => {
	vi.useRealTimers();
	document.body.replaceChildren();
});

describe("shared markdown view", () => {
	it("renders headings, lists, tables, blockquotes, inline code, links, and fenced code blocks with token-based prose styles", async () => {
		const el = document.createElement("agent-logbook-markdown");
		el.markdown = [
			"# Architecture",
			"",
			"Use `renderIcon()` and [the docs](https://example.com/docs).",
			"",
			"- First item",
			"- Second item",
			"",
			"> Quoted guidance",
			"",
			"| Column | Value |",
			"| --- | --- |",
			"| Mode | Light |",
			"",
			"```ts",
			"const answer = 42;",
			"```"
		].join("\n");

		document.body.appendChild(el);
		await el.updateComplete;

		const prose = el.shadowRoot?.querySelector(".markdown-prose");
		expect(prose).not.toBeNull();
		expect(prose?.querySelector("h1")?.textContent).toBe("Architecture");
		expect(prose?.querySelectorAll("ul > li").length).toBe(2);
		expect(prose?.querySelector("blockquote")?.textContent?.trim()).toBe("Quoted guidance");
		expect(prose?.querySelector("p code")?.textContent).toBe("renderIcon()");
		expect(prose?.querySelector("a")?.getAttribute("href")).toBe("https://example.com/docs");
		expect(prose?.querySelector(".md-table-wrap > table tbody tr td")?.textContent).toBe("Mode");
		expect(prose?.querySelector(".md-code-block .md-code-lang")?.textContent).toBe("ts");
		expect(prose?.querySelector(".md-code-block pre code")?.textContent).toContain("const answer = 42;");

		const cssText = markdownProseStyles.cssText;
		expect(cssText).not.toMatch(/#[0-9a-fA-F]{3,8}\b/);
		expect(cssText).not.toMatch(/\b(?:height|width)\s*:\s*stretch\b/);
	});

	it("sanitizes XSS scripts, style tags, javascript links, and inline event handlers", async () => {
		const el = document.createElement("agent-logbook-markdown");
		el.markdown = [
			"Safe intro",
			"",
			'<script>window.__xss = true;</script>',
			'<style>body { display: none; }</style>',
			'<img src="x" onerror="window.__xss = true" alt="broken">',
			'<a href="javascript:alert(1)" onclick="alert(2)">Bad link</a>',
			'<iframe src="https://evil.example"></iframe>',
			"",
			'```js" onclick="alert(3)',
			"console.log('ok');",
			"```"
		].join("\n");

		document.body.appendChild(el);
		await el.updateComplete;

		const prose = el.shadowRoot?.querySelector(".markdown-prose");
		expect(prose).not.toBeNull();
		expect(prose?.querySelector("script")).toBeNull();
		expect(prose?.querySelector("style")).toBeNull();
		expect(prose?.querySelector("iframe")).toBeNull();

		const img = prose?.querySelector("img");
		expect(img?.getAttribute("onerror")).toBeNull();

		const link = prose?.querySelector("a");
		expect(link?.getAttribute("onclick")).toBeNull();
		expect(link?.getAttribute("href") ?? "").not.toMatch(/^javascript:/i);

		const copyButton = prose?.querySelector<HTMLButtonElement>(".md-code-copy");
		expect(copyButton?.getAttribute("onclick")).toBeNull();
		expect(prose?.querySelector(".md-code-block")?.innerHTML).not.toContain("onclick=");
		expect(prose?.textContent).toContain("Safe intro");
	});

	it("copies fenced code block text with clear feedback, timeout reset, and error handling", async () => {
		vi.useFakeTimers();
		const copied: string[] = [];
		let shouldFail = false;

		const el = document.createElement("agent-logbook-markdown");
		el.feedbackDurationMs = 1500;
		el.copyText = async (text) => {
			if (shouldFail) {
				throw new Error("Copy denied");
			}
			copied.push(text);
		};
		el.markdown = [
			"```bash",
			"pnpm test",
			"pnpm typecheck",
			"```"
		].join("\n");

		document.body.appendChild(el);
		await el.updateComplete;

		const copyButton = el.shadowRoot?.querySelector<HTMLButtonElement>("button.md-code-copy");
		expect(copyButton).not.toBeNull();
		expect(copyButton?.getAttribute("aria-label")).toBe("Copy bash code");
		expect(copyButton?.querySelector('svg[data-icon="copy"]')).not.toBeNull();

		copyButton?.click();
		await Promise.resolve();
		await el.updateComplete;

		expect(copied).toEqual(["pnpm test\npnpm typecheck"]);
		expect(copyButton?.dataset.copyState).toBe("copied");
		expect(copyButton?.textContent).toContain("Copied");
		expect(copyButton?.querySelector('svg[data-icon="check"]')).not.toBeNull();
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toContain("Copied");

		vi.advanceTimersByTime(1500);
		await el.updateComplete;
		expect(copyButton?.dataset.copyState).toBe("idle");
		expect(copyButton?.querySelector('svg[data-icon="copy"]')).not.toBeNull();

		shouldFail = true;
		copyButton?.click();
		await Promise.resolve();
		await el.updateComplete;

		expect(copyButton?.dataset.copyState).toBe("error");
		expect(copyButton?.textContent).toContain("Copy failed");
		expect(copyButton?.querySelector('svg[data-icon="error"]')).not.toBeNull();
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toContain("Failed to copy");
	});

	it("handles multiple code blocks, underscore and unlabeled fences, HTML entities in code, and click propagation", async () => {
		vi.useFakeTimers();
		const copied: string[] = [];
		const parentClicks = vi.fn();

		const wrapper = document.createElement("div");
		wrapper.addEventListener("click", parentClicks);

		const el = document.createElement("agent-logbook-markdown");
		el.feedbackDurationMs = 1000;
		el.copyText = async (text) => {
			copied.push(text);
		};
		el.markdown = [
			"```c_sharp",
			'Console.WriteLine("hello");',
			"```",
			"",
			"```",
			'<div class="x">&amp;</div>',
			"```"
		].join("\n");

		wrapper.appendChild(el);
		document.body.appendChild(wrapper);
		await el.updateComplete;

		const langBadges = [...(el.shadowRoot?.querySelectorAll(".md-code-lang") ?? [])].map((node) => node.textContent);
		expect(langBadges).toEqual(["c_sharp", "code"]);

		const buttons = [...(el.shadowRoot?.querySelectorAll<HTMLButtonElement>("button.md-code-copy") ?? [])];
		expect(buttons.length).toBe(2);
		expect(buttons[0]?.getAttribute("aria-label")).toBe("Copy c_sharp code");
		expect(buttons[1]?.getAttribute("aria-label")).toBe("Copy code");

		// HTML inside code block must stay literal text rather than parsed DOM elements.
		const secondCode = el.shadowRoot?.querySelectorAll(".md-code-block pre code")[1];
		expect(secondCode?.querySelector("div")).toBeNull();
		expect(secondCode?.textContent?.trim()).toBe('<div class="x">&amp;</div>');

		buttons[0]?.click();
		await Promise.resolve();
		await el.updateComplete;

		expect(parentClicks).not.toHaveBeenCalled();
		expect(buttons[0]?.dataset.copyState).toBe("copied");
		expect(buttons[1]?.dataset.copyState).toBe("idle");

		vi.advanceTimersByTime(500);
		buttons[1]?.click();
		await Promise.resolve();
		await el.updateComplete;

		expect(copied).toEqual(['Console.WriteLine("hello");', '<div class="x">&amp;</div>']);
		expect(buttons[0]?.dataset.copyState).toBe("copied");
		expect(buttons[1]?.dataset.copyState).toBe("copied");

		// First timer expires at t=1000 while second remains active until t=1500.
		vi.advanceTimersByTime(500);
		await el.updateComplete;
		expect(buttons[0]?.dataset.copyState).toBe("idle");
		expect(buttons[1]?.dataset.copyState).toBe("copied");

		vi.advanceTimersByTime(500);
		await el.updateComplete;
		expect(buttons[1]?.dataset.copyState).toBe("idle");
	});

	it("updates rendered prose, resets active copy feedback on markdown change, and restores emptyText when blank", async () => {
		vi.useFakeTimers();
		const el = document.createElement("agent-logbook-markdown");
		el.emptyText = "No summary yet.";
		el.feedbackDurationMs = 1000;
		el.copyText = async () => {};
		el.markdown = "   ";
		document.body.appendChild(el);
		await el.updateComplete;

		expect(el.shadowRoot?.querySelector(".md-empty")?.textContent).toBe("No summary yet.");

		el.markdown = "## Updated heading\n\n```ts\nconst ok = true;\n```";
		await el.updateComplete;

		expect(el.shadowRoot?.querySelector(".md-empty")).toBeNull();
		expect(el.shadowRoot?.querySelector("h2")?.textContent).toBe("Updated heading");

		el.shadowRoot?.querySelector<HTMLButtonElement>("button.md-code-copy")?.click();
		await Promise.resolve();
		await el.updateComplete;
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toContain("Copied");

		// Clearing markdown while a copy timer is active resets status and shows emptyText again.
		el.markdown = "   ";
		await el.updateComplete;

		expect(el.shadowRoot?.querySelector(".md-empty")?.textContent).toBe("No summary yet.");
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toBe("");
		expect(el.shadowRoot?.querySelector("button.md-code-copy")).toBeNull();

		vi.advanceTimersByTime(1500);
		await el.updateComplete;
		expect(el.shadowRoot?.querySelector('[role="status"]')?.textContent).toBe("");
	});
});
