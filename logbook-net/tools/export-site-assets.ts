// Copies the build output of the website (web/site/dist) into the .NET asset project, which embeds it.
// Run with Bun:
//   bun logbook-net/tools/export-site-assets.ts          build the site with pnpm and copy the output
//   bun logbook-net/tools/export-site-assets.ts --check  build the site and fail when the committed copy differs
//
// The build output is committed (src/AgentLogbook.SiteAssets/Site), so `dotnet build` and `dotnet pack` need neither Bun nor pnpm.
// Only this script and the CI job site-assets use them. Install the web workspace first: `pnpm install --frozen-lockfile` in logbook-net/web.
import { cpSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync } from "node:fs";
import path from "node:path";

const netRoot = path.resolve(import.meta.dir, "..");
const siteRoot = path.join(netRoot, "web/site");
const sourceDirectory = path.join(siteRoot, "dist");
const targetDirectory = path.join(netRoot, "src/AgentLogbook.SiteAssets/Site");

function files(root: string): string[] {
	if (!existsSync(root)) return [];
	return readdirSync(root, { recursive: true, withFileTypes: true })
		.filter((entry) => entry.isFile())
		.map((entry) => path.relative(root, path.join(entry.parentPath, entry.name)).split(path.sep).join("/"))
		.sort();
}

const build = Bun.spawnSync(["pnpm", "build"], { cwd: siteRoot, stdout: "pipe", stderr: "pipe" });
if (build.exitCode !== 0) {
	console.error(`pnpm build of web/site failed.\n${build.stdout.toString()}${build.stderr.toString()}`);
	process.exit(1);
}

const sourceFiles = files(sourceDirectory);
if (!sourceFiles.includes("index.html")) {
	console.error(`${sourceDirectory} has no index.html after the build.`);
	process.exit(1);
}

if (process.argv.includes("--check")) {
	const targetFiles = files(targetDirectory);
	const same = sourceFiles.length === targetFiles.length
		&& sourceFiles.every((file, index) => file === targetFiles[index] && readFileSync(path.join(sourceDirectory, file)).equals(readFileSync(path.join(targetDirectory, file))));
	if (!same) {
		console.error("The embedded site differs from a fresh build of web/site. Run bun logbook-net/tools/export-site-assets.ts and commit the result.");
		process.exit(1);
	}

	console.log("the embedded site is current");
} else {
	rmSync(targetDirectory, { recursive: true, force: true });
	mkdirSync(targetDirectory, { recursive: true });
	cpSync(sourceDirectory, targetDirectory, { recursive: true });
	console.log(`copied ${sourceFiles.length} files`);
}
