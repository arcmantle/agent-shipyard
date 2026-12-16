import { css } from "lit";

export const markdownProseStyles = css`
:host {
	display: block;
	min-width: 0;
	color: var(--text);
}

.markdown-prose {
	min-width: 0;
	color: var(--text);
	font-size: 0.9375rem;
	line-height: 1.65;
	overflow-wrap: anywhere;
}

.markdown-prose > :first-child {
	margin-top: 0;
}

.markdown-prose > :last-child {
	margin-bottom: 0;
}

.markdown-prose h1,
.markdown-prose h2,
.markdown-prose h3,
.markdown-prose h4,
.markdown-prose h5,
.markdown-prose h6 {
	margin: 1.5em 0 0.6em;
	color: var(--text);
	font-weight: 600;
	letter-spacing: -0.015em;
	line-height: 1.3;
}

.markdown-prose h1 {
	padding-bottom: 0.3em;
	border-bottom: 1px solid var(--border-muted);
	font-size: 1.4rem;
}

.markdown-prose h2 {
	padding-bottom: 0.25em;
	border-bottom: 1px solid var(--border-muted);
	font-size: 1.15rem;
}

.markdown-prose h3 {
	font-size: 1rem;
}

.markdown-prose h4,
.markdown-prose h5,
.markdown-prose h6 {
	font-size: 0.9375rem;
	color: var(--muted);
}

.markdown-prose p {
	margin: 0 0 0.85em;
}

.markdown-prose ul,
.markdown-prose ol {
	margin: 0 0 0.85em;
	padding-left: 1.5em;
}

.markdown-prose li {
	margin: 0.25em 0;
}

.markdown-prose li > ul,
.markdown-prose li > ol {
	margin-top: 0.25em;
	margin-bottom: 0.25em;
}

.markdown-prose hr {
	height: 1px;
	margin: 1.25em 0;
	border: 0;
	background: var(--border-muted);
}

.markdown-prose a {
	color: var(--accent);
	text-decoration: none;
	text-underline-offset: 2px;
}

.markdown-prose a:hover {
	text-decoration: underline;
}

.markdown-prose a:focus-visible {
	outline: 2px solid var(--focus-ring);
	outline-offset: 2px;
	border-radius: 3px;
}

.markdown-prose blockquote {
	margin: 0 0 0.9em;
	padding: 0.55em 1em;
	border-left: 3px solid var(--accent);
	border-radius: 0 6px 6px 0;
	background: color-mix(in srgb, var(--surface-muted) 72%, transparent);
	color: var(--muted);
}

.markdown-prose blockquote > :first-child {
	margin-top: 0;
}

.markdown-prose blockquote > :last-child {
	margin-bottom: 0;
}

.markdown-prose :not(pre) > code {
	padding: 0.15em 0.4em;
	border: 1px solid var(--border-muted);
	border-radius: 5px;
	background: var(--surface-muted);
	color: var(--text);
	font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
	font-size: 0.85em;
}

.markdown-prose .md-table-wrap {
	width: 100%;
	margin: 0 0 1em;
	overflow-x: auto;
	border: 1px solid var(--border);
	border-radius: 8px;
}

.markdown-prose table {
	width: 100%;
	border-collapse: collapse;
	font-size: 0.875rem;
	line-height: 1.45;
}

.markdown-prose th,
.markdown-prose td {
	padding: 8px 12px;
	border-bottom: 1px solid var(--border-muted);
	border-right: 1px solid var(--border-muted);
	text-align: left;
	vertical-align: top;
}

.markdown-prose th:last-child,
.markdown-prose td:last-child {
	border-right: 0;
}

.markdown-prose tbody tr:last-child td {
	border-bottom: 0;
}

.markdown-prose thead th {
	background: var(--surface-muted);
	color: var(--text);
	font-weight: 600;
}

.markdown-prose tbody tr:nth-child(even) {
	background: color-mix(in srgb, var(--surface-muted) 42%, transparent);
}

.markdown-prose .md-code-block {
	margin: 0 0 1em;
	overflow: hidden;
	border: 1px solid var(--border);
	border-radius: 8px;
	background: var(--surface-muted);
}

.markdown-prose .md-code-header {
	display: flex;
	align-items: center;
	justify-content: space-between;
	gap: 8px;
	padding: 6px 10px 6px 12px;
	border-bottom: 1px solid var(--border-muted);
	background: color-mix(in srgb, var(--surface) 60%, var(--surface-muted));
}

.markdown-prose .md-code-lang {
	color: var(--muted);
	font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
	font-size: 0.72rem;
	font-weight: 600;
	letter-spacing: 0.03em;
	text-transform: lowercase;
}

.markdown-prose .md-code-copy {
	display: inline-flex;
	align-items: center;
	gap: 5px;
	min-height: 24px;
	padding: 2px 8px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--muted);
	cursor: pointer;
	font-family: inherit;
	font-size: 0.75rem;
	font-weight: 600;
	line-height: 1;
	transition: border-color 120ms ease, background-color 120ms ease, color 120ms ease;
}

.markdown-prose .md-code-copy:hover {
	border-color: var(--accent);
	color: var(--text);
}

.markdown-prose .md-code-copy:focus-visible {
	outline: 2px solid var(--focus-ring);
	outline-offset: 2px;
}

.markdown-prose .md-code-copy[data-copy-state="copied"] {
	border-color: var(--success);
	background: var(--success-bg);
	color: var(--success);
}

.markdown-prose .md-code-copy[data-copy-state="error"] {
	border-color: var(--danger);
	background: var(--danger-bg);
	color: var(--danger);
}

.markdown-prose .md-code-copy-icon {
	display: inline-flex;
	align-items: center;
}

.markdown-prose pre {
	margin: 0;
	padding: 12px 14px;
	overflow-x: auto;
	background: transparent;
	font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
	font-size: 0.84rem;
	line-height: 1.55;
}

.markdown-prose pre code {
	display: block;
	padding: 0;
	border: 0;
	background: transparent;
	color: var(--text);
	font-family: inherit;
	font-size: inherit;
}

.markdown-prose img {
	max-width: 100%;
	height: auto;
	border-radius: 6px;
}

.md-empty {
	margin: 0;
	color: var(--muted);
	font-size: 0.875rem;
}

.sr-only {
	position: absolute;
	width: 1px;
	height: 1px;
	padding: 0;
	margin: -1px;
	overflow: hidden;
	clip: rect(0, 0, 0, 0);
	white-space: nowrap;
	border: 0;
}
`;
