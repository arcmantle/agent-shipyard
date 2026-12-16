import { css } from "lit";
import { markdownProseStyles } from "../../styles/markdown-prose-styles.js";
import { issueBrowserControlStyles, issueBrowserTypographyStyles } from "../../styles/issue-browser-shared-styles.js";

/** Styles of the Instructions workspace. The sub-components render into its light DOM, so one sheet styles them all. Colors come from Theme Studio tokens only. */
export const instructionsStyles = [markdownProseStyles, issueBrowserTypographyStyles, issueBrowserControlStyles, css`
[data-part] {
	display: contents;
}
	:host {
		display: flex;
		flex-direction: column;
		min-width: 0;
		min-height: 0;
		height: 100%;
		background: var(--surface);
		color: var(--text);
	}
	.page-header {
		padding: 20px 24px;
		border-bottom: 1px solid var(--border);
	}
	h1 {
		margin: 0 0 8px;
		font-size: 22px;
	}
	h2 {
		margin: 0;
		font-size: 18px;
		overflow-wrap: anywhere;
	}
	.pending-changes {
		flex-shrink: 0;
		max-height: 180px;
		overflow: auto;
		padding: 12px 24px;
		border-bottom: 1px solid var(--border);
		background: var(--surface-muted);
	}
	.pending-toolbar {
		display: flex;
		align-items: center;
		flex-wrap: wrap;
		gap: 8px;
	}
	.pending-toolbar h2 {
		font-size: 15px;
	}
	.pending-toolbar button {
		display: inline-flex;
	}
	.pending-changes details {
		margin-top: 8px;
		overflow-wrap: anywhere;
	}
	.pending-changes pre {
		white-space: pre-wrap;
		overflow-wrap: anywhere;
	}
	p {
		margin: 6px 0;
		overflow-wrap: anywhere;
	}
	.workspace {
		display: grid;
		grid-template-columns: 300px minmax(0, 1fr);
		grid-template-rows: minmax(0, 1fr);
		flex: 1;
		min-height: 0;
	}
	.catalog {
		display: flex;
		flex-direction: column;
		gap: 16px;
		min-width: 0;
		min-height: 0;
		padding: 16px;
		border-right: 1px solid var(--border);
	}
	.categories {
		display: grid;
		grid-template-columns: repeat(3, minmax(0, 1fr));
		gap: 4px;
	}
	.categories button {
		padding: 4px;
		font-size: 13px;
	}
	button, input {
		min-height: 40px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface);
		color: var(--text);
		font: inherit;
	}
	button {
		align-items: center;
		gap: 8px;
		padding: 8px 12px;
		cursor: pointer;
	}
	button[data-save-instruction] {
		display: inline-flex;
		margin-left: auto;
	}
	button:disabled {
		opacity: 0.5;
		cursor: default;
	}
	button:hover, button[aria-selected="true"], button[aria-pressed="true"] {
		border-color: var(--accent);
		background: var(--surface-muted);
	}
	button:focus-visible, input:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: 2px;
	}
	.page-header {
		position: relative;
		padding-right: 76px;
	}
	.set-actions {
		position: absolute;
		top: 20px;
		right: 24px;
	}
	.item-actions {
		position: relative;
		flex-shrink: 0;
	}
	.set-actions summary, .item-actions summary {
		display: flex;
		align-items: center;
		justify-content: center;
		box-sizing: border-box;
		width: 40px;
		height: 40px;
		border: 1px solid var(--border);
		border-radius: 6px;
		background: var(--surface);
		cursor: pointer;
		list-style: none;
	}
	.set-actions summary::-webkit-details-marker, .item-actions summary::-webkit-details-marker {
		display: none;
	}
	.set-actions summary:focus-visible, .item-actions summary:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: 2px;
	}
	.set-actions button, .item-actions button {
		position: absolute;
		z-index: 2;
		top: 44px;
		right: 0;
		display: flex;
		width: max-content;
		max-width: calc(100vw - 48px);
	}
	input {
		box-sizing: border-box;
		width: 100%;
		padding: 8px;
	}
	.items {
		overflow: auto;
	}
	.item-row {
		display: flex;
		align-items: center;
		gap: 6px;
		margin-bottom: 8px;
	}
	.item-row .item {
		flex: 1;
		min-width: 0;
		margin-bottom: 0;
	}
	[data-remove-fragment] {
		display: inline-flex;
		justify-content: center;
		width: 40px;
		flex-shrink: 0;
		padding: 8px;
	}
	.item {
		display: flex;
		flex-wrap: wrap;
		gap: 6px;
		width: 100%;
		margin-bottom: 8px;
		padding: 12px;
		text-align: left;
	}
	.item-name {
		width: 100%;
		overflow-wrap: anywhere;
	}
	.metadata {
		color: var(--muted);
		font-size: 12px;
	}
	.update {
		color: var(--accent);
		font-size: 12px;
	}
	.detail {
		min-width: 0;
		padding: 24px;
		overflow: auto;
	}
	.item-header {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 12px;
		padding-bottom: 16px;
		border-bottom: 1px solid var(--border);
	}
	.item-metadata {
		display: flex;
		flex-wrap: wrap;
		gap: 8px;
	}
	.item-views, .preview-toolbar {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
		margin: 16px 0;
	}
	.preview-toolbar button {
		display: inline-flex;
	}
	[data-instruction-dependencies] ul {
		padding: 0;
		list-style: none;
	}
	[data-instruction-dependencies] li {
		display: flex;
		flex-wrap: wrap;
		align-items: center;
		gap: 8px;
		padding: 8px 0;
		border-bottom: 1px solid var(--border);
		overflow-wrap: anywhere;
	}
	[data-open-instruction] {
		display: inline-flex;
		max-width: 100%;
		text-align: left;
		overflow-wrap: anywhere;
	}
	[data-open-instruction] svg {
		flex-shrink: 0;
	}
	article {
		line-height: 1.6;
		overflow-wrap: anywhere;
	}
	article pre {
		padding: 12px;
		background: var(--surface-muted);
	}
	article img {
		max-width: 100%;
	}
	article table {
		display: block;
		max-width: 100%;
		overflow: auto;
	}
	article a {
		color: var(--accent);
	}
	.inline-diff {
		margin: 12px 0;
		line-height: 1.6;
	}
	.inline-diff ins, .inline-diff del, .inline-diff span {
		display: block;
		padding: 6px 12px;
		border-left: 3px solid transparent;
	}
	.inline-diff ins {
		border-left-color: var(--success);
		background: color-mix(in srgb, var(--success) 12%, var(--surface));
		text-decoration: none;
	}
	.inline-diff del {
		border-left-color: var(--danger);
		background: color-mix(in srgb, var(--danger) 12%, var(--surface));
	}
	.diff-legend {
		color: var(--muted);
		font-size: 12px;
	}
	summary {
		padding: 12px 0;
		cursor: pointer;
	}
	.back {
		display: none;
		width: 40px;
		flex-shrink: 0;
	}
	pre {
		white-space: pre-wrap;
		overflow-wrap: anywhere;
		font-size: 14px;
		line-height: 1.6;
	}
	.empty {
		color: var(--muted);
	}
	.error {
		display: flex;
		align-items: center;
		gap: 12px;
		padding: 12px 24px;
		color: var(--danger);
		overflow-wrap: anywhere;
	}
	.navigation-dialog::backdrop, .fragment-dialog::backdrop, .restore-dialog::backdrop, .reset-dialog::backdrop {
		background: var(--overlay-backdrop);
	}
	.navigation-dialog, .fragment-dialog, .restore-dialog, .reset-dialog {
		box-sizing: border-box;
		width: min(calc(100% - 32px), 520px);
		max-height: calc(100dvh - 32px);
		padding: 24px;
		border: 1px solid var(--border);
		border-radius: 8px;
		background: var(--surface);
		color: var(--text);
		overflow: auto;
	}
	.reset-dialog li, .reset-dialog h4 {
		overflow-wrap: anywhere;
	}
	.conflict {
		padding: 12px 0;
	}
	.conflict pre {
		max-height: 200px;
		overflow: auto;
	}
	.navigation-actions {
		display: flex;
		flex-wrap: wrap;
		justify-content: flex-end;
		gap: 8px;
		margin-top: 24px;
	}
	@media (max-width: 900px) {
		.page-header {
			padding: 12px 64px 12px 16px;
		}
		.page-header p {
			display: inline-block;
			margin: 4px 8px 0 0;
			font-size: 12px;
		}
		.set-actions {
			top: 12px;
			right: 16px;
		}
		.pending-changes {
			box-sizing: border-box;
			max-height: min(180px, 25dvh);
			padding: 8px 16px;
		}
		.workspace {
			grid-template-columns: minmax(0, 1fr);
		}
		.workspace[data-selected="true"] .catalog, .workspace[data-selected="false"] .detail {
			display: none;
		}
		.back {
			display: block;
		}
		.item-header {
			position: sticky;
			z-index: 3;
			top: 0;
			gap: 8px;
			padding: 12px 0;
			background: var(--surface);
		}
		.item-header h2 {
			flex: 1;
			min-width: 0;
		}
		.item-metadata {
			order: 1;
			flex-basis: 100%;
		}
	}
	`];
