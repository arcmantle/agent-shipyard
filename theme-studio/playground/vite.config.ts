import { resolve } from "node:path";
import { defineConfig } from "vite";

export default defineConfig({
	optimizeDeps: {
		exclude: ["@arcmantle/theme-studio"],
		include: ["@arcmantle/theme-studio > sucrase"]
	},
	server: {
		host: "127.0.0.1",
		port: Number(process.env.PORT ?? 5179),
		watch: {
			ignored: ["!**/node_modules/@arcmantle/theme-studio/**"]
		},
		fs: {
			allow: [resolve(import.meta.dirname, "..")]
		}
	}
});
