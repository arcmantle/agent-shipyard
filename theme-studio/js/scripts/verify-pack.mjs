import { execFileSync } from "node:child_process";
import { readFileSync } from "node:fs";
import { dirname, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = dirname(fileURLToPath(import.meta.url));
const pkgRoot = resolve(here, "..");
const pkg = JSON.parse(readFileSync(resolve(pkgRoot, "package.json"), "utf8"));

for (const field of ["dependencies", "peerDependencies", "optionalDependencies"]) {
	const deps = pkg[field] ?? {};
	if ("lit" in deps) {
		throw new Error(`Unexpected "lit" dependency in package.json ${field}.`);
	}
}

const requiredFiles = new Set([
	"dist/vendor/three.iife.min.js",
	"dist/animations/canvas-types.d.ts",
	"dist/bootstrap.iife.js",
	"dist/cli.js"
]);

for (const binTarget of Object.values(pkg.bin ?? {})) {
	if (typeof binTarget === "string") {
		requiredFiles.add(binTarget.replace(/^\.\//, ""));
	}
}

for (const target of Object.values(pkg.exports ?? {})) {
	if (typeof target === "string") {
		requiredFiles.add(target.replace(/^\.\//, ""));
	} else if (target && typeof target === "object") {
		for (const subPath of Object.values(target)) {
			if (typeof subPath === "string") {
				requiredFiles.add(subPath.replace(/^\.\//, ""));
			}
		}
	}
}

const raw = execFileSync("npm", ["pack", "--dry-run", "--json"], {
	cwd: pkgRoot,
	encoding: "utf8"
});
const packInfo = JSON.parse(raw);
const packedFiles = new Set((packInfo[0]?.files ?? []).map((entry) => entry.path));

const missing = [...requiredFiles].filter((file) => !packedFiles.has(file)).sort();
if (missing.length > 0) {
	throw new Error(`Missing required files in npm pack --dry-run:\n- ${missing.join("\n- ")}`);
}

console.log(
	`Verified ${pkg.name}@${pkg.version}: ${packedFiles.size} files packed, including all ${requiredFiles.size} required export and asset files.`
);
