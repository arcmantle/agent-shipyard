/** Names the tenant of a request. A request without it uses the personal tenant on a hosted site. */
export const TENANT_HEADER_NAME = "x-agent-logbook-tenant";
/** Names the loopback-only local Dev user of a request. Ignored and never sent in hosted Entra mode. */
export const DEV_USER_HEADER_NAME = "x-agent-logbook-dev-user";
/** The browser storage key of the selected tenant. A hosted site adds ":" and the user name. */
export const SELECTED_TENANT_STORAGE_KEY = "agent-logbook-selected-tenant";
/** The per-tab browser storage key of the selected local Dev user. */
export const DEV_USER_STORAGE_KEY = "agent-logbook-dev-user";
