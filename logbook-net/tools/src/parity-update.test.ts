import { afterAll, expect, test } from "bun:test";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

// One rule: a changed .NET answer fails the check, and `--update` writes the answer as the new golden file.
const dir = mkdtempSync(path.join(tmpdir(), "parity-update-test-"));
afterAll(() => rmSync(dir, { recursive: true, force: true }));
const contract = path.join(dir, "contract");
const answerFile = path.join(dir, "answer.txt");
const script = path.join(dir, "fake-cli.mjs");
writeFileSync(script, `import { readFileSync } from "node:fs"; console.log(JSON.stringify({ answer: readFileSync(${JSON.stringify(answerFile)}, "utf8") }));`);
mkdirSync(path.join(contract, "cases/cli"), { recursive: true });
mkdirSync(path.join(contract, "golden/cli"), { recursive: true });
writeFileSync(path.join(contract, "cases/cli/x.case.json"), JSON.stringify({ id: "cli/x", surface: "cli", workspace: { folder: "ws" }, argv: ["a"], stdout: "json" }));
writeFileSync(path.join(contract, "intended-differences.json"), "[]");
const golden = path.join(contract, "golden/cli/x.golden.json");
const orphan = path.join(contract, "golden/cli/gone.golden.json");

const parity = (...extra: string[]) => {
	const run = Bun.spawnSync(["bun", path.join(import.meta.dir, "parity.ts"), "check", "--contract", contract, "--candidate-cli", JSON.stringify([process.execPath, script]), ...extra], { stdout: "pipe", stderr: "pipe" });
	return { status: run.exitCode, output: `${run.stdout}${run.stderr}` };
};

test("a changed answer fails the check and update mode makes it pass", () => {
	writeFileSync(answerFile, "one");
	expect(parity("--update").status).toBe(0);
	expect(readFileSync(golden, "utf8")).toContain('"one"');
	expect(parity().status).toBe(0);

	writeFileSync(answerFile, "two");
	const failed = parity();
	expect(failed.status).toBe(1);
	expect(failed.output).toContain("FAIL cli/x");

	writeFileSync(orphan, "{}");
	expect(parity("--update").status).toBe(0);
	expect(readFileSync(golden, "utf8")).toContain('"two"');
	expect(existsSync(orphan)).toBe(false);
	expect(parity().status).toBe(0);
});
