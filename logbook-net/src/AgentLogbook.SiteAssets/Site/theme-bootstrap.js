/* Synchronous pre-paint theme bootstrap. Runs before first paint to avoid light-to-dark flash. */
(function () {
	var CACHE_KEY = "theme-studio.activeTheme.v1";
	var MODE_KEY = "theme-studio.mode.v1";
	var LEGACY_MODE_KEY = "agent-logbook-theme";

	var LIGHT_TOKENS = {
		"--bg-canvas": "#f0f4f9",
		"--bg-surface": "#ffffff",
		"--bg-elevated": "#f6f9fc",
		"--bg-hover": "#e8eff8",
		"--bg-active": "#e2edfc",
		"--text-primary": "#0f1c2e",
		"--text-secondary": "#465870",
		"--text-muted": "#556882",
		"--accent": "#8a6410",
		"--accent-hover": "#755309",
		"--accent-soft": "rgba(138, 100, 16, 0.14)",
		"--success": "#186342",
		"--warning": "#85550e",
		"--danger": "#b42b2b",
		"--border-subtle": "#dfe7f1",
		"--border-strong": "#94a7c0"
	};

	var DARK_TOKENS = {
		"--bg-canvas": "#0f141d",
		"--bg-surface": "#1b2433",
		"--bg-elevated": "#243145",
		"--bg-hover": "#2e3d55",
		"--bg-active": "#1b314e",
		"--text-primary": "#edf2f8",
		"--text-secondary": "#9aaac0",
		"--text-muted": "#7b8ea9",
		"--accent": "#d6ad4f",
		"--accent-hover": "#e8c46a",
		"--accent-soft": "rgba(214, 173, 79, 0.16)",
		"--success": "#6ee7a8",
		"--warning": "#f3cb74",
		"--danger": "#ff9b91",
		"--border-subtle": "#202b3c",
		"--border-strong": "#4d6280"
	};

	function readStorage(key) {
		try {
			return window.localStorage ? window.localStorage.getItem(key) : null;
		} catch (_err) {
			return null;
		}
	}

	function resolveMode(preference) {
		if (preference === "light" || preference === "dark") {
			return preference;
		}
		if (typeof window.matchMedia === "function" && window.matchMedia("(prefers-color-scheme: dark)").matches) {
			return "dark";
		}
		return "light";
	}

	try {
		var root = document.documentElement;
		if (!root) {
			return;
		}

		var storedMode = readStorage(MODE_KEY);
		if (storedMode !== "system" && storedMode !== "light" && storedMode !== "dark") {
			var legacyMode = readStorage(LEGACY_MODE_KEY);
			storedMode = legacyMode === "light" || legacyMode === "dark" ? legacyMode : null;
		}

		var cached = null;
		var rawCache = readStorage(CACHE_KEY);
		if (rawCache) {
			try {
				var parsed = JSON.parse(rawCache);
				if (parsed && typeof parsed === "object" && typeof parsed.id === "string") {
					cached = parsed;
				}
			} catch (_parseErr) {
				cached = null;
			}
		}

		var preference = storedMode || (cached ? (cached.baseMode === "light" ? "light" : "dark") : "system");
		var mode = storedMode
			? resolveMode(storedMode)
			: cached
				? (cached.baseMode === "light" ? "light" : "dark")
				: resolveMode("system");

		root.dataset.theme = mode;
		root.dataset.themeMode = mode;
		root.dataset.themePreference = preference;
		root.style.colorScheme = mode;

		var defaults = mode === "light" ? LIGHT_TOKENS : DARK_TOKENS;
		var rawTokens = (cached && cached.tokens && typeof cached.tokens === "object") ? cached.tokens : {};
		var resolved = {};
		var keys = Object.keys(defaults);
		for (var i = 0; i < keys.length; i++) {
			var key = keys[i];
			resolved[key] = rawTokens[key] || defaults[key];
		}

		var hasBackdrop = Boolean(
			cached && (
				(cached.backgroundMode === "image" && cached.backgroundImageUrl) ||
				(cached.backgroundMode === "canvas" && cached.canvasScriptSource)
			)
		);
		var surfaceOpacity = cached && typeof cached.surfaceOpacity === "number" ? cached.surfaceOpacity : 0.86;
		var surfaceBlurPx = cached && typeof cached.surfaceBlurPx === "number" ? cached.surfaceBlurPx : 14;
		var surfacePct = Math.round(Math.min(1, Math.max(0.35, surfaceOpacity)) * 100);
		var canvasPct = Math.max(8, Math.min(45, Math.round((surfacePct - 35) * 0.55)));
		var elevatedPct = Math.min(94, surfacePct + 6);
		var chromePct = Math.min(95, surfacePct + 12);

		var effectiveCanvas = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-canvas"] + " " + canvasPct + "%, transparent)"
			: resolved["--bg-canvas"];
		var effectiveSurface = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-surface"] + " " + surfacePct + "%, transparent)"
			: resolved["--bg-surface"];
		var effectiveElevated = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-elevated"] + " " + elevatedPct + "%, transparent)"
			: resolved["--bg-elevated"];
		var effectiveRail = hasBackdrop
			? "color-mix(in srgb, " + resolved["--bg-surface"] + " " + chromePct + "%, transparent)"
			: resolved["--bg-canvas"];
		var surfaceBackdrop = hasBackdrop && surfaceBlurPx > 0 ? "blur(" + surfaceBlurPx + "px)" : "none";

		root.style.setProperty("--bg-base", resolved["--bg-canvas"]);
		for (var j = 0; j < keys.length; j++) {
			var tokenKey = keys[j];
			root.style.setProperty(tokenKey, resolved[tokenKey]);
		}
		root.style.setProperty("--bg-canvas", effectiveCanvas);
		root.style.setProperty("--bg-surface", effectiveSurface);
		root.style.setProperty("--bg-elevated", effectiveElevated);
		root.style.setProperty("--surface-backdrop", surfaceBackdrop);
		root.style.setProperty("--surface-blur-px", (hasBackdrop ? surfaceBlurPx : 0) + "px");
		root.style.setProperty("--page-bg", effectiveCanvas);
		root.style.setProperty("--surface", effectiveSurface);
		root.style.setProperty("--surface-muted", effectiveElevated);
		root.style.setProperty("--rail-bg", effectiveRail);
		root.style.setProperty("--border", resolved["--border-strong"]);
		root.style.setProperty("--border-muted", resolved["--border-subtle"]);
		root.style.setProperty("--text", resolved["--text-primary"]);
		root.style.setProperty("--muted", resolved["--text-muted"]);
		root.dataset.hasBackdrop = hasBackdrop ? "true" : "false";
		var themeColorMetas = document.querySelectorAll('meta[name="theme-color"]');
		for (var k = 0; k < themeColorMetas.length; k++) {
			themeColorMetas[k].setAttribute("content", resolved["--bg-surface"]);
		}
	} catch (_err) {
		// Keep default stylesheet fallbacks if bootstrap fails.
	}
})();
