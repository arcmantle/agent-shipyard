// Development entry point of the alog command for every operating system (the shim of install-dev-shim.ts runs it with Bun).
// It has the same split as the package: a program (AgentLogbook.Tool) and a host/ folder next to it (AgentLogbook.LocalHost).
// It is a normal managed (JIT) build, not native AOT. It builds again only when a source file is newer than the last build,
// so the command always runs the current code. Build text goes to stderr, so stdout stays clean for --mcp and --json.
import { copyFileSync, existsSync, mkdirSync, readdirSync, rmSync, statSync, utimesSync, writeFileSync } from "node:fs";
import path from "node:path";

const root = path.resolve(import.meta.dir, "..");
const out = path.join(root, "artifacts", "dev");
const stamp = path.join(out, ".built");
const lock = `${out}.lock`;
const program = path.join(out, process.platform === "win32" ? "AgentLogbook.Tool.exe" : "AgentLogbook.Tool");
const sourceExtensions = new Set([".cs", ".csproj", ".json", ".props", ".targets"]);

/** True when a source file is newer than the stamp of the last build. */
function stale(): boolean {
	if (!existsSync(stamp)) {
		return true;
	}

	const built = statSync(stamp).mtimeMs;
	const walk = (folder: string): boolean => {
		for (const entry of readdirSync(folder, { withFileTypes: true })) {
			if (entry.isDirectory()) {
				if (entry.name !== "bin" && entry.name !== "obj" && walk(path.join(folder, entry.name))) {
					return true;
				}
			} else if (sourceExtensions.has(path.extname(entry.name)) && statSync(path.join(folder, entry.name)).mtimeMs > built) {
				return true;
			}
		}

		return false;
	};

	return walk(path.join(root, "src"));
}

/** One build at a time: several agents can start the command together. The lock is a folder, which both Unix and Windows create atomically. */
async function takeLock(): Promise<void> {
	mkdirSync(path.join(root, "artifacts"), { recursive: true });
	while (true) {
		try {
			mkdirSync(lock);
			return;
		} catch {
			await Bun.sleep(200);
		}
	}
}

async function build(): Promise<void> {
	const dotnet = (project: string, output: string, extra: string[]) =>
		Bun.spawn(["dotnet", "build", path.join(root, "src", project), "-o", output, ...extra, "--nologo", "-v", "q"], { stdout: "pipe", stderr: "pipe" });
	const chunks: string[] = [];
	const run = async (child: ReturnType<typeof dotnet>) => {
		const [stdout, stderr, code] = await Promise.all([new Response(child.stdout).text(), new Response(child.stderr).text(), child.exited]);
		chunks.push(stdout, stderr);
		return code;
	};

	const spinner = process.stderr.isTTY ? startSpinner() : undefined;
	try {
		// The two builds share the obj folders of the libraries, so they run one after the other.
		let code = await run(dotnet("AgentLogbook.LocalHost", path.join(out, "host"), ["-p:UseAppHost=false"]));
		if (code === 0) {
			code = await run(dotnet("AgentLogbook.Tool", out, ["-p:PublishAot=false"]));
		}

		if (code !== 0) {
			process.stderr.write(chunks.join(""));
			process.exit(1);
		}
	} finally {
		spinner?.();
	}

	// Each build removes the library files of the other, so the host folder gets the libraries that the program folder has.
	for (const name of readdirSync(out)) {
		const target = path.join(out, "host", name);
		if (name.startsWith("AgentLogbook.") && statSync(path.join(out, name)).isFile() && !existsSync(target)) {
			copyFileSync(path.join(out, name), target);
		}
	}

	writeFileSync(stamp, "");
	utimesSync(stamp, new Date(), new Date());
}

function startSpinner(): () => void {
	const frames = ["|", "/", "-", "\\"];
	let index = 0;
	const timer = setInterval(() => process.stderr.write(`\r${frames[index++ % frames.length]} Building alog...`), 100);
	return () => {
		clearInterval(timer);
		process.stderr.write("\r\x1b[K");
	};
}

if (stale()) {
	await takeLock();
	try {
		if (stale()) {
			await build();
		}
	} finally {
		rmSync(lock, { recursive: true, force: true });
	}
}

const child = Bun.spawn([program, ...process.argv.slice(2)], { stdin: "inherit", stdout: "inherit", stderr: "inherit" });
process.exit(await child.exited);
