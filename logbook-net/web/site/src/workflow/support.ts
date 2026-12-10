import { expect, vi } from "vitest";
import { AgentLogbookStore } from "../services/agent-logbook-store.js";
import "../components/instructions-view.js";
import { apiUrl } from "./browser-setup.js";

export type Source = { key: string; kind: string; frontmatter: string; body: string; version: string; source: { type: string; revision: number; contentHash: string } };

export async function getJson<T = any>(path: string): Promise<T> {
	const response = await fetch(path);
	if (!response.ok) throw new Error(`${path} answered ${response.status}.`);
	return response.json() as Promise<T>;
}

export function postJson(path: string, body: unknown) {
	return fetch(path, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
}

export const readSource = (key: string) => getJson<Source>(`/api/instructions/source?key=${encodeURIComponent(key)}`);

/** Makes the saved texts different on each run, so that a run on a used database still changes the stored text. */
export const run = Date.now().toString(36);

/** The skill keys. Each test takes its own skill by index: the database is shared. The tests need ten skills. */
export async function skillKeys(): Promise<string[]> {
	const catalog = await getJson<{ items: { key: string; kind: string }[] }>("/api/instructions/catalog");
	const keys = catalog.items.filter((item) => item.kind === "skill").map((item) => item.key).sort();
	if (keys.length < 10) throw new Error(`The workflow tests need ten skills in the catalog, found ${keys.length}.`);
	return keys;
}

export async function fragmentKeys(): Promise<string[]> {
	const catalog = await getJson<{ items: { key: string; kind: string }[] }>("/api/instructions/catalog");
	return catalog.items.filter((item) => item.kind === "fragment").map((item) => item.key).sort();
}

/** Opens the instruction page of the site on the real host, with the editor of the skill ready. */
export async function mountInstruction(key: string) {
	const store = new AgentLogbookStore();
	await store.openInstructions();
	store.selectInstructionCategory("skill");
	await store.selectInstruction(key);
	const view = document.createElement("agent-logbook-instructions-view");
	view.store = store;
	document.body.append(view);
	await view.updateComplete;
	const editor = view.shadowRoot!.querySelector("agent-logbook-instruction-editor")!;
	await vi.waitFor(() => expect(editor.shadowRoot?.querySelector('[contenteditable="true"]')).toBeTruthy());
	return { store, view, editor };
}

type Mounted = Awaited<ReturnType<typeof mountInstruction>>;

/** Edits the document with the fragment picker, as a person does, and returns the key of the fragment that was inserted. */
export async function insertFragment({ view, editor }: Mounted): Promise<string> {
	editor.shadowRoot!.querySelector<HTMLButtonElement>("[data-insert-fragment]")!.click();
	await editor.updateComplete;
	const choice = editor.shadowRoot!.querySelector<HTMLButtonElement>("[data-fragment-key]")!;
	const key = choice.dataset.fragmentKey!;
	choice.click();
	await vi.waitFor(() => expect(view.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-instruction]")!.disabled).toBe(false));
	return key;
}

export function clickSave({ view }: Mounted) {
	view.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-instruction]")!.click();
}

export const hostUrl = apiUrl;
