// Checks the production API image by its reference, with a real PostgreSQL that uses TLS.
//
//   bun logbook-net/tests/verify-api-image.ts <image> [--pg-name <container>] [--pg-port <port>] [--env NAME=VALUE]
//
// <image> is a registry digest reference (ghcr.io/arcmantle/logbook-api@sha256:...), or a local image id
// (sha256:..., from `docker image inspect --format '{{.Id}}' <tag>`) for a local build. The script starts its own
// PostgreSQL container (default name logbook-net-image-pg, default port 5485 on 127.0.0.1) and removes it at the end.
//
// It checks: every base image of the Dockerfile has a digest; the image sets a non-root user and the process runs as it;
// missing and wrong settings stop the image with exit code 2 and the output has no setting value; the startup setup runs
// with PostgreSQL (roles, schema, instruction defaults) with sslmode=verify-full; the live and ready probes answer;
// the embedded site is served at `/`; and SIGTERM stops the image with exit code 0.
//
// On a host with another CPU architecture (for example Apple silicon) the emulated JIT of the linux/amd64 image can crash at random;
// run it there with --env DOTNET_EnableHWIntrinsic=0. The workflow runs it on a native amd64 runner with no extra setting.
//
// The managed identity is replaced by a token server of this script. The image uses the real ManagedIdentityCredential
// with IDENTITY_ENDPOINT and IDENTITY_HEADER (the App Service and Container Apps endpoint), and the token that the server
// returns for a client id is the PostgreSQL password of that role. What this script cannot check: Azure itself
// (the registration of a principal with pgaadauth_create_principal_with_oid, the token of a real identity, the Entra
// sign-in of a user). The two login roles exist before the start, so the registration step finds them.
import { execFileSync, spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import path from "node:path";

const args = process.argv.slice(2);
const option = (name: string, fallback: string) => {
	const index = args.indexOf(name);
	return index < 0 ? fallback : (args.splice(index, 2)[1] ?? fallback);
};
const pgName = option("--pg-name", "logbook-net-image-pg");
const pgPort = option("--pg-port", "5485");
// Extra environment variables for the started image, for example --env DOTNET_EnableHWIntrinsic=0. Only a local run on a host with another CPU
// architecture needs them (the emulated JIT of the linux/amd64 image can crash there); the workflow runs the image on a native amd64 runner.
const extraEnv: string[] = [];
for (let index = args.indexOf("--env"); index >= 0; index = args.indexOf("--env")) extraEnv.push(...["-e", args.splice(index, 2)[1] ?? ""]);
const image = args[0];
if (!image) throw new Error("Usage: bun verify-api-image.ts <image digest reference or local image id> [--pg-name n] [--pg-port p]");

const platform = "linux/amd64";
const suffix = Math.random().toString(36).slice(2, 8);
const network = `logbook-net-image-check-${suffix}`;
const apiName = `logbook-net-image-api-${suffix}`;
const pgHost = "pg.logbook-check.test";
const database = "agent_logbook";
const owner = "lbcheck_owner";
const runtimeRole = "lbcheck_runtime";
const migrationRole = "lbcheck_migration";
const passwords: Record<string, string> = { postgres: "check-only-super", [runtimeRole]: "check-only-runtime", [migrationRole]: "check-only-migration" };
const clients = { setup: "cccccccc-0000-4000-8000-000000000001", runtime: "aaaaaaaa-0000-4000-8000-000000000001", migration: "bbbbbbbb-0000-4000-8000-000000000001" };
const tenantId = "11111111-1111-4111-8111-111111111111";
const entraClientId = "22222222-2222-4222-8222-222222222222";

const failures: string[] = [];
const check = (name: string, ok: boolean, detail = "") => {
	if (!ok) failures.push(name);
	console.log(`${ok ? "ok  " : "FAIL"} ${name}${!ok && detail ? `\n       ${detail.split("\n").join("\n       ")}` : ""}`);
};

function docker(...dockerArgs: string[]) {
	const result = spawnSync("docker", dockerArgs, { encoding: "utf8" });
	return { code: result.status ?? -1, out: result.stdout ?? "", err: result.stderr ?? "" };
}
function dockerOk(...dockerArgs: string[]) {
	const result = docker(...dockerArgs);
	if (result.code !== 0) throw new Error(`docker ${dockerArgs[0]} failed: ${result.err.trim()}`);
	return result.out.trim();
}
const sleep = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));

