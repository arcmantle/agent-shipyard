import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { createServer, type Server, type ServerResponse } from "node:http";
import { tmpdir } from "node:os";
import path from "node:path";
import { CLI_FIXTURE_RELEASE, loadInstructionFixtures } from "./instruction-fixtures.ts";
import { legacyInstallDefaultsCommand, legacyStoreMcpCommand } from "./legacy-mcp.ts";
import type { CliTarget, RpcTarget } from "./recorder.ts";

/** The TypeScript checkout with built packages. `AGENT_LOGBOOK_TS_ROOT` points to another checkout (for example a worktree without a build). */
export function legacyRoot(netRoot: string): string {
	return path.resolve(process.env.AGENT_LOGBOOK_TS_ROOT ?? path.join(netRoot, "../logbook"));
}

/** The built TypeScript CLI. It needs neither PostgreSQL nor an API host: a case that opens a store uses a local store in its isolated home. */
export function legacyCli(logbookRoot: string): CliTarget {
	// The recorded process runs with an isolated HOME, so a version-manager shim for `node` would not work: use the real binary.
	const nodeBinary = Bun.spawnSync(["node", "-p", "process.execPath"]).stdout.toString().trim();
	if (!nodeBinary) throw new Error("cannot resolve the node binary");
	// The MCP cases that need a store run the tool code of the checkout through a bundle of legacy-mcp.ts, not the release server with its background daemon.
	let storeMcpCommand: string[] | undefined;
	const command = [nodeBinary, path.join(logbookRoot, "packages/cli/dist/cli.js")];
	let release: Promise<string> | undefined;
	let installCommand: string[] | undefined;
	return {
		command,
		// The instruction cases read the fixture release. The built CLI asks for its own release, which has a build hash and no defaults in a store that no
		// daemon filled, so the recorder installs the fixture items into the SQLite store of the case under that name.
		async instructionRelease(workspace, env) {
			release ??= readLegacyRelease(command, workspace, env);
			const name = await release;
			installCommand ??= legacyInstallDefaultsCommand(logbookRoot, nodeBinary);
			const installed = Bun.spawnSync([...installCommand, name], { cwd: workspace, env });
			if (installed.exitCode !== 0) throw new Error(`cannot install the instruction defaults: ${installed.stderr.toString().trim()}`);
			return { releaseNames: [name] };
		},
		// The bundle takes a few seconds to build, so it is built when the first case that needs a store asks for it.
		get storeMcpCommand() {
			return (storeMcpCommand ??= legacyStoreMcpCommand(logbookRoot, nodeBinary));
		}
	};
}

/** The release name that the built TypeScript CLI asks for: a command that needs instruction defaults names it when the store has none. */
async function readLegacyRelease(command: string[], workspace: string, env: Record<string, string>): Promise<string> {
	const probe = Bun.spawnSync([...command, "instruction", "list"], { cwd: workspace, env });
	const found = /Instruction defaults unavailable for release: (\S+)/.exec(`${probe.stderr}${probe.stdout}`);
	if (!found) throw new Error(`cannot read the instruction release of the TypeScript CLI: ${probe.stderr.toString().trim()}`);
	return found[1];
}

export type Legacy = { cli: CliTarget; rpc: RpcTarget; close(): Promise<void> };

const ADMIN_URL = process.env.AGENT_ISSUES_TEST_PG_URL ?? "postgres://agent_issues:agent_issues_dev_only@127.0.0.1:5433/agent_issues";
const APP_URL = process.env.AGENT_ISSUES_TEST_PG_APP_URL ?? "postgres://agent_issues_app:agent_issues_app_dev_only@127.0.0.1:5433/agent_issues";

