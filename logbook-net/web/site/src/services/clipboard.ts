export type ClipboardWriter = (text: string) => Promise<void>;

export async function copyTextToClipboard(text: string): Promise<void> {
	let clipboardError: unknown;

	if (typeof navigator !== "undefined" && navigator.clipboard && typeof navigator.clipboard.writeText === "function") {
		try {
			await navigator.clipboard.writeText(text);
			return;
		} catch (error) {
			clipboardError = error;
		}
	}

	if (typeof document !== "undefined" && typeof document.execCommand === "function") {
		const textarea = document.createElement("textarea");
		textarea.value = text;
		textarea.setAttribute("readonly", "");
		textarea.style.position = "fixed";
		textarea.style.opacity = "0";
		textarea.style.pointerEvents = "none";
		document.body.appendChild(textarea);
		textarea.select();
		try {
			if (document.execCommand("copy")) {
				return;
			}
		} finally {
			textarea.remove();
		}
	}

	if (clipboardError !== undefined) {
		throw clipboardError;
	}

	throw new Error("Clipboard write is unavailable.");
}
