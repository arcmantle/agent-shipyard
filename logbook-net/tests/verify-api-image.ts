// Checks the production API image by its reference, with a real PostgreSQL that uses TLS.
//
//   bun logbook-net/tests/verify-api-image.ts <image> [--expected-version <semver>] [--second-image <image2>] [--second-expected-version <semver>] [--pg-name <container>] [--pg-port <port>] [--env NAME=VALUE]
//
// <image> is a registry digest reference (ghcr.io/arcmantle/logbook-api@sha256:...), or a local image id
// (sha256:..., from `docker image inspect --format '{{.Id}}' <tag>`) for a local build. Pass --second-image <image2>
// built with a bumped APP_VERSION to verify a real two-image upgrade against the same database. The script starts its own
// PostgreSQL container (default name logbook-net-image-pg, default port 5485 on 127.0.0.1) and removes it at the end.
//
// It checks: every base image of the Dockerfile has a digest; the image sets a non-root user and the process runs as it;
// missing and wrong settings stop the image with exit code 2 and the output has no setting value; the Azure Managed Identity
// startup setup runs with PostgreSQL (roles, control and data schemas, instruction defaults) with sslmode=verify-full; the live and ready
// probes answer; the runtime role has sessions on the control database and on the data database; the embedded site is served at `/`;
// SIGTERM stops the image with exit code 0; self-hosted PostgreSQL password mode runs --setup-only on the two databases (exit 0, no
// HTTP listener) followed by runtime-only startup with CONTROL_DATABASE_URL and DATABASE_URL and without DATABASE_SETUP_CONFIG; and a
// second image version imports updated instruction defaults without immutable-bundle failure.
//
// On a host with another CPU architecture (for example Apple silicon) the linux/amd64 image runs under emulation. Use an engine that
// emulates it with Rosetta (Docker Desktop setting, or a colima profile with --vm-type vz --vz-rosetta). With QEMU emulation the image
// can crash at random, or its first database connection can take longer than the connection timeout; --env DOTNET_EnableHWIntrinsic=0
// does not always help. The workflow runs it on a native amd64 runner with no extra setting.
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
const expectedVersion = option("--expected-version", "");
const secondImage = option("--second-image", "");
const secondExpectedVersion = option("--second-expected-version", "");
// Extra environment variables for the started image, for example --env DOTNET_EnableHWIntrinsic=0. Only a local run on a host with another CPU
// architecture needs them (the emulated JIT of the linux/amd64 image can crash there); the workflow runs the image on a native amd64 runner.
const extraEnv: string[] = [];
for (let index = args.indexOf("--env"); index >= 0; index = args.indexOf("--env")) extraEnv.push(...["-e", args.splice(index, 2)[1] ?? ""]);
const image = args[0];
if (!image) throw new Error("Usage: bun verify-api-image.ts <image digest reference or local image id> [--expected-version <semver>] [--second-image <image2>] [--second-expected-version <semver>] [--pg-name n] [--pg-port p]");
if (secondExpectedVersion && !secondImage) throw new Error("--second-expected-version requires --second-image");

