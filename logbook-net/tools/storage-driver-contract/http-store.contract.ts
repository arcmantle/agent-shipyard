// Runs the shared TypeScript storage-driver contract through the TypeScript HttpStore against a running .NET API host.
// `run.ts` starts it and selects the tests of the ported slices; nothing else in the contract applies to the .NET API yet.
import { createHash, randomUUID } from "node:crypto";
import { expect } from "vitest";
import { HttpStore } from "../../../logbook/packages/core/dist/index.js";
import { runStorageDriverContractSuite } from "../../../logbook/packages/core/dist/features/storage-driver/storage-driver-contract.js";

const baseUrl = process.env.AGENT_LOGBOOK_API_URL;
if (!baseUrl) throw new Error("AGENT_LOGBOOK_API_URL must name the .NET API host. Start it with run.ts.");

// The Local API host has one tenant, where the TypeScript contract run gives each store a tenant of its own. A store without an identity
// therefore works unscoped in the tenant, as it does there. A project identity that the contract names (openStoreForProject) is kept, so two
// stores of one test share the project. A suffix of the test name keeps one test from another, where the contract gives each its own tenant:
// getProjectDiscovery returns only the projects of the current test, under the names that the contract gave them. The comment tests expect the
// project title in an error message, so their project keeps its name. They only read the issues that they create, so a project that an earlier
// run left is harmless. An identity that is already a project id or reference selects that project, and is not renamed.
const runId = randomUUID();
const testSuffix = () => `-${createHash("sha1").update(`${runId}\n${expect.getState().currentTestName ?? ""}`).digest("hex").slice(0, 10)}`;
const isProjectSelector = (identity: string) =>
	/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(identity) || /^PROJ_[0-9A-Z]{20,}$/.test(identity);
// The TypeScript HttpStore is the release before the rename and sends `x-agent-issues-*` headers; the .NET host reads the renamed `x-agent-logbook-*` ones.
const renameHeaders: typeof fetch = (input, init) => {
	const headers = new Headers(init?.headers);
	for (const [name, value] of [...headers]) {
		if (name.startsWith("x-agent-issues-")) {
			headers.delete(name);
			headers.set(name.replace("x-agent-issues-", "x-agent-logbook-"), value);
		}
	}
	return fetch(input, { ...init, headers });
};
const open = (projectIdentity?: string) => new HttpStore({ baseUrl, tenantId: "local", bearerToken: "contract", projectIdentity, fetchImpl: renameHeaders });

// A context test needs a glossary of its own. Without a project identity every store shares the one shared glossary of the tenant, so a test of
// the context groups opens its store in a project of its own, as the TypeScript contract run gives each store a tenant of its own.
const isContextTest = () => /storage-driver seam: context (lifecycle|revision history) /.test(expect.getState().currentTestName ?? "");

// Discovery lists the projects of the whole tenant, so it is cut down to the projects of the current test.
const withTestProjects = <T extends { getProjectDiscovery: () => Promise<any> }>(store: T, suffix: string): T =>
	new Proxy(store, {
		get(target, property, receiver) {
			if (property !== "getProjectDiscovery") {
				const value = Reflect.get(target, property, target);
				return typeof value === "function" ? value.bind(target) : value;
			}
			return async (...args: unknown[]) => {
				const discovery = await (target.getProjectDiscovery as (...a: unknown[]) => Promise<any>).apply(target, args);
				if (discovery.kind !== "available") return discovery;
				const projects = discovery.projects
					.filter((entry: any) => entry.project.title.endsWith(suffix))
					.map((entry: any) => ({ ...entry, project: { ...entry.project, title: entry.project.title.slice(0, -suffix.length) } }));
				return { ...discovery, projects };
			};
		}
	});

runStorageDriverContractSuite({
	label: "HttpStore over the .NET API host",
	openStore: () => (isContextTest() ? open(`context-${randomUUID().slice(0, 12)}`) : open()),
	openStoreForProject: (projectIdentity: string) => {
		if (projectIdentity.startsWith("comment-project-") || isProjectSelector(projectIdentity)) return open(projectIdentity);
		const suffix = testSuffix();
		return withTestProjects(open(`${projectIdentity}${suffix}`), suffix);
	}
});
