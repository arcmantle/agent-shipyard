import { afterEach, describe, expect, it, vi } from "vitest";

import { copyTextToClipboard } from "./clipboard.js";

const originalClipboardDescriptor = Object.getOwnPropertyDescriptor(navigator, "clipboard");
const originalExecCommandDescriptor = Object.getOwnPropertyDescriptor(document, "execCommand");

afterEach(() => {
	if (originalClipboardDescriptor) {
		Object.defineProperty(navigator, "clipboard", originalClipboardDescriptor);
	} else {
		delete (navigator as { clipboard?: unknown }).clipboard;
	}

	if (originalExecCommandDescriptor) {
		Object.defineProperty(document, "execCommand", originalExecCommandDescriptor);
	} else {
		delete (document as { execCommand?: unknown }).execCommand;
	}

	document.body.replaceChildren();
});

describe("copyTextToClipboard", () => {
	it("writes text through navigator.clipboard.writeText when available", async () => {
		const writeText = vi.fn().mockResolvedValue(undefined);
		Object.defineProperty(navigator, "clipboard", {
			configurable: true,
			value: { writeText }
		});

		await copyTextToClipboard("ISS_7VA1FG2ECW8YW9D96N5CW6SPQZ");

		expect(writeText).toHaveBeenCalledWith("ISS_7VA1FG2ECW8YW9D96N5CW6SPQZ");
	});

	it("falls back to document.execCommand when navigator.clipboard.writeText rejects", async () => {
		const writeText = vi.fn().mockRejectedValue(new DOMException("Permission denied", "NotAllowedError"));
		Object.defineProperty(navigator, "clipboard", {
			configurable: true,
			value: { writeText }
		});

		let copiedTextareaValue = "";
		const execCommand = vi.fn((command: string) => {
			if (command === "copy") {
				const textarea = document.body.querySelector<HTMLTextAreaElement>("textarea");
				copiedTextareaValue = textarea?.value ?? "";
				return true;
			}
			return false;
		});
		Object.defineProperty(document, "execCommand", {
			configurable: true,
			value: execCommand
		});

		await copyTextToClipboard("fallback text");

		expect(writeText).toHaveBeenCalledWith("fallback text");
		expect(execCommand).toHaveBeenCalledWith("copy");
		expect(copiedTextareaValue).toBe("fallback text");
		expect(document.body.querySelector("textarea")).toBeNull();
	});

	it("throws when both clipboard API and execCommand fallback are unavailable or fail", async () => {
		Object.defineProperty(navigator, "clipboard", {
			configurable: true,
			value: undefined
		});
		Object.defineProperty(document, "execCommand", {
			configurable: true,
			value: vi.fn().mockReturnValue(false)
		});

		await expect(copyTextToClipboard("unreachable")).rejects.toThrow("Clipboard write is unavailable.");
		expect(document.body.querySelector("textarea")).toBeNull();

		const permissionError = new DOMException("Denied", "NotAllowedError");
		Object.defineProperty(navigator, "clipboard", {
			configurable: true,
			value: { writeText: vi.fn().mockRejectedValue(permissionError) }
		});

		await expect(copyTextToClipboard("denied")).rejects.toThrow("Denied");
	});
});
