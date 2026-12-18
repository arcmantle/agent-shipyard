// Checks docs/installation.md against the pack metadata in the Tool project.
// It reads files only: it needs no SDK, no network, and no published package.
import { readFileSync } from "node:fs";
import path from "node:path";

function fail(message: string): never {
	console.error(`FAIL: ${message}`);
	process.exit(1);
}

export function verifyInstallGuide(root: string): { packageId: string; commandName: string } {
	const guidePath = path.join(root, "docs", "installation.md");
	const projectPath = path.join(root, "src", "AgentLogbook.Tool", "AgentLogbook.Tool.csproj");

	const guide = readFileSync(guidePath, "utf8");
	const project = readFileSync(projectPath, "utf8");

	const packageId = project.match(/<PackageId>(.*?)<\/PackageId>/)?.[1]?.trim() ?? "";
	const commandName = project.match(/<ToolCommandName>(.*?)<\/ToolCommandName>/)?.[1]?.trim() ?? "";
	if (!packageId || !commandName) {
		fail("pack metadata not found in the Tool project");
	}

	const lines = guide.split(/\r?\n/);
	const hasExactLine = (expected: string) => lines.includes(expected);

	if (!hasExactLine(`dotnet tool install --global ${packageId}`)) {
		fail(`guide lacks the install command for ${packageId}`);
	}
	if (!hasExactLine(`dotnet tool update --global ${packageId}`)) {
		fail(`guide lacks the update command for ${packageId}`);
	}
	if (!hasExactLine(`${commandName} --version`)) {
		fail(`guide lacks '${commandName} --version'`);
	}
	if (!guide.includes("~/.dotnet/tools")) {
		fail("guide lacks the ~/.dotnet/tools PATH check");
	}
	if (!guide.includes(".NET 11 SDK")) {
		fail("guide lacks the .NET 11 SDK prerequisite");
	}
	if (!guide.includes("includes the .NET 11 runtime")) {
		fail("guide does not say the SDK includes the runtime");
	}

	// The guide must not tell users to pass a source, credentials, or a local manifest.
	const forbiddenOption = /--(add-source|source|configfile|local|tool-manifest|tool-path)/;
	for (const line of lines) {
		if (/^\s*dotnet tool (install|update)\b/.test(line) && forbiddenOption.test(line)) {
			fail("guide install or update command uses a source, credential, or manifest option");
		}
	}
	if (/dotnet new tool-manifest|dotnet tool restore|npm (i|install)|npx /i.test(guide)) {
		fail("guide names a local manifest or npm distribution as an install path");
	}

	console.log(`OK: installation guide matches ${packageId} / ${commandName}`);
	return { packageId, commandName };
}

if (import.meta.main) {
	const root = path.resolve(import.meta.dir, "..");
	verifyInstallGuide(root);
}