const work = mkdtempSync(path.join(tmpdir(), "logbook-image-check-"));
let tokenServer: ReturnType<typeof Bun.serve> | undefined;

function cleanup() {
	tokenServer?.stop(true);
	docker("rm", "--force", apiName);
	docker("rm", "--force", pgName);
	docker("network", "rm", network);
	rmSync(work, { recursive: true, force: true });
}

async function main() {
	// 1. The base images of the Dockerfile have digests.
	const dockerfile = readFileSync(new URL("../docker/api.Dockerfile", import.meta.url), "utf8");
	const bases = dockerfile.split("\n").filter((line) => /^FROM\s/.test(line));
	check("every FROM of the Dockerfile is pinned by a sha256 digest", bases.length > 0 && bases.every((line) => /@sha256:[0-9a-f]{64}/.test(line)), bases.join("\n"));

	// 2. The image: platform, user, and a missing or wrong setting.
	const inspected = JSON.parse(dockerOk("image", "inspect", image))[0];
	check("the image is linux/amd64", inspected.Os === "linux" && inspected.Architecture === "amd64", `${inspected.Os}/${inspected.Architecture}`);
	check("the image sets a non-root user", !!inspected.Config.User && inspected.Config.User !== "root" && inspected.Config.User !== "0", `User=${inspected.Config.User}`);

	const missing = docker("run", "--rm", "--platform", platform, image);
	check("missing settings stop the image with exit code 2", missing.code === 2, `exit ${missing.code}\n${missing.err}`);
	check("the missing-settings message names the setting", missing.err.includes("Invalid production configuration: DATABASE_URL"), missing.err);

	const secret = "must-not-appear-in-output";
	const wrong = docker(
		"run", "--rm", "--platform", platform,
		"-e", `DATABASE_URL=postgres://user:${secret}@db.example/agent_logbook?sslmode=verify-full`,
		"-e", `DATABASE_MANAGED_IDENTITY_CLIENT_ID=${clients.runtime}`, "-e", `ENTRA_TENANT_ID=${tenantId}`, "-e", `ENTRA_CLIENT_ID=${entraClientId}`,
		image);
	check("a setting with a password stops the image with exit code 2", wrong.code === 2 && wrong.err.includes("DATABASE_URL"), `exit ${wrong.code}\n${wrong.err}`);
	check("the output has no setting value", !wrong.out.includes(secret) && !wrong.err.includes(secret));

	// 3. PostgreSQL with TLS, and the token server.
	docker("rm", "--force", pgName);
	dockerOk("network", "create", network);
	const openssl = (...opensslArgs: string[]) => execFileSync("openssl", opensslArgs, { stdio: "ignore", cwd: work });
	openssl("req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2", "-subj", "/CN=logbook-check-ca", "-keyout", "ca.key", "-out", "ca.pem");
	openssl("req", "-newkey", "rsa:2048", "-nodes", "-subj", `/CN=${pgHost}`, "-keyout", "server.key", "-out", "server.csr");
	writeFileSync(path.join(work, "san.cnf"), `subjectAltName=DNS:${pgHost}\n`);
	openssl("x509", "-req", "-in", "server.csr", "-CA", "ca.pem", "-CAkey", "ca.key", "-CAcreateserial", "-days", "2", "-extfile", "san.cnf", "-out", "server.crt");

	dockerOk(
		"create", "--name", pgName, "--network", network, "--network-alias", pgHost, "-p", `127.0.0.1:${pgPort}:5432`,
		"-e", `POSTGRES_PASSWORD=${passwords.postgres}`, "--entrypoint", "sh", "postgres:16-alpine",
		"-c", "cp /tls/server.crt /tls/server.key /var/lib/postgresql/ && chown postgres /var/lib/postgresql/server.* && chmod 600 /var/lib/postgresql/server.key"
			+ " && exec docker-entrypoint.sh postgres -c ssl=on -c ssl_cert_file=/var/lib/postgresql/server.crt -c ssl_key_file=/var/lib/postgresql/server.key");
	dockerOk("cp", work, `${pgName}:/tls`);
	dockerOk("start", pgName);

	const psql = (sql: string, db = "postgres", user = "postgres") =>
		docker("exec", "-e", `PGPASSWORD=${passwords[user]}`, pgName, "psql", "-h", "127.0.0.1", "-U", user, "-d", db, "-tAc", sql);
	let pgReady = false;
	for (let attempt = 0; attempt < 60 && !pgReady; attempt++) {
		pgReady = psql("select 1").out.trim() === "1";
		if (!pgReady) await sleep(1000);
	}
	if (!pgReady) throw new Error("PostgreSQL did not start.");
	for (const sql of [
		`CREATE DATABASE ${database}`,
		`CREATE ROLE ${runtimeRole} LOGIN PASSWORD '${passwords[runtimeRole]}'`,
		`CREATE ROLE ${migrationRole} LOGIN PASSWORD '${passwords[migrationRole]}'`,
	]) {
		const result = psql(sql);
		if (result.code !== 0) throw new Error(`PostgreSQL setup failed: ${result.err}`);
	}
	check("PostgreSQL serves TLS", psql("show ssl").out.trim() === "on");

	const requested: string[] = [];
	const passwordOfClient: Record<string, string> = { [clients.setup]: passwords.postgres, [clients.runtime]: passwords[runtimeRole], [clients.migration]: passwords[migrationRole] };
	tokenServer = Bun.serve({
		hostname: "0.0.0.0",
		port: 0,
		fetch(request) {
			const url = new URL(request.url);
			const clientId = url.searchParams.get("client_id") ?? "";
			if (request.headers.get("X-IDENTITY-HEADER") !== "check-only" || !(clientId in passwordOfClient)) return new Response("denied", { status: 400 });
			requested.push(clientId);
			return Response.json({
				access_token: passwordOfClient[clientId], expires_on: String(Math.floor(Date.now() / 1000) + 3600),
				resource: url.searchParams.get("resource"), token_type: "Bearer", client_id: clientId,
			});
		},
	});

	// 4. Start the image with the setup.
	const setupConfig = JSON.stringify({
		database_url: `postgres://${pgHost}:5432/${database}?sslmode=verify-full`,
		tenant_id: tenantId,
		owner_role: owner,
		identities: {
			setup: { client_id: clients.setup, principal_id: "dddddddd-0000-4000-8000-000000000001", role: "postgres" },
			runtime: { client_id: clients.runtime, principal_id: "dddddddd-0000-4000-8000-000000000002", role: runtimeRole },
			migration: { client_id: clients.migration, principal_id: "dddddddd-0000-4000-8000-000000000003", role: migrationRole },
		},
	});
	dockerOk(
		"create", "--name", apiName, "--platform", platform, "--network", network, "--add-host", "host.docker.internal:host-gateway", "-p", "127.0.0.1::8080",
		"-e", `DATABASE_URL=postgres://${runtimeRole}@${pgHost}:5432/${database}?sslmode=verify-full`,
		"-e", `DATABASE_MANAGED_IDENTITY_CLIENT_ID=${clients.runtime}`, "-e", `ENTRA_TENANT_ID=${tenantId}`, "-e", `ENTRA_CLIENT_ID=${entraClientId}`,
		"-e", `DATABASE_SETUP_CONFIG=${setupConfig}`,
		"-e", `IDENTITY_ENDPOINT=http://host.docker.internal:${tokenServer.port}/msi/token`, "-e", "IDENTITY_HEADER=check-only",
		"-e", "SSL_CERT_FILE=/ca.pem", ...extraEnv,
		image);
	dockerOk("cp", path.join(work, "ca.pem"), `${apiName}:/ca.pem`);
	dockerOk("start", apiName);

	const mapped = () => /:(\d+)\s*$/m.exec(docker("port", apiName, "8080/tcp").out)?.[1];
	let port: string | undefined;
	let ready = false;
	for (let attempt = 0; attempt < 120 && !ready; attempt++) {
		if (docker("inspect", "--format", "{{.State.Running}}", apiName).out.trim() !== "true") break;
		port ??= mapped();
		if (port) ready = await fetch(`http://127.0.0.1:${port}/health/ready`).then((r) => r.status === 200, () => false);
		if (!ready) await sleep(1000);
	}
	const logs = docker("logs", apiName);
	check("the image starts with PostgreSQL and the setup, and the ready probe answers 200", ready, logs.out + logs.err);
	if (!ready || !port) return;
	const base = `http://127.0.0.1:${port}`;

	check("the live probe answers 200", (await fetch(`${base}/health/live`)).status === 200);
	check("the setup asked a token for each of the three identities", Object.values(clients).every((client) => requested.includes(client)), requested.join(","));
	const uid = docker("exec", apiName, "sh", "-c", "awk '/^Uid:/ {print $2}' /proc/1/status").out.trim();
	check("the application process (PID 1) runs as a non-root user", /^\d+$/.test(uid) && uid !== "0", `uid ${uid}`);

	const tables = psql("select count(*) from pg_tables where schemaname = 'public'", database).out.trim();
	check("the setup created the schema", Number(tables) > 0, `tables ${tables}`);
	check("the schema tables belong to the owner role", psql(`select count(*) from pg_tables where schemaname = 'public' and tableowner <> '${owner}'`, database).out.trim() === "0");
	check("the runtime role has no special right", psql(`select not (rolsuper or rolcreaterole or rolcreatedb or rolbypassrls) from pg_roles where rolname = '${runtimeRole}'`).out.trim() === "t");
	const defaults = psql("select count(*) from instruction_bundles", database);
	check("the setup installed the instruction defaults", defaults.code === 0 && Number(defaults.out.trim()) > 0, defaults.err || defaults.out);

	// 5. The embedded site.
	const root = await fetch(`${base}/`);
	const html = await root.text();
	check("the site entry page is served at /", root.status === 200 && (root.headers.get("content-type") ?? "").startsWith("text/html") && html.includes("<html"), `${root.status} ${root.headers.get("content-type")}`);
	const assetPath = /(?:src|href)="(\/assets\/[^"]+\.js)"/.exec(html)?.[1];
	const asset = assetPath ? await fetch(`${base}${assetPath}`) : undefined;
	check("a script of the site is served from /assets/", !!asset && asset.status === 200 && (await asset.text()).length > 1000, assetPath ?? "no script in index.html");
	check("an unknown site file is not served", (await fetch(`${base}/assets/missing-file.js`)).status === 404);

	// 6. SIGTERM stops the image.
	const stop = docker("stop", "--time", "20", apiName);
	const exit = docker("inspect", "--format", "{{.State.ExitCode}}", apiName).out.trim();
	check("SIGTERM stops the image with exit code 0", stop.code === 0 && exit === "0", `exit ${exit}\n${docker("logs", apiName).err}`);
}

try {
	await main();
} catch (error) {
	check(`the check ran to the end (${error instanceof Error ? error.message : String(error)})`, false);
} finally {
	cleanup();
}
if (failures.length > 0) {
	console.error(`\n${failures.length} check(s) failed.`);
	process.exit(1);
}
console.log("\nAll image checks passed.");
