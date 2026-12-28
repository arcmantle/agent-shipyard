/** Names the tenant of a request. A request without it uses the personal tenant on a hosted site. */
export const TENANT_HEADER_NAME = "x-agent-logbook-tenant";
/** The browser storage key of the selected tenant. A hosted site adds ":" and the user name. */
export const SELECTED_TENANT_STORAGE_KEY = "agent-logbook-selected-tenant";
