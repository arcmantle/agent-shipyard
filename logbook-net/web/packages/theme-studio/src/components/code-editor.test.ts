import { afterEach, describe, expect, it } from "vitest";
import type { CodeEditorValueChangeDetail, ThemeCodeEditor } from "../index.js";
import "../index.js";

describe("theme-code-editor", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("handles Tab indent, Shift+Tab unindent including leading-newline at index 0, Cmd/Ctrl+S save, scroll sync, and error line highlight", async () => {
		const editor = document.createElement("theme-code-editor") as ThemeCodeEditor;
		editor.value = "\n  indented";
		document.body.append(editor);
		await editor.updateComplete;

		const changes: string[] = [];
		let saveRequests = 0;
		editor.addEventListener("value-change", (e) => {
			changes.push((e as CustomEvent<CodeEditorValueChangeDetail>).detail.value);
		});
		editor.addEventListener("save-request", () => {
			saveRequests++;
		});

		const textarea = editor.shadowRoot?.querySelector<HTMLTextAreaElement>("textarea");
		const gutter = editor.shadowRoot?.querySelector<HTMLElement>(".gutter");
		expect(textarea).not.toBeNull();
		expect(gutter).not.toBeNull();

		// Regression guard: Shift+Tab at index 0 on "\n  indented" must NOT strip spaces from line 2.
		textarea!.selectionStart = 0;
		textarea!.selectionEnd = 0;
		textarea!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, cancelable: true }));
		await editor.updateComplete;
		expect(editor.value).toBe("\n  indented");
		expect(textarea!.selectionStart).toBe(0);

		// Shift+Tab on indented line 2 strips two leading spaces on line 2 only.
		textarea!.selectionStart = 4;
		textarea!.selectionEnd = 4;
		textarea!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", shiftKey: true, cancelable: true }));
		await editor.updateComplete;
		expect(editor.value).toBe("\nindented");
		expect(changes.at(-1)).toBe("\nindented");

		// Tab inserts two spaces at caret.
		textarea!.selectionStart = 1;
		textarea!.selectionEnd = 1;
		textarea!.dispatchEvent(new KeyboardEvent("keydown", { key: "Tab", cancelable: true }));
		await editor.updateComplete;
		expect(editor.value).toBe("\n  indented");

		// Cmd+S / Ctrl+S dispatches save-request and prevents default.
		const saveEvent = new KeyboardEvent("keydown", { key: "s", metaKey: true, cancelable: true });
		textarea!.dispatchEvent(saveEvent);
		expect(saveEvent.defaultPrevented).toBe(true);
		expect(saveRequests).toBe(1);

		// Scroll synchronizes gutter scrollTop with textarea scrollTop.
		textarea!.scrollTop = 48;
		textarea!.dispatchEvent(new Event("scroll"));
		expect(gutter!.scrollTop).toBe(48);

		// Diagnostic highlights the matching gutter line and shows the alert bar.
		editor.diagnostic = { ok: false, message: "Unexpected token", line: 2, column: 5 };
		await editor.updateComplete;
		const lineNums = [...editor.shadowRoot!.querySelectorAll(".line-num")];
		expect(lineNums[0]?.classList.contains("has-error")).toBe(false);
		expect(lineNums[1]?.classList.contains("has-error")).toBe(true);
		expect(editor.shadowRoot?.querySelector('[role="alert"]')?.textContent).toContain("Line 2:5");
		expect(editor.shadowRoot?.querySelector('[role="alert"]')?.textContent).toContain("Unexpected token");
	});
});
