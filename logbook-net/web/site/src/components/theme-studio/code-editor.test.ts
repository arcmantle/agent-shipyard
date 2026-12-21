import { afterEach, describe, expect, it } from "vitest";
import { EditorView } from "@codemirror/view";
import type { CodeEditorValueChangeDetail, ThemeCodeEditor } from "./index.js";
import "./index.js";

describe("theme-code-editor", () => {
	afterEach(() => {
		document.body.replaceChildren();
	});

	it("mounts CodeMirror 6 with TypeScript syntax highlighting, value-change sync, Cmd/Ctrl+S save, readOnly, and error line highlight", async () => {
		const editor = document.createElement("theme-code-editor") as ThemeCodeEditor;
		editor.value = "const count: number = 42;\nexport default count;";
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

		const cmEditor = editor.shadowRoot?.querySelector<HTMLElement>(".cm-editor");
		const cmContent = editor.shadowRoot?.querySelector<HTMLElement>(".cm-content");
		expect(cmEditor).not.toBeNull();
		expect(cmContent).not.toBeNull();
		expect(cmContent?.getAttribute("aria-label")).toBe("Canvas TypeScript script editor");

		const view = EditorView.findFromDOM(cmEditor!);
		expect(view).not.toBeNull();
		expect(view!.state.doc.toString()).toBe("const count: number = 42;\nexport default count;");

		// User document edit inside CodeMirror updates editor.value and emits value-change.
		view!.dispatch({
			changes: { from: 0, to: 5, insert: "let" }
		});
		expect(editor.value).toBe("let count: number = 42;\nexport default count;");
		expect(changes.at(-1)).toBe("let count: number = 42;\nexport default count;");

		// External property update syncs CodeMirror doc without emitting a duplicate value-change.
		const previousChangeCount = changes.length;
		editor.value = "const next = 1;\nconst broken = ;";
		await editor.updateComplete;
		expect(view!.state.doc.toString()).toBe("const next = 1;\nconst broken = ;");
		expect(changes.length).toBe(previousChangeCount);

		// Cmd+S / Ctrl+S dispatches save-request and prevents default.
		const isMac = /Mac/.test(navigator.platform);
		const saveEvent = new KeyboardEvent("keydown", {
			key: "s",
			metaKey: isMac,
			ctrlKey: !isMac,
			bubbles: true,
			cancelable: true
		});
		cmContent!.dispatchEvent(saveEvent);
		expect(saveEvent.defaultPrevented).toBe(true);
		expect(saveRequests).toBe(1);

		// readOnly disables editing.
		editor.readOnly = true;
		await editor.updateComplete;
		expect(view!.state.readOnly).toBe(true);

		// Diagnostic highlights the matching line and renders the alert bar.
		editor.diagnostic = { ok: false, message: "Unexpected token", line: 2, column: 16 };
		await editor.updateComplete;
		const lines = [...editor.shadowRoot!.querySelectorAll(".cm-line")];
		expect(lines[0]?.classList.contains("cm-diagnostic-line")).toBe(false);
		expect(lines[1]?.classList.contains("cm-diagnostic-line")).toBe(true);
		expect(editor.shadowRoot?.querySelector('[role="alert"]')?.textContent).toContain("Line 2:16");
		expect(editor.shadowRoot?.querySelector('[role="alert"]')?.textContent).toContain("Unexpected token");
	});
});
