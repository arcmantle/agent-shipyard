import { css, html, nothing } from "lit";
import { when } from "lit/directives/when.js";

/** Replaces the whole site when the host refuses every tenant of this load. */
export function renderTenantBlocked(message: string, onAction: (() => void) | null, actionLabel = "Sign out") {
	return html`
	<main
		class="tenant-blocked"
		data-tenant-blocked
		role="alert"
	>
		<h1>Tenant not available</h1>
		<p>${message}</p>
		${when(
			onAction !== null,
			() => html`
			<button
				type="button"
				@click=${onAction}
			>
				${actionLabel}
			</button>
			`,
			() => nothing
		)}
	</main>
	`;
}

export function renderTenantNotice(message: string, onDismiss: () => void) {
	return html`
	<div
		class="tenant-notice"
		data-tenant-notice
		role="alert"
	>
		<span>${message}</span>
		<button
			type="button"
			@click=${onDismiss}
		>
			Dismiss
		</button>
	</div>
	`;
}

export const tenantNoticeStyles = css`
.tenant-blocked {
	display: flex;
	flex-direction: column;
	align-items: center;
	justify-content: center;
	gap: 12px;
	height: 100%;
	padding: 24px;
	text-align: center;
	background: var(--page-bg);
	color: var(--text);
}
.tenant-blocked p {
	max-width: 46ch;
	margin: 0;
}
.tenant-notice {
	position: fixed;
	bottom: 16px;
	left: 50%;
	z-index: 40;
	display: flex;
	align-items: center;
	gap: 12px;
	width: max-content;
	max-width: calc(100vw - 32px);
	padding: 10px 14px;
	border: 1px solid var(--warn);
	border-radius: 8px;
	background: var(--warn-bg);
	box-shadow: 0 12px 28px var(--shadow);
	color: var(--text);
	font-size: 13px;
	transform: translateX(-50%);
}
.tenant-blocked button,
.tenant-notice button {
	padding: 6px 12px;
	border: 1px solid var(--border);
	border-radius: 6px;
	background: var(--surface);
	color: var(--text);
	cursor: pointer;
	font: inherit;
	font-size: 12px;
	font-weight: 600;
}
`;
