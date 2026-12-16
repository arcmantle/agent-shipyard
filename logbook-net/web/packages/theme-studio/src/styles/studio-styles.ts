import { css } from "lit";

export const themeStudioBaseStyles = css`
	*,
	*::before,
	*::after {
		box-sizing: border-box;
	}

	button,
	input,
	select,
	textarea {
		font: inherit;
		color: inherit;
	}

	button,
	select {
		cursor: pointer;
	}

	:focus-visible {
		outline: 2px solid var(--accent);
		outline-offset: 2px;
	}

	h1,
	h2,
	h3,
	p {
		margin: 0;
	}

	.button {
		display: inline-flex;
		align-items: center;
		justify-content: center;
		gap: 6px;
		min-height: 34px;
		padding: 6px 12px;
		border-radius: var(--radius-sm, 6px);
		border: 1px solid var(--border-strong);
		background: var(--bg-elevated);
		color: var(--text-primary);
		font-size: 13px;
		font-weight: 600;
		white-space: nowrap;
		transition: background-color 120ms ease, border-color 120ms ease;
	}

	.button:hover:not(:disabled) {
		background: var(--bg-hover);
	}

	.button:disabled {
		opacity: 0.45;
		cursor: default;
	}

	.button.primary {
		background: var(--accent);
		border-color: var(--accent);
		color: var(--on-accent, var(--bg-surface));
	}

	.button.primary:hover:not(:disabled) {
		background: var(--accent-hover);
		border-color: var(--accent-hover);
	}

	.button.danger {
		border-color: color-mix(in srgb, var(--danger) 50%, transparent);
		color: var(--danger);
	}

	.button.danger:hover:not(:disabled) {
		background: color-mix(in srgb, var(--danger) 12%, transparent);
	}

	.compact-btn {
		min-height: 28px;
		padding: 4px 10px;
		font-size: 12px;
	}

	.tiny-btn {
		min-height: 24px;
		padding: 2px 8px;
		font-size: 11px;
	}

	.field-label {
		display: block;
		font-size: 12px;
		font-weight: 600;
		color: var(--text-secondary);
		margin-bottom: 4px;
	}

	.text-input,
	.select-input {
		width: 100%;
		min-height: 34px;
		padding: 6px 10px;
		border-radius: var(--radius-sm, 6px);
		border: 1px solid var(--border-strong);
		background: var(--bg-elevated);
		color: var(--text-primary);
		font-size: 13px;
	}

	.text-input:focus,
	.select-input:focus {
		outline: none;
		border-color: var(--accent);
	}

	input[type="range"] {
		width: 100%;
		accent-color: var(--accent);
	}

	input[type="color"] {
		width: 34px;
		height: 30px;
		padding: 0;
		border: 1px solid var(--border-strong);
		border-radius: var(--radius-sm, 6px);
		background: transparent;
		cursor: pointer;
		flex-shrink: 0;
	}

	.checkbox-label {
		display: inline-flex;
		align-items: center;
		gap: 8px;
		font-size: 13px;
		color: var(--text-secondary);
		cursor: pointer;
		user-select: none;
	}

	.checkbox-label input[type="checkbox"] {
		width: 15px;
		height: 15px;
		margin: 0;
		accent-color: var(--accent);
		cursor: pointer;
	}

	.feedback {
		padding: 10px 14px;
		border-radius: var(--radius-sm, 6px);
		font-size: 13px;
		background: color-mix(in srgb, var(--success) 14%, transparent);
		border: 1px solid color-mix(in srgb, var(--success) 40%, transparent);
		color: var(--success);
	}

	.feedback.error {
		background: color-mix(in srgb, var(--danger) 14%, transparent);
		border-color: color-mix(in srgb, var(--danger) 40%, transparent);
		color: var(--danger);
	}
`;

export const themeStudioLayoutStyles = css`
	.split {
		display: grid;
		grid-template-columns: 280px minmax(0, 1fr);
		gap: 18px;
		align-items: start;
	}
	.split > * {
		min-width: 0;
	}
	.card {
		background: var(--bg-surface);
		backdrop-filter: var(--surface-backdrop);
		border: 1px solid var(--border-strong);
		border-radius: var(--radius-lg, 12px);
		padding: 18px;
	}
	.card h2 {
		margin: 0 0 6px;
		font-size: 16px;
		font-weight: 700;
	}
	.sub {
		margin: 0 0 12px;
		font-size: 13px;
		color: var(--text-secondary);
	}
	.list-header {
		margin-bottom: 10px;
	}
	.list-header h2 {
		margin: 0;
	}
	.list-item {
		padding: 10px 12px;
		border-radius: var(--radius-md, 8px);
		border: 1px solid var(--border-subtle);
		background: var(--bg-canvas);
		margin-bottom: 8px;
		cursor: pointer;
		display: flex;
		flex-direction: column;
		gap: 4px;
	}
	.list-item.selected {
		border-color: var(--accent);
		background: var(--bg-active);
		box-shadow: inset 3px 0 0 var(--accent);
	}
	.item-head {
		display: flex;
		align-items: center;
		justify-content: space-between;
		gap: 8px;
	}
	.item-title {
		font-size: 13px;
	}
	.item-meta {
		font-size: 11px;
		color: var(--text-muted);
	}
	.pill {
		display: inline-block;
		padding: 2px 8px;
		border-radius: 999px;
		font-size: 10px;
		font-weight: 700;
		background: var(--bg-elevated);
		color: var(--text-secondary);
	}
	.pill.active-pill {
		background: var(--accent-soft);
		color: var(--accent);
	}
	.grid {
		display: grid;
		grid-template-columns: repeat(auto-fit, minmax(210px, 1fr));
		gap: 12px;
	}
	.grid > * {
		min-width: 0;
	}
	.btn-row {
		display: flex;
		gap: 8px;
		flex-wrap: wrap;
		align-items: center;
		margin-top: 14px;
	}
	.upload-label {
		cursor: pointer;
	}
	.hidden-file {
		display: none;
	}
	@media (max-width: 960px) {
		.split {
			grid-template-columns: 1fr;
		}
	}
`;
