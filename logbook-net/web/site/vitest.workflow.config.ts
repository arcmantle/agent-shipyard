import { defineConfig } from "vitest/config";

// The browser workflow tests. They run the site clients (the store and the instruction editor) in jsdom against a real .NET Local API host.
// `src/workflow/host-setup.ts` starts the host. See "Browser workflow tests" in `logbook-net/README.md` to run them.
export default defineConfig({
	test: {
		environment: "jsdom",
		include: ["src/workflow/**/*.workflow.ts"],
		globalSetup: ["src/workflow/host-setup.ts"],
		setupFiles: ["src/workflow/browser-setup.ts"],
		// The tests share one host and one database.
		fileParallelism: false,
		testTimeout: 60_000,
		hookTimeout: 120_000
	}
});
