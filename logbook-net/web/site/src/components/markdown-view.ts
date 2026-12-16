import { LitElement, html, nothing, type PropertyValues } from "lit";
import { when } from "lit/directives/when.js";
import DOMPurify from "dompurify";
import { Marked } from "marked";

import { copyTextToClipboard, type ClipboardWriter } from "../services/clipboard.js";
import { markdownProseStyles } from "../styles/markdown-prose-styles.js";
import { renderIcon, type LogbookIconName } from "./icons.js";

type CodeBlockEntry = {
	code: string;
	lang: string;
};

const DEFAULT_FEEDBACK_DURATION_MS = 1800;
const LANGUAGE_CLASS_PATTERN = /^language-([a-z0-9_#+.-]+)$/i;

const markdownParser = new Marked({
	breaks: false,
	gfm: true
});

export function renderSanitizedMarkdown(markdown: string): string {
	const rawHtml = markdownParser.parse(markdown, { async: false });
	return DOMPurify.sanitize(rawHtml, {
		FORBID_TAGS: ["style"]
	});
}

function extractLanguage(codeElement: Element | null): string {
	if (!codeElement) return "";
	for (const className of codeElement.classList) {
		const match = LANGUAGE_CLASS_PATTERN.exec(className);
		if (match?.[1]) {
			return match[1];
		}
	}
	return "";
}

function setCopyButtonState(
	button: HTMLButtonElement,
	state: "idle" | "copied" | "error",
	iconName: LogbookIconName,
	labelText: string
) {
	button.dataset.copyState = state;
	const iconSlot = button.querySelector(".md-code-copy-icon");
	const labelSlot = button.querySelector(".md-code-copy-label");
	iconSlot?.replaceChildren(renderIcon(iconName, { size: 14 }));
	if (labelSlot) {
		labelSlot.textContent = labelText;
	}
}

export class MarkdownView extends LitElement {
	static properties = {
		copyText: { attribute: false },
		emptyText: { type: String, attribute: "empty-text" },
		feedbackDurationMs: { type: Number, attribute: "feedback-duration-ms" },
		markdown: { type: String },
		statusMessage: { state: true }
	};

	public copyText: ClipboardWriter = copyTextToClipboard;
	public emptyText = "";
	public feedbackDurationMs = DEFAULT_FEEDBACK_DURATION_MS;
	public markdown = "";
	protected statusMessage = "";

	protected codeByButton = new WeakMap<HTMLButtonElement, CodeBlockEntry>();
	protected activeTimers = new Map<HTMLButtonElement, ReturnType<typeof setTimeout>>();
	protected renderGeneration = 0;

	protected override willUpdate(changedProperties: PropertyValues<this>) {
		if (changedProperties.has("markdown")) {
			this.renderGeneration += 1;
			this.clearAllTimers();
			this.codeByButton = new WeakMap();
			this.statusMessage = "";
		}
	}

	public override disconnectedCallback() {
		this.renderGeneration += 1;
		for (const copyButton of this.activeTimers.keys()) {
			setCopyButtonState(copyButton, "idle", "copy", "Copy");
		}
		this.clearAllTimers();
		this.statusMessage = "";
		super.disconnectedCallback();
	}

	protected clearAllTimers() {
		for (const timer of this.activeTimers.values()) {
			clearTimeout(timer);
		}
		this.activeTimers.clear();
	}

	protected scheduleButtonReset(copyButton: HTMLButtonElement, generation: number) {
		const existingTimer = this.activeTimers.get(copyButton);
		if (existingTimer !== undefined) {
			clearTimeout(existingTimer);
			this.activeTimers.delete(copyButton);
		}

		const resetTimer = setTimeout(() => {
			if (this.renderGeneration === generation) {
				setCopyButtonState(copyButton, "idle", "copy", "Copy");
			}
			this.activeTimers.delete(copyButton);
			if (this.activeTimers.size === 0 && this.renderGeneration === generation) {
				this.statusMessage = "";
			}
		}, this.feedbackDurationMs);
		this.activeTimers.set(copyButton, resetTimer);
	}

	protected override updated(changedProperties: PropertyValues<this>) {
		if (changedProperties.has("markdown")) {
			this.syncRenderedMarkdown();
		}
	}

	protected syncRenderedMarkdown() {
		const container = this.renderRoot.querySelector<HTMLElement>(".markdown-prose");
		if (!container) return;

		const markdown = this.markdown ?? "";
		if (!markdown.trim()) {
			container.replaceChildren();
			return;
		}

		container.innerHTML = renderSanitizedMarkdown(markdown);
		this.enhanceTables(container);
		this.enhanceCodeBlocks(container);
	}

	protected enhanceTables(container: HTMLElement) {
		for (const table of container.querySelectorAll("table")) {
			if (table.parentElement?.classList.contains("md-table-wrap")) continue;
			const wrapper = document.createElement("div");
			wrapper.className = "md-table-wrap";
			table.parentNode?.insertBefore(wrapper, table);
			wrapper.appendChild(table);
		}
	}

	protected enhanceCodeBlocks(container: HTMLElement) {
		for (const pre of container.querySelectorAll("pre")) {
			if (pre.parentElement?.classList.contains("md-code-block")) continue;

			const codeElement = pre.querySelector("code");
			const lang = extractLanguage(codeElement);
			const rawCode = (codeElement?.textContent ?? pre.textContent ?? "").replace(/\n$/, "");

			const wrapper = document.createElement("div");
			wrapper.className = "md-code-block";

			const header = document.createElement("div");
			header.className = "md-code-header";

			const langBadge = document.createElement("span");
			langBadge.className = "md-code-lang";
			langBadge.textContent = lang || "code";

			const copyButton = document.createElement("button");
			copyButton.type = "button";
			copyButton.className = "md-code-copy";
			copyButton.dataset.copyState = "idle";
			copyButton.setAttribute("aria-label", lang ? `Copy ${lang} code` : "Copy code");

			const iconSlot = document.createElement("span");
			iconSlot.className = "md-code-copy-icon";
			iconSlot.appendChild(renderIcon("copy", { size: 14 }));

			const labelSlot = document.createElement("span");
			labelSlot.className = "md-code-copy-label";
			labelSlot.textContent = "Copy";

			copyButton.append(iconSlot, labelSlot);
			header.append(langBadge, copyButton);

			this.codeByButton.set(copyButton, { code: rawCode, lang });

			pre.parentNode?.insertBefore(wrapper, pre);
			wrapper.append(header, pre);
		}
	}

	protected onProseClick = async (event: Event) => {
		const target = event.target as Element | null;
		const copyButton = target?.closest<HTMLButtonElement>("button.md-code-copy") ?? null;
		if (!copyButton) return;

		const entry = this.codeByButton.get(copyButton);
		if (!entry) return;

		event.stopPropagation();
		const generation = this.renderGeneration;

		try {
			await this.copyText(entry.code);
			if (!this.isConnected || this.renderGeneration !== generation) return;
			setCopyButtonState(copyButton, "copied", "check", "Copied");
			this.statusMessage = entry.lang ? `Copied ${entry.lang} code` : "Copied code";
		} catch {
			if (!this.isConnected || this.renderGeneration !== generation) return;
			setCopyButtonState(copyButton, "error", "error", "Copy failed");
			this.statusMessage = entry.lang ? `Failed to copy ${entry.lang} code` : "Failed to copy code";
		}

		this.scheduleButtonReset(copyButton, generation);
	};

	override render() {
		const isBlank = (this.markdown ?? "").trim().length === 0;
		const emptyText = (this.emptyText ?? "").trim();

		return html`
		${when(
			isBlank && emptyText.length > 0,
			() => html`<p class="md-empty">${emptyText}</p>`,
			() => nothing
		)}
		<div
			class="markdown-prose"
			?hidden=${isBlank}
			@click=${this.onProseClick}
		></div>
		<span aria-live="polite" class="sr-only" role="status">${this.statusMessage}</span>
		`;
	}

	static styles = markdownProseStyles;
}

if (!customElements.get("agent-logbook-markdown")) {
	customElements.define("agent-logbook-markdown", MarkdownView);
}

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-markdown": MarkdownView;
	}
}
