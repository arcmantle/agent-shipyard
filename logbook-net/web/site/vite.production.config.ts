import { defineConfig, type Plugin } from "vite";

import { createTenantPrePaintScript } from "./src/tenancy/pre-paint-theme.js";

function themeBootstrapPlugin(): Plugin {
	const script = createTenantPrePaintScript();

	return {
		name: "theme-studio-pre-paint-bootstrap",
		configureServer(server) {
			server.middlewares.use("/theme-bootstrap.js", (_req, res) => {
				res.setHeader("Content-Type", "application/javascript; charset=utf-8");
				res.end(script);
			});
		},
		generateBundle() {
			this.emitFile({
				type: "asset",
				fileName: "theme-bootstrap.js",
				source: script
			});
		}
	};
}

export default defineConfig({
	plugins: [themeBootstrapPlugin()],
	build: {
		rollupOptions: {
			output: { inlineDynamicImports: true }
		}
	}
});