const platform = "linux/amd64";
const suffix = Math.random().toString(36).slice(2, 8);
const network = `logbook-net-image-check-${suffix}`;
const apiName = `logbook-net-image-api-${suffix}`;
const pwApiName = `logbook-net-image-pw-api-${suffix}`;
const pgHost = "pg.logbook-check.test";
// Each mode has its own control and data database. The password mode uses the default names of a deployment.
const controlDatabase = "agent_logbook_control_mi";
const database = "agent_logbook_data_mi";
const owner = "lbcheck_owner";
const runtimeRole = "lbcheck_runtime";
const migrationRole = "lbcheck_migration";
const pwControlDatabase = "agent_logbook_control";
const pwDatabase = "agent_logbook_data";
const pwOwner = "lbpw_owner";
const pwRuntimeRole = "lbpw_runtime";
const pwMigrationRole = "lbpw_migration";
const passwords: Record<string, string> = {
	postgres: "check-only-super",
	[runtimeRole]: "check-only-runtime",
	[migrationRole]: "check-only-migration",
	[pwRuntimeRole]: "check-only-pw-runtime",
	[pwMigrationRole]: "check-only-pw-migration",
};
const clients = { setup: "cccccccc-0000-4000-8000-000000000001", runtime: "aaaaaaaa-0000-4000-8000-000000000001", migration: "bbbbbbbb-0000-4000-8000-000000000001" };
const tenantId = "11111111-1111-4111-8111-111111111111";
const oidcIssuer = "https://auth.example.test";
const oidcAudience = "logbook-api";
const oidcClientId = "logbook-web";
const oidcScopes = "openid profile email";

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
	docker("rm", "--force", pwApiName);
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

	const missing = docker("run", "--rm", "--platform", platform, ...extraEnv, image);
	check("missing settings stop the image with exit code 2", missing.code === 2, `exit ${missing.code}\n${missing.err}`);
	check("the missing-settings message names the setting", missing.err.includes("Invalid production configuration: DATABASE_URL"), missing.err);

	const secret = "must-not-appear-in-output";
	const oidcSettings = [
		"-e", `DATABASE_MANAGED_IDENTITY_CLIENT_ID=${clients.runtime}`,
		"-e", `OIDC_ISSUER=${oidcIssuer}`,
		"-e", `OIDC_AUDIENCE=${oidcAudience}`,
		"-e", `OIDC_CLIENT_ID=${oidcClientId}`,
		"-e", `OIDC_SCOPES=${oidcScopes}`,
	];
	const wrong = docker(
		"run", "--rm", "--platform", platform,
		"-e", `DATABASE_URL=postgres://user:${secret}@db.example/agent_logbook_data?sslmode=verify-full`,
		...oidcSettings,
		...extraEnv,
		image);
	check("a setting with a password stops the image with exit code 2", wrong.code === 2 && wrong.err.includes("DATABASE_URL"), `exit ${wrong.code}\n${wrong.err}`);
	check("the output has no setting value", !wrong.out.includes(secret) && !wrong.err.includes(secret));

	const noControl = docker(
		"run", "--rm", "--platform", platform,
		"-e", "DATABASE_URL=postgres://user@db.example/agent_logbook_data?sslmode=verify-full",
		...oidcSettings,
		...extraEnv,
		image);
	check("a missing control database URL stops the image with exit code 2 and names it",
		noControl.code === 2 && noControl.err.includes("Invalid production configuration: CONTROL_DATABASE_URL"), `exit ${noControl.code}\n${noControl.err}`);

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
		`CREATE DATABASE ${controlDatabase}`,
		`CREATE DATABASE ${database}`,
		`CREATE ROLE ${runtimeRole} LOGIN PASSWORD '${passwords[runtimeRole]}'`,
		`CREATE ROLE ${migrationRole} LOGIN PASSWORD '${passwords[migrationRole]}'`,
	]) {
		const result = psql(sql);
		if (result.code !== 0) throw new Error(`PostgreSQL setup failed: ${result.err}`);
	}
	check("PostgreSQL serves TLS", psql("show ssl").out.trim() === "on");

	// The checks of one control database and one data database after the setup.
	const value = (sql: string, db = "postgres") => psql(sql, db).out.trim();
	const checkDatabases = (mode: string, control: string, data: string, ownerName: string, runtime: string) => {
		check(`${mode} setup created the control schema in the control database only`,
			value("select count(*) > 0 from control_schema_migrations", control) === "t"
				&& value("select to_regclass('public.control_tenants') is not null and to_regclass('public.schema_migrations') is null", control) === "t");
		check(`${mode} setup created the data schema in the data database only`,
			value("select count(*) > 0 from schema_migrations", data) === "t"
				&& value("select to_regclass('public.control_tenants') is null and to_regclass('public.control_schema_migrations') is null", data) === "t");
		for (const db of [control, data]) {
			check(`${mode} tables of ${db} belong to the owner role`,
				value(`select count(*) from pg_tables where schemaname = 'public' and tableowner <> '${ownerName}'`, db) === "0");
			check(`${mode} ${db} gives the right to connect to the runtime role and not to every role`,
				value(`select has_database_privilege('${runtime}', '${db}', 'CONNECT') and not has_database_privilege('public', '${db}', 'CONNECT')`) === "t");
		}
		check(`${mode} runtime role has no special right`,
			value(`select not (rolsuper or rolcreaterole or rolcreatedb or rolbypassrls) from pg_roles where rolname = '${runtime}'`) === "t");
	};
	// The ready probe asks both databases, so the pools of the API hold a session on each one.
	const sessionDatabases = (runtime: string) => value(`select string_agg(distinct datname, ',' order by datname) from pg_stat_activity where usename = '${runtime}'`);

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
		"-e", `CONTROL_DATABASE_URL=postgres://${runtimeRole}@${pgHost}:5432/${controlDatabase}?sslmode=verify-full`,
		"-e", `DATABASE_URL=postgres://${runtimeRole}@${pgHost}:5432/${database}?sslmode=verify-full`,
		"-e", `DATABASE_MANAGED_IDENTITY_CLIENT_ID=${clients.runtime}`,
		"-e", `OIDC_ISSUER=${oidcIssuer}`, "-e", `OIDC_AUDIENCE=${oidcAudience}`, "-e", `OIDC_CLIENT_ID=${oidcClientId}`, "-e", `OIDC_SCOPES=${oidcScopes}`,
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

	const tables = value("select count(*) from pg_tables where schemaname = 'public'", database);
	check("the setup created the schema", Number(tables) > 0, `tables ${tables}`);
	checkDatabases("managed-identity", controlDatabase, database, owner, runtimeRole);
	const miSessions = sessionDatabases(runtimeRole);
	check("the API is connected to the control database and the data database", miSessions === `${controlDatabase},${database}`, miSessions);
	const sqlLiteral = (value: string) => `'${value.replace(/'/g, "''")}'`;
	const miBundles = psql("select version from instruction_bundles order by version", database);
	const miVersions = miBundles.out.trim().split("\n").filter(Boolean);
	check("the setup installed the instruction bundle", miBundles.code === 0 && miVersions.length > 0, miBundles.err || miBundles.out);
	if (expectedVersion) {
		check(`managed-identity instruction_bundles records expected version ${expectedVersion}`,
			miVersions.length === 1 && miVersions[0] === expectedVersion,
			miVersions.join(", "));
	}
	const miDefaults = miVersions.length > 0
		? psql(`select count(*) from instruction_defaults where version = ${sqlLiteral(miVersions[0])}`, database)
		: { code: 1, out: "0", err: "no instruction bundle installed" };
	check("the setup installed instruction_defaults rows for the release version",
		miDefaults.code === 0 && Number(miDefaults.out.trim()) > 0,
		miDefaults.err || miDefaults.out);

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

	// 7. Self-hosted PostgreSQL password mode: --setup-only on the two databases, followed by runtime-only startup without DATABASE_SETUP_CONFIG.
	for (const db of [pwControlDatabase, pwDatabase]) {
		const created = psql(`CREATE DATABASE ${db}`);
		if (created.code !== 0) throw new Error(`PostgreSQL password-mode database setup failed: ${created.err}`);
	}

	const pwRuntimeSettings = [
		"-e", `CONTROL_DATABASE_URL=postgres://${pwRuntimeRole}@${pgHost}:5432/${pwControlDatabase}?sslmode=require`,
		"-e", `DATABASE_URL=postgres://${pwRuntimeRole}@${pgHost}:5432/${pwDatabase}?sslmode=require`,
		"-e", `DATABASE_PASSWORD=${passwords[pwRuntimeRole]}`,
		"-e", `OIDC_ISSUER=${oidcIssuer}`, "-e", `OIDC_AUDIENCE=${oidcAudience}`, "-e", `OIDC_CLIENT_ID=${oidcClientId}`, "-e", `OIDC_SCOPES=${oidcScopes}`,
	];
	const pwSetupConfig = JSON.stringify({
		database_url: `postgres://${pgHost}:5432/${pwDatabase}?sslmode=require`,
		owner_role: pwOwner,
		identities: {
			setup: { role: "postgres" },
			runtime: { role: pwRuntimeRole },
			migration: { role: pwMigrationRole },
		},
	});
	const runPwSetup = (targetImage: string) => docker(
		"run", "--rm", "--platform", platform, "--network", network,
		...pwRuntimeSettings,
		"-e", `DATABASE_SETUP_PASSWORD=${passwords.postgres}`,
		"-e", `DATABASE_MIGRATION_PASSWORD=${passwords[pwMigrationRole]}`,
		"-e", `DATABASE_SETUP_CONFIG=${pwSetupConfig}`,
		...extraEnv,
		targetImage, "--setup-only");

	const pwSetup = runPwSetup(image);
	check("password-mode --setup-only exits with code 0", pwSetup.code === 0, `exit ${pwSetup.code}\n${pwSetup.out}${pwSetup.err}`);
	check("password-mode --setup-only completes without starting an HTTP listener",
		pwSetup.out.includes("Database setup completed.") && !pwSetup.out.includes("listening on"),
		pwSetup.out + pwSetup.err);
	check("password-mode --setup-only output contains no passwords",
		![passwords.postgres, passwords[pwRuntimeRole], passwords[pwMigrationRole]].some((pw) => pwSetup.out.includes(pw) || pwSetup.err.includes(pw)));

	const pwTables = value("select count(*) from pg_tables where schemaname = 'public'", pwDatabase);
	check("password-mode --setup-only created the schema", Number(pwTables) > 0, `tables ${pwTables}`);
	checkDatabases("password-mode", pwControlDatabase, pwDatabase, pwOwner, pwRuntimeRole);
	const v1Bundles = psql("select version from instruction_bundles order by version", pwDatabase);
	const v1Versions = v1Bundles.out.trim().split("\n").filter(Boolean);
	const v1Version = v1Versions[0] ?? "";
	check("password-mode --setup-only installed the instruction bundle", v1Bundles.code === 0 && v1Version.length > 0, v1Bundles.err || `version=${v1Version}`);
	if (expectedVersion) {
		check(`password-mode instruction_bundles records expected version ${expectedVersion}`,
			v1Versions.length === 1 && v1Version === expectedVersion,
			v1Versions.join(", "));
	}
	const v1Defaults = v1Version
		? psql(`select count(*) from instruction_defaults where version = ${sqlLiteral(v1Version)}`, pwDatabase)
		: { code: 1, out: "0", err: "no instruction bundle installed" };
	check("password-mode --setup-only installed instruction_defaults rows for v1",
		v1Defaults.code === 0 && Number(v1Defaults.out.trim()) > 0,
		v1Defaults.err || v1Defaults.out);

	// Start runtime-only without DATABASE_SETUP_CONFIG or setup/migration passwords.
	dockerOk(
		"create", "--name", pwApiName, "--platform", platform, "--network", network, "-p", "127.0.0.1::8080",
		...pwRuntimeSettings,
		...extraEnv,
		image);
	dockerOk("start", pwApiName);

	const pwMapped = () => /:(\d+)\s*$/m.exec(docker("port", pwApiName, "8080/tcp").out)?.[1];
	let pwPort: string | undefined;
	let pwReady = false;
	for (let attempt = 0; attempt < 120 && !pwReady; attempt++) {
		if (docker("inspect", "--format", "{{.State.Running}}", pwApiName).out.trim() !== "true") break;
		pwPort ??= pwMapped();
		if (pwPort) pwReady = await fetch(`http://127.0.0.1:${pwPort}/health/ready`).then((r) => r.status === 200, () => false);
		if (!pwReady) await sleep(1000);
	}
	const pwLogs = docker("logs", pwApiName);
	check("password-mode runtime-only start (without DATABASE_SETUP_CONFIG) answers 200 on /health/ready", pwReady, pwLogs.out + pwLogs.err);
	if (pwReady && pwPort) {
		const pwBase = `http://127.0.0.1:${pwPort}`;
		check("password-mode runtime-only /health/live answers 200", (await fetch(`${pwBase}/health/live`)).status === 200);
		const pwSessions = sessionDatabases(pwRuntimeRole);
		check("password-mode runtime-only start is connected to the control database and the data database",
			pwSessions === `${pwControlDatabase},${pwDatabase}`, pwSessions);
	}
	const pwStop = docker("stop", "--time", "20", pwApiName);
	const pwExit = docker("inspect", "--format", "{{.State.ExitCode}}", pwApiName).out.trim();
	check("SIGTERM stops the runtime-only start with exit code 0", pwStop.code === 0 && pwExit === "0", `exit ${pwExit}`);

	// 8. Second image version imports updated instruction defaults without immutable-bundle failure.
	if (secondImage) {
		const secondInspected = JSON.parse(dockerOk("image", "inspect", secondImage))[0];
		check("the second image is linux/amd64", secondInspected.Os === "linux" && secondInspected.Architecture === "amd64", `${secondInspected.Os}/${secondInspected.Architecture}`);
		// Simulate that the first release had older instruction content so the same version fails as immutable.
		const mutate = psql(`UPDATE instruction_bundles SET content_hash = '${"0".repeat(64)}' WHERE version = ${sqlLiteral(v1Version)}`, pwDatabase);
		if (mutate.code !== 0) throw new Error(`Failed to simulate prior bundle hash: ${mutate.err}`);

		const v1MutatedSetup = runPwSetup(image);
		const v1MutatedOutput = v1MutatedSetup.out + v1MutatedSetup.err;
		check("re-running v1 --setup-only after bundle mutation fails with immutable-bundle error",
			v1MutatedSetup.code !== 0
				&& (v1MutatedOutput.includes("Instruction bundle is immutable")
					|| v1MutatedOutput.includes("Database setup failed at stage 'instruction defaults': InvalidOperationException")),
			`exit ${v1MutatedSetup.code}\n${v1MutatedOutput}`);

		const v2Setup = runPwSetup(secondImage);
		check("second image version --setup-only imports updated instruction defaults without immutable-bundle failure",
			v2Setup.code === 0 && v2Setup.out.includes("Database setup completed."),
			`exit ${v2Setup.code}\n${v2Setup.out}${v2Setup.err}`);
		const versions = psql("select version from instruction_bundles order by version", pwDatabase).out.trim().split("\n").filter(Boolean);
		const v2Version = versions.find((v) => v !== v1Version) ?? "";
		check("instruction_bundles contains both distinct release versions",
			versions.length === 2 && versions.includes(v1Version) && v2Version.length > 0,
			versions.join(", "));
		if (secondExpectedVersion) {
			check(`instruction_bundles records expected second version ${secondExpectedVersion}`,
				v2Version === secondExpectedVersion,
				versions.join(", "));
		}
		const v1DefaultsAfterUpgrade = psql(`select count(*) from instruction_defaults where version = ${sqlLiteral(v1Version)}`, pwDatabase);
		check("instruction_defaults retains rows for v1 after upgrade",
			v1DefaultsAfterUpgrade.code === 0 && Number(v1DefaultsAfterUpgrade.out.trim()) > 0,
			v1DefaultsAfterUpgrade.err || v1DefaultsAfterUpgrade.out);
		const v2Defaults = v2Version
			? psql(`select count(*) from instruction_defaults where version = ${sqlLiteral(v2Version)}`, pwDatabase)
			: { code: 1, out: "0", err: "missing v2 version" };
		check("instruction_defaults contains rows for v2",
			v2Defaults.code === 0 && Number(v2Defaults.out.trim()) > 0,
			v2Defaults.err || v2Defaults.out);
	} else {
		// Single-image mode (e.g. CI): simulate a prior release with a different content hash and verify this image imports its own release alongside it.
		const priorVersion = v1Version === "0.0.0-prior" ? "0.0.0-prior-prev" : "0.0.0-prior";
		const reset = psql(
			`DELETE FROM instruction_defaults; DELETE FROM instruction_bundles; INSERT INTO instruction_bundles (version, content_hash) VALUES (${sqlLiteral(priorVersion)}, '${"0".repeat(64)}');`,
			pwDatabase);
		if (reset.code !== 0) throw new Error(`Failed to seed prior instruction bundle: ${reset.err}`);

		const upgradeSetup = runPwSetup(image);
		check("image --setup-only imports its release version alongside a prior release without immutable-bundle failure",
			upgradeSetup.code === 0 && upgradeSetup.out.includes("Database setup completed."),
			`exit ${upgradeSetup.code}\n${upgradeSetup.out}${upgradeSetup.err}`);
		const versions = psql("select version from instruction_bundles order by version", pwDatabase).out.trim().split("\n").filter(Boolean);
		check("instruction_bundles contains both the prior release and this image release",
			versions.length === 2 && versions.includes(priorVersion) && versions.includes(v1Version),
			versions.join(", "));
		const upgradeDefaults = psql(`select count(*) from instruction_defaults where version = ${sqlLiteral(v1Version)}`, pwDatabase);
		check("instruction_defaults contains rows for the imported release version",
			upgradeDefaults.code === 0 && Number(upgradeDefaults.out.trim()) > 0,
			upgradeDefaults.err || upgradeDefaults.out);
	}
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
