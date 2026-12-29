import { DEFAULT_BOOTSTRAP_CACHE_KEY, createPrePaintBootstrapScript } from "@arcmantle/theme-studio/bootstrap";

import { SELECTED_TENANT_STORAGE_KEY } from "./tenant-header.js";

// The script that paints the cached theme before the site starts. The build writes it to /theme-bootstrap.js.

export function createTenantPrePaintScript(): string {
	// The cached theme of another tenant never paints. The tenant is the one in the address. Without one, the user name of
	// a hosted session is not known yet, so the cache must agree with each stored selection.
	const guard = `(function () {
	try {
		var tenant = new URLSearchParams(location.hash.slice(1)).get("tenant") || new URLSearchParams(location.search).get("tenant");
		var expected = tenant ? [tenant] : [];
		for (var i = 0; !tenant && i < localStorage.length; i++) {
			var key = localStorage.key(i);
			if (key.indexOf(${JSON.stringify(SELECTED_TENANT_STORAGE_KEY)}) === 0) expected.push(localStorage.getItem(key));
		}
		var cached = JSON.parse(localStorage.getItem(${JSON.stringify(DEFAULT_BOOTSTRAP_CACHE_KEY)}));
		if (cached && expected.some(function (id) { return id !== cached.tenantId && id !== cached.tenantSlug; })) {
			window.__THEME_STUDIO_BOOTSTRAP__ = { cacheStorageKey: "theme-studio.none" };
		}
	} catch (_error) {
		// Storage that can not be read has no cached theme.
	}
})();
`;
	return guard + createPrePaintBootstrapScript({ legacyModeStorageKey: "agent-logbook-theme" });
}
