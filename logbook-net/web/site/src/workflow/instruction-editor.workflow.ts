import { describe, expect, it, vi } from "vitest";
import { requests } from "./browser-setup.js";
import { clickSave, fragmentKeys, run, getJson, insertFragment, mountInstruction, postJson, readSource, skillKeys, type Source } from "./support.js";

// The instruction editor of the site, with the real store, against the real .NET Local API host and its database.
// Each test takes its own skill, so that the saves of one test do not change the revisions of another.
const skill = async (index: number) => (await skillKeys())[index]!;

describe("instruction editor against the real API", () => {
	it("keeps the frontmatter of a skill when the body is saved, and sends the two fields apart", async () => {
		const key = await skill(0);
		const before = await readSource(key);
		expect(before.frontmatter).toMatch(/^---\n[\s\S]*name: /);
		const mounted = await mountInstruction(key);

		const inserted = await insertFragment(mounted);
		requests.length = 0;
		clickSave(mounted);
		await vi.waitFor(() => expect(mounted.store.instructionSource.get()?.source.revision).toBe(before.source.revision + 1));

		const save = requests.find((request) => request.method === "POST" && request.path.startsWith("/api/instructions/source"));
		expect(save?.body).toMatchObject({ key, frontmatter: before.frontmatter, expectedRevision: before.source.revision });
		expect(typeof (save!.body as { body: unknown }).body).toBe("string");
		const after = await readSource(key);
		expect(after.frontmatter).toBe(before.frontmatter);
		expect(after.body).toContain(`<!-- include:${inserted} -->`);
		expect(after.source.type).toBe("override");
		expect(mounted.store.instructionSource.get()?.frontmatter).toBe(before.frontmatter);
	});

	it("refuses a changed frontmatter as a request that is not valid, and accepts the stored frontmatter with a new body", async () => {
		const key = await skill(1);
		const before = await readSource(key);

		const changed = await postJson("/api/instructions/source", { key, frontmatter: "---\nname: other\n---\n", body: "\nx\n", expectedRevision: before.source.revision });
		expect(changed.status).toBe(400);
		expect(changed.headers.get("content-type")).toContain("text/plain");
		expect(await changed.text()).toBe("Plugin frontmatter is read-only.");
		expect((await readSource(key)).source.revision).toBe(before.source.revision);

		const saved = await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: `\nOnly the body changes ${run}.\n`, expectedRevision: before.source.revision });
		expect(saved.status).toBe(200);
		const result = await saved.json() as Source;
		expect(result.frontmatter).toBe(before.frontmatter);
		expect(result.body).toBe(`\nOnly the body changes ${run}.\n`);
		expect(result.source).toMatchObject({ type: "override", revision: before.source.revision + 1 });
	});

	it("saves several instructions in one commit with separate fields through the store", async () => {
		const keys = [await skill(2), await skill(3)];
		const before = await Promise.all(keys.map(readSource));
		const mounted = await mountInstruction(keys[0]!);

		const result = await mounted.store.commitInstructionChanges(before.map((source, index) => ({
			operation: "save" as const, key: source.key, frontmatter: source.frontmatter, body: `\nTogether ${index} ${run}.\n`, expectedRevision: source.source.revision
		})));

		expect(result.changes).toHaveLength(2);
		const after = await Promise.all(keys.map(readSource));
		after.forEach((source, index) => {
			expect(source.frontmatter).toBe(before[index]!.frontmatter);
			expect(source.body).toBe(`\nTogether ${index} ${run}.\n`);
			expect(source.source.revision).toBe(before[index]!.source.revision + 1);
		});
		const commit = requests.find((request) => request.path.startsWith("/api/instructions/changes"));
		expect((commit!.body as { changes: { frontmatter: string }[] }).changes.map((change) => change.frontmatter)).toEqual(before.map((source) => source.frontmatter));
	});

	it("shows the conflict panel with the current source when the revision is stale, and saves against it only after a choice", async () => {
		const key = await skill(4);
		const before = await readSource(key);
		const mounted = await mountInstruction(key);
		const inserted = await insertFragment(mounted);

		const other = await postJson("/api/instructions/source", { key, frontmatter: before.frontmatter, body: `\nSaved by another person ${run}.\n`, expectedRevision: before.source.revision });
		expect(other.status).toBe(200);
		const { view, store } = mounted;
		requests.length = 0;
		clickSave(mounted);

		await vi.waitFor(() => expect(view.shadowRoot!.querySelector("[data-current-instruction]")).toBeTruthy());
		expect(view.shadowRoot!.querySelector("[data-current-instruction]")!.textContent).toContain(`Saved by another person ${run}.`);
		expect(view.shadowRoot!.textContent).toContain(`Editing revision ${before.source.revision}`);
		expect(view.shadowRoot!.textContent).toContain(`Saved revision ${before.source.revision + 1}`);
		expect(view.shadowRoot!.querySelector('[role="alert"]')).toBeTruthy();
		expect(store.instructionConflict.get()?.body).toBe(`\nSaved by another person ${run}.\n`);
		// The structured refusal carries the current source: the store needs no second read for it.
		expect(requests.filter((request) => request.method === "GET" && request.path.startsWith("/api/instructions/source"))).toHaveLength(0);
		expect((await readSource(key)).body).toBe(`\nSaved by another person ${run}.\n`);

		view.shadowRoot!.querySelector<HTMLButtonElement>("[data-retry-instruction-save]")!.click();
		await vi.waitFor(() => expect(store.instructionSource.get()?.source.revision).toBe(before.source.revision + 2));
		expect(view.shadowRoot!.querySelector("[data-current-instruction]")).toBeNull();
		expect((await readSource(key)).body).toContain(`<!-- include:${inserted} -->`);
	});

	it("shows the source apart from the preview, and expands the includes only in the preview", async () => {
		const [key] = [await skill(5)];
		const before = await readSource(key);
		const mounted = await mountInstruction(key);
		const inserted = await insertFragment(mounted);
		const fragment = await readSource(inserted);
		const { view } = mounted;

		view.shadowRoot!.querySelector<HTMLButtonElement>('[data-instruction-view="preview"]')!.click();
		await vi.waitFor(() => expect(view.shadowRoot!.querySelector("[data-assembled-text]")).toBeTruthy());

		const assembled = view.shadowRoot!.querySelector("[data-assembled-text]")!.textContent!;
		expect(assembled).not.toContain(`<!-- include:${inserted} -->`);
		expect(assembled).toContain(fragment.body.trim().split("\n")[0]!.trim());
		expect(assembled.startsWith(before.frontmatter)).toBe(true);
		expect(view.shadowRoot!.querySelector("[data-instruction-preview]")).toBeTruthy();
		// The preview is a read: it saves nothing.
		expect((await readSource(key)).source.revision).toBe(before.source.revision);

		view.shadowRoot!.querySelector<HTMLButtonElement>('[data-instruction-view="edit"]')!.click();
		await view.updateComplete;
		expect(view.shadowRoot!.querySelector<HTMLButtonElement>("[data-save-instruction]")!.disabled).toBe(false);
		const source = await mounted.editor.readMarkdown();
		expect(source).toContain(`<!-- include:${inserted} -->`);
	});

	it("shows the saved source in the compare view, and the history route lists the stored revisions", async () => {
		const key = await skill(6);
		const before = await readSource(key);
		const mounted = await mountInstruction(key);
		const saved = await mounted.store.saveInstructionSource(`\nA saved body ${run}.\n`, before.source.revision);
		expect(saved).toBe(true);
		await mounted.view.updateComplete;

		mounted.view.shadowRoot!.querySelector<HTMLButtonElement>('[data-instruction-view="compare"]')!.click();
		await vi.waitFor(() => expect(mounted.view.shadowRoot!.querySelector('[aria-label="Source differences"]')?.textContent).toContain(`A saved body ${run}.`));
		mounted.view.shadowRoot!.querySelector<HTMLButtonElement>('[data-instruction-view="history"]')!.click();
		const history = await getJson<{ revisions: Source[] }>(`/api/instructions/history?key=${encodeURIComponent(key)}`);
		expect(history.revisions.map((revision) => revision.source.revision)).toContain(before.source.revision + 1);
		const stored = await getJson<Source>(`/api/instructions/revision?key=${encodeURIComponent(key)}&revision=${before.source.revision + 1}`);
		expect(stored.body).toBe(`\nA saved body ${run}.\n`);
		expect(stored.frontmatter).toBe(before.frontmatter);
	});

	it("opens the fragments that the catalog lists as separate documents with empty frontmatter", async () => {
		const [fragment] = await fragmentKeys();
		const source = await readSource(fragment!);
		expect(source.kind).toBe("fragment");
		expect(source.frontmatter).toBe("");
	});
});
