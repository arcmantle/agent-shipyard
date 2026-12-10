// Records the expected initiative export from the TypeScript implementation.
//   AGENT_LOGBOOK_TS_ROOT=<checkout with built packages> bun generate.ts
// It writes initiative-input.json (the input), initiative-report.md (the single-file report) and initiative-folder/ (the folder export), with a fixed clock.
import { mkdirSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import path from "node:path";

const root = process.env.AGENT_LOGBOOK_TS_ROOT ?? path.resolve(import.meta.dir, "../../../../../logbook");
const { renderInitiativeMarkdownExport } = await import(path.join(root, "packages/cli/src/export/export-markdown.ts"));
const { writeInitiativeDirectoryExport } = await import(path.join(root, "packages/cli/src/export/export-files.ts"));

const user = (n: number) => `00000000-0000-4000-8000-00000000000${n}`;
const entity = (id: string, kind: string, title: string, body: string, extra: Record<string, unknown> = {}, n = 1) => ({
	id, reference: id, shortReference: id.slice(0, 6), createdBy: user(1), updatedBy: user(2), kind, title, status: "todo", body, bodySource: "authored",
	category: null, priority: null, type: null, revision: 1, contentHash: "h", createdAt: `2026-01-0${n}T10:00:00.000Z`, updatedAt: `2026-01-0${n}T11:00:00.000Z`, ...extra
});
const initiative = entity("INIT_1", "initiative", "Export \"quoted\" \\ title é", "", { status: "in-progress" });
const prd = entity("PRD_1", "prd", "The PRD", "PRD body.\n", {}, 2);
const story = entity("US_1", "userStory", "The story", "", {}, 3);
const adr = entity("ADR_1", "adr", "The ADR", "ADR body.", { status: "accepted" }, 4);
const issue1 = entity("ISS_1", "issue", "First issue", "First body.\n\nSecond paragraph.\n", { category: "feature", priority: "high", type: "task" }, 5);
const issue2 = entity("ISS_2", "issue", "Second issue", "   \n", {}, 6);
const plan = entity("PLAN_1", "plan", "The plan", "", { status: "in-progress" }, 7);
const debt = entity("DEBT_1", "debt", "A debt", "Debt body.", {}, 8);
const comment = (id: string, issueId: string, body: string | null, extra: Record<string, unknown> = {}) => ({
	id, reference: `C_${id}`, shortReference: id, issueId, createdBy: user(1), updatedBy: user(3), body, referencedIssueIds: [], tombstone: false, revision: 1, contentHash: "c",
	createdAt: "2026-02-01T10:00:00.000Z", updatedAt: "2026-02-01T11:00:00.000Z", ...extra
});
const entry = (id: string, role: string, body: string | null, extra: Record<string, unknown> = {}, n = 1) => ({
	id, reference: `PE_${id}`, shortReference: id, planId: "PLAN_1", createdBy: user(1), updatedBy: user(1), role, body, scopeDirection: null, referencedEntityIds: [], supersededEntryIds: [],
	tombstone: false, revision: 1, contentHash: "p", createdAt: `2026-03-0${n}T10:00:00.000Z`, updatedAt: `2026-03-0${n}T10:00:00.000Z`, ...extra
});
const relation = (from: string, type: string, to: string, n: number) => ({ fromId: from, toId: to, type, createdBy: user(1), createdAt: `2026-04-0${n}T10:00:00.000Z` });
const input = {
	bundle: {
		initiative, entities: [initiative, prd, story, adr, issue1, issue2, plan, debt], prds: [prd], userStories: [story], adrs: [adr], issues: [issue1, issue2],
		fixLinks: [], subIssueLinks: [], blockerLinks: [], constrainsLinks: [], versionCoverage: []
	},
	commentsByIssueId: {
		ISS_1: [
			comment("K1", "ISS_1", "A comment.\n"),
			comment("K2", "ISS_1", null, { tombstone: true, referencedIssueIds: ["ISS_2", "ISS_3"] }),
			comment("K3", "ISS_1", "Unknown author.", { createdBy: user(9), updatedBy: user(9) })
		]
	},
	context: {
		context: {
			id: "CTX_1", reference: "CTX_1", shortReference: "CTX_1", createdBy: user(1), updatedBy: null, key: "INIT_1", scopeKind: "initiative", scopeEntityId: "INIT_1", scopeLabel: "Export title",
			title: "Context title", summary: "Context summary.", revision: 1, contentHash: "x", createdAt: "2026-01-01T10:00:00.000Z", updatedAt: "2026-01-01T10:00:00.000Z", exists: true
		},
		terms: [
			{ id: "T1", reference: "T1", shortReference: "T1", createdBy: user(1), updatedBy: user(2), term: "Order", definition: "A request", avoid: ["Purchase", "Request"], revision: 1, contentHash: "t", createdAt: "2026-01-01T10:00:00.000Z", updatedAt: "2026-01-01T10:00:00.000Z" },
			{ id: "T2", reference: "T2", shortReference: "T2", createdBy: user(1), updatedBy: user(1), term: "Item", definition: "A unit", avoid: [], revision: 1, contentHash: "t", createdAt: "2026-01-01T10:00:00.000Z", updatedAt: "2026-01-01T10:00:00.000Z" }
		]
	},
	relations: [
		relation("INIT_1", "tracks", "ISS_1", 1), relation("INIT_1", "tracks", "ISS_2", 2), relation("ISS_1", "blocks", "ISS_2", 3), relation("INIT_1", "owns", "PLAN_1", 4),
		relation("INIT_1", "tracks", "OUTSIDE_1", 5)
	],
	planEntries: [
		entry("E1", "question", "Which engine?", {}, 1),
		entry("E2", "decision", "Use PostgreSQL.", { referencedEntityIds: ["ISS_1", "ISS_2"], supersededEntryIds: ["E1"] }, 2),
		entry("E3", "scope", "Included thing.", { scopeDirection: "included" }, 3),
		entry("E4", "constraint", null, { tombstone: true, supersededEntryIds: ["MISSING"] }, 4),
		entry("E5", "preference", "Other plan.", { planId: "OTHER" }, 5)
	],
	users: [
		{ id: user(1), authenticationSubject: "subject-one", displayName: "User One", updatedAt: "2026-01-01T00:00:00.000Z" },
		{ id: user(3), authenticationSubject: "subject-three", displayName: null, updatedAt: "2026-01-01T00:00:00.000Z" }
	]
};

const fixed = new Date("2026-05-06T07:08:09.123Z");
const RealDate = Date;
globalThis.Date = class extends RealDate {
	constructor(...args: unknown[]) {
		super(...(args.length ? (args as [string]) : [fixed.toISOString()]));
	}
} as DateConstructor;

const here = import.meta.dir;
writeFileSync(path.join(here, "initiative-input.json"), `${JSON.stringify(input, null, "\t")}\n`);
writeFileSync(path.join(here, "initiative-report.md"), `${renderInitiativeMarkdownExport(input).trimEnd()}\n`);
const folder = path.join(here, "initiative-folder");
rmSync(folder, { recursive: true, force: true });
mkdirSync(folder, { recursive: true });
writeInitiativeDirectoryExport({ ...input, outputPath: folder, force: true });
const count = (dir: string): number => readdirSync(dir).reduce((sum, name) => sum + (statSync(path.join(dir, name)).isDirectory() ? count(path.join(dir, name)) : 1), 0);
console.log(`wrote ${count(folder)} folder files`);

// The project report: the snapshot is the initiative input plus an orphan, a project ADR, a shared glossary and a second, empty initiative.
const { renderProjectMarkdownExport } = await import(path.join(root, "packages/cli/src/export/export-markdown.ts"));
const second = entity("INIT_2", "initiative", "Empty initiative", "", {}, 9);
const orphan = entity("DEBT_9", "debt", "An orphan", "Orphan body.", { createdAt: "2026-01-10T10:00:00.000Z" }, 9);
const projectAdr = entity("ADR_9", "adr", "A project ADR", "Project ADR body.", { status: "accepted", createdAt: "2026-01-11T10:00:00.000Z" }, 9);
const sharedContext = { context: { ...input.context.context, scopeKind: "project", scopeEntityId: "PROJ_1", key: "default:PROJ_1", scopeLabel: "Project" }, terms: [] };
const snapshot = {
	generatedAt: "2026-05-06T07:08:09.000Z",
	users: input.users,
	issueComments: {},
	planEntries: input.planEntries,
	entities: [...input.bundle.entities, second, orphan, projectAdr],
	relations: input.relations,
	orphans: [orphan],
	projectAdrs: [projectAdr],
	initiatives: [input.bundle, { initiative: second, entities: [second], prds: [], userStories: [], adrs: [], issues: [], fixLinks: [], subIssueLinks: [], blockerLinks: [], constrainsLinks: [], versionCoverage: [] }],
	contexts: { shared: sharedContext, initiatives: [input.context] }
};
writeFileSync(path.join(here, "project-snapshot.json"), `${JSON.stringify({ snapshot, commentsByIssueId: input.commentsByIssueId }, null, "\t")}\n`);
writeFileSync(path.join(here, "project-report.md"), `${renderProjectMarkdownExport({ snapshot, commentsByIssueId: input.commentsByIssueId }).trimEnd()}\n`);
