import { createHash } from "node:crypto";

const UUID = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/gi;
const REFERENCE = /\b[A-Z]+(?:_[A-Z]+)*_[0-9A-HJKMNP-TV-Z]{26}\b/g;
const SHORT_REFERENCE = /\b[A-Z]+(?:_[A-Z]+)*_[0-9A-HJKMNP-TV-Z]{6}\b/g;
const SNAPSHOT_LINE = /(Snapshot: )([0-9a-f]{64})\b/g;
const TIMESTAMP = /\b\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})\b/g;

/**
 * Creates the approved normalizer for one recording. Each call has its own placeholder numbering,
 * so placeholders follow the order of first appearance in that recording.
 * `literals` maps exact strings (temporary paths, tenant) to placeholders; longer strings are replaced first.
 * Content hashes are not changed: they are deterministic, and a difference is a defect. A snapshot digest of an issue breakdown is the
 * exception: it hashes the target ID and reference, which are random in each recording, so its value is a placeholder. Before the
 * value becomes a placeholder, the normalizer computes the digest again from the target ID, the target reference and the issues of the
 * same object (the SHA-256 of their compact JSON) and fails when it differs, so a wrong digest cannot hide behind a placeholder.
 * The .NET tests also check the digest algorithm against fixed vectors.
 */
export function createNormalizer(literals: Record<string, string> = {}) {
	const tables = new Map<string, Map<string, string>>();
	const ordered = Object.entries(literals)
		.filter(([literal]) => literal.length > 0)
		.sort((a, b) => b[0].length - a[0].length);

	const token = (kind: string, value: string) => {
		let table = tables.get(kind);
		if (!table) tables.set(kind, (table = new Map()));
		let placeholder = table.get(value);
		if (!placeholder) table.set(value, (placeholder = `<${kind}#${table.size + 1}>`));
		return placeholder;
	};

	const normalizeString = (input: string): string => {
		let value = input.replace(/\r\n/g, "\n");
		for (const [literal, placeholder] of ordered) value = value.split(literal).join(placeholder);
		return value
			.replace(SNAPSHOT_LINE, (_, label: string, digest: string) => `${label}${token("digest", digest)}`)
			.replace(TIMESTAMP, "<timestamp>")
			.replace(UUID, (match) => token("uuid", match.toLowerCase()))
			.replace(REFERENCE, (match) => token("ref", match))
			.replace(SHORT_REFERENCE, (match) => token("sref", match));
	};

	const verifySnapshotDigest = (value: object, digest: string) => {
		const draft = value as Record<string, unknown>;
		const { targetId, targetReference, issues } = draft;
		if (typeof targetId !== "string" || typeof targetReference !== "string" || !Array.isArray(issues)) return;
		const expected = createHash("sha256").update(JSON.stringify({ targetId, targetReference, issues })).digest("hex");
		if (expected !== digest) throw new Error(`snapshotDigest ${digest} is not the SHA-256 of the target and issues (expected ${expected})`);
	};

	const normalize = (value: unknown): unknown => {
		if (typeof value === "string") return normalizeString(value);
		if (Array.isArray(value)) return value.map(normalize);
		if (value && typeof value === "object") {
			const sorted: Record<string, unknown> = {};
			const entries = Object.entries(value).map(([key, item]) => [normalizeString(key), item] as const);
			if (new Set(entries.map(([key]) => key)).size !== entries.length) throw new Error("normalization merges two object keys");
			for (const [key, item] of entries.sort((a, b) => (a[0] < b[0] ? -1 : a[0] > b[0] ? 1 : 0))) {
				if (key === "snapshotDigest" && typeof item === "string" && /^[0-9a-f]{64}$/.test(item)) {
					verifySnapshotDigest(value, item);
					sorted[key] = token("digest", item);
				} else {
					sorted[key] = normalize(item);
				}
			}
			return sorted;
		}
		return value;
	};

	return normalize;
}
