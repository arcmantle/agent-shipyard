import { copyFileSync, mkdirSync, writeFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const pkgRoot = resolve(here, "..");

function copyAsset(source, target) {
	mkdirSync(dirname(target), { recursive: true });
	copyFileSync(source, target);
}

copyAsset(
	resolve(pkgRoot, "src/vendor/three.iife.min.js"),
	resolve(pkgRoot, "dist/vendor/three.iife.min.js")
);

copyAsset(
	resolve(pkgRoot, "../animations/canvas-types.d.ts"),
	resolve(pkgRoot, "dist/animations/canvas-types.d.ts")
);

const bootstrapModuleUrl = pathToFileURL(resolve(pkgRoot, "dist/bootstrap.js")).href;
const { createPrePaintBootstrapScript } = await import(bootstrapModuleUrl);
const standaloneScript = createPrePaintBootstrapScript();
const bootstrapTarget = resolve(pkgRoot, "dist/bootstrap.iife.js");
mkdirSync(dirname(bootstrapTarget), { recursive: true });
writeFileSync(bootstrapTarget, standaloneScript, "utf8");
