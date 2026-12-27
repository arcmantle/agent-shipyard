import { css } from "lit";

export const recordRowStyles = css`
button.line,
button.child,
button.ai-ref {
	display: flex;
	gap: 12px;
	align-items: center;
	box-sizing: border-box;
	width: 100%;
	min-height: 40px;
	padding: 8px 12px;
	border: 0;
	border-radius: 8px;
	background: transparent;
	color: inherit;
	cursor: pointer;
	font: inherit;
	text-align: left;
}
button.line:hover,
button.child:hover,
button.ai-ref:hover {
	background: color-mix(in srgb, var(--text) 8%, transparent);
}
button.line.active,
button.child.is-active-ref,
button.ai-ref.is-active-ref {
	background: var(--accent-soft);
	box-shadow: inset 3px 0 0 var(--accent);
}
button.line:focus-visible,
button.child:focus-visible,
button.ai-ref:focus-visible {
	outline: 2px solid var(--focus-ring);
	outline-offset: -2px;
}
.idtag,
.r-id {
	flex: 0 0 auto;
	min-width: 11ch;
	color: var(--muted);
	font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
	font-size: 11px;
}
.line-title,
.child-title,
.r-title {
	flex: 1;
	min-width: 0;
	font-size: 14px;
	font-weight: var(--record-title-weight, 450);
	line-height: 1.4;
	overflow-wrap: anywhere;
}
button.line .badge,
button.child .badge,
button.ai-ref .badge {
	flex: 0 0 auto;
	gap: 6px;
	justify-content: flex-start;
	min-width: 88px;
	min-height: 0;
	padding: 0;
	border: 0;
	background: transparent;
	font-weight: 500;
}
button.line .badge::before,
button.child .badge::before,
button.ai-ref .badge::before {
	content: "";
	width: 7px;
	height: 7px;
	border-radius: 50%;
	background: currentColor;
}
button.line .badge.neutral,
button.child .badge.neutral,
button.ai-ref .badge.neutral {
	color: var(--muted);
}
`;

export const recordTreeStyles = css`
.record-tab.record-browser,
.ai-record-tab.record-browser {
	border: 0;
	background: transparent;
}
.record-browser-list {
	gap: 2px;
	padding: 8px 0 0;
}
.record-tree,
.ai-record-tree {
	display: grid;
	gap: 8px;
	padding: 0;
}
.issue-tree,
.issue-branch,
.ai-issue-tree,
.ai-issue-tree-node,
.ai-refs {
	display: grid;
	gap: 2px;
}
.story-tree-block,
.ai-story-block {
	display: grid;
	gap: 2px;
	padding: 4px;
	border-radius: 10px;
	background: color-mix(in srgb, var(--text) 4%, transparent);
}
.story-tree-block > agent-logbook-record-list-item,
.ai-story-block > button.ai-ref {
	--record-title-weight: 650;
}
.children,
.ai-story-issues,
.issue-branch-children,
.ai-issue-tree-children {
	display: grid;
	gap: 2px;
	margin: 0 0 0 17px;
	padding: 0 0 0 4px;
	border-left: 1px solid var(--border-muted);
}
`;
