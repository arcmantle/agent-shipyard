// Checks the production database contract of the isolated agent_logbook database on a real PostgreSQL server.
//
//   AGENT_LOGBOOK_ROLE_CHECK_PG_URL=postgres://postgres:<password>@127.0.0.1:5483/postgres bun logbook-net/tests/verify-database-roles.ts
//
// Use a throwaway server. The script creates and then drops the roles agent_logbook_owner, agent_logbook_runtime
// and agent_logbook_migration and two databases. It fails at once if one of these names exists already.
// It does the same grants as the API database setup, with a small tenant table instead of the full schema.
// The .NET tests in AgentLogbook.Storage.Postgres.Tests check the same boundaries against the full schema.
import { SQL } from "bun";
import { readFileSync } from "node:fs";

const adminUrl = process.env.AGENT_LOGBOOK_ROLE_CHECK_PG_URL;
if (!adminUrl) throw new Error("Set AGENT_LOGBOOK_ROLE_CHECK_PG_URL to a throwaway PostgreSQL superuser URL.");

const database = "agent_logbook";
const otherDatabase = "logbook";
const owner = "agent_logbook_owner";
const runtime = "agent_logbook_runtime";
const migration = "agent_logbook_migration";
const password = "role-check-only";

// The Terraform module must declare the same names as this check.
const terraform = readFileSync(new URL("../../logbook/infra/terraform/modules/logbook-backend/main.tf", import.meta.url), "utf8");
for (const name of [database, owner, runtime, migration]) {
	if (!new RegExp(`=\\s*"${name}"`).test(terraform)) throw new Error(`The Terraform module does not declare ${name}.`);
}

const failures: string[] = [];
const check = (name: string, ok: boolean) => { if (!ok) failures.push(name); console.log(`${ok ? "ok  " : "FAIL"} ${name}`); };

function connect(db: string, user?: string): SQL {
	const url = new URL(adminUrl!);
	url.pathname = `/${db}`;
	if (user) { url.username = user; url.password = password; }
	return new SQL({ url: url.href, max: 1, connectionTimeout: 5 });
}

/** The SQLSTATE of the first failure, or "ok" when the statement succeeds. */
async function stateOf(sql: SQL, statement: string): Promise<string> {
	try {
		await sql.unsafe(statement);
		return "ok";
	} catch (error) {
		return String((error as { errno?: string; code?: string }).errno ?? (error as { code?: string }).code);
	}
}

async function tenantRows(sql: SQL, tenant: string | null): Promise<string[]> {
	return await sql.begin(async (tx) => {
		if (tenant !== null) await tx.unsafe(`SELECT set_config('app.tenant_id', '${tenant}', true)`);
		return (await tx.unsafe("SELECT tenant_id FROM notes ORDER BY tenant_id")).map((row: { tenant_id: string }) => row.tenant_id);
	});
}

const admin = connect("postgres");
const attributes = "NOINHERIT NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS";

async function cleanup(): Promise<void> {
	for (const db of [database, otherDatabase]) await admin.unsafe(`DROP DATABASE IF EXISTS ${db} WITH (FORCE)`).catch((error) => console.error("Cleanup failed:", error));
	for (const role of [migration, runtime, owner]) await admin.unsafe(`DROP ROLE IF EXISTS ${role}`).catch((error) => console.error("Cleanup failed:", error));
}

// Stop before any change when a contract name exists, so cleanup never drops real data.
const existingRoles = await admin`SELECT rolname FROM pg_roles WHERE rolname IN ${admin([owner, runtime, migration])}`;
const existingDatabases = await admin`SELECT datname FROM pg_database WHERE datname IN ${admin([database, otherDatabase])}`;
if (existingRoles.length || existingDatabases.length) {
	await admin.close();
	throw new Error("A contract role or database exists already. Use a throwaway server.");
}

