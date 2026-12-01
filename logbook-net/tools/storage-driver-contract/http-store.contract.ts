// Runs the shared TypeScript storage-driver contract through the TypeScript HttpStore against a running .NET API host.
// `run.ts` starts it and selects the tests of the ported slices; nothing else in the contract applies to the .NET API yet.
import { randomUUID } from "node:crypto";
import { HttpStore } from "../../../logbook/packages/core/dist/index.js";
import { runStorageDriverContractSuite } from "../../../logbook/packages/core/dist/features/storage-driver/storage-driver-contract.js";

const baseUrl = process.env.AGENT_LOGBOOK_API_URL;
if (!baseUrl) throw new Error("AGENT_LOGBOOK_API_URL must name the .NET API host. Start it with run.ts.");

// The Local API host has one tenant, where the TypeScript contract run gives each store a tenant of its own. A store without an identity
// therefore works unscoped in the tenant, as it does there. A project identity that the contract names (openStoreForProject) is kept,
// so two stores of one test share the project; the run id keeps one run from another.
const runId = randomUUID().slice(0, 8);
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

runStorageDriverContractSuite({
	label: "HttpStore over the .NET API host",
	openStore: () => open(),
	openStoreForProject: (projectIdentity: string) => open(`${projectIdentity}-${runId}`)
});
