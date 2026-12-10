// Wire shapes of the instruction methods of the .NET host (src/AgentLogbook.Core/Rpc/InstructionRpc.cs).
// The instruction methods are JSON-RPC methods, so they are not in the OpenAPI document and have no generated type.
// The backend owns every rule of the instruction text (frontmatter split, include rules, revisions). This file only types the data.

export type InstructionKind = "agent" | "skill" | "fragment";

export type InstructionSource =
	| { type: "default"; revision: number; contentHash: string }
	| { type: "personal"; revision: number; contentHash: string }
	| { type: "override"; revision: number; contentHash: string; defaultVersion: string };

export type InstructionReleaseChanges = {
	defaultVersion: string;
	newerDefaultAvailable: boolean | null;
	defaultChanged: boolean;
	dependencies: { added: string[]; removed: string[]; changed: string[] };
};

/** One instruction of the catalog. `body` is the whole stored text. */
export type InstructionManagedItem = {
	key: string;
	kind: InstructionKind;
	body: string;
	source: InstructionSource;
	releaseChanges?: InstructionReleaseChanges;
};

export type InstructionCatalog = { version: string; items: InstructionManagedItem[] };

/** One instruction source for the editor: the backend gives the frontmatter block and the body apart. */
export type InstructionSourceResult = {
	key: string;
	kind: InstructionKind;
	frontmatter: string;
	body: string;
	source: InstructionSource;
	version: string;
	releaseChanges?: InstructionReleaseChanges;
};

export type InstructionHistory = { version: string; key: string; revisions: InstructionSourceResult[] };

export type InstructionComparison = {
	version: string;
	key: string;
	currentSource: InstructionSourceResult;
	defaultSource: InstructionSourceResult | null;
	different: boolean | null;
	newerDefaultVersions: string[];
};

export type InstructionDependencyInspection = {
	version: string;
	key: string;
	source: InstructionSource;
	dependencies: Array<{ key: string; direct: boolean; source: InstructionSource | null; reason?: "missing" | "not-fragment" }>;
	affectedInstructions: string[];
	modifiedFragments: string[];
};

/** The preview splits the expanded text in `frontmatter` and `body`. */
export type InstructionPreview = {
	key: string;
	kind: InstructionKind;
	frontmatter: string;
	body: string;
	source: InstructionSource;
	version: string;
	fragments: Array<{ key: string; source: InstructionSource }>;
	pending: true;
	pendingKeys: string[];
};

export type InstructionResetInspection = {
	version: string;
	key: string;
	currentSource: InstructionSourceResult;
	proposedSource: InstructionSourceResult;
	affectedInstructions: string[];
	modifiedFragments: string[];
};

export type InstructionExpectedRevision = { key: string; sourceType: "override" | "personal"; expectedRevision: number };

export type InstructionResetAllInspection = {
	version: string;
	owner: { type: "cloud"; tenantId: string; userId: string };
	overrides: Array<{ currentSource: InstructionSourceResult; proposedSource: InstructionSourceResult | null }>;
	personalFragments: InstructionSourceResult[];
	affectedInstructions: string[];
	expectedRevisions: InstructionExpectedRevision[];
};

/** A pending change. The editor sends `frontmatter` and `body` as two fields; the backend joins them. */
export type InstructionChange =
	| { operation: "save"; key: string; frontmatter: string; body: string; expectedRevision: number }
	| { operation: "remove"; key: string; expectedRevision: number };

export type InstructionChangesResult = {
	version: string;
	changes: Array<{ operation: "save" | "remove"; source: InstructionSourceResult }>;
};

export type InstructionFragmentErrorReason = "invalid-source" | "revision-conflict" | "referenced" | "already-exists" | "not-personal";

/** The structured error data of a refused instruction request (the `data` of the JSON-RPC error). */
export type InstructionErrorData =
	| { instructionError: true; reason: "invalid-source"; key: string | null }
	| { instructionWriteError: true; reason: "revision-conflict" | "invalid-source"; currentSource: InstructionSourceResult }
	| { instructionFragmentError: true; reason: InstructionFragmentErrorReason; currentSource?: InstructionSourceResult; affectedReferences: string[] };

/** A refused instruction request. It holds the message and the structured error data of the backend and parses nothing. */
export class InstructionRequestError extends Error {
	constructor(message: string, data?: InstructionErrorData) {
		super(message);
		this.name = "InstructionRequestError";
		this.data = data;
	}

	public readonly data: InstructionErrorData | undefined;
}

/** The whole stored text of a source: the frontmatter block and the body, as the backend joins them. */
export function instructionText(source: { frontmatter: string; body: string }): string {
	return source.frontmatter + source.body;
}
