import { LitElement, html } from "lit";
import { choose } from "lit/directives/choose.js";

import "../components/theme-studio/popover.js";
import type { LogbookSelect } from "../components/theme-studio/popover.js";
import type { KnownUser, TenantMemberSelector } from "./tenant-api.js";

/** How the form names one user. <c>self</c> is the signed-in user, who needs no selector. */
export type TenantUserChoice = { by: "self" | keyof TenantMemberSelector; value: string };

export function selectorOfChoice({ by, value }: TenantUserChoice): TenantMemberSelector | null {
	const trimmed = value.trim();
	return by === "self" || !trimmed ? null : { [by]: trimmed };
}

export function userName(user: KnownUser): string {
	return user.displayName ?? user.upn ?? user.email ?? user.objectId;
}

/** Names a user by a known login, by email or user principal name, or by Entra object ID. It renders in light DOM. */
export class TenantUserPicker extends LitElement {
	static properties = {
		choice: { attribute: false },
		users: { attribute: false },
		allowSelf: { type: Boolean },
		allowKnownUsers: { attribute: false },
		disabled: { type: Boolean }
	};

	constructor() {
		super();
		this.choice = { by: "userId", value: "" };
		this.users = [];
		this.allowSelf = false;
		this.allowKnownUsers = true;
		this.disabled = false;
	}

	declare choice: TenantUserChoice;
	declare users: readonly KnownUser[];
	declare allowSelf: boolean;
	declare allowKnownUsers: boolean;
	declare disabled: boolean;

	protected override createRenderRoot() {
		return this;
	}

	protected activeBy(): TenantUserChoice["by"] {
		return !this.allowKnownUsers && this.choice.by === "userId" ? "emailOrUpn" : this.choice.by;
	}

	protected emit(choice: TenantUserChoice) {
		this.dispatchEvent(new CustomEvent<TenantUserChoice>("tenant-user-choice", { detail: choice }));
	}

	protected onByChange = (event: Event) => {
		this.emit({ by: (event.currentTarget as LogbookSelect).value as TenantUserChoice["by"], value: "" });
	};

	protected onKnownUserChange = (event: Event) => {
		this.emit({ by: "userId", value: (event.currentTarget as LogbookSelect).value });
	};

	protected onTextInput = (event: Event) => {
		this.emit({ by: this.activeBy(), value: (event.currentTarget as HTMLInputElement).value });
	};

	protected renderText(label: string, placeholder: string) {
		return html`
		<input
			aria-label=${label}
			class="access-input"
			data-user-text
			?disabled=${this.disabled}
			placeholder=${placeholder}
			type="text"
			.value=${this.choice.value}
			@input=${this.onTextInput}
		>
		`;
	}

	protected override render() {
		const options = [
			...(this.allowSelf ? [{ value: "self", label: "Me" }] : []),
			...(this.allowKnownUsers ? [{ value: "userId", label: "Known user" }] : []),
			{ value: "emailOrUpn", label: "Email or UPN" },
			{ value: "objectId", label: "Entra object ID" }
		];
		const activeBy = this.activeBy();

		return html`
		<logbook-select
			class="access-select"
			data-user-by
			?disabled=${this.disabled}
			label="Find the user by"
			.options=${options}
			.value=${activeBy}
			@change=${this.onByChange}
		></logbook-select>
		${choose(activeBy, [
			["userId", () => html`
				<logbook-select
					class="access-select grow"
					data-user-known
					?disabled=${this.disabled}
					label="Known user"
					.options=${this.users.map((user) => ({ value: user.id, label: `${userName(user)} (${user.upn ?? user.email ?? user.objectId})` }))}
					placeholder="Select a user"
					.value=${this.choice.value}
					@change=${this.onKnownUserChange}
				></logbook-select>
			`],
			["emailOrUpn", () => this.renderText("Email or UPN", "name@example.com")],
			["objectId", () => this.renderText("Entra object ID", "00000000-0000-0000-0000-000000000000")]
		])}
		`;
	}
}

customElements.define("agent-logbook-tenant-user-picker", TenantUserPicker);

declare global {
	interface HTMLElementTagNameMap {
		"agent-logbook-tenant-user-picker": TenantUserPicker;
	}
}