try {
	await admin.unsafe(`CREATE ROLE ${owner} NOLOGIN ${attributes}`);
	await admin.unsafe(`CREATE ROLE ${runtime} LOGIN ${attributes} PASSWORD '${password}'`);
	await admin.unsafe(`CREATE ROLE ${migration} LOGIN ${attributes} PASSWORD '${password}'`);
	await admin.unsafe(`GRANT ${owner} TO ${migration} WITH ADMIN FALSE, INHERIT FALSE, SET TRUE`);
	for (const db of [database, otherDatabase]) {
		await admin.unsafe(`CREATE DATABASE ${db}`);
		await admin.unsafe(`REVOKE ALL ON DATABASE ${db} FROM PUBLIC`);
	}
	await admin.unsafe(`GRANT CONNECT ON DATABASE ${database} TO ${runtime}, ${migration}`);

	// The setup steps of the API: the owner takes the public schema, then creates and grants the tables.
	const setup = connect(database);
	await setup.unsafe(`ALTER SCHEMA public OWNER TO ${owner}`);
	await setup.unsafe("REVOKE CREATE ON SCHEMA public FROM PUBLIC");
	await setup.begin(async (tx) => {
		await tx.unsafe(`SET LOCAL ROLE ${owner}`);
		await tx.unsafe(`GRANT USAGE ON SCHEMA public TO ${runtime}`);
		await tx.unsafe("CREATE TABLE notes (tenant_id text NOT NULL, body text NOT NULL)");
		await tx.unsafe("ALTER TABLE notes ENABLE ROW LEVEL SECURITY");
		await tx.unsafe("ALTER TABLE notes FORCE ROW LEVEL SECURITY");
		await tx.unsafe("CREATE POLICY tenant ON notes USING (tenant_id = current_setting('app.tenant_id', true)) WITH CHECK (tenant_id = current_setting('app.tenant_id', true))");
		await tx.unsafe(`GRANT SELECT, INSERT, UPDATE, DELETE ON notes TO ${runtime}`);
		await tx.unsafe("CREATE TABLE defaults (id int NOT NULL)");
		await tx.unsafe(`GRANT SELECT ON defaults TO ${runtime}`);
	});
	await setup.close();

	// Owner: it cannot sign in.
	check("the owner role cannot log in", await stateOf(connect(database, owner), "SELECT 1") !== "ok");

	// Runtime: it connects to agent_logbook only, reads and writes only its tenant, and cannot change the schema or roles.
	const run = connect(database, runtime);
	check("the runtime role connects to agent_logbook", await stateOf(run, "SELECT 1") === "ok");
	check("the runtime role cannot connect to the old logbook database", await stateOf(connect(otherDatabase, runtime), "SELECT 1") === "42501");
	for (const statement of [
		"CREATE TABLE forbidden (id int)",
		"ALTER TABLE notes DISABLE ROW LEVEL SECURITY",
		`SET ROLE ${owner}`,
		`SET ROLE ${migration}`,
		"CREATE ROLE agent_logbook_forbidden_check",
		"INSERT INTO defaults VALUES (1)",
		"TRUNCATE notes",
		"UPDATE defaults SET id = 2",
		"DELETE FROM defaults",
	]) {
		check(`the runtime role is denied: ${statement}`, await stateOf(run, statement) === "42501");
	}
	for (const tenant of ["tenant-a", "tenant-b"]) {
		await run.begin(async (tx) => {
			await tx.unsafe(`SELECT set_config('app.tenant_id', '${tenant}', true)`);
			await tx.unsafe(`INSERT INTO notes VALUES ('${tenant}', 'x')`);
		});
	}
	check("the runtime role sees only the rows of its tenant", JSON.stringify(await tenantRows(run, "tenant-a")) === '["tenant-a"]');
	check("the runtime role sees no rows without a tenant", (await tenantRows(run, null)).length === 0);
	check("the runtime role cannot write another tenant", await run.begin(async (tx) => {
		await tx.unsafe("SELECT set_config('app.tenant_id', 'tenant-a', true)");
		try { await tx.unsafe("INSERT INTO notes VALUES ('tenant-b', 'x')"); return false; } catch (error) { return (error as { errno?: string }).errno === "42501"; }
	}));
	await run.close();

	// Migration: it can act as the owner, and has no data access of its own.
	const migrate = connect(database, migration);
	check("the migration role connects to agent_logbook", await stateOf(migrate, "SELECT 1") === "ok");
	check("the migration role cannot connect to the old logbook database", await stateOf(connect(otherDatabase, migration), "SELECT 1") === "42501");
	check("the migration role has no data access of its own", await stateOf(migrate, "SELECT count(*) FROM notes") === "42501");
	check("the migration role can act as the owner", await migrate.begin(async (tx) => {
		await tx.unsafe(`SET LOCAL ROLE ${owner}`);
		await tx.unsafe("CREATE TABLE migrated (id int)");
		return (await tx.unsafe("SELECT tableowner FROM pg_tables WHERE tablename = 'migrated'"))[0].tableowner === owner;
	}));
	check("the migration role cannot create roles", await stateOf(migrate, "CREATE ROLE agent_logbook_forbidden_check") === "42501");
	await migrate.close();

	const attributeRows = await admin`SELECT rolname, rolcanlogin, rolinherit, rolsuper, rolcreaterole, rolcreatedb, rolreplication, rolbypassrls
		FROM pg_roles WHERE rolname IN ${admin([owner, runtime, migration])}`;
	check("the three roles have the restricted attributes", attributeRows.length === 3 && attributeRows.every((row: Record<string, unknown>) =>
		!row.rolinherit && !row.rolsuper && !row.rolcreaterole && !row.rolcreatedb && !row.rolreplication && !row.rolbypassrls && row.rolcanlogin === (row.rolname !== owner)));
} finally {
	await cleanup();
	await admin.close();
}

if (failures.length) {
	console.error(`${failures.length} check(s) failed.`);
	process.exit(1);
}
console.log("All database role checks passed.");
