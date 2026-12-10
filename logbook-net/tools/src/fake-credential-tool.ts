// A fake of the operating-system credential tools that the TypeScript CLI runs (`security` on macOS, `secret-tool` on Linux).
// The recorder puts a wrapper for this file first in PATH of a case with `fakeCredentialStore`, so the CLI never reaches the real credential store.
// The secrets live in the JSON file that FAKE_CREDENTIAL_STORE names. Usage: bun fake-credential-tool.ts <tool name> <arguments...>
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import path from "node:path";

const [toolPath, ...args] = process.argv.slice(2);
const tool = path.basename(toolPath ?? "");
const file = process.env.FAKE_CREDENTIAL_STORE;
if (!file) {
	console.error("FAKE_CREDENTIAL_STORE is not set.");
	process.exit(2);
}

const store: Record<string, string> = existsSync(file) ? JSON.parse(readFileSync(file, "utf8")) : {};
const save = () => writeFileSync(file, JSON.stringify(store));
/** The value that follows a flag, such as `-a` or `-s`. */
const flag = (name: string) => args[args.indexOf(name) + 1];

if (tool === "security") {
	const key = `${flag("-s")}:${flag("-a")}`;
	switch (args[0]) {
		case "add-generic-password":
			store[key] = flag("-w");
			save();
			break;
		case "find-generic-password":
			if (!(key in store)) process.exit(44);
			process.stdout.write(`${store[key]}\n`);
			break;
		case "delete-generic-password":
			if (!(key in store)) process.exit(44);
			delete store[key];
			save();
			break;
		default:
			process.exit(2);
	}
} else if (tool === "secret-tool") {
	// `secret-tool store --label <label> service <s> account <a>` reads the secret from standard input.
	const key = `${args[args.indexOf("service") + 1]}:${args[args.indexOf("account") + 1]}`;
	switch (args[0]) {
		case "store":
			store[key] = await Bun.stdin.text();
			save();
			break;
		case "lookup":
			if (!(key in store)) process.exit(1);
			process.stdout.write(store[key]);
			break;
		case "clear":
			delete store[key];
			save();
			break;
		default:
			process.exit(2);
	}
} else {
	console.error(`The fake credential tool does not know the tool ${tool}.`);
	process.exit(2);
}