/** Starts the TypeScript implementation: an API host on a free port over real PostgreSQL, and the built CLI. */
export async function startLegacy(logbookRoot: string): Promise<Legacy> {
	const api = await import(path.join(logbookRoot, "packages/api-pg/dist/index.js"));
	const cleanup = await import(path.join(logbookRoot, "packages/api-pg/dist/db/test-tenant-cleanup.js"));
	const core = await import(path.join(logbookRoot, "packages/core/dist/index.js"));
	const siteRoutes = await import(path.join(logbookRoot, "packages/core/dist/site/site-routes.js"));
	const confirmations = await import(path.join(logbookRoot, "packages/core/dist/site/confirmation-tokens.js"));
	const adminPool = api.createPgPool({ connectionString: ADMIN_URL });
	const appPool = api.createPgPool({ connectionString: APP_URL });
	let server: { server: { close(): void; address(): unknown; once(event: string, listener: () => void): void } } | undefined;
	let site: Server | undefined;
	let siteFiles: string | undefined;
	try {
		await api.migratePgDatabase(adminPool);
		// The instruction defaults that the instruction cases read (contract/instruction-fixtures). The release tables hold no tenant data, so the cleanup keeps them.
		for (const bundle of loadInstructionFixtures()) await api.installInstructionBundle(adminPool, bundle);
		const authProvider = new api.LocalAuthProvider({ secret: "parity-recorder-only-secret" });
		server = api.createApiServer({
			authMetadata: { provider: "entra", tenantId: "tenant-a", clientId: "client-a" },
			authProvider,
			pool: appPool,
			port: 0
		});
		await new Promise<void>((resolve) => server!.server.once("listening", resolve));
		const apiUrl = `http://127.0.0.1:${(server.server.address() as { port: number }).port}`;
		// The website routes of the release (site-routes.ts) over an HttpStore of the API host, as the cloud site reads. A site request names the tenant
		// and the login of its case in headers, because the host serves every case in turn.
		// One set of open `/events` streams for every request, and a broadcast on a mutation, as the hosted site does for its streams. The entry page is a file of a
		// folder of its own: the real site bundle differs by design from the copied site, so a case observes only the headers of a served file.
		const clients = new Set<ServerResponse>();
		siteFiles = mkdtempSync(path.join(tmpdir(), "logbook-site-files-"));
		writeFileSync(path.join(siteFiles, "index.html"), "<!doctype html><title>parity</title>");
		const entryPage = path.join(siteFiles, "index.html");
		// One token store for every request, as the hosted site has: a token that a request issues is consumed by a later request.
		const confirmationTokens = new confirmations.ConfirmationTokenStore(Date.now);
		site = createServer((request, response) => {
			const tenant = String(request.headers["x-parity-tenant"] ?? "");
			const bearer = String(request.headers.authorization ?? "").replace(/^Bearer /, "");
			void siteRoutes.handleSiteRequest(request, response, {
				defaultTenant: tenant,
				clients,
				onMutation: (event: unknown) => {
					for (const client of clients) client.write(`data: ${JSON.stringify(event)}\n\n`);
				},
				confirmationTokens,
				instructionVersion: () => CLI_FIXTURE_RELEASE,
				resolveAsset: (pathname: string) => pathname === "/" || pathname === "/index.html" ? { path: entryPage, contentType: "text/html; charset=utf-8" } : undefined,
				openStore: async (scope: { projectIdentity?: string }) => ({
					store: new core.HttpStore({ baseUrl: apiUrl, bearerToken: bearer, tenantId: tenant, projectIdentity: scope.projectIdentity }),
					dbPath: "",
					owner: { type: "cloud", tenantId: tenant, userId: "parity-user" },
					backend: "cloud"
				})
			}).catch((error: unknown) => {
				response.writeHead(500, { "Content-Type": "text/plain" });
				response.end(error instanceof Error ? error.message : "site route failed");
			});
		});
		await new Promise<void>((resolve) => site!.listen(0, "127.0.0.1", resolve));
		return {
			cli: legacyCli(logbookRoot),
			rpc: {
				url: apiUrl,
				siteUrl: `http://127.0.0.1:${(site.address() as { port: number }).port}`,
				issueToken: (tenantId: string) => authProvider.issueToken({ userId: "parity-user", tenantId }) as Promise<string>,
				newTenantId: () => cleanup.createTestTenantId() as string,
				projectIdentityHeader: "x-agent-issues-project-identity",
				actorSubject: "parity-user"
			},
			async close() {
				site?.close();
				if (siteFiles) rmSync(siteFiles, { recursive: true, force: true });
				server?.server.close();
				await cleanup.cleanupTestTenants(adminPool);
				await adminPool.end();
				await appPool.end();
			}
		};
	} catch (error) {
		site?.close();
		if (siteFiles) rmSync(siteFiles, { recursive: true, force: true });
		server?.server.close();
		await adminPool.end();
		await appPool.end();
		throw error;
	}
}
